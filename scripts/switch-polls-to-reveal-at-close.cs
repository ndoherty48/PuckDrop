#:project ../API/src/PuckDrop.Infrastructure/PuckDrop.Infrastructure.csproj
#:property PublishAot=false

// One-off, for the release that added pickReveal (issue #42). Delete it, and its E2E test, once run.
//
// Polls saved before that release have no pickReveal, which reads as AfterScoring. This sets
// WhenVotingCloses on the ones that haven't stopped taking picks: Drafts, and Open polls whose
// deadline is still ahead. Everything else is left alone.
//
//   dotnet run scripts/switch-polls-to-reveal-at-close.cs              lists what would change
//   dotnet run scripts/switch-polls-to-reveal-at-close.cs -- --apply   changes it
//
// Saving an old poll after the release but before this runs writes AfterScoring on it, just as an admin
// choosing it would. Those are listed as CHECK and never changed: switch them on Edit poll if need be.
//
// Uses the usual AWS credentials and region (AWS_PROFILE, AWS_REGION). Safe to run again.

using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using PuckDrop.Domain.Enums;
using PuckDrop.Infrastructure.DynamoDb;

if (args.Except(["--apply"]).Any())
{
    Console.Error.WriteLine("Usage: dotnet run scripts/switch-polls-to-reveal-at-close.cs [-- --apply]");
    return 2;
}

var apply = args.Contains("--apply");
var utcNow = DateTime.UtcNow;
using var dynamoDb = new AmazonDynamoDBClient();

var polls = new List<Dictionary<string, AttributeValue>>();
Dictionary<string, AttributeValue>? startKey = null;
do
{
    var page = await dynamoDb.ScanAsync(new ScanRequest
    {
        TableName = DynamoDbKeys.TableName,
        ConsistentRead = true,
        ExclusiveStartKey = startKey,
        // The main copy of each poll; the season's copy is found from it below
        FilterExpression = "SK = :poll AND (attribute_not_exists(pickReveal) OR pickReveal = :afterScoring)",
        ExpressionAttributeValues = new()
        {
            [":poll"] = new(DynamoDbKeys.PollSK),
            [":afterScoring"] = new(nameof(PickReveal.AfterScoring))
        }
    });
    polls.AddRange(page.Items ?? []);
    startKey = page.LastEvaluatedKey;
} while (startKey is { Count: > 0 });

int switched = 0, left = 0, toCheck = 0, changedMeanwhile = 0;
foreach (var poll in polls)
{
    var name = $"{poll["title"].S} ({poll["status"].S}, {poll["pollId"].S})";
    if (!IsStillToTakePicks(poll))
    {
        left++;
        Console.WriteLine($"Leave   {name}");
        continue;
    }

    if (poll.ContainsKey("pickReveal"))
    {
        toCheck++;
        Console.WriteLine($"CHECK   {name}: already set to After scoring, by an admin or by a save since the release.");
        continue;
    }

    if (apply && !await TrySwitchAsync(poll))
    {
        changedMeanwhile++;
        Console.WriteLine($"SKIPPED {name}: it changed while this was running. Run this again.");
        continue;
    }

    switched++;
    Console.WriteLine($"Switch  {name}");
}

Console.WriteLine($"{switched} {(apply ? "switched" : "to switch")}, {left} left alone, {toCheck} to check, {changedMeanwhile} skipped.");
if (!apply && switched > 0)
    Console.WriteLine("Nothing was changed. Add -- --apply to change them.");
return changedMeanwhile == 0 ? 0 : 1;

bool IsStillToTakePicks(Dictionary<string, AttributeValue> poll) => poll["status"].S switch
{
    nameof(PollStatus.Draft) => true,
    nameof(PollStatus.Open) => Deadline(poll) > utcNow,
    _ => false
};

// From the index key, which is always ISO 8601: the deadline attribute is written in whatever
// date format the machine that saved it uses. It's UTC, though a re-saved poll loses the Z.
static DateTime Deadline(Dictionary<string, AttributeValue> poll) => DateTime.Parse(
    poll["GSI2SK"].S["DEADLINE#".Length..], CultureInfo.InvariantCulture,
    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

async Task<bool> TrySwitchAsync(Dictionary<string, AttributeValue> poll)
{
    // The date is in the season copy's key as yyyy-MM-dd but in the attribute in a local format,
    // so the copy is found by its poll ID rather than by rebuilding the key.
    var seasonCopies = await dynamoDb.QueryAsync(new QueryRequest
    {
        TableName = DynamoDbKeys.TableName,
        ConsistentRead = true,
        KeyConditionExpression = "PK = :season AND begins_with(SK, :poll)",
        FilterExpression = "pollId = :pollId",
        ExpressionAttributeValues = new()
        {
            [":season"] = new(DynamoDbKeys.SeasonPK(poll["seasonId"].S)),
            [":poll"] = new("POLL#"),
            [":pollId"] = poll["pollId"]
        }
    });
    if (seasonCopies.Items is not [var seasonCopy])
        return false;

    try
    {
        await dynamoDb.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems = [Switch(poll), Switch(seasonCopy)]
        });
        return true;
    }
    catch (TransactionCanceledException ex)
        when (ex.CancellationReasons?.Any(r => r.Code is "ConditionalCheckFailed" or "TransactionConflict") == true)
    {
        return false;
    }

    // Only if it's still as it was read, so an admin's save in between always wins
    TransactWriteItem Switch(Dictionary<string, AttributeValue> copy) => new()
    {
        Update = new Update
        {
            TableName = DynamoDbKeys.TableName,
            Key = new() { ["PK"] = copy["PK"], ["SK"] = copy["SK"] },
            UpdateExpression = "SET pickReveal = :reveal",
            ConditionExpression = "attribute_not_exists(pickReveal) AND #status = :status AND deadline = :deadline",
            ExpressionAttributeNames = new() { ["#status"] = "status" },
            ExpressionAttributeValues = new()
            {
                [":reveal"] = new(nameof(PickReveal.WhenVotingCloses)),
                [":status"] = poll["status"],
                [":deadline"] = poll["deadline"]
            }
        }
    };
}
