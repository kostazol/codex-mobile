/** Shared, timer-free retry admission. Callers own their connection and polling. */
export class ReconnectBackoff {
  private failures = 0;
  private after = 0;
  constructor(private now = () => performance.now(), private random = Math.random) {}
  allowed() { return this.now() >= this.after; }
  failed() {
    const cap = Math.min(30000, 1000 * 2 ** Math.min(this.failures++, 5));
    this.after = this.now() + Math.floor(cap * (0.75 + this.random() * 0.25));
  }
  reset() { this.failures = 0; this.after = 0; }
}
