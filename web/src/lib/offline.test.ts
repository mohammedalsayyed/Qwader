import { describe, expect, it, vi } from 'vitest';
import { salesApi, type CreateSaleInput, type OfflineProduct, type Sale } from '@/api/sales';
import { findByCode, queueSale, searchCustomers, searchProducts, snapshotAge, syncQueue, type OfflineSnapshot } from './offline';

const product = (id: number, displayName: string, search: string, sku: string, barcode: string | null = null): OfflineProduct => ({
  id, sku, barcode, displayName, search, unitName: 'قطعة', imageFileId: null, quantity: 5, retailPrice: 10, wholesalePrice: 8, minSalePrice: 7, averageCost: null,
});

const snapshot = {
  generatedAt: new Date('2026-11-04T08:00:00Z').toISOString(),
  maxHours: 24,
  products: [
    product(1, 'غلاية كهربائية', 'غلايه كهربائيه p-001', 'P-001', '6291041500213'),
    product(2, 'مكواة بخار', 'مكواه بخار p-002', 'P-002'),
    product(3, 'غلاية زجاج', 'غلايه زجاج p-010', 'P-010'),
  ],
  customers: [
    { id: 7, code: 'C-00007', name: 'أحمد سالم', phone: '0599123456', search: 'احمد سالم', balance: 0 },
  ],
} as unknown as OfflineSnapshot;

describe('offline till search', () => {
  it('matches every word after Arabic normalization, like the server', () => {
    expect(searchProducts(snapshot, 'غلاية').map((p) => p.id)).toEqual([3, 1]); // newest first, as on the server
    expect(searchProducts(snapshot, 'غلايه زجاج').map((p) => p.id)).toEqual([3]);
  });

  it('ignores spaces typed or left out', () => {
    expect(searchProducts(snapshot, 'غلايهزجاج').map((p) => p.id)).toEqual([3]);
    expect(searchProducts(snapshot, 'مكو اه بخار').map((p) => p.id)).toEqual([2]);
  });

  it('puts an exact code first and finds by barcode', () => {
    expect(searchProducts(snapshot, 'p-010')[0].id).toBe(3);
    expect(findByCode(snapshot, '6291041500213')?.id).toBe(1);
    expect(findByCode(snapshot, 'p-002')?.id).toBe(2);
    expect(findByCode(snapshot, 'x')).toBeUndefined();
  });

  it('finds customers by name or phone', () => {
    expect(searchCustomers(snapshot, 'احمد').map((c) => c.id)).toEqual([7]);
    expect(searchCustomers(snapshot, '0599123').map((c) => c.id)).toEqual([7]);
  });

  it('stops offline selling once the copy is older than the store limit', () => {
    const at = (h: number) => Date.parse(snapshot.generatedAt) + h * 3_600_000;
    expect(snapshotAge(snapshot, at(23)).usable).toBe(true);
    expect(snapshotAge(snapshot, at(25)).usable).toBe(false);
    expect(snapshotAge(null).usable).toBe(false);
  });
});

describe('sending queued sales', () => {
  it('a sale made after a round with nothing to send is still sent', async () => {
    const create = vi.spyOn(salesApi, 'create').mockResolvedValue({} as Sale);
    expect(await syncQueue(1)).toBe(0); // the app opened with nothing waiting
    await queueSale({ key: 'k1', userId: 1, input: {} as CreateSaleInput, total: 5, customerName: 'x' });
    expect(await syncQueue(1)).toBe(1);
    expect(create).toHaveBeenCalledTimes(1);
  });

  it('two calls at once send a sale once', async () => {
    const create = vi.spyOn(salesApi, 'create').mockClear().mockResolvedValue({} as Sale);
    await queueSale({ key: 'k2', userId: 1, input: {} as CreateSaleInput, total: 5, customerName: 'x' });
    expect(await Promise.all([syncQueue(1), syncQueue(1)])).toEqual([1, 1]);
    expect(create).toHaveBeenCalledTimes(1);
  });
});
