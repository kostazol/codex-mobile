import { readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import { pinnedDotnet, dotnetEnvironment } from './dotnet-sdk.mjs';
import { captureSecurityCommand } from './security-scans.mjs';

const source = 'https://api.nuget.org/v3/index.json';
export function reviewNugetReport(report, project) {
  if (report?.version !== 1 || report.parameters !== '--vulnerable --include-transitive'
      || !Array.isArray(report.sources) || report.sources.length !== 1 || report.sources[0] !== source
      || !Array.isArray(report.projects) || report.projects.length !== 1
      || path.resolve(report.projects[0].path ?? '') !== path.resolve(project)
      || (report.logs !== undefined && (!Array.isArray(report.logs) || report.logs.length !== 0))
      || (report.projects[0].logs !== undefined && (!Array.isArray(report.projects[0].logs) || report.projects[0].logs.length !== 0))
      || Object.keys(report).some(key => !['version', 'parameters', 'sources', 'projects', 'logs'].includes(key))
      || Object.keys(report.projects[0]).some(key => !['path', 'frameworks', 'logs'].includes(key))) throw Error('Security NuGet report is incomplete or has unexpected advisory sources.');
  const findings = [];
  for (const framework of report.projects[0].frameworks ?? []) {
    if (typeof framework.framework !== 'string') throw Error('Security NuGet report has an invalid framework.');
    for (const dependency of [...(framework.topLevelPackages ?? []), ...(framework.transitivePackages ?? [])]) {
      if (typeof dependency.id !== 'string' || !dependency.id || typeof dependency.resolvedVersion !== 'string'
          || !Array.isArray(dependency.vulnerabilities) || !dependency.vulnerabilities.length) throw Error('Security NuGet report has an invalid package.');
      for (const issue of dependency.vulnerabilities) {
        if (!['Low', 'Moderate', 'High', 'Critical'].includes(issue.severity) || typeof issue.advisoryurl !== 'string' || !issue.advisoryurl.startsWith('https://'))
          throw Error('Security NuGet advisory is invalid.');
        findings.push({ ecosystem: 'NuGet', name: dependency.id, version: dependency.resolvedVersion, severity: issue.severity, advisory: issue.advisoryurl });
      }
    }
  }
  return findings;
}

async function projectsUnder(directory) {
  const projects = [];
  for (const entry of await readdir(directory, { withFileTypes: true })) {
    if (['bin', 'obj'].includes(entry.name)) continue;
    const file = path.join(directory, entry.name);
    if (entry.isDirectory()) projects.push(...await projectsUnder(file));
    else if (entry.name.endsWith('.csproj')) projects.push(file);
  }
  return projects;
}

export async function auditDotnetDependencies(tree) {
  const dotnet = await pinnedDotnet(), env = dotnetEnvironment(dotnet);
  const projects = [...await projectsUnder(path.join(tree, 'server')), ...await projectsUnder(path.join(tree, 'apps/desktop'))].sort();
  if (!projects.length) throw Error('Security NuGet project inventory is empty.');
  const packages = new Set(), findings = [];
  for (const project of projects) {
    const restored = captureSecurityCommand(dotnet, ['restore', project, '--locked-mode', '--force', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all'], { cwd: tree, env, timeout: 180000 });
    if (restored.status !== 0) throw Error('Security NuGet locked restore or mandatory vulnerability audit failed.');
    let locked;
    try { locked = JSON.parse(await readFile(path.join(path.dirname(project), 'packages.lock.json'), 'utf8')); }
    catch { throw Error('Security NuGet lock is missing or invalid.'); }
    if (locked?.version !== 1 || !locked.dependencies || !Object.keys(locked.dependencies).length) throw Error('Security NuGet graph is incomplete.');
    for (const dependencies of Object.values(locked.dependencies)) for (const [name, item] of Object.entries(dependencies)) {
      if (item.type === 'Project') continue;
      if (!['Direct', 'Transitive', 'CentralTransitive'].includes(item.type) || typeof item.resolved !== 'string' || typeof item.contentHash !== 'string') throw Error('Security NuGet graph has an unresolved package.');
      packages.add(name.toLowerCase() + '@' + item.resolved);
    }
    const checked = captureSecurityCommand(dotnet, ['package', 'list', '--project', project, '--vulnerable', '--include-transitive', '--format', 'json', '--output-version', '1', '--no-restore'], { cwd: tree, env, timeout: 60000 });
    if (checked.status !== 0 || checked.stderr?.trim()) throw Error('Security NuGet advisory lookup failed.');
    let report; try { report = JSON.parse(checked.stdout); } catch { throw Error('Security NuGet advisory response is invalid.'); }
    findings.push(...reviewNugetReport(report, project));
  }
  const distinct = [...new Map(findings.map(row => [JSON.stringify(row), row])).values()];
  return { provider: 'NuGet VulnerabilityInfo', source, projects: projects.length, packages: packages.size, findings: distinct };
}
