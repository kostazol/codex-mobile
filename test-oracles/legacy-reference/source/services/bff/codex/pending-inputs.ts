import type { Question } from '../../../contracts/types.js';
import { revision } from '../domain.js';
type Native = Record<string, any>;
export const confirmationPrefix = 'mcp-confirmation:';
export const confirmationChoices = ['Allow once', 'Decline'];

/** Only human-facing MCP confirmation fields; never tool arguments or ambient metadata. */
export function pendingInputPath(path: (string | number)[]): boolean {
  if (path[0] !== 'requests') return false;
  if (path.length <= 2) return true;
  if (path.length === 3) return ['id', 'method', 'params'].includes(String(path[2]));
  if (path[2] !== 'params') return false;
  if (path.length === 4) return ['threadId', 'turnId', 'serverName', 'mode', 'message', 'requestedSchema', '_meta'].includes(String(path[3]));
  if (path[3] === 'requestedSchema') {
    // Retain all root/property names so unsupported schema cannot look empty.
    return path.length === 5 || path.length === 6 && path[4] === 'required';
  }
  if (path[3] !== '_meta') return false;
  if (path.length === 5) return ['codex_approval_kind', 'connector_id', 'connector_name', 'tool_name', 'tool_title', 'riskLevel', 'tool_params_display'].includes(String(path[4]));
  return path[4] === 'tool_params_display' && (path.length === 6 || path.length === 7 && ['display_name', 'name', 'value'].includes(String(path[6])));
}

export function pendingInputFields(value: Native): Native {
  if (!value || typeof value.method !== 'string' || value.method.length > 200 || !(typeof value.id === 'string' && value.id.length <= 256 || Number.isSafeInteger(value.id))) return {};
  if (value.method !== 'mcpServer/elicitation/request') return { method: value.method, id: value.id };
  const source = value.params ?? {}, params: Native = {};
  for (const key of ['threadId', 'turnId', 'serverName', 'mode', 'message']) if (typeof source[key] === 'string' && source[key].length <= 2048) params[key] = source[key];
  if (source.requestedSchema && typeof source.requestedSchema === 'object') params.requestedSchema = Object.fromEntries(Object.entries(source.requestedSchema).map(([key, field]) => [key, key === 'properties' && field && typeof field === 'object' ? Array.isArray(field) ? [] : Object.fromEntries(Object.keys(field).map(name => [name, {}])) : key === 'required' && Array.isArray(field) ? field.every(value => typeof value === 'string') ? field.slice(0, 32) : ['unsupported'] : field !== null && typeof field === 'object' ? {} : field]));
  const meta = source._meta;
  if (meta && typeof meta === 'object') {
    params._meta = Object.fromEntries(['codex_approval_kind', 'connector_id', 'connector_name', 'tool_name', 'tool_title', 'riskLevel'].filter(key => typeof meta[key] === 'string' && meta[key].length <= 2048).map(key => [key, meta[key]]));
    if (Array.isArray(meta.tool_params_display)) params._meta.tool_params_display = meta.tool_params_display.slice(0, 9).map((row: Native) => Object.fromEntries(['name', 'display_name', 'value'].filter(key => typeof row?.[key] === 'string' && row[key].length <= 2048).map(key => [key, row[key]])));
  }
  return { id: value.id, method: value.method, params };
}

export function pendingConfirmation(threadId: string, epoch: string, owner: string, request: Native): Question | null {
  const p = request.params, schema = p?.requestedSchema, meta = p?._meta;
  if (request.method !== 'mcpServer/elicitation/request' || p?.threadId !== threadId || typeof p.turnId !== 'string' || !/^[a-zA-Z0-9_-]{1,128}$/.test(p.turnId) || p.mode !== 'form' || meta?.codex_approval_kind !== 'mcp_tool_call') return null;
  if (!schema || schema.type !== 'object' || !schema.properties || typeof schema.properties !== 'object' || Array.isArray(schema.properties) || Object.keys(schema.properties).length || Object.keys(schema).some(key => !['type', 'properties', 'required', 'additionalProperties', 'title', 'description'].includes(key)) || schema.required !== undefined && (!Array.isArray(schema.required) || schema.required.length) || schema.additionalProperties !== undefined && schema.additionalProperties !== false) return null;
  if (typeof p.message !== 'string' || !p.message.trim()) return null;
  const lines = [p.message];
  if (typeof meta.connector_name === 'string') lines.push(meta.connector_name);
  if (typeof meta.tool_name === 'string') lines.push(meta.tool_name);
  if (typeof meta.tool_title === 'string') lines.push(meta.tool_title);
  if (meta.riskLevel === 'high' || meta.riskLevel === 'low') lines.push(`Risk: ${meta.riskLevel}`);
  const details = meta.tool_params_display ?? [];
  if (!Array.isArray(details) || !details.length || details.length > 8) return null;
  for (const detail of details) {
    if (typeof detail?.value !== 'string' || detail.value.length > 512 || typeof (detail.display_name ?? detail.name) !== 'string') return null;
    lines.push(`${detail.display_name ?? detail.name}: ${detail.value}`);
  }
  const question = lines.join('\n');
  if (Buffer.byteLength(question) > 2048) return null;
  return { id: confirmationPrefix + revision({ epoch, owner, threadId, request }), turnId: p.turnId, question, options: [...confirmationChoices], answer: null };
}
