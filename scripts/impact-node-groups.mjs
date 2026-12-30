// Only reviewed suites may leave the conservative Node stage. New tests
// keep the complete plan inputs until their non-import reads are classified.
const groups = {
  'node-scanners': ['security-scanners'],
  'node-security': ['security-delivery', 'security-dotnet', 'security-dotnet-runtime',
    'security-policy', 'security-typescript'],
  'node-delivery': ['impact-bridge-catalog', 'impact-bridge-delivery', 'impact-macos-delivery',
    'impact-reuse-execution'],
  'node-performance': ['performance-artifacts', 'performance-capture', 'performance-coordinates',
    'performance-delivery', 'performance-distribution', 'performance-evidence',
    'performance-orchestration', 'performance-profile-budget', 'performance-profile-module',
    'performance-reinspection-storage'],
};
const owners = new Map(Object.entries(groups).flatMap(([id, names]) =>
  names.map(name => ['tests/' + name + '.test.mjs', id])));

/** @param {string[]} files */
export function nodeGroups(files) {
  const grouped = new Map();
  for (const file of files) {
    const id = owners.get(file) ?? 'node';
    if (!grouped.has(id)) grouped.set(id, []);
    grouped.get(id).push(file);
  }
  return grouped;
}

// Imports, child entry points and literal file references are followed by
// scriptClosure. Include the reporter, tsc inputs and computed reads too.
/** @param {{id:string, files:string[]}} stage @param {string[]} files */
export function nodeGroupInputs(stage, files) {
  if (!Object.hasOwn(groups, stage.id) || !stage.files.every(file => owners.get(file) === stage.id)) return null;
  const inputs = files.filter(file => file.endsWith('.ts') ||
    file.startsWith('config/') || file.startsWith('security/') || /^scripts\/.*\.lock(?:\.json)?$/.test(file));
  if (stage.id === 'node-security') {
    // The failed-prerequisite fixture copies the CLI and its support scripts by basename.
    inputs.push(...files.filter(file => /^scripts\/(?:security.*|mobile|feature-.*|dotnet-sdk|bootstrap|validation-inputs|distribution|legacy-reference)\.mjs$/.test(file)));
  }
  if (stage.id === 'node-delivery') {
    inputs.push(...files.filter(file => /^scripts\/(?:delivery.*|impact-.*)\.mjs$/.test(file) ||
      file.startsWith('contracts/')));
  }
  if (stage.id === 'node-performance') {
    inputs.push(...files.filter(file => /^scripts\/(?:android-)?performance.*\.mjs$/.test(file) ||
      file.startsWith('apps/android/performance/')));
  }
  return inputs;
}
