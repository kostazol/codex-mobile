import {ensureCurrentSecurityReceipt,requireCurrentSecurityReceipt,writeSecurityReport} from './security.mjs';
import {buildWithSecurity} from './security-delivery.mjs';
import {ensureSigningKey,gradle} from './impact-command.mjs';
import {inspectDistributionApk,distributionPaths} from './distribution.mjs';
import {mkdir,writeFile} from 'node:fs/promises';import path from 'node:path';
export async function buildSecuredApk(root){await mkdir(path.join(root,'artifacts'),{recursive:true});await ensureSigningKey(root);const {artifact,security}=await buildWithSecurity({check:ensureCurrentSecurityReceipt,validate:requireCurrentSecurityReceipt,build:async()=>{await gradle(root,['assemblePreview'],path.join(root,'artifacts/standalone-apk-build.log'));return inspectDistributionApk(path.join(root,distributionPaths.apk));}});await writeSecurityReport({...security,distribution:{sha256:artifact.sha256,packageName:artifact.packageName,signerSha256:artifact.signerSha256}});await writeFile(path.join(root,'artifacts/apk-distribution.json'),JSON.stringify(artifact,null,2));return artifact;}
