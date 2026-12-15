using System.Text.Json;
using EsCode.Application.Models;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// Cline-inspired duplicate file-read superseding + OpenCode-inspired zero-LLM tool output pruning.
/// Runs inside a turn's tool loop to prevent redundant file reads and stale tool outputs from exhausting
/// small/local model context windows (e.g. 32K) without extra LLM summarization calls.
/// </summary>
public static class TurnContextPruner
{
    private const int RecentProtectedToolMessages = 4;
    private const int PruneTriggerChars = 1200;

    public static void PruneInTurn(AgentTurnState state)
    {
        if (state.LlmMessages.Count <= state.InitialMessageCount + 2) return;

        SupersedeDuplicateFileReads(state.LlmMessages, state.InitialMessageCount);

        int estimatedTokens = EstimateTotalTokens(state.LlmMessages);
        int softPruneThreshold = (int)(state.AvailableInputBudget * 0.65);
        if (estimatedTokens > softPruneThreshold)
        {
            PruneOldToolOutputs(state.LlmMessages, state.InitialMessageCount);
        }
    }

    private static void SupersedeDuplicateFileReads(List<LlmChatMessage> messages, int startIdx)
    {
        // Map tool_call_id -> normalized file path for read_file/write_file/edit_file
        var callIdToPath = new Dictionary<string, (string ToolName, string Path)>(StringComparer.Ordinal);
        for (int i = startIdx; i < messages.Count; i++)
        {
            var msg = messages[i];
            if (msg.Role != "assistant" || msg.ToolCalls is null) continue;
            foreach (var tc in msg.ToolCalls)
            {
                if (tc.Name is not ("read_file" or "write_file" or "edit_file")) continue;
                var path = ExtractPath(tc.ArgumentsJson);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    callIdToPath[tc.Id] = (tc.Name, NormalizePath(path));
                }
            }
        }

        // Walk backwards: the latest read/edit of a path supersedes any earlier read_file of that same path.
        var seenLatestPath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = messages.Count - 1; i >= startIdx; i--)
        {
            var msg = messages[i];
            if (msg.Role != "tool" || string.IsNullOrEmpty(msg.ToolCallId)) continue;
            if (!callIdToPath.TryGetValue(msg.ToolCallId, out var info)) continue;

            if (!seenLatestPath.Add(info.Path) && info.ToolName == "read_file" && (msg.Content?.Length ?? 0) > 160)
            {
                messages[i] = msg with
                {
                    Content = $"[Superseded: earlier read of '{info.Path}' was replaced by a newer read or edit in this turn.]"
                };
            }
        }
    }

    private static void PruneOldToolOutputs(List<LlmChatMessage> messages, int startIdx)
    {
        int toolSeenFromEnd = 0;
        for (int i = messages.Count - 1; i >= startIdx; i--)
        {
            var msg = messages[i];
            if (msg.Role != "tool") continue;
            toolSeenFromEnd++;
            if (toolSeenFromEnd <= RecentProtectedToolMessages) continue;

            var content = msg.Content ?? string.Empty;
            if (content.Length <= PruneTriggerChars) continue;

            var head = content[..400];
            var tail = content[^200..];
            messages[i] = msg with
            {
                Content = $"{head}\n\n[... pruned {content.Length - 600} chars from older tool output ...]\n\n{tail}"
            };
        }
    }

    private static string? ExtractPath(string argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            foreach (var key in new[] { "path", "file_path", "filePath", "filename", "file" })
            {
                if (doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    return el.GetString()?.Trim();
                }
            }
        }
        catch
        {
            // Ignore malformed JSON
        }
        return null;
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').TrimStart('.', '/');

    private static int EstimateTotalTokens(List<LlmChatMessage> messages)
    {
        int chars = 0;
        foreach (var m in messages)
        {
            chars += m.Content?.Length ?? 0;
            if (m.ToolCalls is not null)
            {
                foreach (var tc in m.ToolCalls) chars += tc.ArgumentsJson?.Length ?? 0;
            }
        }
        return chars / 4;
    }
}
