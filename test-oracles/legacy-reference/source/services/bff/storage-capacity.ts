import { statfs } from 'node:fs/promises';
import { HttpError } from './domain.js';

export const DEFAULT_UPLOAD_RESERVE_BYTES = 64 * 1024 * 1024;
export type StorageProbe = (directory: string) => Promise<{ bavail: bigint; bsize: bigint }>;
export interface StorageCapacitySnapshot {
  availableBytes: number | null;
  reservedBytes: number;
  reserveBytes: number;
  measurementAvailable: boolean;
  precisionClamped: boolean;
}
export function uploadReserveBytes(value?: string): number {
  if (value === undefined || value === '') return DEFAULT_UPLOAD_RESERVE_BYTES;
  if (!/^[1-9][0-9]{0,15}$/.test(value)) throw Error('CODEX_MOBILE_UPLOAD_RESERVE_BYTES must be an integer of at least one MiB.');
  const bytes = Number(value);
  if (!Number.isSafeInteger(bytes) || bytes < 1024 * 1024) throw Error('CODEX_MOBILE_UPLOAD_RESERVE_BYTES must be a safe integer of at least one MiB.');
  return bytes;
}
export const storageNumber = (value: bigint) => Number(value > BigInt(Number.MAX_SAFE_INTEGER) ? BigInt(Number.MAX_SAFE_INTEGER) : value);

/** Best-effort growth admission within this BFF; never a file/history quota. */
export class StorageCapacity {
  private pending = 0n;
  private gate = Promise.resolve();
  private reserve: bigint;
  private probe: StorageProbe;
  constructor(private directory: string, options: { reserveBytes?: number; probe?: StorageProbe } = {}) {
    const reserve = options.reserveBytes ?? DEFAULT_UPLOAD_RESERVE_BYTES;
    if (!Number.isSafeInteger(reserve) || reserve < 0) throw RangeError('Invalid storage reserve.');
    this.reserve = BigInt(reserve);
    this.probe = options.probe ?? (directory => statfs(directory, { bigint: true }));
  }
  private serialize<T>(work: () => Promise<T>) {
    const result = this.gate.then(work); this.gate = result.then(() => {}, () => {}); return result;
  }
  private async available() {
    try {
      const value = await this.probe(this.directory);
      if (typeof value.bavail !== 'bigint' || value.bavail < 0n || typeof value.bsize !== 'bigint' || value.bsize <= 0n) throw Error('Invalid filesystem measurement.');
      return value.bavail * value.bsize;
    } catch { throw new HttpError(503, 'storage_capacity_unavailable', 'The PC could not measure available disk space. Check storage and retry this file transfer.', true); }
  }
  async withWrite<T>(bytes: number, work: () => Promise<T>): Promise<T> {
    if (!Number.isSafeInteger(bytes) || bytes < 0) throw RangeError('Invalid write reservation.');
    // An identical overlap retry needs no new space/probe and can acknowledge
    // already verified bytes while capacity measurement is unavailable.
    if (bytes === 0) return work();
    const needed = BigInt(bytes) + 4096n;
    await this.serialize(async () => {
      const available = await this.available();
      if (available < this.reserve + this.pending + needed) throw new HttpError(507, 'upload_storage_reserve', 'The PC needs more free disk space to continue this file. Free space and retry; the original transfer is preserved.', true);
      this.pending += needed;
    });
    try { return await work(); }
    finally { await this.serialize(async () => { this.pending -= needed; }); }
  }
  async snapshot(): Promise<StorageCapacitySnapshot> {
    let available: bigint | null = null;
    try { available = await this.available(); } catch { /* Unknown is not zero. */ }
    return { availableBytes: available === null ? null : storageNumber(available), reservedBytes: storageNumber(this.pending), reserveBytes: storageNumber(this.reserve), measurementAvailable: available !== null, precisionClamped: available !== null && available > BigInt(Number.MAX_SAFE_INTEGER) };
  }
}
