using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Infrastructure.Tools;

/// <summary>
/// Allows the model (especially in Plan mode) to ask 1–4 structured multiple-choice clarifying questions
/// before writing the implementation plan. The frontend renders an interactive card with options plus
/// a custom "Diğer" input for each question.
/// </summary>
public sealed class AskUserQuestionTool : IModeGatedToolHandler
{
    public const string ToolName = "ask_user_question";

    public string Name => ToolName;

    public string Description =>
        "Ask the user 1–4 concise multiple-choice clarifying questions when requirements have meaningful ambiguity, " +
        "architectural choices, or better alternatives to propose before creating a plan. " +
        "Put your recommended option first (prefix with '(Önerilen)' or '(Recommended)') and include a short rationale in description. " +
        "The UI automatically adds a 'Diğer' (custom text) option to every question. " +
        "After calling this tool, end your turn briefly and wait for the user's answers — do NOT write the full plan yet.";

    public ToolPermissionFlags RequiredPermissions => ToolPermissionFlags.None;

    public bool IsConcurrencySafe => false;

    public bool IsAvailableIn(ModeProfile mode) => mode.ModeType == AgentModeType.Plan;

    public object ParametersSchema => new
    {
        type = "object",
        properties = new
        {
            questions = new
            {
                type = "array",
                minItems = 1,
                maxItems = 5,
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        id = new { type = "string", description = "Short unique id like q1, q2." },
                        question = new { type = "string", description = "Clear, concise question for the user." },
                        multiSelect = new { type = "boolean", description = "True if the user may pick more than one option." },
                        options = new
                        {
                            type = "array",
                            minItems = 2,
                            maxItems = 6,
                            items = new
                            {
                                type = "object",
                                properties = new
                                {
                                    label = new { type = "string", description = "Short option label (put recommended first)." },
                                    description = new { type = "string", description = "Optional 1-line rationale or trade-off." }
                                },
                                required = new[] { "label" }
                            }
                        }
                    },
                    required = new[] { "question", "options" }
                }
            }
        },
        required = new[] { "questions" }
    };

    public Task<ToolExecutionResult> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (!doc.RootElement.TryGetProperty("questions", out var questions) ||
                questions.ValueKind != JsonValueKind.Array ||
                questions.GetArrayLength() == 0)
            {
                return Task.FromResult(new ToolExecutionResult(true, false,
                    "Error: 'questions' must be a non-empty array of question objects."));
            }

            return Task.FromResult(new ToolExecutionResult(true, true,
                $"Presented {questions.GetArrayLength()} clarifying question(s) to the user. " +
                "End your turn now with a single brief sentence inviting the user to pick their preferences; do NOT generate the plan yet."));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(new ToolExecutionResult(true, false, $"Invalid JSON arguments: {ex.Message}"));
        }
    }
}
