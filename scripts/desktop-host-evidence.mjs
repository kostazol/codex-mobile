// Accepted portable scenarios. Require their exact output once, including the
// final count, before collection can admit the desktop execution.
export const portableHostScenarios = [
  'preview rejects production port and overlapping state',
  'production declares its exact target and rejects linked state before writes',
  'concurrent start coalesces and stop owns only its child',
  'source loss and recovery keep the same bridge process',
  'restart retries failed factories with bounded backoff',
  'stop cancels a pending recovery',
  'late source observation cannot overwrite a new generation',
  'dispose serializes with start and prevents resurrection',
  'dispose joins retired observations before releasing its probe',
  'dispose immediately closes start and restart admission',
  'dispose immediately closes automatic recovery admission',
  'C# preview rejects the existing tray port and legacy host configuration',
  'private readiness accepts the C# owner token and rejects foreign records',
  'local control reports status without launching the backend or Codex',
  'desktop pairing protects the local admin route and encodes a short-lived invitation',
  'desktop device management verifies one exact revocation against the active phone list',
  'background update downloads default to enabled and preserve the saved choice separately',
  'authenticated Bridge release discovery verifies downloaded bytes and keeps the token on the API host',
  'managed App Server status distinguishes tested, untested and unknown versions',
  'Bridge compatibility catalog verifies exact combinations and preserves last-good cached evidence',
  'Desktop discovery scopes exact executable identity to the current Windows session',
  'explicit shared restart uses the installed launcher while Desktop is running',
  'a newer ordinary Desktop after a shared exit prompts for the shared restart',
  'Desktop queue wake activates only the audited registered protocol with an exact UUID',
  'Desktop native queue wake requires the audited owner and never activates a URI',
  'startup registration and exact live supervision remain independent',
  'local control coalesces replay and rejects changed payload or host',
  'local control opens the exact Bridge window without launching its backend or ChatGPT Desktop',
  'local control reports backend startup failures without a false success',
  'local control receipts retain their own outcome across a later host command',
  'local control cannot dispatch unknown fields commands or oversized frames',
  'local queue wake validates its payload and binds activation to the current host and operation',
  'local control drains an admitted operation after its caller disconnects',
  'local quit returns its receipt and signals the host exactly once',
  'occupied candidate port never starts or stops a foreign server',
  'port changes persist the exact profile and current control address',
  'occupied and invalid ports preserve the running backend and settings',
  'failed port starts and concurrent configuration edits roll back safely',
  'concurrent port changes serialize and stale probes retain their generation',
];

export function requirePortableHostEvidence(output) {
  const lines = output.split(/\r?\n/);
  const passed = lines.filter(line => line.startsWith('PASS '));
  const expected = portableHostScenarios.map(name => 'PASS ' + name);
  if (passed.length !== expected.length || new Set(passed).size !== expected.length
    || expected.some(line => !passed.includes(line))
    || lines.filter(line => line === `Desktop host: ${expected.length} behavioral checks passed.`).length !== 1) {
    throw Error('Incomplete portable Desktop host execution');
  }
}
