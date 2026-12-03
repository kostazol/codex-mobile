import { readFile } from 'node:fs/promises';
import { readDeliveryConfig } from './delivery-config.mjs';
import { distributionPackage } from './distribution.mjs';
import { pushConfigPath } from './push-config.mjs';

const pushKeys = ['relayOrigin', 'firebaseProjectId', 'firebaseApplicationId', 'firebaseSenderId', 'firebaseApiKey'];
const sha256 = /^[a-f0-9]{64}$/;

export async function usesNeutralPublicPush(root) {
  const channel = await readDeliveryConfig(root).catch(error => {
    if (error.code !== 'ENOENT') throw error;
  });
  if (channel?.private !== false) return false;

  const file = await pushConfigPath(root);
  const config = JSON.parse((await readFile(file, 'utf8')).replace(/^\uFEFF/, ''));
  return config !== null && typeof config === 'object' && !Array.isArray(config) &&
    Object.keys(config).length === pushKeys.length &&
    pushKeys.every(key => typeof config[key] === 'string' && !config[key].trim());
}

export function requireNeutralPushDistribution(distribution, candidateSha256 = distribution?.sha256) {
  if (distribution?.ownerPushConfigured !== false) throw Error('Expected neutral Push metadata in the signed APK');
  if (distribution.packageName !== distributionPackage || typeof distribution.signerSha256 !== 'string' ||
      !sha256.test(distribution.signerSha256) || typeof distribution.sha256 !== 'string' ||
      !sha256.test(distribution.sha256) || distribution.sha256 !== candidateSha256) {
    throw Error('Neutral Push check has the wrong signed APK identity');
  }
}
