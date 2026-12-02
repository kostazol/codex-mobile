import test from 'node:test';
import assert from 'node:assert/strict';
import { parseDistributionMetadata, requireDistribution } from '../scripts/distribution.mjs';

const good = { packageName: 'dev.codex.mobile.debug', versionCode: 44, versionName: '0.11.31', signerSha256: 'a'.repeat(64), debuggable: false, testOnly: false, allowBackup: false, cleartextByDefault: false };
const manifest = shell => `E: manifest
  E: application
    A: http://schemas.android.com/apk/res/android:allowBackup(0x01010280)=false
    A: http://schemas.android.com/apk/res/android:usesCleartextTraffic(0x010104ec)=false
    E: profileable
      A: http://schemas.android.com/apk/res/android:shell(0x01010500)=${shell}
    E: activity
`;

test('compiled profileable shell flags are read independently of application debugging flags', () => {
  for (const enabled of [true, false]) {
    const parsed = parseDistributionMetadata("package: name='dev.codex.mobile.debug' versionCode='44' versionName='0.11.31'", manifest(enabled), `Signer #1 certificate SHA-256 digest: ${good.signerSha256}\n`);
    assert.equal(parsed.profileableByShell, enabled);
    assert.equal(parsed.debuggable, false);
  }
  assert.throws(() => parseDistributionMetadata("package: name='dev.codex.mobile.debug' versionCode='44' versionName='0.11.31'", manifest('unknown'), `Signer #1 certificate SHA-256 digest: ${good.signerSha256}\n`));
});

test('shipping rejects the profileable benchmark while explicit tooling admission retains every shipping protection', () => {
  assert.throws(() => requireDistribution({ ...good, profileableByShell: true }), /profil/i);
  requireDistribution({ ...good, profileableByShell: true }, undefined, { allowShellProfiling: true });
  for (const flag of ['debuggable', 'testOnly', 'allowBackup', 'cleartextByDefault']) {
    assert.throws(() => requireDistribution({ ...good, profileableByShell: true, [flag]: true }, undefined, { allowShellProfiling: true }), /disable/);
  }
  assert.throws(() => requireDistribution({ ...good, profileableByShell: true, packageName: 'other.app' }, undefined, { allowShellProfiling: true }), /identity/);
});
