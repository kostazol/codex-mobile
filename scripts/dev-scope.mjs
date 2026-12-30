import { parseArgs } from 'node:util';

/** @param {string[]} args */
export function parseDev(args) {
  const [action, ...rest] = args;
  const { values, positionals } = parseArgs({ args: rest, allowPositionals: true, strict: true, options: {
    write: { type: 'boolean' }, online: { type: 'boolean' }, suite: { type: 'string' },
    test: { type: 'string', multiple: true }, profile: { type: 'string' },
  } });
  const target = positionals[0];
  if (!action || !['context', 'check', 'register', 'contracts', 'deps'].includes(action) ||
      positionals.length !== (['contracts', 'deps'].includes(action) ? 0 : 1) ||
      Object.keys(values).some(key => (key === 'online' ? action !== 'deps' : action !== 'register')) ||
      (action === 'register' && !values.suite && (values.test || values.profile))) {
    throw Error('Use dev context <module|path>, check <module>, register <feature|all> [--suite Class --test method] [--write], contracts or deps [--online]');
  }
  return { action, target, ...values };
}

/** @param {string[]} names @param {string} language */
export function classesFor(names, language) {
  const classes = [...new Set(names)].sort();
  if (!classes.length || classes.some(name => !/^[A-Za-z_][A-Za-z_0-9]*$/.test(name))) {
    throw Error('Choose a narrower module with named ' + language + ' tests');
  }
  return classes;
}

/** @param {string[]} classes */
export function quickGradleTasks(classes) {
  return ['--daemon', '--console=plain', '-Pkotlin.incremental=true', '-Pandroid.builder.sdkDownload=false',
    ':app:testPreviewUnitTest', ...classesFor(classes, 'JVM').flatMap(name => ['--tests', 'dev.codex.mobile.' + name])];
}

/** @param {string} input */
export function normalizedTarget(input) {
  const value = input.replaceAll('\\', '/').replace(/^\.\//, '');
  if (!value || value.startsWith('/') || value.split('/').includes('..') || /[:\0\n\r]/.test(value)) {
    throw Error('Expected a module or repository-relative path');
  }
  return value;
}
