import { api, apiDownload, type PagedResult } from './client';

export type MovementType =
  | 'OpeningBalance'
  | 'Purchase'
  | 'PurchaseReturn'
  | 'PurchaseVoid'
  | 'Sale'
  | 'SaleReturn'
  | 'SaleVoid'
  | 'SaleReturnVoid'
  | 'SaleRestore'
  | 'Damaged'
  | 'Lost'
  | 'Found'
  | 'CountIncrease'
  | 'CountDecrease'
  | 'ArchiveWriteOff'
  | 'CostCorrection'
  | 'ConversionOut'
  | 'ConversionIn';

export const MOVEMENT_LABELS: Record<MovementType, string> = {
  OpeningBalance: 'رصيد افتتاحي',
  Purchase: 'شراء',
  PurchaseReturn: 'مردود مشتريات',
  PurchaseVoid: 'إلغاء شراء',
  Sale: 'بيع',
  SaleReturn: 'مرتجع بيع',
  SaleVoid: 'إلغاء بيع',
  SaleReturnVoid: 'إلغاء مرتجع بيع',
  SaleRestore: 'استعادة فاتورة ملغاة',
  Damaged: 'تالف',
  Lost: 'مفقود',
  Found: 'زيادة / عثور',
  CountIncrease: 'زيادة جرد',
  CountDecrease: 'نقص جرد',
  ArchiveWriteOff: 'تصفير عند الأرشفة',
  CostCorrection: 'تصحيح تكلفة',
  ConversionOut: 'تفكيك / تجميع (خرج)',
  ConversionIn: 'تفكيك / تجميع (دخل)',
};

export interface StockMovement {
  id: number;
  occurredAt: string;
  productId: number;
  productName: string;
  sku: string;
  type: MovementType;
  quantity: number;
  balanceAfter: number;
  unitCost: number | null;
  sourceType: string;
  sourceId: number | null;
  sourceNumber: string | null;
  notes: string | null;
  userName: string | null;
  warehouseName: string;
}

export interface MovementParams {
  productId?: number;
  type?: MovementType;
  /** The report's groups: Gains = found + count increase, Losses = damaged + lost + count decrease. */
  group?: 'Gains' | 'Losses';
  from?: string;
  to?: string;
  search?: string;
}

export interface InventorySummary {
  productCount: number;
  totalQuantity: number;
  stockValue: number | null;
  lowCount: number;
  outCount: number;
  /** By «الصنف العام» (groupId null: categories without one); only once there are general categories. */
  groups?: { groupId: number | null; name: string; productCount: number; quantity: number; value: number | null }[] | null;
}

export type AdjustmentKind = 'Damaged' | 'Lost' | 'Found';
export type StockCountStatus = 'Open' | 'Posted' | 'Cancelled';

export interface StockCountListItem {
  id: number;
  number: string;
  status: StockCountStatus;
  warehouseName: string;
  lineCount: number;
  countedLines: number;
  createdAt: string;
  postedAt: string | null;
  notes: string | null;
}

export interface StockCountLine {
  id: number;
  productId: number;
  sku: string;
  productName: string;
  unitName: string;
  currentQuantity: number;
  expectedQuantity: number | null;
  countedQuantity: number | null;
  difference: number | null;
}

export interface StockCount {
  id: number;
  number: string;
  status: StockCountStatus;
  warehouseId: number;
  warehouseName: string;
  notes: string | null;
  createdAt: string;
  postedAt: string | null;
  lines: StockCountLine[];
}

