import { useCallback, useEffect, useState } from 'react';
import type { ProductDetail, ProductListItem, ProductUnit } from '@/api/catalog';
import type { PriceTier } from '@/api/sales';
import { round2, round3 } from '@/lib/numbers';

export interface CartLine {
  /** productId:unit — the same product may be on the invoice by the piece and by the dozen. */
  key: string;
  productId: number;
  /** Extra unit sold in (dozen); null = the product's base unit. */
  productUnitId: number | null;
  /** Base units in one of this line's unit (1 for the base unit). */
  factor: number;
  /** The product's stock in base units. */
  stock: number;
  /** What the product can be sold in, to switch the line's unit. */
  base: UnitChoice;
  units: ProductUnit[];
  name: string;
  sku: string;
  unitName: string;
  imageFileId: string | null;
  available: number;
  retailPrice: number;
  wholesalePrice: number;
  minSalePrice: number;
  /** Average cost when the viewer may see it; used only for warnings. */
  cost: number | null;
  /** The product's cost is zero (no purchase price entered): warned about, never refused. */
  noCost?: boolean;
  quantity: number;
  unitPrice: number;
  /** Price typed by hand; switching retail/wholesale leaves it alone. */
  customPrice: boolean;
  lineDiscount: number;
}

/** The prices of one way of selling a product (its base unit or an extra unit). */
export interface UnitChoice {
  productUnitId: number | null;
  unitName: string;
  factor: number;
  retailPrice: number;
  wholesalePrice: number;
  minSalePrice: number;
}

export const lineKey = (productId: number, productUnitId: number | null) => `${productId}:${productUnitId ?? 0}`;

export const unitChoices = (l: Pick<CartLine, 'base' | 'units'>): UnitChoice[] => [
  l.base,
  ...l.units.map((u) => ({ productUnitId: u.id, unitName: u.unitName, factor: u.factor, retailPrice: u.retailPrice, wholesalePrice: u.wholesalePrice, minSalePrice: u.minSalePrice })),
];

/**
 * The quantity «+» gives a line in the base unit that holds `have`, with `left` in stock for it: one more, or — for what is sold
 * in fractions (by the kilo) with less than one left — all of what is left (0.71). Null when nothing more fits.
 */
export function oneMore(have: number, left: number, fractions: boolean): number | null {
  const wanted = round3(have + 1);
  if (wanted <= round3(left)) return wanted;
  const rest = round3(left - have);
  return fractions && rest > 0 && rest < 1 ? round3(left) : null;
}

/** How much of each line can still be sold: the product's stock less what its other lines take, in the line's unit. */
export function withAvailability(changed: CartLine[]): CartLine[] {
  // Every change to the lines passes here: − and + on a fraction leave no stray digits (the server refuses them).
  const lines = changed.map((l) => (round3(l.quantity) === l.quantity ? l : { ...l, quantity: round3(l.quantity) }));
  return lines.map((l) => {
    const others = lines.filter((o) => o.productId === l.productId && o.key !== l.key).reduce((s, o) => s + o.quantity * o.factor, 0);
    // A bigger unit counts whole packs (28 pieces = 2 dozens, not 2.333); the base unit keeps fractions (kg, metres).
    const fits = (l.stock - others) / l.factor;
    const available = Math.max(0, l.factor === 1 ? Math.floor(fits * 1000 + 1e-6) / 1000 : Math.floor(fits + 1e-9));
    return available === l.available ? l : { ...l, available };
  });
}

/** Editing an existing invoice: saving voids it and makes this one (together). */
export interface CartEditing {
  saleId: number;
  number: string;
  /** The invoice's day (yyyy-mm-dd): it stays on it unless another is chosen. */
  day?: string;
  invoiceDiscount: number;
  /** null: «زبون نقدي». */
  customer: { id: number; name: string; phone: string | null; code: string; balance: number } | null;
  walkInName: string | null;
  walkInPhone: string | null;
  payments: { accountId: number; amount: number; reference: string | null }[];
  notes: string | null;
}

/** Who the invoice is for, as typed or chosen at checkout: kept with the invoice (also when it is put aside). */
export interface CartCustomer {
  mode: 'walkin' | 'customer';
  /** A registered customer chosen from the list. */
  customer: { id: number; name: string; phone: string | null; code: string; balance: number } | null;
  /** A new customer's name and phone, typed in. */
  name: string;
  phone: string;
}

