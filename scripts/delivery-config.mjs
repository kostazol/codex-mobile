import { lstat, readFile } from 'node:fs/promises';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';

const repositoryName = /^[A-Za-z0-9][A-Za-z0-9-]{0,38}\/[A-Za-z0-9_.-]{1,100}$/;

export async function readDeliveryConfig(root, { requireRepository = false, environment = process.env } = {}) {
  const override = environment.CODEX_MOBILE_DELIVERY_CONFIG;
  if (override && !path.isAbsolute(override)) throw Error('Use an absolute CODEX_MOBILE_DELIVERY_CONFIG path.');
  const file = override || path.join(root, 'config', 'delivery.json');
  await assertReleasePath(file, [path.join(root, '.local/bff')]);
  const info = await lstat(file);
  if (!info.isFile() || info.size > 16384) throw Error('Invalid delivery configuration file.');
  const contents = (await readFile(file, 'utf8')).replace(/^\uFEFF/, '');
  let config;
  try { config = JSON.parse(contents); }
  catch { throw Error('Invalid delivery configuration JSON.'); }
  if (config?.schema !== 1 || typeof config.private !== 'boolean' ||
      (config.repository !== '' && !validDeliveryRepository(config.repository))) throw Error('Invalid delivery channel.');
  if (requireRepository && !config.repository) throw Error('Configure an explicit delivery repository before publishing.');
  return config;
}

export function validDeliveryRepository(name) {
  return typeof name === 'string' && name === name.trim() && repositoryName.test(name) &&
    !['.', '..'].includes(name.split('/')[1]) && !name.toLowerCase().endsWith('.git');
}
