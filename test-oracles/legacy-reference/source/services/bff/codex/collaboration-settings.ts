type Native = Record<string, any>;
/** Private PC-only mode settings, needed to preserve instructions when queueing. */
export function collaborationPath(parts: (string | number)[]) {
  return parts.length === 0 || parts.length === 1 && ['mode', 'settings'].includes(String(parts[0])) || parts.length === 2 && parts[0] === 'settings' && ['model', 'reasoning_effort', 'developer_instructions'].includes(String(parts[1]));
}
export function collaborationFields(source: any): Native | undefined {
  if (!source || typeof source.mode !== 'string' || !source.settings || typeof source.settings.model !== 'string' || !(source.settings.reasoning_effort === null || typeof source.settings.reasoning_effort === 'string') || !(source.settings.developer_instructions === null || typeof source.settings.developer_instructions === 'string') || Buffer.byteLength(JSON.stringify(source)) > 65536) return undefined;
  return { mode: source.mode, settings: { model: source.settings.model, reasoning_effort: source.settings.reasoning_effort, developer_instructions: source.settings.developer_instructions } };
}
