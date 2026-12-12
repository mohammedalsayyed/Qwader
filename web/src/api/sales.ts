import type { ProductUnit } from './catalog';
import { api, type PagedResult } from './client';
import { round2, round3 } from '@/lib/numbers';
import type { ReturnSettlement, Statement } from './stock';

export type PriceTier = 'Retail' | 'Wholesale';
export type SaleStatus = 'Posted' | 'PartiallyReturned' | 'Returned' | 'Voided';
export type ReturnCondition = 'Sellable' | 'Damaged';

export interface SaleListItem {
  id: number;
  number: string;
  date: string;
  customerName: string;
  customerPhone: string | null;
  isWalkIn: boolean;
  total: number;
  paidAmount: number;
  returnedTotal: number;
  status: SaleStatus;
  salespersonName: string;
  itemCount: number;
  /** Still owed: after later collections and returns credited to the customer. */
  remaining: number;
  soldOffline: boolean;
  /** Sold without internet and broke a rule nobody has reviewed yet. */
  needsReview: boolean;
}

export interface SaleLine {
  id: number;
  productId: number;
  sku: string;
  productName: string;
  unitName: string;
  quantity: number;
  unitPrice: number;
  lineDiscount: number;
  lineTotal: number;
  netTotal: number;
  returnedQuantity: number;
  unitCost: number | null;
  priceOverridden: boolean;
  /** Base units in one of this line's unit (12 for a dozen). */
  unitFactor?: number;
  /** The extra unit it was sold in (a dozen); null: the base unit. */
  productUnitId?: number | null;
}

export interface Sale {
  id: number;
  number: string;
  date: string;
  status: SaleStatus;
  priceTier: PriceTier;
  customerId: number;
  customerName: string;
  customerPhone: string | null;
  isWalkIn: boolean;
  grossTotal: number;
  lineDiscountTotal: number;
  invoiceDiscount: number;
  total: number;
  paidAmount: number;
  remaining: number;
  returnedTotal: number;
  totalCost: number | null;
  profit: number | null;
  salespersonName: string;
  notes: string | null;
  voidedAt: string | null;
  voidReason: string | null;
  /** A voided invoice brought back (once only). */
  restoredAt: string | null;
  lines: SaleLine[];
  payments: { id: number; accountId: number; accountName: string; amount: number; reference: string | null }[];
  /** Every return, cancelled ones too (voidedAt set): those count for nothing and are shown for the history only. */
  returns: { id: number; number: string; date: string; total: number; settlement: ReturnSettlement; reason: string | null;
    voidedAt: string | null; voidReason: string | null; refundAccountName: string | null;
    lines?: ReturnLine[]; createdBy?: string | null; voidedBy?: string | null }[];
  transfers: { id: number; number: string; amount: number; accountName: string; reference: string | null; status: 'Pending' | 'Confirmed' | 'Rejected'; accountId?: number }[];
  soldOffline: boolean;
  /** What an offline sale broke (one problem per line), for a manager to review. */
  reviewNote: string | null;
  reviewedAt: string | null;
  reviewedByName: string | null;
  /** Of what is owed, how much the customer's own credit (old balance «له», an advance…) can pay now. */
  creditAvailable?: number;
}

export interface CreateSaleInput {
  idempotencyKey: string;
  priceTier: PriceTier;
  customerId?: number | null;
  customerName?: string | null;
  customerPhone?: string | null;
  invoiceDiscount: number;
  /** productUnitId: sold in an extra unit (dozen); null/absent = the base unit. Quantity and price are per that unit. */
  lines: { productId: number; quantity: number; unitPrice: number; lineDiscount: number; productUnitId?: number | null }[];
  payments: { accountId: number; amount: number; reference?: string | null }[];
  notes?: string | null;
  /** Set when the sale was made without internet: when it happened. */
  soldOfflineAt?: string | null;
  /** The open quote («عرض سعر») this sale is made from: it becomes «تحوّل لفاتورة». */
  quotationId?: number | null;
  /** The day of the sale and its payment (yyyy-mm-dd); absent = today, or the invoice's own day when editing. */
  date?: string | null;
}