export interface Cart {
  /** Idempotency key of this sale: the same key on every retry, a new one after success. */
  key: string;
  tier: PriceTier;
  lines: CartLine[];
  editing?: CartEditing | null;
  customer?: CartCustomer | null;
  /** «تاريخ الفاتورة» when the seller chose one (yyyy-mm-dd); absent = today (an edit: the invoice's own day). */
  date?: string | null;
  /** «عرض سعر»: saved as a quote (no stock, no money). Quantities may go over the stock, with a warning. */
  quote?: boolean;
  /** Made from this quote («حوّله لفاتورة»): the sale converts it, and its own reservation is not counted against it. */
  fromQuote?: { id: number; number: string } | null;
}

/** Products whose quantity on the cart is over the stock (a quote may ask for more): name, wanted and stock, in base units. */
export function overStock(lines: CartLine[]) {
  const byProduct = new Map<number, { name: string; unitName: string; wanted: number; stock: number }>();
  for (const l of lines) {
    const p = byProduct.get(l.productId) ?? { name: l.name, unitName: l.base.unitName, wanted: 0, stock: l.stock };
    p.wanted = round3(p.wanted + l.quantity * l.factor);
    byProduct.set(l.productId, p);
  }
  return [...byProduct.values()].filter((p) => p.wanted > round3(p.stock) + 0.0005);
}

/** The name a held invoice goes by: its customer's, if one was given. */
export const customerLabel = (c: CartCustomer | null | undefined) =>
  !c || c.mode !== 'customer' ? '' : c.customer?.name ?? c.name.trim();

const STORAGE_KEY = 'qwader.pos.cart.v1';
const HELD_KEY = 'qwader.pos.held.v1';

/** An invoice put aside while its customer is still choosing: the whole cart, kept on this device until taken back. */
export interface HeldCart {
  id: string;
  label: string;
  heldAt: string;
  cart: Cart;
}

function loadHeld(): HeldCart[] {
  try {
    const raw = localStorage.getItem(HELD_KEY);
    const parsed = raw ? (JSON.parse(raw) as HeldCart[]) : [];
    return Array.isArray(parsed) ? parsed.filter((h) => h?.cart?.key && Array.isArray(h.cart.lines)) : [];
  } catch {
    return [];
  }
}

function saveHeld(held: HeldCart[]) {
  try {
    localStorage.setItem(HELD_KEY, JSON.stringify(held));
  } catch {
    /* ignore: kept in memory */
  }
}
const newCart = (tier: PriceTier = 'Retail'): Cart => ({ key: crypto.randomUUID(), tier, lines: [] });

function load(): Cart {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as Cart;
      if (parsed?.key && Array.isArray(parsed.lines)) {
        // Carts saved before units: every line is in the base unit.
        parsed.lines = parsed.lines.map((l) => l.key ? l : {
          ...l, key: lineKey(l.productId, null), productUnitId: null, factor: 1, stock: l.available, units: [],
          base: { productUnitId: null, unitName: l.unitName, factor: 1, retailPrice: l.retailPrice, wholesalePrice: l.wholesalePrice, minSalePrice: l.minSalePrice },
        });
        return parsed;
      }
    }
  } catch {
    /* storage unavailable or corrupt: start empty */
  }
  return newCart();
}

export const tierPrice = (l: Pick<CartLine, 'retailPrice' | 'wholesalePrice'>, tier: PriceTier) => (tier === 'Wholesale' ? l.wholesalePrice : l.retailPrice);

/**
 * The lowest price that is still not a discount: the product's average cost (of the unit sold), never above the list price.
 * Only what goes under the cost is a discount, as the invoice records it. A viewer who may not see the cost sees none.
 */
export const floorPrice = (l: Pick<CartLine, 'retailPrice' | 'wholesalePrice' | 'cost'>, tier: PriceTier) =>
  Math.min(Math.round((l.cost ?? 0) * 100) / 100, tierPrice(l, tier));

export const lineTotal = (l: CartLine) => round2(round2(l.quantity * l.unitPrice) - l.lineDiscount);

