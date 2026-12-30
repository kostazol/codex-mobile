import {createHash, randomUUID} from 'node:crypto';

// Keep the receipt private. Published compatibility reports include only the criteria.
export const continuityCriterion = 'Queue and model continuity (v1): edit, reorder, inherited settings and Desktop consumption verified.';
const digest = text => createHash('sha256').update(text).digest('hex');
const requireEvidence = (condition, message) => { if (!condition) throw Error(message); };
const same = (left, right) => Array.isArray(left) && left.length === right.length && right.every((x,i) => x === left[i]);
const ids = rows => rows.map(row => row?.id);
const validIds = (rows,n) => Array.isArray(rows) && rows.length === n && new Set(rows).size === n &&
  rows.every(id => typeof id === 'string' && /^[a-zA-Z0-9_-]{1,128}$/.test(id));

// The caller binds the adapters to one quiet diagnostic ID and journals each
// intent before POST. Never retry a write, including a lost acknowledgement.
export async function exerciseWaitingQueue({initial, replacement, read, mutate, assertActive}) {
  const before = ids(initial);
  const original = initial.map(row => row.message.text);
  requireEvidence(validIds(before,3) && new Set(original).size === 3 && replacement &&
    !original.includes(replacement), 'Expected three distinct diagnostic messages and a new edit');
  const check = (page,order,texts) => {
    requireEvidence(page?.revision && !page.truncated && page.orderComplete !== false &&
      Array.isArray(page.items) && same(ids(page.items),order) &&
      page.items.every((item,i) => item.state === 'queued' && item.message.text === texts[i]),
      'Diagnostic queue identity, order or exact text differs');
  };
  const page = await read();
  check(page,before,original);
  const again = await read();
  check(again,before,original);
  requireEvidence(again.revision === page.revision,'Unchanged queue returned different revisions');
  await assertActive();
  const edit = await mutate({operationId:randomUUID(),expectedRevision:again.revision,
    action:'edit',itemId:before[0],text:replacement,index:null});
  requireEvidence(edit.status === 200,'Diagnostic edit was not accepted');
  const edited = await read();
  check(edited,before,[replacement,original[1],original[2]]);
  requireEvidence(edited.revision !== again.revision,'Edit did not change revision');
  await assertActive();
  const move = await mutate({operationId:randomUUID(),expectedRevision:edited.revision,
    action:'move',itemId:before[2],index:0,text:null});
  requireEvidence(move.status === 200,'Diagnostic move was not accepted');
  const moved = await read();
  check(moved,[before[2],before[0],before[1]],[original[2],replacement,original[1]]);
  requireEvidence(moved.revision !== edited.revision,'Move did not change revision');
  await assertActive();
  return {before,afterEdit:ids(edited.items),afterMove:ids(moved.items),
    revisions:[page.revision,again.revision,edited.revision,moved.revision],
    original:original.map(digest),edited:digest(replacement),
    observed:moved.items.map(row => digest(row.message.text))};
}

export function requireQueueContinuity(report) {
  const q = report.queueContinuity;
  requireEvidence(q?.schema === 1 && validIds(q.before,3) && same(q.afterEdit,q.before) &&
    same(q.afterMove,[q.before[2],q.before[0],q.before[1]]) &&
    Array.isArray(q.revisions) && q.revisions.length === 4 && q.revisions[0] === q.revisions[1] &&
    validIds(q.revisions.slice(1),3),'Missing stable revision, edit or move readback');
  requireEvidence(Array.isArray(q.original) && q.original.length === 3 &&
    [...q.original,q.edited].every(x => typeof x === 'string' && /^[a-f0-9]{64}$/.test(x)) &&
    new Set([...q.original,q.edited]).size === 4 && same(q.observed,[q.original[2],q.edited,q.original[1]]) &&
    same(q.consumed,q.observed),'The edited queue differs from the native inputs in consumption order');
  const pair = report.dispatchedSelection;
  const matches = x => x?.model === pair.model && x.effort === pair.effort;
  requireEvidence(['gpt-6-luna','gpt-6.1-terra'].includes(pair?.model) && pair.effort === 'low' &&
    matches(q.beforeQueue) && matches(q.afterQueue) && q.inherited === true &&
    Array.isArray(q.turns) && validIds(ids(q.turns),4) && q.turns.every(matches) &&
    same(q.desktopTurns,ids(q.turns)) && Array.isArray(report.exactNativeItemCounts) &&
    report.exactNativeItemCounts.length === 4 && report.exactNativeItemCounts.every((row,i) =>
      row?.user === 1 && row.exactInput === 1 && row.exactReply === 1 &&
      (i === 0 || row.inputSha256 === q.consumed[i-1])),
    'Missing matching Desktop turns, model and effort, or exact native effects');
}
