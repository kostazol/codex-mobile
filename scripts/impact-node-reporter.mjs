/** Preserve actual node:test execution events, including source identities. */
export default async function* reporter(source) {
 for await (const event of source) {
  if (['test:pass','test:fail','test:summary'].includes(event.type)) yield JSON.stringify(event,(_key,value)=>value instanceof Error?{message:value.message,stack:value.stack}:value)+'\n';
 }
}
