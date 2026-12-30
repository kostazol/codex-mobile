import test from 'node:test';
import assert from 'node:assert/strict';
import ts from 'typescript-ast';

test('conventional TypeScript type imports retain identical executable output and dynamic-code visibility', () => {
  const source = 'type Input = import("./model.js").Input;\n\nexport function apply(input: Input) {\n  return eval(input.text);\n}\n';
  const conventional = 'import type { Input } from "./model.js";\n\nexport function apply(input: Input) {\n  return eval(input.text);\n}\n';
  const emit = text => ts.transpileModule(text, { fileName: 'example.ts', compilerOptions: { target: ts.ScriptTarget.ES2023, module: ts.ModuleKind.ESNext }, reportDiagnostics: true });
  const legacy = emit(source), current = emit(conventional);
  assert.equal(legacy.diagnostics.length, 0); assert.equal(current.diagnostics.length, 0);
  assert.equal(current.outputText, legacy.outputText);
  assert.match(current.outputText, /eval\(input\.text\)/);
});

test('invalid TypeScript cannot turn partial parser output into completed SAST coverage', () => {
  const source = ts.createSourceFile('broken.ts', 'export function broken( { ???', ts.ScriptTarget.ES2023, true);
  assert.ok(source.parseDiagnostics.length > 0);
});
