import type { ComposerPermissions, PermissionPreset } from '../../../contracts/types.js';
import { HttpError } from '../domain.js';

type Native = Record<string, any>;
const object = (value: unknown): value is Native => Boolean(value) && typeof value === 'object' && !Array.isArray(value);
export const permissionKeys = new Set(['approvalPolicy', 'approvalsReviewer', 'sandboxPolicy', 'permissions', 'activePermissionProfile', 'runtimeWorkspaceRoots']);

/** These private fields never cross the mobile API. Unknown policy members must
 * survive projection so a future native policy cannot be mistaken for a preset. */
export function permissionFields(source: unknown): Native {
  if (!object(source)) return {};
  if (source.permissionObservationInvalid === true) return { permissionObservationInvalid: true };
  const fields = Object.fromEntries(Object.entries(source).filter(([key]) => permissionKeys.has(key)));
  if (Buffer.byteLength(JSON.stringify(fields)) > 16384) return { permissionObservationInvalid: true };
  return fields;
}

export function permissionPath(path: (string | number)[]): boolean {
  return path.length === 0 || permissionKeys.has(String(path[0])) && path.length <= 8;
}

function currentPolicy(current: Native | undefined, latest: Native | undefined): Native | null {
  if (!object(current) || current.permissionObservationInvalid || latest?.permissionObservationInvalid) return null;
  const selected = { ...current, ...permissionFields(latest) };
  // A missing profile field is not proof of absence. The owner is the authority;
  // neither config.toml nor a different owner's snapshot can fill this gap.
  if (!Object.hasOwn(selected, 'activePermissionProfile') && !Object.hasOwn(selected, 'permissions')) return null;
  if (selected.activePermissionProfile != null && (!object(selected.activePermissionProfile) || typeof selected.activePermissionProfile.id !== 'string' || !selected.activePermissionProfile.id || selected.activePermissionProfile.id.length > 200)) return null;
  if (selected.permissions != null && (typeof selected.permissions !== 'string' || !selected.permissions || selected.permissions.length > 200)) return null;
  if (!(typeof selected.approvalPolicy === 'string' && selected.approvalPolicy.length > 0 && selected.approvalPolicy.length <= 200 || object(selected.approvalPolicy) && Object.keys(selected.approvalPolicy).length > 0)) return null;
  if (typeof selected.approvalsReviewer !== 'string' || !selected.approvalsReviewer || selected.approvalsReviewer.length > 200 || !object(selected.sandboxPolicy) || typeof selected.sandboxPolicy.type !== 'string' || !selected.sandboxPolicy.type) return null;
  if (selected.runtimeWorkspaceRoots !== undefined && (!Array.isArray(selected.runtimeWorkspaceRoots) || selected.runtimeWorkspaceRoots.length > 64 || selected.runtimeWorkspaceRoots.some((root: unknown) => typeof root !== 'string' || root.length > 2048))) return null;
  // Mirror the owner's _ke precedence, including explicit profile clearing.
  if (latest && Object.hasOwn(latest, 'activePermissionProfile')) selected.permissions = null;
  else if (latest && Object.hasOwn(latest, 'permissions')) selected.activePermissionProfile = null;
  return selected;
}

function classify(source: Native): PermissionPreset | 'custom' | null {
  if (source.activePermissionProfile != null || source.permissions != null) return 'custom';
  const policy = source.sandboxPolicy;
  const validKeys = new Set(['type', 'writableRoots', 'networkAccess', 'excludeTmpdirEnvVar', 'excludeSlashTmp', 'readOnlyAccess']);
  if (Object.keys(policy).some(key => !validKeys.has(key))) return 'custom';
  if (policy.writableRoots !== undefined && (!Array.isArray(policy.writableRoots) || policy.writableRoots.length > 64 || policy.writableRoots.some((root: unknown) => typeof root !== 'string' || root.length > 2048))) return null;
  if (policy.networkAccess !== undefined && typeof policy.networkAccess !== 'boolean') return 'custom';
  if (['networkAccess', 'excludeTmpdirEnvVar', 'excludeSlashTmp'].some(key => policy[key] !== undefined && policy[key] !== false)) return 'custom';
  if (policy.readOnlyAccess !== undefined && (!object(policy.readOnlyAccess) || policy.readOnlyAccess.type !== 'fullAccess' || Object.keys(policy.readOnlyAccess).length !== 1)) return 'custom';
  const reviewer = source.approvalsReviewer === 'guardian_subagent' ? 'auto_review' : source.approvalsReviewer;
  if (source.approvalPolicy === 'on-request' && policy.type === 'workspaceWrite') {
    if (reviewer === 'user') return 'default';
    if (reviewer === 'auto_review') return 'auto-review';
  }
  if (source.approvalPolicy === 'on-request' && reviewer === 'user' && policy.type === 'readOnly') return 'read-only';
  if (source.approvalPolicy === 'never' && reviewer === 'user' && policy.type === 'dangerFullAccess') return 'full-access';
  return 'custom';
}

