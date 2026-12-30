// Limit competing HTTP fixture collections without changing .NET's view of
// processor capacity for the server and native helpers exercised by the tests.
/** @param {string} resultsDirectory
 * @param {{project?:string,classes?:string[],platform?:string}} [options] */
export function serverTestArguments(resultsDirectory, {
  project = 'server/CodexMobile.Tests/CodexMobile.Tests.csproj',
  classes = ['*'],
  platform = process.platform,
} = {}) {
  const args = ['test', '--project', project, '-c', 'Release', '--report-trx', '--results-directory=' + resultsDirectory];
  if (platform === 'win32') args.push('--max-threads', '4');
  if (!classes.includes('*')) args.push('--filter-class', ...classes.map(name => 'CodexMobile.Tests.' + name));
  return args;
}