/**
 * As the server counts them: each line's quantity × price rounded on its own, then added up. (Added up first and rounded
 * once, two lines of 0.505 make 1.01 where the server makes 1.02 — and the sale was refused as paid an agora short.)
 */
export function cartTotals(cart: Cart) {
  const gross = round2(cart.lines.reduce((s, l) => s + round2(l.quantity * l.unitPrice), 0));
  const lineDiscounts = round2(cart.lines.reduce((s, l) => s + l.lineDiscount, 0));
  const listTotal = round2(cart.lines.reduce((s, l) => s + round2(l.quantity * tierPrice(l, cart.tier)), 0));
  // A price lowered below the product's price is saved as a discount on the line (the server does the same).
  // Only a price under the cost is a discount (down to the cost it is just the selling price), as the invoice records it.
  const priceReductions = round2(cart.lines.reduce((s, l) =>
    s + Math.max(0, round2(l.quantity * floorPrice(l, cart.tier)) - round2(l.quantity * l.unitPrice)), 0));
  const items = cart.lines.reduce((s, l) => s + l.quantity * l.factor, 0);
  return { gross, lineDiscounts, priceReductions, subtotal: round2(gross - lineDiscounts), listTotal, items };
}

type ProductLike = Pick<ProductListItem, 'id' | 'displayName' | 'sku' | 'unitName' | 'imageFileId' | 'quantity' | 'retailPrice' | 'wholesalePrice' | 'minSalePrice' | 'averageCost' | 'units' | 'noCost'>;

export function toCartProduct(p: ProductDetail): ProductLike {
  return { ...p, averageCost: p.averageCost };
}

/** A new cart line for `quantity` of the product in its base unit or in `unit`, at the tier's price. */
function makeLine(p: ProductLike, unit: ProductUnit | null, quantity: number, tier: PriceTier): CartLine {
  const base: UnitChoice = { productUnitId: null, unitName: p.unitName, factor: 1, retailPrice: p.retailPrice, wholesalePrice: p.wholesalePrice, minSalePrice: p.minSalePrice };
  const choice = unit ? unitChoices({ base, units: p.units ?? [] }).find((u) => u.productUnitId === unit.id) ?? base : base;
  return {
    key: lineKey(p.id, unit?.id ?? null),
    productId: p.id,
    productUnitId: choice.productUnitId,
    factor: choice.factor,
    stock: p.quantity,
    base,
    units: p.units ?? [],
    name: p.displayName,
    sku: p.sku,
    unitName: choice.unitName,
    imageFileId: p.imageFileId,
    available: 0,
    retailPrice: choice.retailPrice,
    wholesalePrice: choice.wholesalePrice,
    minSalePrice: choice.minSalePrice,
    cost: p.averageCost == null ? null : p.averageCost * choice.factor,
    noCost: p.noCost ?? p.averageCost === 0,
    quantity,
    unitPrice: tier === 'Wholesale' ? choice.wholesalePrice : choice.retailPrice,
    customPrice: false,
    lineDiscount: 0,
  };
}

