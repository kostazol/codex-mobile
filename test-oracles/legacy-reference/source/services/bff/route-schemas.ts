export const operationId = { type: 'string', format: 'uuid' };
export const secret = { type: 'string', minLength: 20, maxLength: 256 };
export const body = (properties: object, optional: string[] = []) => ({ type: 'object', required: Object.keys(properties).filter(key => !optional.includes(key)), additionalProperties: false, properties });
