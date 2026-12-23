import { describe, expect, it } from 'vitest';
import { clearPurchaseDraft, loadPurchaseDraft, savePurchaseDraft, type PurchaseDraft } from './purchaseDraft';

function memory() {
  const m = new Map<string, string>();
  return { getItem: (k: string) => m.get(k) ?? null, setItem: (k: string, v: string) => void m.set(k, v), removeItem: (k: string) => void m.delete(k), m };
}

const draft = (over: Partial<PurchaseDraft> = {}): PurchaseDraft => ({
  savedAt: '2026-12-23T10:00:00Z', supplier: { id: 3, name: 'مورد' }, date: '2026-12-23', supplierInvoiceNo: '77', notes: '', discount: '',
  pays: [{ amount: '100' }], lines: [{ productId: 1, quantity: '2' }], total: 250, ...over,
});

describe('purchase draft on the device', () => {
  it('keeps the invoice and gives it back as it was', () => {
    const s = memory();
    savePurchaseDraft(1, draft(), s);
    expect(loadPurchaseDraft(1, s)).toEqual(draft());
  });

  it('is per user', () => {
    const s = memory();
    savePurchaseDraft(1, draft(), s);
    expect(loadPurchaseDraft(2, s)).toBeNull();
  });

  it('an empty invoice keeps nothing and clears what was kept', () => {
    const s = memory();
    savePurchaseDraft(1, draft(), s);
    savePurchaseDraft(1, draft({ supplier: null, lines: [] }), s);
    expect(loadPurchaseDraft(1, s)).toBeNull();
    expect(s.m.size).toBe(0);
  });

  it('a supplier alone is worth keeping', () => {
    const s = memory();
    savePurchaseDraft(1, draft({ lines: [] }), s);
    expect(loadPurchaseDraft(1, s)?.supplier?.name).toBe('مورد');
  });

  it('clears after saving, and ignores something broken', () => {
    const s = memory();
    savePurchaseDraft(1, draft(), s);
    clearPurchaseDraft(1, s);
    expect(loadPurchaseDraft(1, s)).toBeNull();
    s.setItem('qwader:purchase-draft:1', '{not json');
    expect(loadPurchaseDraft(1, s)).toBeNull();
  });
});