const presets: { id: PermissionPreset; approval: string; reviewer: string; sandbox: string }[] = [
  { id: 'default', approval: 'on-request', reviewer: 'user', sandbox: 'workspace-write' },
  { id: 'auto-review', approval: 'on-request', reviewer: 'auto_review', sandbox: 'workspace-write' },
  { id: 'read-only', approval: 'on-request', reviewer: 'user', sandbox: 'read-only' },
  { id: 'full-access', approval: 'never', reviewer: 'user', sandbox: 'danger-full-access' },
];

/** Null requirements is a confirmed unrestricted result, not a failed read. */
function availablePresets(response: unknown): PermissionPreset[] | null {
  if (!object(response) || !Object.hasOwn(response, 'requirements')) return null;
  const requirements = response.requirements;
  if (requirements === null) return presets.map(preset => preset.id);
  if (!object(requirements)) return null;
  for (const key of ['allowedApprovalPolicies', 'allowedApprovalsReviewers', 'allowedSandboxModes']) {
    const values = requirements[key];
    if (values != null && (!Array.isArray(values) || values.length > 64 || values.some(value => typeof value !== 'string'))) return null;
  }
  // A named-profile requirement cannot be satisfied by inventing a legacy preset.
  if (requirements.allowedPermissionProfiles != null) return [];
  const allows = (key: string, value: string) => requirements[key] == null || requirements[key].some((entry: string) => (key === 'allowedApprovalsReviewers' && entry === 'guardian_subagent' ? 'auto_review' : entry) === value);
  return presets.filter(preset => allows('allowedApprovalPolicies', preset.approval) && allows('allowedApprovalsReviewers', preset.reviewer) && allows('allowedSandboxModes', preset.sandbox)
    // The newer autoReview object has a different policy grammar. Until audited,
    // do not infer that auto-review is available from the old reviewer list.
    && !(preset.id === 'auto-review' && requirements.autoReview != null)).map(preset => preset.id);
}

export function observePermissions(current: Native | undefined, latest: Native | undefined, requirements: unknown): ComposerPermissions {
  const source = currentPolicy(current, latest), currentPreset = source && classify(source), available = availablePresets(requirements);
  const known = currentPreset !== null && available !== null;
  return { known, current: currentPreset, available: available ?? [], canSelect: false,
    unavailableReason: !known ? 'Current permissions could not be verified. Refresh this chat.' : !available?.length ? 'Host requirements do not allow these permission presets.' : 'Permission selection is unavailable for this conversation.' };
}

/** An explicit preset is local editor intent until submission. No native policy
 * is reconstructed for an inherited or unchanged choice. Named/custom profiles
 * are only cleared when the user deliberately selects a different preset. */
export function permissionOverrides(preset: PermissionPreset, cwd: unknown, current: Native | undefined, latest: Native | undefined, requirements: unknown): Native {
  const options = observePermissions(current, latest, requirements);
  if (!options.known || !options.available.includes(preset)) throw new HttpError(409, 'permission_unavailable', 'The selected permissions are no longer available. Refresh or keep the current permissions. No message was sent.');
  if (preset === options.current) return {};
  const choice = presets.find(choice => choice.id === preset)!;
  if ((preset === 'default' || preset === 'auto-review') && cwd != null && (typeof cwd !== 'string' || !cwd || cwd.length > 2048)) throw new HttpError(409, 'permission_unavailable', 'The chat workspace is unavailable. No message was sent.');
  return { approvalPolicy: choice.approval, approvalsReviewer: choice.reviewer, permissions: null,
    sandboxPolicy: preset === 'read-only' ? { type: 'readOnly' } : preset === 'full-access' ? { type: 'dangerFullAccess' }
      : { type: 'workspaceWrite', writableRoots: cwd ? [cwd] : [], networkAccess: false, excludeTmpdirEnvVar: false, excludeSlashTmp: false } };
}
