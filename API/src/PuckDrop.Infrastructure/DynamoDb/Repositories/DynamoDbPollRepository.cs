using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;
using PuckDrop.Application.Models;
using PuckDrop.Application.Repositories;
using PuckDrop.Infrastructure.DynamoDb.Items;
using PuckDrop.Infrastructure.DynamoDb.Mappers;

namespace PuckDrop.Infrastructure.DynamoDb.Repositories;

public class DynamoDbPollRepository(IAmazonDynamoDB dynamoDb) : IPollRepository
{

    public async Task<GameDayPoll?> GetByIdAsync(string pollId, CancellationToken cancellationToken = default)
    {
        var response = await dynamoDb.GetItemAsync(new GetItemRequest
        {
            TableName = DynamoDbKeys.TableName,
            Key = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new(DynamoDbKeys.PollPK(pollId)),
                ["SK"] = new(DynamoDbKeys.PollSK)
            }
        }, cancellationToken);

        if (!response.IsItemSet)
            return null;

        return MapPollFromAttributes(response.Item);
    }

    public async Task<PollWithQuestions?> GetWithQuestionsAsync(
        string pollId, CancellationToken cancellationToken = default)
    {
        // Query GSI1 to get poll + questions + options in a single query
        var response = await dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = DynamoDbKeys.TableName,
            IndexName = DynamoDbKeys.GSI1IndexName,
            KeyConditionExpression = "GSI1PK = :pk",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":pk"] = new(DynamoDbKeys.PollPK(pollId))
            }
        }, cancellationToken);

        if (response.Items.Count == 0)
            return null;

        GameDayPoll? poll = null;
        var questions = new List<Question>();
        var options = new List<Option>();

        foreach (var item in response.Items)
        {
            var sk = item["GSI1SK"].S;

            if (sk == DynamoDbKeys.PollSK)
            {
                poll = MapPollFromAttributes(item);
            }
            else if (sk.StartsWith("Q#"))
            {
                questions.Add(MapQuestionFromAttributes(item));
            }
            else if (sk.StartsWith("OPT#"))
            {
                options.Add(MapOptionFromAttributes(item));
            }
        }

        if (poll is null)
            return null;

        return new PollWithQuestions(poll, questions, options);
    }

    public async Task<IReadOnlyList<GameDayPoll>> ListBySeasonAsync(string seasonId, CancellationToken cancellationToken = default)
    {
        var response = await dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = DynamoDbKeys.TableName,
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :skPrefix)",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":pk"] = new(DynamoDbKeys.SeasonPK(seasonId)),
                [":skPrefix"] = new("POLL#")
            }
        }, cancellationToken);

        return response.Items.Select(MapPollFromAttributes).ToList();
    }

    public async Task<IReadOnlyList<GameDayPoll>> GetActiveAsync(string seasonId, CancellationToken cancellationToken = default)
    {
        var response = await dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = DynamoDbKeys.TableName,
            IndexName = DynamoDbKeys.GSI2IndexName,
            KeyConditionExpression = "GSI2PK = :pk",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":pk"] = new(DynamoDbKeys.GSI2PK_PollStatus(seasonId, PollStatus.Open.ToString()))
            }
        }, cancellationToken);

        return response.Items.Select(MapPollFromAttributes).ToList();
    }

    public async Task SavePollAsync(
        GameDayPoll poll, DateOnly? previousGameDate = null, PollStatus? expectedStatus = null,
        CancellationToken cancellationToken = default)
    {
        var mainItem = ToPollAttributes(DynamoDbMapper.ToItem(poll));
        var collectionItem = ToPollAttributes(DynamoDbMapper.ToSeasonCollectionItem(poll));

        var mainPut = new Put { TableName = DynamoDbKeys.TableName, Item = mainItem };
        if (expectedStatus is { } expected)
        {
            mainPut.ConditionExpression = "#status = :expected";
            mainPut.ExpressionAttributeNames = new() { ["#status"] = "status" };
            mainPut.ExpressionAttributeValues = new() { [":expected"] = new(expected.ToString()) };
        }

        var transactItems = new List<TransactWriteItem>
        {
            new() { Put = mainPut },
            new() { Put = new Put { TableName = DynamoDbKeys.TableName, Item = collectionItem } }
        };

        // The season-collection copy's SK is keyed by game date, so a date change needs the old
        // copy deleted or it's left behind as a stale duplicate alongside the new one.
        if (previousGameDate is { } previous && previous != poll.GameDate)
        {
            transactItems.Add(new TransactWriteItem
            {
                Delete = new Delete
                {
                    TableName = DynamoDbKeys.TableName,
                    Key = new Dictionary<string, AttributeValue>
                    {
                        ["PK"] = new(DynamoDbKeys.SeasonPK(poll.SeasonId)),
                        ["SK"] = new(DynamoDbKeys.PollSeasonSK(previous, poll.PollId))
                    }
                }
            });
        }

        try
        {
            await dynamoDb.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems = transactItems
            }, cancellationToken);
        }
        catch (TransactionCanceledException ex)
            when (ex.CancellationReasons?.Any(r => r.Code == "ConditionalCheckFailed") == true)
        {
            throw new InvalidOperationException(
                "This poll's status changed while you were saving. Reload the page and try again.", ex);
        }
    }

    public async Task SaveQuestionAsync(Question question, IReadOnlyList<Option> options, CancellationToken cancellationToken = default)
    {
        var transactItems = new List<TransactWriteItem>
        {
            new() { Put = new Put { TableName = DynamoDbKeys.TableName, Item = ToQuestionAttributes(DynamoDbMapper.ToItem(question)) } }
        };

        foreach (var option in options)
        {
            transactItems.Add(new TransactWriteItem
            {
                Put = new Put { TableName = DynamoDbKeys.TableName, Item = ToOptionAttributes(DynamoDbMapper.ToItem(option, question.PollId)) }
            });
        }

        await dynamoDb.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems = transactItems
        }, cancellationToken);
    }

    public async Task DeleteQuestionAsync(string pollId, string questionId, CancellationToken cancellationToken = default)
    {
        // Read the poll's whole item collection (poll + questions + options) and pick out the
        // target question below. The question's SK carries its sort order before its id
        // (Q#{sortOrder}#{questionId}), so there's no begins_with that selects one question by
        // id, and SK is a key attribute so it can't go in a FilterExpression either.
        var response = await dynamoDb.QueryAsync(new QueryRequest
        {
            TableName = DynamoDbKeys.TableName,
            KeyConditionExpression = "PK = :pk",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":pk"] = new(DynamoDbKeys.PollPK(pollId))
            }
        }, cancellationToken);

        var transactItems = new List<TransactWriteItem>();

        foreach (var item in response.Items)
        {
            var sk = item["SK"].S;

            // Match the specific question or its options
            bool isTargetQuestion = sk.StartsWith(DynamoDbKeys.QuestionSKPrefix) && item.ContainsKey("questionId") && item["questionId"].S == questionId;
            bool isTargetOption = sk.StartsWith($"{DynamoDbKeys.OptionSKPrefix}{questionId}#");

            if (isTargetQuestion || isTargetOption)
            {
                transactItems.Add(new TransactWriteItem
                {
                    Delete = new Delete
                    {
                        TableName = DynamoDbKeys.TableName,
                        Key = new Dictionary<string, AttributeValue>
                        {
                            ["PK"] = item["PK"],
                            ["SK"] = item["SK"]
                        }
                    }
                });
            }
        }

        if (transactItems.Count > 0)
        {
            await dynamoDb.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems = transactItems
            }, cancellationToken);
        }
    }

    public async Task UpdateQuestionsAsync(IReadOnlyList<Question> questions, CancellationToken cancellationToken = default)
    {
        // A transaction with zero items is a ValidationException, not a no-op.
        if (questions.Count == 0) return;

        // An update of correctOptionId alone, not a Put of the whole item: a Put would write back
        // the wording scoring read, undoing a rewording that landed in between.
        var transactItems = questions.Select(q => new TransactWriteItem
        {
            Update = q.CorrectOptionId is { } correctOptionId
                ? new Update
                {
                    TableName = DynamoDbKeys.TableName,
                    Key = QuestionKey(q),
                    UpdateExpression = "SET correctOptionId = :correctOptionId",
                    ConditionExpression = "attribute_exists(PK)",
                    ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                    {
                        [":correctOptionId"] = new(correctOptionId)
                    }
                }
                : new Update
                {
                    TableName = DynamoDbKeys.TableName,
                    Key = QuestionKey(q),
                    UpdateExpression = "REMOVE correctOptionId",
                    ConditionExpression = "attribute_exists(PK)"
                }
        }).ToList();

        await WriteToExistingItemsAsync(transactItems,
            $"A question in poll '{questions[0].PollId}' no longer exists.", cancellationToken);
    }

    public async Task RewordQuestionAsync(
        Question question, IReadOnlyList<Option> options, CancellationToken cancellationToken = default)
    {
        // Updates of the text alone, not Puts: a Put would write back whatever correct option was
        // read, undoing a re-score that landed in between. attribute_exists stops an update from
        // quietly creating a half-item for a question or option deleted since it was read.
        // "text" isn't a DynamoDB reserved word, but it's aliased anyway so it never matters.
        var transactItems = new List<TransactWriteItem>
        {
            new() { Update = TextUpdate(QuestionKey(question), question.Text) }
        };

        transactItems.AddRange(options.Select(o => new TransactWriteItem
        {
            Update = TextUpdate(new Dictionary<string, AttributeValue>
            {
                ["PK"] = new(DynamoDbKeys.PollPK(question.PollId)),
                ["SK"] = new(DynamoDbKeys.OptionSK(o.QuestionId, o.SortOrder))
            }, o.Text)
        }));

        await WriteToExistingItemsAsync(transactItems,
            $"Question '{question.QuestionId}' or one of its options no longer exists.", cancellationToken);

        static Update TextUpdate(Dictionary<string, AttributeValue> key, string text) => new()
        {
            TableName = DynamoDbKeys.TableName,
            Key = key,
            UpdateExpression = "SET #text = :text",
            ConditionExpression = "attribute_exists(PK)",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#text"] = "text" },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":text"] = new(text) }
        };
    }

    /// <summary>
    /// Runs a transaction of updates conditioned on attribute_exists(PK), turning a failed
    /// condition - an item deleted since it was read, e.g. by another admin - into a
    /// KeyNotFoundException (a 404) rather than an unmapped TransactionCanceledException (a 500).
    /// </summary>
    private async Task WriteToExistingItemsAsync(
        List<TransactWriteItem> transactItems, string notFoundMessage, CancellationToken cancellationToken)
    {
        try
        {
            await dynamoDb.TransactWriteItemsAsync(new TransactWriteItemsRequest
            {
                TransactItems = transactItems
            }, cancellationToken);
        }
        catch (TransactionCanceledException ex)
            when (ex.CancellationReasons?.Any(r => r.Code == "ConditionalCheckFailed") == true)
        {
            throw new KeyNotFoundException(notFoundMessage, ex);
        }
    }

    private static Dictionary<string, AttributeValue> QuestionKey(Question question) => new()
    {
        ["PK"] = new(DynamoDbKeys.PollPK(question.PollId)),
        ["SK"] = new(DynamoDbKeys.QuestionSK(question.SortOrder, question.QuestionId))
    };

    // ─── Attribute Helpers ────────────────────────────────────────────────────

    private static Dictionary<string, AttributeValue> ToPollAttributes(PollItem item)
    {
        var attrs = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new(item.PK),
            ["SK"] = new(item.SK),
            ["pollId"] = new(item.PollId),
            ["seasonId"] = new(item.SeasonId),
            ["gameDate"] = new(item.GameDate.ToString()),
            ["title"] = new(item.Title),
            ["deadline"] = new(item.Deadline.ToString()),
            ["status"] = new(item.Status),
            ["createdBy"] = new(item.CreatedBy),
            ["createdAt"] = new(item.CreatedAt.ToString())
        };

        if (item.GSI1PK is not null) attrs["GSI1PK"] = new(item.GSI1PK);
        if (item.GSI1SK is not null) attrs["GSI1SK"] = new(item.GSI1SK);
        if (item.GSI2PK is not null) attrs["GSI2PK"] = new(item.GSI2PK);
        if (item.GSI2SK is not null) attrs["GSI2SK"] = new(item.GSI2SK);
        if (item.PickReveal is not null) attrs["pickReveal"] = new(item.PickReveal);
        if (item.CancelledFromStatus is not null) attrs["cancelledFromStatus"] = new(item.CancelledFromStatus);
        if (item.CancellationReason is not null) attrs["cancellationReason"] = new(item.CancellationReason);
        if (item.CancelledBy is not null) attrs["cancelledBy"] = new(item.CancelledBy);
        if (item.CancelledByName is not null) attrs["cancelledByName"] = new(item.CancelledByName);
        if (item.CancelledAt is not null) attrs["cancelledAt"] = new(item.CancelledAt.Value.ToString());

        return attrs;
    }

    private static Dictionary<string, AttributeValue> ToQuestionAttributes(QuestionItem item)
    {
        var attrs = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new(item.PK),
            ["SK"] = new(item.SK),
            ["questionId"] = new(item.QuestionId),
            ["pollId"] = new(item.PollId),
            ["text"] = new(item.Text),
            ["sortOrder"] = new() { N = item.SortOrder.ToString() }
        };

        if (item.GSI1PK is not null) attrs["GSI1PK"] = new(item.GSI1PK);
        if (item.GSI1SK is not null) attrs["GSI1SK"] = new(item.GSI1SK);
        if (item.CorrectOptionId is not null) attrs["correctOptionId"] = new(item.CorrectOptionId);

        return attrs;
    }

    private static Dictionary<string, AttributeValue> ToOptionAttributes(OptionItem item)
    {
        var attrs = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new(item.PK),
            ["SK"] = new(item.SK),
            ["optionId"] = new(item.OptionId),
            ["questionId"] = new(item.QuestionId),
            ["text"] = new(item.Text),
            ["sortOrder"] = new() { N = item.SortOrder.ToString() }
        };

        if (item.GSI1PK is not null) attrs["GSI1PK"] = new(item.GSI1PK);
        if (item.GSI1SK is not null) attrs["GSI1SK"] = new(item.GSI1SK);

        return attrs;
    }

    private static GameDayPoll MapPollFromAttributes(Dictionary<string, AttributeValue> attrs)
    {
        var item = new PollItem
        {
            PK = attrs["PK"].S,
            SK = attrs["SK"].S,
            PollId = attrs["pollId"].S,
            SeasonId = attrs["seasonId"].S,
            GameDate = DateOnly.Parse(attrs["gameDate"].S),
            Title = attrs["title"].S,
            Deadline = DateTime.Parse(attrs["deadline"].S),
            Status = attrs["status"].S,
            CreatedBy = attrs["createdBy"].S,
            CreatedAt = DateTime.Parse(attrs["createdAt"].S),
            PickReveal = attrs.GetValueOrDefault("pickReveal")?.S,
            CancelledFromStatus = attrs.GetValueOrDefault("cancelledFromStatus")?.S,
            CancellationReason = attrs.GetValueOrDefault("cancellationReason")?.S,
            CancelledBy = attrs.GetValueOrDefault("cancelledBy")?.S,
            CancelledByName = attrs.GetValueOrDefault("cancelledByName")?.S,
            CancelledAt = attrs.TryGetValue("cancelledAt", out var cancelledAt) ? DateTime.Parse(cancelledAt.S) : null
        };
        return DynamoDbMapper.ToDomainWithStatus(item);
    }

    private static Question MapQuestionFromAttributes(Dictionary<string, AttributeValue> attrs)
    {
        var item = new QuestionItem
        {
            PK = attrs["PK"].S,
            SK = attrs["SK"].S,
            QuestionId = attrs["questionId"].S,
            PollId = attrs["pollId"].S,
            Text = attrs["text"].S,
            SortOrder = int.Parse(attrs["sortOrder"].N),
            CorrectOptionId = attrs.TryGetValue("correctOptionId", out var val) ? val.S : null
        };
        return DynamoDbMapper.ToDomainWithCorrectOption(item);
    }

    private static Option MapOptionFromAttributes(Dictionary<string, AttributeValue> attrs)
    {
        var item = new OptionItem
        {
            PK = attrs["PK"].S,
            SK = attrs["SK"].S,
            OptionId = attrs["optionId"].S,
            QuestionId = attrs["questionId"].S,
            Text = attrs["text"].S,
            SortOrder = int.Parse(attrs["sortOrder"].N)
        };
        return DynamoDbMapper.ToDomain(item);
    }
}
