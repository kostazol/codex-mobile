/** Storage failure is not an owner refusal; callers must preserve dispatch context. */
export class AttachmentStorageError extends Error {
  constructor(cause: unknown) {
    super('The PC could not update attachment storage. Check disk space and permissions, then retry.', { cause });
    this.name = 'AttachmentStorageError';
  }
}
