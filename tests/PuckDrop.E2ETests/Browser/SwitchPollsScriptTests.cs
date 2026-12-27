using System.Diagnostics;
using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Microsoft.Playwright;
using Xunit;

namespace PuckDrop.E2ETests.Browser;

/// <summary>
/// Runs scripts/switch-polls-to-reveal-at-close.cs, the one-off for issue #42, against polls as they
/// were stored before pickReveal existed. Delete it along with the script.
/// </summary>
/// <remarks>
/// The old polls are copies of one the app itself saved, with pickReveal taken off, so their keys and
/// date formats are the real ones.
/// </remarks>
[Collection(E2ETestCollection.Name)]
public class SwitchPollsScriptTests(AppHostFixture fixture)
{
    private const string TableName = "PuckDrop";
    private const string Switched = "WhenVotingCloses";

    [Fact]
    public async Task SwitchesOnlyPollsStillToTakePicks_OnBothCopies_AndOnlyWithApply()
    {
        var ct = TestContext.Current.CancellationToken;
        using var dynamoDb = new AmazonDynamoDBClient(
            new BasicAWSCredentials("local", "local"),
            new AmazonDynamoDBConfig { ServiceURL = fixture.DynamoDbEndpoint.ToString() });

        var adminSession = await fixture.LoginAndCaptureSessionAsync(TestData.AdminUsername, TestData.AdminPassword);
        await using var adminContext = await fixture.NewAuthenticatedBrowserContextAsync(adminSession);
        var admin = await adminContext.NewPageAsync();
        await fixture.GotoWithBootstrapRetryAsync(admin, new Uri(fixture.BlazorBaseUri, "admin/polls").ToString());
        await AdminPollActions.CreatePollAsync(admin, $"E2E Switch {Guid.NewGuid():N}");
        var template = await ReadCopiesAsync(dynamoDb, admin.Url.Split('/')[^2], ct);
        Assert.All(template, copy => Assert.Equal(Switched, copy["pickReveal"].S));

        var future = DateTime.UtcNow.AddHours(6);
        var past = DateTime.UtcNow.AddHours(-1);
        var saved = new List<Dictionary<string, AttributeValue>>();
        try
        {
            var draft = await SaveOldPollAsync("Draft", past);
            var open = await SaveOldPollAsync("Open", future);
            var openPastDeadline = await SaveOldPollAsync("Open", past);
            var closed = await SaveOldPollAsync("Closed", past);
            var scored = await SaveOldPollAsync("Scored", past);
            var cancelled = await SaveOldPollAsync("Cancelled", future);
            var alreadySet = await SaveOldPollAsync("Open", future, "AfterScoring");

            // Without --apply it only lists them
            var dryRun = await RunScriptAsync(ct);
            Assert.Contains("Nothing was changed.", dryRun);
            await ExpectAsync(open, null);

            var applied = await RunScriptAsync(ct, "--apply");

            await ExpectAsync(draft, Switched);
            await ExpectAsync(open, Switched);
            foreach (var pollId in new[] { openPastDeadline, closed, scored, cancelled })
                await ExpectAsync(pollId, null);
            await ExpectAsync(alreadySet, "AfterScoring");
            Assert.Contains(applied.Split('\n'), line => line.StartsWith("CHECK") && line.Contains(alreadySet));

            // Safe to run twice
            Assert.StartsWith("0 switched", (await RunScriptAsync(ct, "--apply")).Trim().Split('\n')[^1]);
        }
        finally
        {
            // An Open poll left behind would take Home's top spot from the tests after this one
            foreach (var copy in saved)
                await dynamoDb.DeleteItemAsync(TableName, new() { ["PK"] = copy["PK"], ["SK"] = copy["SK"] }, CancellationToken.None);
        }

        async Task<string> SaveOldPollAsync(string status, DateTime deadline, string? pickReveal = null)
        {
            var templateId = template[0]["pollId"].S;
            var pollId = $"{templateId}-{status}-{Guid.NewGuid():N}";
            foreach (var original in template)
            {
                var copy = original.ToDictionary(
                    a => a.Key, a => a.Value.S is { } s ? new AttributeValue(s.Replace(templateId, pollId)) : a.Value);
                copy["status"] = new(status);
                copy["deadline"] = new(deadline.ToString(CultureInfo.InvariantCulture));
                if (copy.ContainsKey("GSI2PK"))
                {
                    copy["GSI2PK"] = new($"SEASON#{copy["seasonId"].S}#STATUS#{status}");
                    copy["GSI2SK"] = new($"DEADLINE#{deadline:O}");
                }

                copy.Remove("pickReveal");
                if (pickReveal is not null)
                    copy["pickReveal"] = new(pickReveal);

                await dynamoDb.PutItemAsync(TableName, copy, ct);
                saved.Add(copy);
            }

            return pollId;
        }

        async Task ExpectAsync(string pollId, string? pickReveal)
        {
            var copies = await ReadCopiesAsync(dynamoDb, pollId, ct);
            Assert.All(copies, copy => Assert.Equal(pickReveal, copy.GetValueOrDefault("pickReveal")?.S));
        }
    }

    /// <summary>A poll's two copies: its own item, then the season's.</summary>
    private static async Task<List<Dictionary<string, AttributeValue>>> ReadCopiesAsync(
        IAmazonDynamoDB dynamoDb, string pollId, CancellationToken ct)
    {
        var poll = await dynamoDb.GetItemAsync(
            TableName, new() { ["PK"] = new($"POLL#{pollId}"), ["SK"] = new("POLL") }, consistentRead: true, ct);
        var season = await dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = TableName,
            ConsistentRead = true,
            KeyConditionExpression = "PK = :season AND begins_with(SK, :poll)",
            FilterExpression = "pollId = :pollId",
            ExpressionAttributeValues = new()
            {
                [":season"] = new($"SEASON#{poll.Item["seasonId"].S}"),
                [":poll"] = new("POLL#"),
                [":pollId"] = new(pollId)
            }
        }, ct);
        return [poll.Item, Assert.Single(season.Items)];
    }

    private async Task<string> RunScriptAsync(CancellationToken ct, params string[] arguments)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "PuckDrop.slnx")))
            root = root.Parent ?? throw new DirectoryNotFoundException("No PuckDrop.slnx above the test output.");

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in (string[])["run", "scripts/switch-polls-to-reveal-at-close.cs", "--", .. arguments])
            start.ArgumentList.Add(argument);
        start.Environment["AWS_ENDPOINT_URL_DYNAMODB"] = fixture.DynamoDbEndpoint.ToString();
        start.Environment["AWS_ACCESS_KEY_ID"] = "local";
        start.Environment["AWS_SECRET_ACCESS_KEY"] = "local";
        start.Environment["AWS_REGION"] = "eu-west-2";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}\n{await output}\n{await error}");
        return await output;
    }
}