/** Cart state kept in localStorage, so a reload or a dropped connection never loses a sale in progress. */
export function useCart() {
  const [cart, setCart] = useState<Cart>(load);

  useEffect(() => {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(cart));
    } catch {
      /* ignore: the cart still works in memory */
    }
  }, [cart]);

  /**
   * Opens an invoice for editing: its lines at the prices they were sold at, with the products' stock counted as if the
   * invoice were already voided (its own quantities come back when it is saved).
   */
  const startEdit = useCallback((tier: PriceTier, editing: CartEditing,
    items: { p: ProductLike; unit: ProductUnit | null; quantity: number; unitPrice: number; lineDiscount: number }[]) => {
    setCart(() => {
      const lines = items.map(({ p, unit, quantity, unitPrice, lineDiscount }) => {
        const line = makeLine(p, unit, quantity, tier);
        return { ...line, unitPrice, lineDiscount, customPrice: unitPrice !== tierPrice(line, tier) };
      });
      return { ...newCart(tier), lines: withAvailability(lines), editing };
    });
  }, []);

  /** «حوّله لفاتورة»: the quote's lines at the prices chosen (the quote's or today's); the sale converts it. */
  const startFromQuote = useCallback((tier: PriceTier, quote: { id: number; number: string }, customer: CartCustomer,
    items: { p: ProductLike; unit: ProductUnit | null; quantity: number; unitPrice: number | null; lineDiscount: number }[]) => {
    setCart(() => {
      const lines = items.map(({ p, unit, quantity, unitPrice, lineDiscount }) => {
        const line = makeLine(p, unit, quantity, tier);
        return unitPrice == null ? line : { ...line, unitPrice, lineDiscount, customPrice: unitPrice !== tierPrice(line, tier) };
      });
      return { ...newCart(tier), lines: withAvailability(lines), fromQuote: quote, customer };
    });
  }, []);

  /** Switches the invoice between a sale and a quote («عرض سعر»). */
  const setQuote = useCallback((quote: boolean) => setCart((c) => ({ ...c, quote })), []);

  // Two tabs of the till load the same saved cart, and so the same key. When the other tab finishes a sale with it (its
  // cart empties under a new key), this tab takes a new key and keeps its lines: its sale is never taken for a repeat of
  // the other one. (The server refuses a reused key with other goods too.)
  useEffect(() => {
    const onStorage = (e: StorageEvent) => {
      if (e.key !== STORAGE_KEY || !e.oldValue || !e.newValue) return;
      try {
        const before = JSON.parse(e.oldValue) as Cart;
        const after = JSON.parse(e.newValue) as Cart;
        if (after.key === before.key || after.lines.length > 0) return;
        setCart((c) => (c.key === before.key ? { ...c, key: crypto.randomUUID() } : c));
      } catch {
        /* not a cart */
      }
    };
    window.addEventListener('storage', onStorage);
    return () => window.removeEventListener('storage', onStorage);
  }, []);

  /** Adds one (of the base unit, or of `unit`; `fractions`: see oneMore). Returns an Arabic message when stock does not allow it. */
  const add = useCallback((p: ProductLike, unit: ProductUnit | null = null, fractions = true): string | null => {
    let error: string | null = null;
    setCart((c) => {
      const key = lineKey(p.id, unit?.id ?? null);
      const factor = unit?.factor ?? 1;
      const existing = c.lines.find((l) => l.key === key);
      const others = c.lines.filter((l) => l.productId === p.id && l.key !== key).reduce((s, l) => s + l.quantity * l.factor, 0);
      const have = existing?.quantity ?? 0;
      const wanted = unit || c.quote ? round3(have + 1) : oneMore(have, p.quantity - others, fractions);
      if (!c.quote && (wanted === null || round3(wanted * factor + others) > p.quantity)) {
        const left = Math.max(0, round3(p.quantity - others));
        error = left <= 0 ? `«${p.displayName}» غير متوفر في المخزون`
          : unit ? `المتوفر من «${p.displayName}» ${left} ${p.unitName} فقط — لا يكفي ${wanted} ${unit.unitName}`
          : `المتوفر من «${p.displayName}» هو ${left} فقط`;
        return c;
      }
      if (existing) return { ...c, lines: withAvailability(c.lines.map((l) => (l === existing ? { ...l, quantity: wanted!, stock: p.quantity } : l))) };
      return { ...c, lines: withAvailability([makeLine(p, unit, wanted!, c.tier), ...c.lines]) };
    });
    return error;
  }, []);

  const update = useCallback((key: string, patch: Partial<CartLine>) => {
    setCart((c) => ({ ...c, lines: withAvailability(c.lines.map((l) => (l.key === key ? { ...l, ...patch } : l))) }));
  }, []);

  const remove = useCallback((key: string) => setCart((c) => ({ ...c, lines: withAvailability(c.lines.filter((l) => l.key !== key)) })), []);

  /** Sells the line in another unit (piece <-> dozen): its prices follow; a line already in that unit absorbs it. Returns an error message. */
  const changeUnit = useCallback((key: string, productUnitId: number | null): string | null => {
    let error: string | null = null;
    setCart((c) => {
      const line = c.lines.find((l) => l.key === key);
      const choice = line && unitChoices(line).find((u) => u.productUnitId === productUnitId);
      if (!line || !choice || line.productUnitId === productUnitId) return c;
      const newKey = lineKey(line.productId, productUnitId);
      const target = c.lines.find((l) => l.key === newKey);
      const quantity = target ? round3(target.quantity + 1) : 1;
      const others = c.lines.filter((l) => l.productId === line.productId && l.key !== key && l.key !== newKey).reduce((s, l) => s + l.quantity * l.factor, 0);
      if (!c.quote && round3(quantity * choice.factor + others) > line.stock) {
        error = `المتوفر من «${line.name}» لا يكفي ${choice.unitName}`;
        return c;
      }
      const switched: CartLine = {
        ...line, key: newKey, productUnitId, factor: choice.factor, unitName: choice.unitName,
        retailPrice: choice.retailPrice, wholesalePrice: choice.wholesalePrice, minSalePrice: choice.minSalePrice,
        cost: line.cost == null ? null : (line.cost / line.factor) * choice.factor,
        quantity, unitPrice: c.tier === 'Wholesale' ? choice.wholesalePrice : choice.retailPrice, customPrice: false, lineDiscount: 0,
      };
      const lines = c.lines.filter((l) => l.key !== newKey).map((l) => (l.key === key ? switched : l));
      return { ...c, lines: withAvailability(lines) };
    });
    return error;
  }, []);

  const setTier = useCallback(
    (tier: PriceTier) =>
      setCart((c) => ({ ...c, tier, lines: c.lines.map((l) => (l.customPrice ? l : { ...l, unitPrice: tierPrice(l, tier) })) })),
    [],
  );

  // A finished sale's price type is not carried to the next customer: every new invoice starts at retail («مفرق»).
  const reset = useCallback(() => setCart(() => newCart()), []);

  // Invoices put aside, shared by the tabs of this device (each keeps its own key, so each is saved once).
  const [held, setHeld] = useState<HeldCart[]>(loadHeld);
  useEffect(() => {
    const onStorage = (e: StorageEvent) => { if (e.key === HELD_KEY) setHeld(loadHeld()); };
    window.addEventListener('storage', onStorage);
    return () => window.removeEventListener('storage', onStorage);
  }, []);
  const writeHeld = useCallback((next: HeldCart[]) => { saveHeld(next); setHeld(next); }, []);

  /** Puts the current invoice aside (its products, prices and key) and starts an empty one. */
  const hold = useCallback((label?: string) => {
    if (cart.lines.length === 0) return;
    const current = loadHeld();
    const name = label?.trim() || customerLabel(cart.customer) || cart.editing?.number && `تعديل ${cart.editing.number}` || `زبون ${current.length + 1}`;
    writeHeld([...current, { id: crypto.randomUUID(), label: name, heldAt: new Date().toISOString(), cart }]);
    setCart(() => newCart());
  }, [cart, writeHeld]);

  /** Takes an invoice back; the one on screen (if it has products) goes aside in its place. */
  const resume = useCallback((id: string) => {
    const current = loadHeld();
    const chosen = current.find((h) => h.id === id);
    if (!chosen) return;
    const rest = current.filter((h) => h.id !== id);
    if (cart.lines.length > 0)
      rest.push({ id: crypto.randomUUID(), label: customerLabel(cart.customer) || (cart.editing?.number ? `تعديل ${cart.editing.number}` : `زبون ${rest.length + 1}`), heldAt: new Date().toISOString(), cart });
    writeHeld(rest);
    setCart(() => chosen.cart);
  }, [cart, writeHeld]);

  /** Remembers who the invoice is for (from checkout), so it stays with it — also when it is put aside. */
  const setCustomer = useCallback((customer: CartCustomer | null) => setCart((c) => ({ ...c, customer })), []);

  const dropHeld = useCallback((id: string) => writeHeld(loadHeld().filter((h) => h.id !== id)), [writeHeld]);
  const renameHeld = useCallback((id: string, label: string) =>
    writeHeld(loadHeld().map((h) => (h.id === id ? { ...h, label: label.trim() || h.label } : h))), [writeHeld]);

  const setDate = useCallback((date: string | null) => setCart((c) => ({ ...c, date })), []);
  return { cart, add, update, remove, changeUnit, setTier, reset, startEdit, startFromQuote, setQuote, held, hold, resume, dropHeld, renameHeld, setCustomer, setDate };
}
