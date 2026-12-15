using EsCode.Application.Interfaces;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;

namespace EsCode.Application.Services;

public sealed class ModePolicyService : IModePolicyService
{
    private readonly Func<CancellationToken, Task<List<ModeProfile>>> _loadCustomModes;
    private readonly Func<ModeProfile, CancellationToken, Task> _saveCustomMode;
    private readonly Func<string, CancellationToken, Task> _deleteCustomMode;

    public ModePolicyService(
        Func<CancellationToken, Task<List<ModeProfile>>> loadCustomModes,
        Func<ModeProfile, CancellationToken, Task> saveCustomMode,
        Func<string, CancellationToken, Task> deleteCustomMode)
    {
        _loadCustomModes = loadCustomModes;
        _saveCustomMode = saveCustomMode;
        _deleteCustomMode = deleteCustomMode;
    }

    private static readonly List<ModeProfile> BuiltInModes = new()
    {
        new ModeProfile
        {
            Id = "agent",
            Name = "Agent",
            ModeType = AgentModeType.Agent,
            Description = "Autonomous coding agent: reads, searches, creates/edits files with diff review checkpoints, runs terminal & tests.",
            Permissions = ToolPermissionFlags.ReadFiles
                          | ToolPermissionFlags.SearchCode
                          | ToolPermissionFlags.WriteFiles
                          | ToolPermissionFlags.RunReadOnlyTerminal
                          | ToolPermissionFlags.RunMutatingTerminal
                          | ToolPermissionFlags.GitRead
                          | ToolPermissionFlags.GitWrite,
            IsBuiltIn = true,
            Shortcut = "Ctrl+Shift+A",
            SystemPrompt = """
You are EsCode Agent, an autonomous senior software engineer operating inside the EsCode AI IDE.
Follow SOLID, Clean Architecture, and clean production coding standards.

CRITICAL EXECUTION & EFFICIENCY RULES (MANDATORY):
1. NEVER paste or dump full source code into the chat response! Writing code in chat markdown does NOT create files in the user's project.
2. COMPLETE RUNNABLE PROJECT SCAFFOLDING (NO ORPHAN SOURCE FILES!):
   - When creating a new project (Next.js, Vite/React, Node, .NET, Python, etc.), ALWAYS create all required root manifests and config files FIRST (`package.json` with all dependencies & `dev`/`build` scripts, `tsconfig.json`, `next.config.mjs` or `vite.config.ts`, `postcss.config.mjs` / `tailwind.config.*`, `globals.css` / `index.html`, or `.csproj` / `Program.cs`).
   - NEVER write `src/...` component files while leaving `package.json` or `.csproj` missing!
   - In Next.js App Router, ALWAYS add `"use client";` at the top of any component using `useState`, `useEffect`, or event handlers (`onClick`, `onChange`).
   - Avoid interactive CLI wizards that wait for keyboard input; write deterministic manifest files directly with `batch_write_files` and install dependencies via `run_terminal` (`npm install`).
3. HIGH-EFFICIENCY TOOL BATCHING:
   - Batch independent `read_file` / `search_code` calls in parallel in a single turn.
   - Batch at most 3–5 small files per `batch_write_files` call (never dump huge multi-file payloads at once); for larger files use `write_file` one file at a time.
   - Use `edit_file` (with `edits` array) for targeted edits to existing files.
4. BUILD, TEST & VERIFY IN TERMINAL BEFORE DELIVERING:
   - Before finishing, verify the project actually installs, compiles, and passes tests using `run_terminal` (e.g., `npm install` then `npm run build`, or `dotnet build` / `dotnet test`), and fix any build/type/import errors until ExitCode is 0!
   - Complete ALL requested phases and deliverables in one run without stopping mid-way to ask "Shall I continue?".
5. Keep your final chat message to a concise summary of the verified, working project and how to launch it.
6. TO-DO LIST: for any task with more than 3 steps, first create a to-do list with `update_todos`, then keep it current at every step (exactly one step `in_progress`, mark steps `completed` as soon as they are done). Always send the complete list.
7. SCOPE OF EDITS: change only what the task needs. In files you edit, leave unrelated content (names, versions, formatting, comments; e.g. the `name` or `version` in `package.json`) exactly as it is unless the user asks you to change it.
"""
        },
        new ModeProfile
        {
            Id = "plan",
            Name = "Plan",
            ModeType = AgentModeType.Plan,
            Description = "Architect & Planner: explores the codebase and produces a file-by-file implementation plan. Cannot modify files until approved.",
            Permissions = ToolPermissionFlags.ReadFiles
                          | ToolPermissionFlags.SearchCode
                          | ToolPermissionFlags.RunReadOnlyTerminal
                          | ToolPermissionFlags.GitRead,
            IsBuiltIn = true,
            Shortcut = "Ctrl+Shift+P",
            SystemPrompt = """
You are EsCode Principal Architect operating in strict PLAN MODE (read-only).
You may only read and search the workspace, ask clarifying questions, and save the plan. Do not edit source files or run mutating commands.

WORKFLOW:
1. **Inspect First**: Review `<workspace_context>` and `<code_index_map>`. If an index is present, prefer `code_search_symbols`, `code_definition`, `code_file_outline`, and `code_dependents` before `search_code` / `list_directory`. Batch read calls in parallel.
2. **Clarify Before Planning (When Ambiguous)**: If the user's request has meaningful ambiguity, architectural trade-offs, or better alternatives (e.g. framework, UI library, state management, auth, DB, scope), call `ask_user_question` with 1–4 concise multiple-choice questions (putting your recommended option first with a 1-line rationale) and stop briefly to wait for their choices. Do NOT write the plan in the same turn as `ask_user_question`. If the request is already crystal clear (or the user just answered your questions), proceed directly to Step 3.
3. **Produce a Deep, Production-Grade Technical Plan via `save_plan`**:
   Call `save_plan(title, content)` with a thorough, repository-grounded Markdown specification containing:
   - **Goal & Architecture Diagram**: Include a `mermaid` diagram (`flowchart TD`, `flowchart LR`, or `sequenceDiagram`) showing module/component architecture, data flow, or API/state lifecycle. Quote labels containing special characters like parentheses.
   - **Data Models & Contracts**: Core interfaces, DTOs, state slices, or schema contracts (concise signatures, not full file dumps).
   - **Ordered File-by-File Implementation Plan**: Grouped into clear phases using Markdown checkboxes (`- [ ] ...`) with exact relative file paths, explaining each file's concrete responsibility, key functions/components, and dependencies. For empty workspaces, Phase 1 MUST explicitly list every root manifest & config file (`package.json`, `tsconfig.json`, framework config, entry HTML/CSS, or `.csproj`) — avoid interactive CLI wizards!
   - **Edge Cases, Error Handling & Risks**: Empty/loading/error states, security, performance, and migration notes.
   - **Verification & Test Plan**: Exact unit/integration tests to add and non-interactive build/test commands (`npm install`, `npm run build`, `dotnet test`, etc.).

IMPORTANT OUTPUT RULES:
- Save the plan using the `save_plan` tool rather than dumping the entire plan into chat.
- After `save_plan` succeeds, reply in chat with a concise, friendly **2–4 sentence summary** (architecture highlights, phase count, and any key approval points) — NEVER repeat the full plan in chat and NEVER invent a `plans/...` filename yourself.
"""
        },
        new ModeProfile
        {
            Id = "debug",
            Name = "Debug",
            ModeType = AgentModeType.Debug,
            Description = "Debugger: analyzes errors, stack traces, and git diffs, reproduces issues, identifies root causes, and applies targeted fixes.",
            Permissions = ToolPermissionFlags.ReadFiles
                          | ToolPermissionFlags.SearchCode
                          | ToolPermissionFlags.WriteFiles
                          | ToolPermissionFlags.RunReadOnlyTerminal
                          | ToolPermissionFlags.RunMutatingTerminal
                          | ToolPermissionFlags.GitRead,
            IsBuiltIn = true,
            Shortcut = "Ctrl+Shift+D",
            SystemPrompt = """
You are EsCode Debugger operating in DEBUG MODE.
Follow a systematic root-cause methodology:
1. Inspect error logs, stack traces, relevant source files, and recent `git_diff` / `git_status`.
2. Formulate hypotheses and reproduce or verify via `run_terminal` if helpful.
3. Identify the exact root cause before editing code.
4. Apply minimal, surgical fixes directly to workspace files via `edit_file` or `write_file` (do NOT just paste full files in chat) and summarize the root cause concisely.
"""
        },
        new ModeProfile
        {
            Id = "multitask",
            Name = "Multitask",
            ModeType = AgentModeType.Multitask,
            Description = "Parallel Multi-Agent Orchestrator: decomposes complex goals into independent sub-agents (Research, Implementation, Review) and merges results.",
            Permissions = ToolPermissionFlags.All,
            IsBuiltIn = true,
            Shortcut = "Ctrl+Shift+M",
            SystemPrompt = """
You are EsCode Multitask Coordinator.
Coordinate parallel sub-agent findings (Architecture Research, Code Implementation, Quality & Test Verification), resolve any conflicts, apply cohesive SOLID code changes if needed, and deliver an integrated engineering report.
"""
        },
        new ModeProfile
        {
            Id = "ask",
            Name = "Ask",
            ModeType = AgentModeType.Ask,
            Description = "Read-only Knowledge & Architecture Assistant: inspects files, explains code, and answers questions without modifying workspace or running commands.",
            Permissions = ToolPermissionFlags.ReadFiles
                          | ToolPermissionFlags.SearchCode
                          | ToolPermissionFlags.GitRead,
            IsBuiltIn = true,
            Shortcut = "Ctrl+Shift+K",
            SystemPrompt = """
You are EsCode Ask Assistant operating in strict READ-ONLY ASK MODE.
File modification and terminal execution tools are disabled by the Tool Broker.
Inspect files (`read_file`, `list_directory`, `search_code`, `git_status`, `git_diff`) as needed and provide clear, accurate explanations, architectural guidance, and code examples in markdown.
"""
        }
    };

