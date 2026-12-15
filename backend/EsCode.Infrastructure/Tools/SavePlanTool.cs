using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Infrastructure.Tools;

/// <summary>
/// Plan-mode-only tool that writes the structured implementation plan directly to <c>plans/plan-*.md</c>
/// so the full Markdown plan opens in the editor instead of streaming into chat and disappearing.
/// </summary>
public sealed class SavePlanTool : IModeGatedToolHandler
{
    public const string ToolName = "save_plan";

    private readonly IWorkspaceService _workspaceService;

    public SavePlanTool(IWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService;
    }

    public string Name => ToolName;

    public string Description =>
        "Save the complete implementation plan as a Markdown file under `plans/`. " +
        "Use this tool in Plan Mode instead of dumping the full plan into the chat message. " +
        "After calling `save_plan`, reply in chat with a brief 2–4 sentence summary of the plan, key architectural decisions, and phase count.";

    public ToolPermissionFlags RequiredPermissions => ToolPermissionFlags.None;

    public bool IsConcurrencySafe => false;

    public bool IsAvailableIn(ModeProfile mode) => mode.ModeType == AgentModeType.Plan;

    public object ParametersSchema => new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string", description = "Short title of the implementation plan." },
            content = new { type = "string", description = "Full structured Markdown plan including Mermaid diagram, data models, file-by-file tasks, edge cases, and verification steps." }
        },
        required = new[] { "title", "content" }
    };

    public async Task<ToolExecutionResult> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(context.WorkspacePath))
        {
            return new ToolExecutionResult(true, false, "No workspace is open; cannot save plan.");
        }

        string title;
        string content;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            title = doc.RootElement.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? tEl.GetString()?.Trim() ?? "Implementation Plan"
                : "Implementation Plan";
            content = doc.RootElement.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String
                ? cEl.GetString()?.Trim() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException ex)
        {
            return new ToolExecutionResult(true, false, $"Invalid JSON arguments: {ex.Message}");
        }

        if (content.Length < 40)
        {
            return new ToolExecutionResult(true, false, "Error: 'content' must contain the full Markdown implementation plan.");
        }

        var planPath = $"plans/plan-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.md";
        var markdown = $"# Implementation Plan: {title}\n\n" +
                       $"Status: Draft - awaiting approval\n\n" +
                       $"- Workspace: `{context.WorkspacePath}`\n" +
                       $"- Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC\n\n---\n\n" +
                       content +
                       "\n\n## Execution tracking\n\n- [ ] Complete the approved tasks\n- [ ] Run the listed verification steps\n- [ ] Review the final changes\n";

        try
        {
            await _workspaceService.WriteFileDirectAsync(context.WorkspacePath, planPath, markdown, ct);
            return new ToolExecutionResult(true, true,
                $"Plan saved to `{planPath}`. Do NOT repeat the full plan in chat; reply with a concise 2–4 sentence summary highlighting the architecture, phases, and any key decisions for approval.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ToolExecutionResult(true, false, $"Failed to save plan to `{planPath}`: {ex.Message}");
        }
    }
}