/** What a till keeps on the device to sell without internet. */
export interface OfflineData {
  generatedAt: string;
  maxHours: number;
  products: OfflineProduct[];
  customers: OfflineCustomer[];
  cursor: OfflineCursor | null;
}

/** Where a device's copy stands, so the next poll asks only for what changed after it. */
export interface OfflineCursor {
  movementId: number;
  ledgerEntryId: number;
  at: string;
}

export interface OfflineChanges {
  generatedAt: string;
  maxHours: number;
  cursor: OfflineCursor;
  products: OfflineProduct[];
  removedProductIds: number[];
  customers: OfflineCustomer[];
  removedCustomerIds: number[];
}

export interface OfflineProduct {
  id: number;
  sku: string;
  barcode: string | null;
  displayName: string;
  /** Normalized search text (name, variants, brand, codes). */
  search: string;
  unitName: string;
  imageFileId: string | null;
  quantity: number;
  retailPrice: number;
  wholesalePrice: number;
  minSalePrice: number;
  averageCost: number | null;
  units?: ProductUnit[] | null;
  /** Cost zero: the till warns when it is sold. */
  noCost?: boolean;
}

export interface OfflineCustomer {
  id: number;
  code: string;
  name: string;
  phone: string | null;
  search: string;
  balance: number;
}

export interface SalesSummary {
  from: string;
  to: string;
  ownSalesOnly: boolean;
  invoiceCount: number;
  grossSales: number;
  discounts: number;
  returns: number;
  netSales: number;
  costOfSales: number | null;
  grossProfit: number | null;
  received: number;
  newDebt: number;
  receivedByAccount: { accountId: number; accountName: string; amount: number }[];
}

export type ReceivedKind = 'Sale' | 'Debt' | 'Deposit' | 'Refund';

export interface ReceivedRow {
  id: number;
  date: string;
  kind: ReceivedKind;
  number: string | null;
  linkType: 'sale' | 'receipt' | 'payment' | null;
  linkId: number | null;
  customerId: number | null;
  customerName: string | null;
  account: string;
  /** Negative: given back to the customer. */
  amount: number;
  note: string | null;
}

/** What the home screen's «المبالغ المستلمة» is made of (adds up to it). */
export interface ReceivedDetails {
  ownSalesOnly: boolean;
  total: number;
  groups: { kind: ReceivedKind; name: string; count: number; amount: number }[];
  byAccount: { accountId: number; accountName: string; amount: number }[];
  rows: PagedResult<ReceivedRow>;
}

export interface DebtInvoice {
  id: number;
  number: string;
  date: string;
  customerId: number;
  customerName: string;
  salesperson: string | null;
  total: number;
  paidAtSale: number;
  collected: number;
  /** Goods returned against the debt: not taken off `remaining`. */
  returned: number;
  pendingTransfers: number;
  remaining: number;
}

/** The invoices the home screen's «ديون جديدة» comes from (adds up to it). */
export interface DebtDetails {
  ownSalesOnly: boolean;
  total: number;
  count: number;
  returned: number;
  customers: { customerId: number; name: string; phone: string | null; invoices: number; remaining: number; currentBalance: number }[];
  rows: PagedResult<DebtInvoice>;
}

/** One return of the period: the invoice it came from may be older. */
/** One product of a return, in the unit it was sold in; Sellable went back on the shelf, Damaged did not. */
export interface ReturnLine {
  productName: string;
  unit: string;
  quantity: number;
  total: number;
  condition: ReturnCondition;
}

