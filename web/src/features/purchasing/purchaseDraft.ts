/**
 * «استكمال فاتورة الشراء»: a new purchase invoice being typed is kept on this device as it is typed, so leaving the screen (a
 * customer came in, a sale to make) loses nothing. Opening «فاتورة شراء جديدة» again offers to go on with it. Kept per user, on
 * this device only; nothing reaches the server (stock, the supplier's account) until the invoice is saved as usual.
 */

/** What the screen needs to put the invoice back as it was left. Lines and payment rows are the form's own rows. */
export interface PurchaseDraft<Line = unknown, Pay = unknown> {
  savedAt: string;
  supplier: { id: number; name: string } | null;
  date: string;
  supplierInvoiceNo: string;
  notes: string;
  discount: string;
  pays: Pay[];
  lines: Line[];
  /** For the «go on» note: the invoice's total when it was left. */
  total: number;
}

type Store = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

const keyOf = (userId: number | string) => `qwader:purchase-draft:${userId}`;

function store(): Store | null {
  try { return typeof localStorage === 'undefined' ? null : localStorage; } catch { return null; }
}

/** Nothing worth keeping: no supplier and no item picked yet. */
export function isEmptyDraft(d: Pick<PurchaseDraft, 'supplier' | 'lines'>): boolean {
  return !d.supplier && d.lines.length === 0;
}

export function loadPurchaseDraft<Line, Pay>(userId: number | string, s: Store | null = store()): PurchaseDraft<Line, Pay> | null {
  if (!s) return null;
  try {
    const raw = s.getItem(keyOf(userId));
    if (!raw) return null;
    const d = JSON.parse(raw) as PurchaseDraft<Line, Pay>;
    return d && Array.isArray(d.lines) && Array.isArray(d.pays) && !isEmptyDraft(d) ? d : null;
  } catch {
    return null;
  }
}

/** Keeps the invoice as it is now; an empty one clears what was kept. */
export function savePurchaseDraft(userId: number | string, d: PurchaseDraft, s: Store | null = store()): void {
  if (!s) return;
  try {
    if (isEmptyDraft(d)) s.removeItem(keyOf(userId));
    else s.setItem(keyOf(userId), JSON.stringify(d));
  } catch { /* storage full or private mode: the screen works as before */ }
}

export function clearPurchaseDraft(userId: number | string, s: Store | null = store()): void {
  try { s?.removeItem(keyOf(userId)); } catch { /* nothing kept */ }
}
