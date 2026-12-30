export const impactBaselineSuite='ImpactBaselineScenarioTest';
/** Every independently selected method starts from the encrypted paired baseline.
 * The control methods are executed by the harness, with all ordinary assertions
 * retained. Physical-device/serial admission is already refused by ui.mjs.
 * @template {{id: string, suite: string}} T
 * @param {T[]} tests
 * @param {{stop: ()=>Promise<void>, capture: ()=>Promise<void>, restore:(id:string)=>Promise<void>,run:(item:T)=>Promise<void>}} actions */
export async function runSelectedNative(tests,{stop,capture,restore,run}) {
 if(!tests.length)throw Error('Missing selected native tests');
 await stop();await capture();
 // Execute both control entry points even for a control-only changed-file plan.
 await stop();await restore('baseline');
 for(const item of tests) {
  if(item.suite===impactBaselineSuite)continue;
  await stop();await restore(item.id);await run(item);
 }
}