export interface ReturnRow {
  id: number;
  number: string;
  date: string;
  saleInvoiceId: number;
  invoiceNumber: string;
  invoiceDate: string;
  /** Null for a walk-in customer. */
  customerId: number | null;
  customerName: string;
  total: number;
  /** Refund: money given back from refundAccount; ReduceBalance: off the customer's account (their debt, or credit for them). */
  settlement: 'ReduceBalance' | 'Refund';
  refundAccount: string | null;
  reason: string | null;
  createdBy: string | null;
  lines?: ReturnLine[];
}

/** The returns behind the home screen's «بعد مرتجعات» (adds up to it). */
export interface ReturnsDetails {
  ownSalesOnly: boolean;
  total: number;
  count: number;
  refunded: number;
  onAccount: number;
  rows: PagedResult<ReturnRow>;
}

/** An invoice of the period paid after the sale: from the customer's credit or by a receipt. */
export interface ReconcileItem {
  saleInvoiceId: number;
  invoiceNumber: string;
  customerName: string;
  /** «رصيد سابق»، «مرتجع INV-…» or the receipt's number. */
  source: string;
  amount: number;
}

/**
 * «من المبيعات إلى المستلم», from the same figures as the home screen's cards:
 * netSales + returns = invoices; invoices − newDebt − fromCredit − collectedLater (+ other) = paidAtSale;
 * paidAtSale + debtCollected + deposits − refunded = received.
 */
export interface SalesReconcile {
  ownSalesOnly: boolean;
  netSales: number;
  returns: number;
  returnCount: number;
  invoices: number;
  invoiceCount: number;
  newDebt: number;
  fromCredit: number;
  collectedLater: number;
  paidAtSale: number;
  other: number;
  debtCollected: number;
  deposits: number;
  refunded: number;
  received: number;
  creditItems: ReconcileItem[];
  collectedItems: ReconcileItem[];
}

/**
 * The sale as the server counts it: quantities to three decimals, money to two. A cart, an invoice put aside or a sale saved
 * without internet by an older copy of the app may hold 0.7349999999999999 for 0.735, which the server refuses.
 */
export const cleanSale = (i: CreateSaleInput): CreateSaleInput => ({
  ...i,
  invoiceDiscount: round2(i.invoiceDiscount),
  lines: i.lines.map((l) => ({ ...l, quantity: round3(l.quantity), unitPrice: round2(l.unitPrice), lineDiscount: round2(l.lineDiscount) })),
  payments: i.payments.map((p) => ({ ...p, amount: round2(p.amount) })),
});

