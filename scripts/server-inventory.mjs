import { readFile } from 'node:fs/promises';
import path from 'node:path';
import ts from 'typescript-ast';
import { prepareLegacyReference } from './legacy-reference.mjs';

export const legacyRouteFiles = ['services/bff/server.ts', 'services/bff/chat-routes.ts', 'services/bff/attachment-routes.ts', 'services/bff/push-routes.ts'];
// Accepted additions have no legacy TS counterpart; never merge them into or weaken that inventory.
export const additionalRoutes = [
  { method: 'POST', path: '/v1/threads/:id/questions/observe', owner: 'server/CodexMobile.Server/Endpoints/QuestionAnswerEndpoints.cs' },
  { method: 'GET', path: '/v1/desktop', owner: 'server/CodexMobile.Server/Endpoints/DesktopApplicationEndpoints.cs' },
  { method: 'POST', path: '/v1/desktop/start', owner: 'server/CodexMobile.Server/Endpoints/DesktopApplicationEndpoints.cs' },
  { method: 'POST', path: '/v1/push/receipt', owner: 'server/CodexMobile.Server/Endpoints/PushEndpoints.cs' },
  { method: 'GET', path: '/v1/push/client-config', owner: 'server/CodexMobile.Server/Endpoints/PushEndpoints.cs' },
  { method: 'GET', path: '/internal/push', owner: 'server/CodexMobile.Server/Endpoints/PushDiagnosticsEndpoints.cs' }
];
// Retired wire routes remain in the frozen inventory with named refusal checks.
const retiredRoutes = new Map([
  ['POST /v1/attachments', 'AttachmentHttpRoutesMatchActualLegacyBodiesStatusesScopeAndOrderedHashes'],
  ['GET /v1/events', 'DiagnosticsEnvelopeMatchesActualLegacyWithoutChangingPrivateIndexes']
]);
export async function legacyRoutes(root) {
  const reference = await prepareLegacyReference(root);
  const routes = [];
  for (const file of legacyRouteFiles) {
    const source = ts.createSourceFile(file, await readFile(path.join(reference.source, file), 'utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TS);
    if (source.parseDiagnostics.length) throw Error('Cannot parse legacy route inventory.');
    function visit(node) {
      if (ts.isCallExpression(node) && ts.isPropertyAccessExpression(node.expression)
          && node.expression.expression.getText(source) === 'app' && ['get', 'post', 'delete', 'put', 'patch'].includes(node.expression.name.text)) {
        if (!node.arguments.length || !ts.isStringLiteral(node.arguments[0])) throw Error('A route needs explicit inventory.');
        routes.push({ method: node.expression.name.text.toUpperCase(), path: node.arguments[0].text, owner: file });
      }
      ts.forEachChild(node, visit);
    }
    visit(source);
  }
  if (!routes.length || new Set(routes.map(route => route.method + ' ' + route.path)).size !== routes.length) throw Error('Missing or duplicate legacy routes.');
  return routes.sort((a, b) => (a.path + a.method).localeCompare(b.path + b.method, 'en'));
}

export function cutoverProblems(manifest, routes, baseline) {
  const problems = [];
  if (manifest.schema !== 1 || manifest.target !== 'dotnet' || !Array.isArray(manifest.routes) || !Array.isArray(manifest.features)) return ['Invalid server migration manifest'];
  for (const route of routes) {
    const entry = manifest.routes.find(item => item.method === route.method && item.path === route.path);
    const retiredCheck = retiredRoutes.get(`${route.method} ${route.path}`);
    if (!entry) problems.push(`Untracked route ${route.method} ${route.path}`);
    else if (entry.status !== (retiredCheck ? 'retired' : 'verified') || !entry.checks?.length
      || (retiredCheck && !entry.checks.includes(retiredCheck))) problems.push(`Pending route ${route.method} ${route.path}`);
  }
  for (const route of additionalRoutes) {
    const entry = manifest.additionalRoutes?.find(item => item.method === route.method && item.path === route.path && item.owner === route.owner);
    if (!entry) problems.push(`Untracked additional route ${route.method} ${route.path}`);
    else if (entry.status !== 'verified' || !entry.checks?.length) problems.push(`Pending additional route ${route.method} ${route.path}`);
  }
  for (const feature of baseline.features) {
    const entry = manifest.features.find(item => item.id === feature.id);
    if (!entry || entry.status !== 'verified' || !entry.checks?.length) problems.push(`Pending accepted feature ${feature.id}`);
  }
  for (const component of ['nativeAdapter', 'persistentState', 'windowsHost', 'publicPushRelay', 'nativeAcceptance', 'security'])
    if (manifest[component] !== 'verified') problems.push(`Pending ${component}`);
  return problems;
}
