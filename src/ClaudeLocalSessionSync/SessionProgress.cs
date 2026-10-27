using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeLocalSessionSync;

internal static class SessionProgress
{
    // Account-local permissions, bridges, environment IDs, display preferences
    // and Desktop entry identity must never be taken from the other account.
    private static readonly string[] Fields =
    [
        "cliSessionId", "priorCliSessionIds", "unarchivedCliSessionId", "preClearCliSessionId",
        "rewindEdges", "transcriptModelStates", "lastActivityAt", "lastTurnEdgeAt",
        "lastAssistantUuid", "completedTurns", "postTurnSummary", "postTurnSummaryFor",
        "turnWrapUp", "interruptedAwaitingPerson", "latestUserFrameAt"
    ];

    public static string Extract(JsonElement root)
    {
        var result = new JsonObject();
        foreach (var field in Fields)
        {
            if (root.TryGetProperty(field, out var value))
            {
                result[field] = JsonNode.Parse(value.GetRawText());
            }
        }

        return result.ToJsonString();
    }

    public static void Copy(JsonObject source, JsonObject destination)
    {
        foreach (var field in Fields)
        {
            destination.Remove(field);
            if (source.TryGetPropertyValue(field, out var value))
            {
                destination[field] = value?.DeepClone();
            }
        }
    }
}
