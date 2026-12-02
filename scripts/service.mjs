import path from 'node:path';
import os from 'node:os';
import { root, win, run } from './bootstrap.mjs';
import { stageBffRuntime } from './runtime-package.mjs';

const id = 'CodexMobileBff';
const home = path.join(root, '.local/windows-service');
/** Render the frozen service format for synthetic compatibility checks. */
export function serviceXml({ release, stateDir, codexHome, executable, port, domain, user, profile = os.homedir(), mock = false }) {
  const value = input => {
    if (typeof input !== 'string' || !input.length || /[\x00-\x1f%]/.test(input)) throw Error('Invalid service setting (control characters and environment expansion are forbidden).');
    return input.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;').replaceAll("'", '&apos;');
  };
  const node = path.join(release, 'node.exe'), entry = path.join(release, 'dist/services/bff/main.js');
  const args = `"${entry}"${mock ? ' --mock' : ''}`;
  return `<service>
  <id>${id}</id>
  <name>Codex Mobile BFF</name>
  <description>Private Codex Mobile bridge with automatic source reconnection.</description>
  <executable>${value(node)}</executable>
  <startarguments>${value(args)}</startarguments>
  <stopexecutable>${value(node)}</stopexecutable>
  <stoparguments>${value(`"${entry}" --stop${mock ? ' --mock' : ''}`)}</stoparguments>
  <workingdirectory>${value(release)}</workingdirectory>
  <env name="CODEX_MOBILE_STATE" value="${value(stateDir)}"/>
  <env name="CODEX_MOBILE_CODEX_PATH" value="${value(executable)}"/>
  <env name="CODEX_HOME" value="${value(codexHome)}"/>
  <env name="USERPROFILE" value="${value(profile)}"/>
  <env name="HOME" value="${value(profile)}"/>
  <env name="LOCALAPPDATA" value="${value(path.join(profile, 'AppData/Local'))}"/>
  <env name="APPDATA" value="${value(path.join(profile, 'AppData/Roaming'))}"/>
  <env name="TEMP" value="${value(path.join(profile, 'AppData/Local/Temp'))}"/>
  <env name="TMP" value="${value(path.join(profile, 'AppData/Local/Temp'))}"/>
  <env name="CODEX_MOBILE_PORT" value="${value(String(port))}"/>
  <env name="CODEX_MOBILE_START_DAEMON" value="1"/>
  <startmode>Automatic</startmode>
  <delayedAutoStart/>
  <stoptimeout>90sec</stoptimeout>
  <onfailure action="restart" delay="10sec"/>
  <onfailure action="restart" delay="30sec"/>
  <onfailure action="restart" delay="60sec"/>
  <resetfailure>1day</resetfailure>
  <serviceaccount><domain>${value(domain)}</domain><user>${value(user)}</user><allowservicelogon>true</allowservicelogon></serviceaccount>
  <logpath>${value(path.join(home, 'logs'))}</logpath>
  <log mode="roll-by-size"><sizeThreshold>10240</sizeThreshold><keepFiles>5</keepFiles></log>
</service>
`;
}

/** Assemble the synthetic rollback fixture without SCM or a live source. */
export async function stageServiceRuntime(release) {
  return stageBffRuntime(release);
}

export async function serviceCommand(args) {
  if (['prepare', 'install', 'update', 'start'].includes(args[0])) throw Error('The Node Windows service is retired. Use Windows Bridge or the portable C# server; existing stopped service diagnostics/removal remain available.');
  if (!win) throw Error('Service inspection/removal applies only to the retired Windows installation.');
  const [action, ...extra] = args;
  if (extra.length || !['validate', 'stop', 'status', 'uninstall'].includes(action)) throw Error('Use service validate|stop|status|uninstall.');
  const script = path.join(root, 'scripts/windows-service.ps1');
  run('powershell.exe', ['-NoProfile', '-File', script, '-Action', action, '-ServiceHome', home]);
}
