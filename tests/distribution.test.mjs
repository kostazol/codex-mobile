import test from 'node:test';
import assert from 'node:assert/strict';
import { parseDistributionMetadata, requireDistribution } from '../scripts/distribution.mjs';

const good = { packageName: 'dev.codex.mobile.debug', versionCode: 44, versionName: '0.11.31', signerSha256: 'a'.repeat(64), debuggable: false, testOnly: false, allowBackup: false, cleartextByDefault: false, profileableByShell: false };
test('distribution inspection reads actual compiled application flags and verified signer metadata', () => {
  const parsed = parseDistributionMetadata("package: name='dev.codex.mobile.debug' versionCode='44' versionName='0.11.31'", `E: manifest
  E: application
    A: http://schemas.android.com/apk/res/android:allowBackup(0x01010280)=false
    A: http://schemas.android.com/apk/res/android:debuggable(0x0101000f)=false
    A: http://schemas.android.com/apk/res/android:usesCleartextTraffic(0x010104ec)=false
    E: activity
`, `Signer #1 certificate SHA-256 digest: ${good.signerSha256}\n`);
  assert.deepEqual(parsed, good); requireDistribution(parsed);
  assert.throws(() => parseDistributionMetadata('', '', ''), /APK/);
});

test('distribution gate rejects debug test backup and cleartext APKs rather than trusting a build name', () => {
  for (const flag of ['debuggable', 'testOnly', 'allowBackup', 'cleartextByDefault']) assert.throws(() => requireDistribution({ ...good, [flag]: true }), /disable/);
  assert.throws(() => requireDistribution({ ...good, packageName: 'dev.codex.mobile' }), /identity/);
});

test('distribution upgrades retain the old signing identity and allow a non-debuggable replacement of a debug baseline', () => {
  const old = { ...good, versionCode: 43, versionName: '0.11.30', debuggable: true };
  requireDistribution(good, old);
  assert.throws(() => requireDistribution(good, { ...old, signerSha256: 'b'.repeat(64) }), /signature/);
  assert.throws(() => requireDistribution(good, { ...old, packageName: 'other.app' }), /identity/);
  assert.throws(() => requireDistribution(good, { ...old, versionCode: 45 }), /version/);
});
