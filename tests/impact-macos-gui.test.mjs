import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { runInNewContext } from 'node:vm';
import { root } from '../scripts/bootstrap.mjs';
import { executableFiles, executablePattern } from '../scripts/macos-installer.mjs';

const source = path.join(root, 'scripts/macos-server');
const gui = await readFile(path.join(source, 'Bridge.js'), 'utf8');
const api = {};
runInNewContext(gui, api);

test('Mac uses the Android invitation grammar with an explicit HTTPS address and bounded lifetime', () => {
  const now = 1800000000000;
  const secret = 'a'.repeat(41) + '_-';
  const origin = api.phoneOrigin(' https://Mac.example.org:443/ ');
  assert.equal(origin, 'https://mac.example.org');
  for (const bad of ['http://example.org', 'https://a@b', 'https://a/code', 'https://a?x', 'https://a:0',
    'https://a#b', 'https://a:65536', 'https://a\nb', 'codexmobile://pair']) assert.equal(api.phoneOrigin(bad), null);
  const invitation = api.invitationFor(origin, { secret, expiresAt: now + 300000 }, now);
  assert.equal(invitation.link, 'codexmobile://pair?v=1&origin=https%3A%2F%2Fmac.example.org&secret=' + secret);
  for (const expiresAt of [now, now - 1, now + 300001, null, 'invalid'])
    assert.throws(() => api.invitationFor(origin, { secret, expiresAt }, now));
  assert.throws(() => api.invitationFor(origin, { secret: secret + '?', expiresAt: now + 1 }, now));
});

test('Mac preview separates source and storage readiness and rejects ambiguous phone targets', () => {
  const state = { apiVersion: 1, ready: false, source: 'ready', storage: 'ready' };
  assert.equal(api.connectionState(state), 'ready');
  assert.equal(api.connectionState(null), 'offline');
  assert.equal(api.connectionState({ ...state, source: 'changed' }), 'source');
  assert.equal(api.connectionState({ ...state, storage: 'unavailable' }), 'storage');
  const device = { id: '00000000-0000-0000-0000-000000000001', name: 'Android\nphone' };
  assert.equal(api.phonesFrom({ devices: [device] })[0].name, 'Android phone');
  assert.throws(() => api.phonesFrom({ devices: [device, device] }));
  assert.throws(() => api.phonesFrom({ devices: [{ ...device, id: 'short' }] }));
});

test('Mac GUI uses private pipes, one foreground owner and an explicitly confirmed revoke with a readback', async () => {
  const shell = await readFile(path.join(source, 'start.sh'), 'utf8');
  assert.match(gui, /task\.arguments = \[command\]/);
  assert.match(gui, /pipe\.fileHandleForWriting\.writeData/);
  assert.match(gui, /server\.task\.terminate/);
  assert.match(gui, /showNotice\(tr\('Revoke access[\s\S]+contains\(before\)[\s\S]+ui-revoke[\s\S]+!contains\(after\)/);
  assert.match(shell, /--config -[^\n]*\\\n[^\n]+127\.0\.0\.1:\$port\/internal\/\$route" <<< "\$headers"/);
  assert.match(shell, /DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0/);
  assert.match(shell, /One-use pairing code \(expires in five minutes\)/);
  assert.doesNotMatch(gui, /doShellScript|console\.|https?:\/\/[^'"]+qr/i);
});

test('Mac app layout shares executable modes between Installer and the portable payload', async () => {
  const script = await readFile(path.join(root, 'scripts/server-macos-package.mjs'), 'utf8');
  const contents = 'Codex Mobile.app/Contents';
  const plist = await readFile(path.join(source, 'Info.plist'), 'utf8');
  assert.match(plist, /<key>CFBundleExecutable<\/key><string>CodexMobile<\/string>/);
  assert.match(plist, /<key>CFBundleVersion<\/key><string>__VERSION__<\/string>/);
  assert.match(script, /replaceAll\('__VERSION__'/);
  const mode = new RegExp(executablePattern);
  for (const file of ['start.sh', 'runtime/CodexMobile.Server', contents + '/MacOS/CodexMobile']) {
    assert(executableFiles.has(file) && mode.test(file) && mode.test('./' + file));
  }
  assert(!mode.test(contents + '/Resources/Bridge.js'));
  assert.match(script, /Resources\/Bridge\.js', 'scripts\/macos-server\/Bridge\.js'/);
  const launch = await readFile(path.join(source, 'launch.sh'), 'utf8');
  assert.match(launch, /^#!\/bin\/bash\n/);
  assert.match(launch, /pwd -P/);
  const shortcut = await readFile(path.join(source, 'postinstall.sh'), 'utf8');
  assert.match(shortcut, /! -e "\$shortcut" .* ! -L "\$shortcut"/);
  assert.match(shortcut, /\/bin\/ln -s "\$app" \/Applications\//);
  assert.doesNotMatch(shortcut, /chmod|chown|launchctl|sudo|\brm\b/);
});