export const inventoryApi = {
  summary: () => api<InventorySummary>('/inventory/summary'),
  movements: (params: MovementParams & { page?: number; pageSize?: number }) =>
    api<PagedResult<StockMovement>>('/inventory/movements', { query: { ...params } }),
  /** Count, quantity and value at cost of the movements matching the filter (value null without cost permission). */
  movementTotal: (params: MovementParams) =>
    api<{ count: number; quantity: number; value: number | null }>('/inventory/movements/total', { query: { ...params } }),
  adjust: (input: { idempotencyKey: string; productId: number; kind: AdjustmentKind; quantity: number; notes?: string | null }) =>
    api<{ number: string; balanceAfter: number }>('/inventory/adjustments', { method: 'POST', body: input }),
  correctCost: (input: { idempotencyKey: string; productId: number; newCost: number; reason: string }) =>
    api<{ number: string; oldCost: number; newCost: number; quantity: number; valueChange: number }>('/inventory/cost-corrections', { method: 'POST', body: input }),
  /** «تفكيك / تجميع»: one product's stock becomes another's at the same value. */
  convert: (input: {
    idempotencyKey: string; fromProductId: number; fromQuantity: number; toProductId: number; toQuantity: number; notes?: string | null;
    /** The second product's selling prices to set with it (left out: unchanged). Its last purchase price follows by itself. */
    toRetailPrice?: number | null; toWholesalePrice?: number | null; toMinSalePrice?: number | null;
    /** Instead of an existing product (toProductId 0): make «… مفكك» now, in this unit (reused if it was made before). */
    newProductUnitId?: number | null;
  }) =>
    api<{ number: string; fromBalanceAfter: number; toBalanceAfter: number; value: number; toUnitCost: number; toProductId: number; toProductName: string | null }>('/inventory/conversions', { method: 'POST', body: input }),
  counts: (params: { page?: number }) => api<PagedResult<StockCountListItem>>('/inventory/counts', { query: params }),
  count: (id: number) => api<StockCount>(`/inventory/counts/${id}`),
  createCount: (input: { categoryId?: number | null; productIds?: number[] | null; notes?: string | null }) =>
    api<StockCount>('/inventory/counts', { method: 'POST', body: input }),
  saveCounts: (id: number, entries: { lineId: number; countedQuantity: number | null }[]) =>
    api<StockCount>(`/inventory/counts/${id}`, { method: 'PUT', body: { entries } }),
  postCount: (id: number) => api<StockCount>(`/inventory/counts/${id}/post`, { method: 'POST' }),
  cancelCount: (id: number) => api<void>(`/inventory/counts/${id}/cancel`, { method: 'POST' }),
};

// ---- Suppliers & purchases ----
export interface SupplierListItem {
  id: number;
  code: string;
  name: string;
  phone: string | null;
  balance: number;
  isActive: boolean;
  /** Linked to a customer record: the same person buys from the store too. */
  isCustomer?: boolean;
}

export interface Supplier extends SupplierListItem {
  address: string | null;
  notes: string | null;
  totalPurchases: number;
  totalPayments: number;
  createdAt: string;
}

export interface SaveSupplierInput {
  name: string;
  /** On creation: the customer this supplier is (the same person), linked at once. */
  linkCustomerId?: number | null;
  phone?: string | null;
  address?: string | null;
  notes?: string | null;
  isActive: boolean;
  openingBalance?: number;
  /** The opening balance was paid to the supplier ahead (goods not arrived yet): theirs to deliver. */
  openingIsAdvance?: boolean;
}

export interface StatementLine {
  date: string;
  type: string;
  reference: string | null;
  sourceType: string;
  sourceId: number | null;
  description: string | null;
  debit: number;
  credit: number;
  balance: number;
  /** An invoice's items (a supplier's purchase invoice, a customer's sale invoice): quantity 0 and a negative total for a discount on the whole invoice. */
  items?: StatementItem[] | null;
}

export interface StatementItem {
  name: string;
  quantity: number;
  unit: string | null;
  price: number;
  total: number;
}

export interface Statement {
  partyId: number;
  partyName: string;
  from: string | null;
  to: string;
  openingBalance: number;
  totalDebit: number;
  totalCredit: number;
  closingBalance: number;
  lines: StatementLine[];
}

export type PurchaseStatus = 'Draft' | 'Posted' | 'Voided';
export type ReturnSettlement = 'ReduceBalance' | 'Refund';

export interface PurchaseListItem {
  id: number;
  number: string;
  date: string;
  supplierId: number;
  supplierName: string;
  supplierInvoiceNo: string | null;
  status: PurchaseStatus;
  total: number;
  paidAmount: number;
  returnedTotal: number;
  lineCount: number;
}

