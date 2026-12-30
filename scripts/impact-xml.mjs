import { SaxesParser } from 'saxes';

/** Retain structural elements only. The strict parser decodes XML entities once
 * and rejects malformed documents. DTDs are unnecessary for SDK reports. */
export function xmlReport(text, expectedRoot) {
  const parser = new SaxesParser({ xmlns: false });
  const stack = [];
  let root;
  parser.on('error', () => { throw Error('Malformed or incomplete XML report'); });
  parser.on('doctype', () => { throw Error('Unsupported XML declaration'); });
  parser.on('opentag', tag => {
    const node = { name: tag.name, attrs: tag.attributes, children: [] };
    if (stack.length) stack.at(-1).children.push(node);
    else root = node;
    stack.push(node);
  });
  parser.on('closetag', () => stack.pop());
  parser.write(text).close();
  if (!root || stack.length || root.name !== expectedRoot) throw Error('Incomplete XML root ' + expectedRoot);
  return root;
}

const children = (node, name) => node.children.filter(child => child.name === name);
const counter = value => /^\d+$/.test(value ?? '') && Number.isSafeInteger(Number(value)) ? Number(value) : NaN;

export function jvmReport(text) {
  const suite = xmlReport(text, 'testsuite');
  const testcases = children(suite, 'testcase');
  const kinds = ['failure', 'error', 'skipped'];
  const statuses = testcases.map(testcase => testcase.children.filter(child => kinds.includes(child.name)));
  const attrs = suite.attrs;
  if (counter(attrs.tests) !== testcases.length || statuses.some(status => status.length > 1)
    || kinds.some((kind, index) => counter(attrs[['failures', 'errors', 'skipped'][index]] ?? '0') !== statuses.filter(status => status[0]?.name === kind).length)) {
    throw Error('Incomplete JVM suite counters');
  }
  return testcases.map((testcase, index) => {
    const { classname, name } = testcase.attrs;
    if (!classname || !name) throw Error('Incomplete JVM testcase identity');
    return { suite: classname, test: name, status: statuses[index].length ? 'failed-or-skipped' : 'passed' };
  });
}

export function requirePassingLint(text) {
  const report = xmlReport(text, 'issues');
  if (report.children.some(issue => issue.name !== 'issue' || !['Error', 'Fatal', 'Warning', 'Information', 'Ignore'].includes(issue.attrs.severity))) {
    throw Error('Invalid lint issue structure');
  }
  if (report.children.some(issue => ['Error', 'Fatal'].includes(issue.attrs.severity))) throw Error('Failed lint');
}

export function trxReport(text) {
  const report = xmlReport(text, 'TestRun');
  const one = (node, name) => {
    const result = children(node, name);
    if (result.length !== 1) throw Error('Missing or duplicate C# ' + name);
    return result[0];
  };
  const summary = one(report, 'ResultSummary');
  const counters = Object.fromEntries(Object.entries(one(summary, 'Counters').attrs).map(([key, value]) => [key, counter(value)]));
  const rows = children(one(report, 'Results'), 'UnitTestResult').map(row => row.attrs);
  if (rows.some(row => row.outcome === 'NotExecuted')) throw Error('Incomplete executed C# results');
  if (counters.total <= 0 || counters.total !== rows.length || counters.executed !== counters.total || counters.passed !== counters.total
    || Object.entries(counters).some(([key, value]) => !Number.isSafeInteger(value) || !['total', 'executed', 'passed', 'completed'].includes(key) && value !== 0)
    || summary.attrs.outcome !== undefined && summary.attrs.outcome !== 'Completed' || rows.some(row => row.outcome !== 'Passed')) {
    throw Error('Failed, skipped or incomplete C# tests');
  }
  return { rows, summary: summary.attrs, definitions: () => children(one(report, 'TestDefinitions'), 'UnitTest').map(node => ({ id: node.attrs.id, className: one(node, 'TestMethod').attrs.className })) };
}
