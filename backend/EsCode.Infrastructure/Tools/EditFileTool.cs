using System.Text;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Infrastructure.Guards;

namespace EsCode.Infrastructure.Tools;

public sealed class EditFileTool : IToolHandler
{
    private readonly IWorkspaceService _workspaceService;
    private readonly IDiffReviewService _diffReviewService;
    private readonly FileWriteGuard _guard;

    public EditFileTool(IWorkspaceService workspaceService, IDiffReviewService diffReviewService, FileWriteGuard guard)
    {
        _workspaceService = workspaceService;
        _diffReviewService = diffReviewService;
        _guard = guard;
    }

    public string Name => "edit_file";
    public string Description => "Surgically replace one snippet (target/replacement) or multiple non-overlapping snippets (edits array) in an existing file. Change only what the task needs: edits to project identity/version fields, removal of dependencies or scripts, CI workflows, lock files, .env files and large deletions need the user's approval first.";
    public ToolPermissionFlags RequiredPermissions => ToolPermissionFlags.WriteFiles;
    public object ParametersSchema => new
    {
        type = "object",
        properties = new
        {
            path = new { type = "string", description = "Relative path to existing file (rootName:relative/path when the workspace has several roots)" },
            target = new { type = "string", description = "Existing snippet to replace (when making a single edit)" },
            replacement = new { type = "string", description = "New snippet to substitute (when making a single edit)" },
            edits = new
            {
                type = "array",
                description = "Optional array of multiple { target, replacement } edits to apply to this file in one call",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        target = new { type = "string" },
                        replacement = new { type = "string" }
                    },
                    required = new[] { "target", "replacement" }
                }
            }
        },
        required = new[] { "path" }
    };

    public async Task<ToolExecutionResult> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct = default)
    {
        var path = ListDirectoryTool.ExtractStringAny(argumentsJson, "path", "file_path", "filePath", "filename", "file");
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ToolExecutionResult(true, false, "Parameter error: 'path' is required.");
        }

        var editPairs = new List<(string Target, string Replacement)>();
        using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson))
        {
            if (doc.RootElement.TryGetProperty("edits", out var editsArr) && editsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in editsArr.EnumerateArray())
                {
                    var raw = item.GetRawText();
                    var t = ListDirectoryTool.ExtractStringAny(raw, "target", "old_str", "oldText", "search");
                    var r = ListDirectoryTool.ExtractStringAny(raw, "replacement", "new_str", "newText", "replace") ?? string.Empty;
                    if (!string.IsNullOrEmpty(t)) editPairs.Add((t, r));
                }
            }
        }

        if (editPairs.Count == 0)
        {
            var singleTarget = ListDirectoryTool.ExtractStringAny(argumentsJson, "target", "old_str", "oldText", "search");
            var singleReplacement = ListDirectoryTool.ExtractStringAny(argumentsJson, "replacement", "new_str", "newText", "replace") ?? string.Empty;
            if (string.IsNullOrEmpty(singleTarget))
            {
                return new ToolExecutionResult(true, false, "Parameter error: provide 'target' and 'replacement' (or 'edits' array).");
            }
            editPairs.Add((singleTarget, singleReplacement));
        }

        var location = _workspaceService.ResolveLocation(context.Workspace, path);
        var current = await _workspaceService.ReadFileAsync(location.Root.Path, location.RelativePath, ct);
        string working = current;

        foreach (var (target, replacement) in editPairs)
        {
            if (!TryApplySnippetReplacement(working, target, replacement, out var nextWorking))
            {
                var snippetPreview = target.Length > 80 ? target[..80] + "..." : target;
                return new ToolExecutionResult(
                    true,
                    false,
                    $"Target snippet not found in '{path}': \"{snippetPreview}\". Call read_file on '{path}' to check exact current lines.");
            }
            working = nextWorking;
        }

        if (await _guard.AuthorizeChangeAsync(context, location, current, working, ct) is { } declined)
        {
            return new ToolExecutionResult(false, false, declined);
        }

        bool agentCreation = _guard.IsAgentCreation(context, location);
        var diff = await _diffReviewService.ProposeFileChangeAsync(
            location,
            working,
            context.Settings.ApplyChangesImmediatelyWithCheckpoint,
            context.SessionId,
            ct);

        _guard.RecordWrite(context, location, agentCreation, working);

        return new ToolExecutionResult(
            true,
            true,
            $"Applied {editPairs.Count} edit(s) to '{location.Address}' (+{diff.AddedLines}/-{diff.RemovedLines}) with review checkpoint.",
            CreatedDiff: diff);
    }

    internal static bool TryApplySnippetReplacement(string content, string target, string replacement, out string updated)
    {
        // 1. Exact ordinal match
        if (content.Contains(target, StringComparison.Ordinal))
        {
            updated = ReplaceFirst(content, target, replacement);
            return true;
        }

        // 2. Line-ending normalized match
        var normContent = content.Replace("\r\n", "\n");
        var normTarget = target.Replace("\r\n", "\n");
        var normReplacement = replacement.Replace("\r\n", "\n");
        if (normContent.Contains(normTarget, StringComparison.Ordinal))
        {
            updated = ReplaceFirst(normContent, normTarget, normReplacement);
            return true;
        }

        // 3. Whitespace/indentation-tolerant trimmed line-sequence match
        var contentLines = normContent.Split('\n');
        var targetLines = normTarget.Trim('\n').Split('\n');
        if (targetLines.Length > 0 && targetLines.Length <= contentLines.Length)
        {
            for (int i = 0; i <= contentLines.Length - targetLines.Length; i++)
            {
                bool allMatch = true;
                for (int j = 0; j < targetLines.Length; j++)
                {
                    if (!string.Equals(contentLines[i + j].Trim(), targetLines[j].Trim(), StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    var before = contentLines.Take(i);
                    var after = contentLines.Skip(i + targetLines.Length);
                    var combined = new List<string>();
                    combined.AddRange(before);
                    combined.Add(normReplacement);
                    combined.AddRange(after);
                    updated = string.Join("\n", combined);
                    return true;
                }
            }
        }

        // 4. OpenCode-style BlockAnchor match: for 3+ line snippets, match unique first+last trimmed lines with >= 70% middle similarity.
        if (targetLines.Length >= 3 && targetLines.Length <= contentLines.Length)
        {
            var firstAnchor = targetLines[0].Trim();
            var lastAnchor = targetLines[^1].Trim();
            if (firstAnchor.Length > 0 && lastAnchor.Length > 0)
            {
                var candidates = new List<(int Start, int End, double Score)>();
                for (int i = 0; i <= contentLines.Length - targetLines.Length; i++)
                {
                    if (!string.Equals(contentLines[i].Trim(), firstAnchor, StringComparison.Ordinal)) continue;
                    int end = i + targetLines.Length - 1;
                    if (!string.Equals(contentLines[end].Trim(), lastAnchor, StringComparison.Ordinal)) continue;

                    int middleCount = targetLines.Length - 2;
                    double totalSim = 0;
                    for (int m = 1; m <= middleCount; m++)
                    {
                        totalSim += LineSimilarity(contentLines[i + m].Trim(), targetLines[m].Trim());
                    }
                    double avgSim = middleCount == 0 ? 1.0 : totalSim / middleCount;
                    if (avgSim >= 0.70) candidates.Add((i, end, avgSim));
                }

                if (candidates.Count == 1)
                {
                    var match = candidates[0];
                    var before = contentLines.Take(match.Start);
                    var after = contentLines.Skip(match.End + 1);
                    var combined = new List<string>();
                    combined.AddRange(before);
                    combined.Add(normReplacement);
                    combined.AddRange(after);
                    updated = string.Join("\n", combined);
                    return true;
                }
            }
        }

        updated = content;
        return false;
    }

    private static double LineSimilarity(string a, string b)
    {
        if (a == b) return 1.0;
        int maxLen = Math.Max(a.Length, b.Length);
        if (maxLen == 0) return 1.0;
        int dist = Levenshtein(a, b);
        return 1.0 - (double)dist / maxLen;
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    private static string ReplaceFirst(string text, string search, string replace)
    {
        int idx = text.IndexOf(search, StringComparison.Ordinal);
        if (idx < 0) return text;
        return string.Concat(text.AsSpan(0, idx), replace, text.AsSpan(idx + search.Length));
    }
}
