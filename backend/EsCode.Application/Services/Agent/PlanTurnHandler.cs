using System.Text.Json;
using System.Text.RegularExpressions;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// Everything a turn does with plan Markdown files: resolving the approved plan to execute, injecting it
/// into the system prompt, saving a Plan-mode draft and marking an executed plan complete.
/// </summary>
public sealed class PlanTurnHandler
{
    private static readonly Regex PlanContinuationIntentRegex = new(
        @"(?i)\b(tamamla|uygula|devam|fazları|planı|build|implement|continue|proceed|complete\s+all|execute\s+plan)\b",
        RegexOptions.Compiled);

    private readonly IWorkspaceService _workspaceService;
    private readonly IContextEngine _contextEngine;
    private readonly IAuditRepository _auditRepository;

    public PlanTurnHandler(IWorkspaceService workspaceService, IContextEngine contextEngine, IAuditRepository auditRepository)
    {
        _workspaceService = workspaceService;
        _contextEngine = contextEngine;
        _auditRepository = auditRepository;
    }

    /// <summary>
    /// Resolves an explicit approved plan, or auto-resumes an unfinished plan of this session when the
    /// user asks to continue ("Tüm fazları tamamla" / "Devam et").
    /// </summary>
    public async Task<(string? Path, string? Content, bool IsApprovedPlanExecution)> ResolveApprovedPlanAsync(
        ChatTurnRequest request,
        ModeProfile mode,
        ChatSession session,
        string workspace,
        CancellationToken ct = default)
    {
        string? approvedPlanPath = request.ApprovedPlanPath;
        string? approvedPlanContent = request.PlanToExecute;
        bool isAgentMode = mode.Id.Equals("agent", StringComparison.OrdinalIgnoreCase);

        if (isAgentMode &&
            string.IsNullOrWhiteSpace(approvedPlanPath) &&
            string.IsNullOrWhiteSpace(approvedPlanContent) &&
            !string.IsNullOrWhiteSpace(workspace) &&
            PlanContinuationIntentRegex.IsMatch(request.UserPrompt ?? string.Empty))
        {
            approvedPlanPath = await PlanExecutionService.TryFindUnfinishedSessionPlanPathAsync(session, workspace, _workspaceService, ct);
        }

        var isApprovedPlanExecution = isAgentMode
                                      && (!string.IsNullOrWhiteSpace(approvedPlanPath)
                                          || !string.IsNullOrWhiteSpace(approvedPlanContent))
                                      && !string.IsNullOrWhiteSpace(workspace);

        if (isApprovedPlanExecution && !string.IsNullOrWhiteSpace(approvedPlanPath))
        {
            var normalizedPlanPath = approvedPlanPath.Replace('\\', '/');
            if (!normalizedPlanPath.StartsWith("plans/", StringComparison.OrdinalIgnoreCase) ||
                normalizedPlanPath.Split('/').Any(segment => segment is ".." or ".") ||
                !approvedPlanPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Approved plan must be a Markdown file inside the workspace plans/ folder.");
            }
            approvedPlanContent = await _workspaceService.ReadFileAsync(workspace, approvedPlanPath, ct);
            approvedPlanPath = normalizedPlanPath;
        }

        return (approvedPlanPath, approvedPlanContent, isApprovedPlanExecution);
    }

    /// <summary>Marks the approved plan "In progress" on disk and returns the system prompt block that mandates executing it.</summary>
    public async Task<string> BeginApprovedPlanExecutionAsync(AgentTurnState state, CancellationToken ct = default)
    {
        if (!state.IsApprovedPlanExecution)
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(state.ApprovedPlanPath))
        {
            state.ApprovedPlanPath = $"plans/approved-plan-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.md";
            state.ApprovedPlanContent = $"# Approved Implementation Plan\n\nStatus: In progress\n\n{PlanExecutionService.CleanHallucinatedPlanLines(state.ApprovedPlanContent ?? string.Empty)}\n";
            await _workspaceService.WriteFileDirectAsync(state.Workspace, state.ApprovedPlanPath, state.ApprovedPlanContent, ct);
        }
        else if (state.ApprovedPlanContent is not null)
        {
            state.ApprovedPlanContent = PlanExecutionService.SetPlanStatus(PlanExecutionService.CleanHallucinatedPlanLines(state.ApprovedPlanContent), "In progress");
            await _workspaceService.WriteFileDirectAsync(state.Workspace, state.ApprovedPlanPath, state.ApprovedPlanContent, ct);
        }

