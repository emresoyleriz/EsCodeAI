import type { ToolExecutionRecord } from '../../types/api';
import { describeWebTool } from './webToolDescriptions';

export type ToolStatus = 'running' | 'success' | 'failed' | 'blocked';

/** Status of a tool call for display: blocked by the broker, still running, succeeded or failed. */
export function toolStatus(tool: ToolExecutionRecord): ToolStatus {
  if (!tool.allowed) return 'blocked';
  if (!tool.durationMs) return 'running';
  return tool.success ? 'success' : 'failed';
}

/** Human-readable "verb + target" label for a tool call (for example `Editing src/app.ts`). */
export function describeToolLive(tool: ToolExecutionRecord): { verb: string; target: string } {
  const web = describeWebTool(tool);
  if (web) return web;
  let target = '';
  try {
    const p = JSON.parse(tool.argumentsJson || '{}');
    target = p.path || p.command || p.query || '';
  } catch {
    target = '';
  }

  switch (tool.toolName) {
    case 'write_file':
    case 'edit_file':
      return { verb: 'Editing', target: target || 'file' };
    case 'batch_write_files': {
      let countLabel = 'files';
      try {
        const parsed = JSON.parse(tool.argumentsJson || '{}');
        if (Array.isArray(parsed.files) && parsed.files.length > 0) {
          countLabel = `${parsed.files.length} files`;
        }
      } catch {
        // malformed arguments: keep the generic label
      }
      return { verb: 'Writing', target: countLabel };
    }
    case 'save_plan':
      return { verb: 'Saved Plan', target: target || 'plans/' };
    case 'ask_user_question':
      return { verb: 'Asking', target: 'netleştirme soruları' };
    case 'update_plan':
      return { verb: 'Completed Plan', target: target || 'plans/' };
    case 'read_file':
      return { verb: 'Reading', target: target || 'file' };
    case 'list_directory':
      return { verb: 'Exploring', target: target || 'workspace' };
    case 'search_code':
      return { verb: 'Searching', target: target || 'codebase' };
    case 'code_search_symbols':
    case 'code_definition':
    case 'code_references':
      return { verb: 'Index lookup', target: codeIndexTarget(tool) || 'symbol' };
    case 'code_file_outline':
      return { verb: 'Outlining', target: target || 'file' };
    case 'code_dependents':
      return { verb: 'Finding dependents of', target: target || 'file' };
    case 'code_graph':
      return { verb: 'Graphing', target: codeIndexTarget(tool) || 'code' };
    case 'run_terminal':
      return { verb: 'Running', target: target.slice(0, 28) || 'terminal' };
    case 'update_todos':
      return { verb: 'Updating', target: 'to-do list' };
    case 'get_diagnostics':
      return { verb: 'Checking diagnostics', target: target || 'workspace' };
    case 'verify_changes':
      return { verb: 'Verifying', target: 'build & syntax' };
    default:
      return { verb: 'Running', target: tool.toolName };
  }
}

/** The symbol or query a `code_*` index tool was asked about. */
function codeIndexTarget(tool: ToolExecutionRecord): string {
  try {
    const p = JSON.parse(tool.argumentsJson || '{}');
    return String(p.symbol || p.query || '');
  } catch {
    return '';
  }
}
