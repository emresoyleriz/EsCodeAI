import type { ChatMessage, ToolExecutionRecord } from '../../types/api';

const PLAN_PATH_IN_RESULT = /`(plans\/[^`\s]+\.md)`/i;

/** Extracts the saved `plans/*.md` path from a `save_plan` tool call's arguments or result. */
export function planPathFromTool(tool: ToolExecutionRecord): string | undefined {
  if (tool.toolName !== 'save_plan' || !tool.success) return undefined;
  try {
    const parsed = JSON.parse(tool.argumentsJson || '{}') as { path?: unknown };
    if (typeof parsed.path === 'string' && parsed.path.trim()) return parsed.path.trim();
  } catch {
    // Fall through to resultContent extraction
  }
  const match = tool.resultContent?.match(PLAN_PATH_IN_RESULT);
  return match ? match[1] : undefined;
}

/** Path of the plan file saved by a successful `save_plan` tool call in this message, if any. */
export function approvedPlanPathOf(msg: ChatMessage): string | undefined {
  const planRecord = msg.toolCalls?.find((tool) => tool.toolName === 'save_plan' && tool.success);
  return planRecord ? planPathFromTool(planRecord) : undefined;
}

/** Most recent user message, used by "re-run". */
export function lastUserMessage(messages: ChatMessage[]): ChatMessage | undefined {
  return [...messages].reverse().find((x) => x.role === 'user');
}