        return $"""


APPROVED PLAN EXECUTION — USER APPROVAL ALREADY GRANTED (MANDATORY):
- THE USER HAS ALREADY APPROVED THIS PLAN. NEVER ask for approval again, NEVER write "Başlamak için onay vermeniz yeterlidir" or "Please approve to begin", and NEVER create or edit any file inside `plans/`!
- Immediately implement the actual application source code files described in the plan using `batch_write_files`, `write_file`, and `edit_file`.
- Batch at most 3–5 small NEW files per `batch_write_files` call (never huge payloads or existing files); use `edit_file` or `write_file` one at a time for larger or existing files.
- Do NOT stop after Phase 1 or mid-plan asking the user to type "continue" — keep executing tool rounds until ALL phases and files in the plan are created and verified.
- EsCode automatically updates `{state.ApprovedPlanPath}` status to Complete once all code files are written and verified.

APPROVED PLAN TO IMPLEMENT ({state.ApprovedPlanPath}):
{_contextEngine.TruncateToTokenBudget(state.ApprovedPlanContent ?? string.Empty, Math.Max(2000, (int)(state.AvailableInputBudget * 0.28)))}
""";
    }

    /// <summary>
    /// Plan mode: saves the answer as a cleaned plan Markdown file (no hallucinated "Plan saved under..." lines).
    /// A turn that was stopped early saves only the closing answer the model wrote without tools; a plan file
    /// that cannot be written is reported in the answer instead of failing the turn.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> SaveGeneratedPlanAsync(AgentTurnState state)
    {
        bool stoppedEarly = state.BudgetExhausted || state.StoppedByLoopGuard;
        bool hasClosingAnswer = stoppedEarly && state.ClosingAnswerStart >= 0;
        if (state.Mode.ModeType != AgentModeType.Plan ||
            (stoppedEarly && !hasClosingAnswer) ||
            state.StopReason == TurnStopReasons.EmptyResponse ||
            state.WasCancelled ||
            string.IsNullOrWhiteSpace(state.Workspace) ||
            state.ExecutedTools.Any(t => t.ToolName is "ask_user_question" or "save_plan" && t.Success))
        {
            yield break;
        }

        var answer = state.FullAssistantText.ToString();
        var planSource = hasClosingAnswer ? answer[Math.Min(state.ClosingAnswerStart, answer.Length)..] : answer;
        if (planSource.Length <= 100)
        {
            yield break;
        }

        var generatedPlanPath = $"plans/plan-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.md";
        var cleanedPlanBody = PlanExecutionService.CleanHallucinatedPlanLines(planSource);

        var planMarkdown = $"# Implementation Plan: {AgentText.BuildTitle(state.UserPromptText)}\n\n" +
                           $"Status: Draft - awaiting approval\n\n" +
                           $"- Request: {state.UserPromptText.Trim()}\n" +
                           $"- Workspace: `{state.Workspace}`\n" +
                           $"- Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC\n\n---\n\n" +
                           cleanedPlanBody +
                           "\n\n## Execution tracking\n\n- [ ] Complete the approved tasks\n- [ ] Run the listed verification steps\n- [ ] Review the final changes\n";

        string? saveError = null;
        try
        {
            await _workspaceService.WriteFileDirectAsync(state.Workspace, generatedPlanPath, planMarkdown, state.LinkedCt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            saveError = ex.Message;
        }

        if (saveError is not null)
        {
            // The plan is still in the answer, and "Build Plan" can run it from there.
            yield return state.AppendDelta(
                $"\n\n> ⚠️ **Plan dosyası kaydedilemedi:** `plans/` klasörüne yazılamadı ({AgentText.TruncateShort(saveError, 160)}). Plan metni yukarıdadır.");
            yield break;
        }

        state.GeneratedPlanPath = generatedPlanPath;
        var savePlanRecord = new ToolExecutionRecord
        {
            CallId = "save-plan-" + Guid.NewGuid().ToString("N")[..12],
            ToolName = "save_plan",
            ArgumentsJson = JsonSerializer.Serialize(new { path = generatedPlanPath }),
            Allowed = true,
            Success = true,
            DurationMs = 1,
            ResultContent = $"Plan saved to `{generatedPlanPath}`."
        };
        state.ExecutedTools.Add(savePlanRecord);
        yield return new AgentStreamEvent("tool_start", Tool: savePlanRecord);
        yield return new AgentStreamEvent("tool_result", Tool: savePlanRecord);

        // Replace the answer with the cleaned version + single authoritative plan file link!
        // (A turn that was stopped early keeps its notices in front of the plan.)
        if (!hasClosingAnswer)
        {
            state.FullAssistantText.Clear();
            state.FullAssistantText.Append(cleanedPlanBody);
        }
        yield return state.AppendDelta($"\n\nPlan dosyası: `{generatedPlanPath}`");

        await _auditRepository.LogAsync(new AuditLogEntry
        {
            Category = "Planning",
            Action = "PlanCreated",
            ModeId = state.Mode.Id,
            Allowed = true,
            Details = generatedPlanPath
        }, state.LinkedCt);
    }

    /// <summary>
    /// Marks the approved plan complete ONLY when source files were written, all planned deliverables
    /// exist, and no loop/budget/verify failure occurred.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> CompleteApprovedPlanAsync(AgentTurnState state)
    {
        if (!state.IsApprovedPlanExecution ||
            !state.ApprovedPlanCreated ||
            state.CreatedDiffs.Count == 0 ||
            state.BudgetExhausted ||
            state.StoppedByLoopGuard ||
            state.LastVerificationFailed ||
            state.ApprovedPlanPath is null ||
            state.ApprovedPlanContent is null ||
            PlanExecutionService.FindMissingPlannedDeliverables(state.Workspace, state.ApprovedPlanContent, state.CreatedDiffs).Count != 0)
        {
            yield break;
        }

        var completedPlan = PlanExecutionService.SetPlanComplete(state.ApprovedPlanContent);
        try
        {
            await _workspaceService.WriteFileDirectAsync(state.Workspace, state.ApprovedPlanPath, completedPlan, state.LinkedCt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The code is written; a plan file that cannot be updated must not fail the finished turn.
            completedPlan = null;
        }
        if (completedPlan is null)
        {
            yield break;
        }
        var completionRecord = new ToolExecutionRecord
        {
            CallId = "complete-plan-" + Guid.NewGuid().ToString("N")[..12],
            ToolName = "update_plan",
            ArgumentsJson = JsonSerializer.Serialize(new { path = state.ApprovedPlanPath, status = "Complete" }),
            Allowed = true,
            Success = true,
            DurationMs = 1,
            ResultContent = $"Plan marked complete: `{state.ApprovedPlanPath}`."
        };
        state.ExecutedTools.Add(completionRecord);
        yield return new AgentStreamEvent("tool_start", Tool: completionRecord);
        yield return new AgentStreamEvent("tool_result", Tool: completionRecord);
        await _auditRepository.LogAsync(new AuditLogEntry
        {
            Category = "Planning",
            Action = "PlanCompleted",
            ModeId = state.Mode.Id,
            Allowed = true,
            Details = state.ApprovedPlanPath
        }, state.LinkedCt);
    }
}