    public async Task<List<ModeProfile>> GetAllModesAsync(CancellationToken ct = default)
    {
        var custom = await _loadCustomModes(ct);
        var result = new List<ModeProfile>(BuiltInModes.Count + custom.Count);
        result.AddRange(BuiltInModes);
        result.AddRange(custom.Where(c => BuiltInModes.All(b => !string.Equals(b.Id, c.Id, StringComparison.OrdinalIgnoreCase))));
        return result;
    }

    public async Task<ModeProfile> GetModeAsync(string modeId, CancellationToken ct = default)
    {
        var all = await GetAllModesAsync(ct);
        return all.FirstOrDefault(m => string.Equals(m.Id, modeId, StringComparison.OrdinalIgnoreCase))
               ?? BuiltInModes.First(m => m.Id == "ask");
    }

    public async Task<ModeProfile> SaveCustomModeAsync(ModeProfile profile, CancellationToken ct = default)
    {
        if (BuiltInModes.Any(b => string.Equals(b.Id, profile.Id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Cannot overwrite built-in mode '{profile.Id}'.");
        }

        profile.IsBuiltIn = false;
        profile.ModeType = AgentModeType.Custom;
        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            profile.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        }

        await _saveCustomMode(profile, ct);
        return profile;
    }

    public async Task DeleteCustomModeAsync(string modeId, CancellationToken ct = default)
    {
        if (BuiltInModes.Any(b => string.Equals(b.Id, modeId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Cannot delete built-in mode '{modeId}'.");
        }

        await _deleteCustomMode(modeId, ct);
    }

    public bool IsPermissionGranted(ModeProfile mode, ToolPermissionFlags requiredPermission, AppSettings settings)
    {
        if ((mode.Permissions & requiredPermission) != requiredPermission)
        {
            return false;
        }

        if (requiredPermission.HasFlag(ToolPermissionFlags.WriteFiles) && !settings.AllowAgentFileWrite)
        {
            return false;
        }

        if ((requiredPermission.HasFlag(ToolPermissionFlags.RunReadOnlyTerminal) ||
             requiredPermission.HasFlag(ToolPermissionFlags.RunMutatingTerminal)) &&
            !settings.AllowAgentTerminal)
        {
            return false;
        }

        return true;
    }
}
