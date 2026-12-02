import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { reviewNugetReport } from '../scripts/security-dotnet.mjs';

test('NuGet advisory parser preserves findings and rejects failed malformed partial or redirected evidence', () => {
  const project = path.resolve('synthetic/Fixture.csproj');
  const clean = { version: 1, parameters: '--vulnerable --include-transitive', sources: ['https://api.nuget.org/v3/index.json'], projects: [{ path: project }] };
  assert.deepEqual(reviewNugetReport(clean, project), []);
  const report = structuredClone(clean);
  report.projects[0].frameworks = [{ framework: 'net10.0', transitivePackages: [{ id: 'Fixture.Package', resolvedVersion: '1.0.0', vulnerabilities: [{ severity: 'Moderate', advisoryurl: 'https://github.com/advisories/GHSA-synthetic-fixture' }] }] }];
  assert.equal(reviewNugetReport(report, project)[0].severity, 'Moderate');
  for (const changed of [{ ...clean, version: 2 }, { ...clean, projects: [] }, { ...clean, sources: ['https://unreviewed.example.invalid'] },
    { ...clean, logs: [{ level: 'Warning', message: 'Advisory lookup failed' }] }, { ...clean, parameters: '--vulnerable' }])
    assert.throws(() => reviewNugetReport(changed, project), /Security NuGet/);
  assert.throws(() => reviewNugetReport(clean, path.resolve('different.csproj')), /Security NuGet/);
  report.projects[0].frameworks[0].transitivePackages[0].vulnerabilities = [];
  assert.throws(() => reviewNugetReport(report, project), /Security NuGet/);
});
