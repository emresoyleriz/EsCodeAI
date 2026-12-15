using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Infrastructure.Llm;

/// <summary>Text fallback for endpoints without native tool calling: tools are described in the system prompt and the model answers with &lt;tool_call&gt; blocks.</summary>
internal static class XmlToolProtocol
{
    public static List<LlmChatMessage> InjectInstructions(
        List<LlmChatMessage> original,
        List<LlmToolDefinition> tools)
    {
        var toolDoc = new StringBuilder();
        toolDoc.AppendLine("\n\n## Tool Calling Format");
        toolDoc.AppendLine("When you need to call a tool, emit an XML block in this exact format:");
        toolDoc.AppendLine("<tool_call>{\"name\": \"tool_name\", \"arguments\": {\"param\": \"value\"}}</tool_call>");
        toolDoc.AppendLine("To create or change a file, put its content ONLY inside the write/edit tool call's arguments. Never show the code in your reply first (no ``` code block of a file you are about to write): the tool call alone writes it, and the user sees the change in the diff.");
        toolDoc.AppendLine("Available tools:");
        foreach (var t in tools)
        {
            toolDoc.AppendLine($"- {t.Name}: {t.Description} | Schema: {JsonSerializer.Serialize(t.ParametersSchema)}");
        }

        var copy = new List<LlmChatMessage>(original.Count);
        for (int i = 0; i < original.Count; i++)
        {
            if (i == 0 && original[i].Role == "system")
            {
                copy.Add(original[i] with { Content = original[i].Content + toolDoc });
            }
            else
            {
                copy.Add(original[i]);
            }
        }
        return copy;
    }
}
