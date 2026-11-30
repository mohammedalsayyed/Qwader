import { describe, expect, it } from 'vitest';
import { cleanSale } from '@/api/sales';
import { cartTotals, oneMore, withAvailability, type Cart, type CartLine } from './cart';

const line = (quantity: number, unitPrice: number, key: string): CartLine => ({
  key, productId: Number(key), productUnitId: null, factor: 1, stock: 10,
  base: { productUnitId: null, unitName: 'كيلو', factor: 1, retailPrice: unitPrice, wholesalePrice: unitPrice, minSalePrice: 0 } as CartLine['base'],
  units: [], name: 'x', sku: key, unitName: 'كيلو', imageFileId: null, available: 10,
  retailPrice: unitPrice, wholesalePrice: unitPrice, minSalePrice: 0, cost: null, quantity, unitPrice, customPrice: false, lineDiscount: 0,
});

describe('cart totals', () => {
  it('rounds each line as the server does, then adds them up', () => {
    // 0.5 × 1.01 = 0.505 each: the server counts 0.51 + 0.51 = 1.02 (adding up first would give 1.01, an agora short).
    const cart: Cart = { key: 'k', tier: 'Retail', lines: [line(0.5, 1.01, '1'), line(0.5, 1.01, '2')] };
    expect(cartTotals(cart).subtotal).toBe(1.02);
    expect(cartTotals(cart).gross).toBe(1.02);
  });
});

describe('quantities', () => {
  it('− on a fraction leaves no stray digits', () => {
    const left = 2.735 - 1 - 1; // the computer's 0.7349999999999999
    expect(left).not.toBe(0.735);
    expect(withAvailability([line(left, 40, '1')])[0].quantity).toBe(0.735);
  });

  it('the whole of a fraction in stock can be sold beside another line of it', () => {
    const lines = [{ ...line(0.1, 1, '1'), stock: 0.3 }, { ...line(0.2, 1, '2'), productId: 1, stock: 0.3 }];
    expect(withAvailability(lines)[1].available).toBe(0.2);
  });

  it('a sale already saved with stray digits is sent clean (OFF-0J7P1F, 2026-11-28)', () => {
    const input = cleanSale({
      idempotencyKey: 'k', priceTier: 'Retail', invoiceDiscount: 0.14, soldOfflineAt: '2026-11-28T14:54:00Z',
      lines: [[1, 7], [1, 8], [0.66, 39], [0.7349999999999999, 40], [2, 65]].map(([quantity, unitPrice], i) => ({ productId: i + 1, quantity, unitPrice, lineDiscount: 0 })),
      payments: [{ accountId: 1, amount: 200 }],
    });
    expect(input.lines.map((l) => l.quantity)).toEqual([1, 1, 0.66, 0.735, 2]);
    const total = input.lines.reduce((s, l) => s + Math.round(l.quantity * l.unitPrice * 100), 0) / 100 - input.invoiceDiscount;
    expect(total).toBeCloseTo(200, 6);
    expect(input.soldOfflineAt).toBe('2026-11-28T14:54:00Z');
  });
});

describe('«+» on what is sold by the kilo', () => {
  it('takes what is left when it is less than one', () => {
    expect(oneMore(0, 0.71, true)).toBe(0.71);
    expect(oneMore(1, 1.71, true)).toBe(1.71);
    expect(oneMore(0.3, 0.71, true)).toBe(0.71);
  });

  it('takes one while there is one, and no more than there is', () => {
    expect(oneMore(0, 2.5, true)).toBe(1);
    expect(oneMore(0, 1, true)).toBe(1);
    expect(oneMore(0.71, 0.71, true)).toBeNull();
    expect(oneMore(0, 0, true)).toBeNull();
    expect(oneMore(0, 0.71, false)).toBeNull(); // a unit counted whole
  });
});