export const salesApi = {
  receivedDetails: (q: { from?: string; to?: string; kind?: ReceivedKind; page: number; pageSize: number }) => api<ReceivedDetails>('/sales/received-details', { query: q }),
  debtDetails: (q: { from?: string; to?: string; customerId?: number; page: number; pageSize: number }) => api<DebtDetails>('/sales/debt-details', { query: q }),
  reconcile: (from?: string, to?: string) => api<SalesReconcile>('/sales/reconcile', { query: { from, to } }),
  returnsDetails: (q: { from?: string; to?: string; page: number; pageSize: number }) => api<ReturnsDetails>('/sales/returns-details', { query: q }),
  create: (input: CreateSaleInput) => api<Sale>('/sales', { method: 'POST', body: cleanSale(input) }),
  /** Edits a sale: the old invoice is voided and this one made, together (one or neither). */
  replace: (id: number, input: CreateSaleInput) => api<Sale>(`/sales/${id}/replace`, { method: 'POST', body: cleanSale(input) }),
  /** Pays what is owed on the invoice from the customer's credit (old balance «له», an advance): no money moves. */
  applyCredit: (id: number) => api<Sale>(`/sales/${id}/apply-credit`, { method: 'POST' }),
  /** Notes, a walk-in's name and phone, or linking a walk-in invoice to a customer: no money or stock moves. */
  updateDetails: (id: number, input: { notes: string | null; customerName?: string | null; customerPhone?: string | null; customerId?: number | null }) =>
    api<Sale>(`/sales/${id}/details`, { method: 'PATCH', body: input }),
  list: (params: { page?: number; pageSize?: number; search?: string; from?: string; to?: string; status?: SaleStatus; customerId?: number; unpaid?: boolean; needsReview?: boolean }) =>
    api<PagedResult<SaleListItem>>('/sales', { query: params }),
  get: (id: number) => api<Sale>(`/sales/${id}`),
  summary: (from?: string, to?: string) => api<SalesSummary>('/sales/summary', { query: { from, to } }),
  return: (
    id: number,
    input: { idempotencyKey: string; settlement: ReturnSettlement; refundAccountId?: number | null; reason?: string | null; lines: { saleInvoiceLineId: number; quantity: number; condition: ReturnCondition }[];
      /** yyyy-mm-dd; today when left out. */
      date?: string | null },
  ) => api<Sale>(`/sales/${id}/returns`, { method: 'POST', body: input }),
  void: (id: number, reason: string, date?: string | null) => api<Sale>(`/sales/${id}/void`, { method: 'POST', body: { reason, date: date || null } }),
  restore: (id: number, reason: string) => api<Sale>(`/sales/${id}/restore`, { method: 'POST', body: { reason } }),
  voidReturn: (id: number, returnId: number, reason: string) => api<Sale>(`/sales/${id}/returns/${returnId}/void`, { method: 'POST', body: { reason } }),
  offlineData: () => api<OfflineData>('/sales/offline-data'),
  offlineChanges: (c: OfflineCursor) => api<OfflineChanges>('/sales/offline-changes', { query: { movementId: c.movementId, ledgerEntryId: c.ledgerEntryId, at: c.at } }),
  markReviewed: (id: number) => api<Sale>(`/sales/${id}/reviewed`, { method: 'POST' }),
};

// ---- Customers ----
export interface CustomerListItem {
  id: number;
  code: string;
  name: string;
  phone: string | null;
  balance: number;
  isActive: boolean;
  isWalkIn: boolean;
  /** Linked to a supplier record: the same person sells to the store too. */
  isSupplier?: boolean;
}

export interface Customer extends CustomerListItem {
  address: string | null;
  notes: string | null;
  totalSales: number;
  totalReturns: number;
  invoiceCount: number;
  lastPurchaseAt: string | null;
  createdAt: string;
}

export interface SaveCustomerInput {
  name: string;
  /** On creation: the supplier this customer is (the same person), linked at once. */
  linkSupplierId?: number | null;
  phone?: string | null;
  address?: string | null;
  notes?: string | null;
  isActive: boolean;
  openingBalance?: number;
}

export const customersApi = {
  list: (params: { page?: number; pageSize?: number; search?: string; withBalance?: boolean; isActive?: boolean; excludeWalkIn?: boolean }, signal?: AbortSignal) =>
    api<PagedResult<CustomerListItem>>('/customers', { query: params, signal }),
  get: (id: number) => api<Customer>(`/customers/${id}`),
  statement: (id: number, from?: string, to?: string) => api<Statement>(`/customers/${id}/statement`, { query: { from, to } }),
  create: (input: SaveCustomerInput) => api<Customer>('/customers', { method: 'POST', body: input }),
  update: (id: number, input: SaveCustomerInput) => api<Customer>(`/customers/${id}`, { method: 'PUT', body: input }),
  /** An old balance from before the system: a debt on the customer (owes) or money that is theirs. */
  oldBalance: (id: number, input: { amount: number; owes: boolean; notes: string | null }) =>
    api<Customer>(`/customers/${id}/old-balance`, { method: 'POST', body: input }),
};

export const SALE_STATUS: Record<SaleStatus, { label: string; tone: 'success' | 'warning' | 'neutral' | 'danger' }> = {
  Posted: { label: 'معتمدة', tone: 'success' },
  PartiallyReturned: { label: 'مرتجع جزئي', tone: 'warning' },
  Returned: { label: 'مرتجعة', tone: 'neutral' },
  Voided: { label: 'ملغاة', tone: 'danger' },
};