export interface PurchaseLine {
  id: number;
  productId: number;
  sku: string;
  productName: string;
  unitName: string;
  quantity: number;
  unitCost: number;
  lineDiscount: number;
  lineTotal: number;
  netUnitCost: number;
  returnedQuantity: number;
  /** Bought in an extra unit (dozen); null = the base unit. */
  productUnitId?: number | null;
  unitFactor?: number;
}

export interface Purchase {
  id: number;
  number: string;
  date: string;
  status: PurchaseStatus;
  supplierId: number;
  supplierName: string;
  supplierInvoiceNo: string | null;
  warehouseId: number;
  warehouseName: string;
  subtotal: number;
  discount: number;
  total: number;
  paidAmount: number;
  remaining: number;
  paymentAccountId: number | null;
  paymentAccountName: string | null;
  notes: string | null;
  createdByName: string | null;
  createdAt: string;
  postedAt: string | null;
  voidedAt: string | null;
  voidReason: string | null;
  lines: PurchaseLine[];
  returns: { id: number; number: string; date: string; total: number; settlement: ReturnSettlement; reason: string | null }[];
  /** Paid at purchase, account by account (an old invoice's single account is one row). */
  payments: { accountId: number; accountName: string; amount: number }[];
  /** Its discount is the store's gain («خصم مكتسب»), apart from the goods' cost; false: an older invoice, spread over the lines. */
  discountIsIncome?: boolean;
}

export interface SavePurchaseInput {
  idempotencyKey: string;
  supplierId: number;
  date?: string | null;
  supplierInvoiceNo?: string | null;
  discount: number;
  paidAmount: number;
  paymentAccountId?: number | null;
  /** Paid from several accounts (cash and bank together); replaces paidAmount/paymentAccountId when sent. */
  payments?: { accountId: number; amount: number }[];
  notes?: string | null;
  lines: { productId: number; quantity: number; unitCost: number; lineDiscount: number; productUnitId?: number | null }[];
  post: boolean;
}

export interface SupplierReportInvoice {
  id: number;
  number: string;
  date: string;
  supplierInvoiceNo: string | null;
  voided: boolean;
  voidReason: string | null;
  subtotal: number;
  discount: number;
  discountIsIncome: boolean;
  total: number;
  paidAmount: number;
  lines: { productId: number; name: string; sku: string | null; unit: string; quantity: number; unitCost: number; lineDiscount: number; lineTotal: number; returnedQuantity: number }[];
  paidWhenBuying: { account: string; amount: number }[];
  returns: { id: number; number: string; date: string; total: number }[];
  /** Payment vouchers tied to the invoice (transport…), an expense of the store. */
  expenses: { paymentVoucherId: number; number: string; date: string; category: string; description: string; account: string; amount: number; voided: boolean }[];
}

/** Everything about a supplier over a period (the «التفاصيل» tab; the same figures as the Excel files). */
export interface SupplierReport {
  supplierId: number;
  name: string;
  code: string;
  phone: string | null;
  from: string | null;
  to: string;
  openingBalance: number;
  oldBalance: number;
  bought: number;
  returned: number;
  paid: number;
  refunded: number;
  closing: number;
  invoices: SupplierReportInvoice[];
  payments: { voucherId: number | null; purchaseInvoiceId: number | null; date: string; number: string; kind: string; account: string; amount: number; voided: boolean; notes: string | null }[];
}

/** One supplier's totals over a period («تقرير الموردين»). */
export interface SupplierTotals {
  supplierId: number;
  name: string;
  code: string;
  phone: string | null;
  invoices: number;
  openingBalance: number;
  oldBalance: number;
  bought: number;
  returned: number;
  paid: number;
  refunded: number;
  closing: number;
}

