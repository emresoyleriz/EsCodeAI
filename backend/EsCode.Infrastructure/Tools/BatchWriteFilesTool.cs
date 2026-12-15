using System.Text;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Infrastructure.Guards;

namespace EsCode.Infrastructure.Tools;

public sealed class BatchWriteFilesTool : IToolHandler
{
    private readonly IDiffReviewService _diffReviewService;
    private readonly IWorkspaceService _workspaceService;
    private readonly FileWriteGuard _guard;

    public BatchWriteFilesTool(IDiffReviewService diffReviewService, IWorkspaceService workspaceService, FileWriteGuard guard)
    {
        _diffReviewService = diffReviewService;
        _workspaceService = workspaceService;
        _guard = guard;
    }

    public string Name => "batch_write_files";
    public string Description => "High-efficiency multi-file writer: create multiple NEW project files in a single tool call instead of writing one file per turn. Never overwrites: if any path already exists the whole call is refused and nothing is written; change existing files with edit_file.";
    public ToolPermissionFlags RequiredPermissions => ToolPermissionFlags.WriteFiles;
    public object ParametersSchema => new
    {
        type = "object",
        properties = new
        {
            files = new
            {
                type = "array",
                description = "List of files to write in one batch (up to 15 files per call)",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        path = new { type = "string", description = "Relative file path inside workspace (rootName:relative/path when the workspace has several roots)" },
                        content = new { type = "string", description = "Complete working content of the file" }
                    },
                    required = new[] { "path", "content" }
                }
            }
        },
        required = new[] { "files" }
    };

    public async Task<ToolExecutionResult> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return new ToolExecutionResult(true, false, "Parameter error: 'files' array is required.");
        }

        using var doc = JsonDocument.Parse(argumentsJson);
        if (!doc.RootElement.TryGetProperty("files", out var filesElem) || filesElem.ValueKind != JsonValueKind.Array)
        {
            return new ToolExecutionResult(true, false, "Parameter error: 'files' must be an array of { path, content } objects.");
        }

        // Check every entry before writing anything: one refused path refuses the whole batch, with no change on disk.
        var planned = new List<(WorkspaceFileLocation Location, string Content)>();
        foreach (var item in filesElem.EnumerateArray().Take(15))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var rawItem = item.GetRawText();
            var path = ListDirectoryTool.ExtractStringAny(rawItem, "path", "file_path", "filePath", "filename", "file");
            if (string.IsNullOrWhiteSpace(path)) continue;
            var content = ListDirectoryTool.ExtractStringAny(rawItem, "content", "code", "text", "body") ?? string.Empty;
            planned.Add((_workspaceService.ResolveLocation(context.Workspace, path), content));
        }

        var refusals = planned.Select(p => _guard.CheckCreate(context, p.Location)).OfType<string>().ToList();
        if (refusals.Count > 0)
        {
            return new ToolExecutionResult(true, false,
                "Batch refused (no file was written): " + string.Join(" ", refusals) +
                " Exclude existing files and only pass NEW files (or use `write_file` / `edit_file` one by one).");
        }
        foreach (var (location, content) in planned)
        {
            if (await _guard.AuthorizeChangeAsync(context, location, null, content, ct) is { } declined)
            {
                return new ToolExecutionResult(false, false, "Batch refused, no file was written. " + declined);
            }
        }

        var diffs = new List<PendingDiffChange>();
        var summaries = new List<string>();
        foreach (var (location, content) in planned)
        {
            bool agentCreation = _guard.IsAgentCreation(context, location);
            var diff = await _diffReviewService.ProposeFileChangeAsync(
                location,
                content,
                context.Settings.ApplyChangesImmediatelyWithCheckpoint,
                context.SessionId,
                ct);
            _guard.RecordWrite(context, location, agentCreation, content);

            diffs.Add(diff);
            summaries.Add($"{location.Address} (+{diff.AddedLines}/-{diff.RemovedLines})");
        }

        if (diffs.Count == 0)
        {
            return new ToolExecutionResult(true, false, "No valid { path, content } entries found in 'files'.");
        }

        return new ToolExecutionResult(
            true,
            true,
            $"Batch-wrote {diffs.Count} file(s): {string.Join(", ", summaries)}",
            CreatedDiff: diffs[0],
            CreatedDiffs: diffs);
    }
}