// ---------------------------------------------------------------- quotations («عروض الأسعار»)

/** open: holds its prices and goods until validUntil; expired: past it (holds nothing); converted to an invoice; voided. */
export type QuotationState = 'open' | 'expired' | 'converted' | 'voided';

export const QUOTATION_STATE: Record<QuotationState, { label: string; tone: 'success' | 'warning' | 'neutral' | 'danger' | 'brand' }> = {
  open: { label: 'قائم', tone: 'success' },
  expired: { label: 'منتهي', tone: 'warning' },
  converted: { label: 'تحوّل لفاتورة', tone: 'brand' },
  voided: { label: 'ملغى', tone: 'danger' },
};

export interface CreateQuotationInput {
  idempotencyKey: string;
  priceTier: PriceTier;
  customerName: string;
  customerPhone: string;
  invoiceDiscount: number;
  lines: CreateSaleInput['lines'];
  notes?: string | null;
  /** Valid until today + this many days. */
  validDays: number;
}

export interface QuotationListItem {
  id: number;
  number: string;
  date: string;
  validUntil: string;
  customerName: string;
  customerPhone: string;
  total: number;
  state: QuotationState;
  salespersonName: string;
  itemCount: number;
  /** Open only: lines the stock no longer covers. */
  shortLines: number;
  saleInvoiceId: number | null;
  saleNumber: string | null;
}

export interface QuotationLine {
  id: number;
  productId: number;
  sku: string;
  productName: string;
  unitName: string;
  productUnitId: number | null;
  unitFactor: number;
  quantity: number;
  unitPrice: number;
  lineDiscount: number;
  lineTotal: number;
  /** Today's price of this unit at the quote's tier. */
  currentPrice: number;
  /** Base unit: in stock now, and what this quote lacks of it. */
  stock: number;
  shortage: number;
  baseUnitName: string;
}

export interface Quotation {
  id: number;
  number: string;
  date: string;
  validUntil: string;
  state: QuotationState;
  priceTier: PriceTier;
  customerId: number | null;
  customerName: string;
  customerPhone: string;
  grossTotal: number;
  lineDiscountTotal: number;
  invoiceDiscount: number;
  total: number;
  notes: string | null;
  salespersonName: string;
  saleInvoiceId: number | null;
  saleNumber: string | null;
  convertedAt: string | null;
  voidedAt: string | null;
  voidReason: string | null;
  voidedByName: string | null;
  canVoid: boolean;
  lines: QuotationLine[];
}

export interface ProductReservation {
  productId: number;
  productName: string;
  baseUnitName: string;
  stock: number;
  reserved: number;
  quotes: { id: number; number: string; customerName: string; quantity: number; validUntil: string }[];
}

export const quotationsApi = {
  list: (q: { state?: QuotationState | ''; search?: string; page: number; pageSize: number }) =>
    api<PagedResult<QuotationListItem>>('/quotations', { query: q }),
  get: (id: number) => api<Quotation>(`/quotations/${id}`),
  create: (input: CreateQuotationInput) => api<Quotation>('/quotations', {
    method: 'POST',
    body: { ...input, invoiceDiscount: round2(input.invoiceDiscount),
      lines: input.lines.map((l) => ({ ...l, quantity: round3(l.quantity), unitPrice: round2(l.unitPrice), lineDiscount: round2(l.lineDiscount) })) },
  }),
  void: (id: number, reason: string) => api<Quotation>(`/quotations/${id}/void`, { method: 'POST', body: { reason } }),
  /** What open quotes hold of these products; `exclude`: the quote being converted. */
  reservations: (productIds: number[], exclude?: number | null) =>
    api<ProductReservation[]>(`/quotations/reservations?${[...productIds.map((id) => `productIds=${id}`), exclude ? `exclude=${exclude}` : ''].filter(Boolean).join('&')}`),
};