export const suppliersApi = {
  /** No ids = every supplier that has anything. */
  totals: (ids: number[], from?: string, to?: string) =>
    api<{ suppliers: SupplierTotals[]; owed: number; ahead: number }>('/suppliers/report', { query: { ids: ids.join(',') || undefined, from, to } }),
  exportTotals: (ids: number[], from: string | undefined, to: string | undefined, single: boolean) =>
    apiDownload('/suppliers/report/export', { ids: ids.join(',') || undefined, from, to, single }, 'suppliers.xlsx'),
  report: (id: number, from?: string, to?: string) => api<SupplierReport>(`/suppliers/${id}/report`, { query: { from, to } }),
  list: (params: { page?: number; pageSize?: number; search?: string; isActive?: boolean; withBalance?: boolean }, signal?: AbortSignal) =>
    api<PagedResult<SupplierListItem>>('/suppliers', { query: params, signal }),
  get: (id: number) => api<Supplier>(`/suppliers/${id}`),
  statement: (id: number, from?: string, to?: string) => api<Statement>(`/suppliers/${id}/statement`, { query: { from, to } }),
  /** Summary, every entry, each invoice in its own section, the payments. */
  exportStatement: (id: number, from?: string, to?: string) => apiDownload(`/suppliers/${id}/statement/export`, { from, to }, 'supplier-statement.xlsx'),
  /** The same on one printed sheet under the store's name. */
  exportStatementSheet: (id: number, from?: string, to?: string) =>
    apiDownload(`/suppliers/${id}/statement/export`, { from, to, single: true }, 'supplier-statement-sheet.xlsx'),
  create: (input: SaveSupplierInput) => api<Supplier>('/suppliers', { method: 'POST', body: input }),
  update: (id: number, input: SaveSupplierInput) => api<Supplier>(`/suppliers/${id}`, { method: 'PUT', body: input }),
  /** An old balance from before the system: owed to the supplier, or paid to them ahead. */
  oldBalance: (id: number, input: { amount: number; owedToSupplier: boolean; notes: string | null }) =>
    api<Supplier>(`/suppliers/${id}/old-balance`, { method: 'POST', body: input }),
};

/** A product of the invoice whose cost is now above a selling price, with suggested prices (cost only for those who see it). */
export interface PriceAlert {
  productId: number;
  name: string;
  sku: string | null;
  cost: number | null;
  retailPrice: number;
  wholesalePrice: number;
  minSalePrice: number;
  suggestedRetail: number;
  suggestedWholesale: number;
  suggestedMin: number;
}

export const purchasesApi = {
  priceAlerts: (id: number) => api<PriceAlert[]>(`/purchases/${id}/price-alerts`),
  list: (params: { page?: number; pageSize?: number; search?: string; supplierId?: number; status?: PurchaseStatus; from?: string; to?: string }) =>
    api<PagedResult<PurchaseListItem>>('/purchases', { query: params }),
  get: (id: number) => api<Purchase>(`/purchases/${id}`),
  create: (input: SavePurchaseInput) => api<Purchase>('/purchases', { method: 'POST', body: input }),
  updateDraft: (id: number, input: SavePurchaseInput) => api<Purchase>(`/purchases/${id}`, { method: 'PUT', body: input }),
  post: (id: number, idempotencyKey: string) => api<Purchase>(`/purchases/${id}/post`, { method: 'POST', body: { idempotencyKey } }),
  void: (id: number, reason: string) => api<Purchase>(`/purchases/${id}/void`, { method: 'POST', body: { reason } }),
  /** Edits a posted purchase: the old one is voided and this one posted, together (one or neither). */
  replace: (id: number, input: SavePurchaseInput) => api<Purchase>(`/purchases/${id}/replace`, { method: 'POST', body: input }),
  /** The notes and the supplier's own invoice number: no money or stock moves. */
  updateDetails: (id: number, input: { notes: string | null; supplierInvoiceNo: string | null }) =>
    api<Purchase>(`/purchases/${id}/details`, { method: 'PATCH', body: input }),
  return: (
    id: number,
    input: { idempotencyKey: string; settlement: ReturnSettlement; refundAccountId?: number | null; reason?: string | null; lines: { purchaseInvoiceLineId: number; quantity: number }[] },
  ) => api<Purchase>(`/purchases/${id}/returns`, { method: 'POST', body: input }),
};
