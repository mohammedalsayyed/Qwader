import { api, apiBlobUrl, type PagedResult } from './client';
import type { AccountType } from './endpoints';

export interface Account {
  id: number;
  name: string;
  type: AccountType;
  providerName: string | null;
  holderName: string | null;
  accountNumber: string | null;
  openingBalance: number;
  currentBalance: number;
  isActive: boolean;
  pendingTransfers: number;
  logoFileId?: string | null;
}

/** One account over one day: opening + in − out = closing. */
export interface AccountDay {
  accountId: number;
  name: string;
  type: AccountType;
  logoFileId: string | null;
  isActive: boolean;
  opening: number;
  in: number;
  out: number;
  closing: number;
  /** Of the movement, what was an opening-balance correction — not money in or out. */
  openingAdjustments?: number;
}

export interface AccountsDay {
  from: string;
  to: string;
  accounts: AccountDay[];
  opening: number;
  in: number;
  out: number;
  closing: number;
  /** The day's net split as the reports see it: cash flow, and what the cash flow leaves out. */
  breakdown: { cashFlow: number; openingBalances: number; voided: number; transfers: number } | null;
}

export interface SaveAccountInput {
  name: string;
  type: AccountType;
  providerName?: string | null;
  holderName?: string | null;
  accountNumber?: string | null;
  isActive: boolean;
  /** The account's logo (an uploaded «AccountLogo» image); null removes it. */
  logoFileId?: string | null;
}

export interface AccountMovement {
  id: number;
  date: string;
  direction: 'In' | 'Out';
  amount: number;
  balanceAfter: number;
  category: string;
  categoryName: string;
  sourceType: string;
  sourceId: number | null;
  sourceNumber: string | null;
  description: string | null;
  userName: string | null;
}

export interface AccountStatement {
  accountId: number;
  accountName: string;
  from: string | null;
  to: string;
  openingBalance: number;
  totalIn: number;
  totalOut: number;
  closingBalance: number;
  movements: PagedResult<AccountMovement>;
}

export interface AccountTransfer {
  id: number;
  number: string;
  date: string;
  fromAccountId: number;
  fromAccountName: string;
  toAccountId: number;
  toAccountName: string;
  amount: number;
  notes: string | null;
  createdByName: string | null;
  /** Cancelled: the money went back to the account it left. */
  voidedAt: string | null;
  voidReason: string | null;
}

export type TransferStatus = 'Pending' | 'Confirmed' | 'Rejected';

export interface IncomingTransfer {
  id: number;
  number: string;
  senderName: string;
  senderPhone: string | null;
  amount: number;
  channel: string | null;
  financialAccountId: number;
  accountName: string;
  referenceNo: string | null;
  transferDate: string;
  proofFileId: string | null;
  status: TransferStatus;
  customerId: number | null;
  customerName: string | null;
  saleInvoiceId: number | null;
  saleInvoiceNumber: string | null;
  notes: string | null;
  recordedByName: string | null;
  createdAt: string;
  reviewedByName: string | null;
  reviewedAt: string | null;
  rejectReason: string | null;
  receiptVoucherId: number | null;
  receiptVoucherNumber: string | null;
}

/** CustomerDeposit: money a customer leaves with the store — their credit («له») until they buy with it or it is paid back. */
export type ReceiptPurpose = 'DebtCollection' | 'OtherIncome' | 'CustomerDeposit' | 'CapitalContribution';
export type PaymentPurpose = 'SupplierPayment' | 'Expense' | 'Other' | 'CustomerRefund' | 'EmployeeAdvance' | 'OwnerWithdrawal';
export type VoucherStatus = 'Posted' | 'Voided';

export interface Voucher {
  id: number;
  number: string;
  date: string;
  partyName: string;
  partyPhone: string | null;
  customerId: number | null;
  supplierId: number | null;
  amount: number;
  financialAccountId: number;
  accountName: string;
  purpose: string;
  purposeName: string;
  reference: string | null;
  notes: string | null;
  attachmentFileId: string | null;
  status: VoucherStatus;
  createdByName: string | null;
  voidedAt: string | null;
  voidReason: string | null;
  incomingTransferId: number | null;
  saleInvoiceId: number | null;
  expenseCategoryName: string | null;
}

export interface ExpenseItem {
  id: number;
  number: string;
  date: string;
  expenseCategoryId: number;
  categoryName: string;
  description: string;
  amount: number;
  financialAccountId: number;
  accountName: string;
  attachmentFileId: string | null;
  paymentVoucherId: number;
  paymentVoucherNumber: string;
  status: VoucherStatus;
  createdByName: string | null;
  /** A cost of this purchase / sale invoice (transport, delivery, packaging…). */
  purchaseInvoiceId?: number | null;
  purchaseInvoiceNumber?: string | null;
  saleInvoiceId?: number | null;
  saleInvoiceNumber?: string | null;
  /** Why it was voided (an edit says which expense took its place). */
  voidReason?: string | null;
}

export interface ExpenseInput {
  idempotencyKey: string; expenseCategoryId: number; description: string; amount: number; financialAccountId: number; date?: string | null; attachmentFileId?: string | null;
  /** A cost of this purchase invoice (transport…) or this sale invoice (delivery, packaging…). */
  purchaseInvoiceId?: number | null; saleInvoiceId?: number | null;
}

export interface ExpenseCategory {
  id: number;
  name: string;
  isActive: boolean;
  expenseCount: number;
}

export interface VoucherListParams {
  page?: number;
  pageSize?: number;
  search?: string;
  from?: string;
  to?: string;
  accountId?: number;
  includeVoided?: boolean;
  customerId?: number;
  supplierId?: number;
  categoryId?: number;
  /** Expenses of these kinds only, comma separated («3,5»); empty is no filter (and is not sent). */
  categoryIds?: string;
  /** Expenses of every kind but these, comma separated. */
  excludeCategoryIds?: string;
  /** Payment vouchers of one kind only. */
  purpose?: PaymentPurpose;
  /** Payment vouchers to this name only (one owner's expenses). */
  beneficiary?: string;
  /** Expenses of this purchase / sale invoice only. */
  purchaseInvoiceId?: number;
  saleInvoiceId?: number;
}

export const accountsApi = {
  list: (includeInactive = false) => api<Account[]>('/financial-accounts', { query: { includeInactive } }),
  get: (id: number) => api<Account>(`/financial-accounts/${id}`),
  create: (input: SaveAccountInput) => api<Account>('/financial-accounts', { method: 'POST', body: input }),
  update: (id: number, input: SaveAccountInput) => api<Account>(`/financial-accounts/${id}`, { method: 'PUT', body: input }),
  setOpening: (id: number, openingBalance: number, notes?: string | null) =>
    api<Account>(`/financial-accounts/${id}/opening-balance`, { method: 'POST', body: { openingBalance, notes } }),
  /** How much every account held over days (yyyy-mm-dd, from–to; today when left out). */
  day: (from?: string, to?: string) => api<AccountsDay>('/financial-accounts/day', { query: { from, to } }),
  statement: (id: number, params: { from?: string; to?: string; page?: number; pageSize?: number }) =>
    api<AccountStatement>(`/financial-accounts/${id}/statement`, { query: params }),
  transfers: (page = 1) => api<PagedResult<AccountTransfer>>('/account-transfers', { query: { page, pageSize: 20 } }),
  transfer: (input: { idempotencyKey: string; fromAccountId: number; toAccountId: number; amount: number; notes?: string | null }) =>
    api<AccountTransfer>('/account-transfers', { method: 'POST', body: input }),
  voidTransfer: (id: number, reason: string) => api<AccountTransfer>(`/account-transfers/${id}/void`, { method: 'POST', body: { reason } }),
};

export const transfersApi = {
  list: (params: { page?: number; pageSize?: number; search?: string; status?: TransferStatus; accountId?: number }) =>
    api<PagedResult<IncomingTransfer>>('/incoming-transfers', { query: params }),
  get: (id: number) => api<IncomingTransfer>(`/incoming-transfers/${id}`),
  create: (input: {
    idempotencyKey: string; senderName: string; senderPhone?: string | null; amount: number; channel?: string | null; financialAccountId: number;
    referenceNo?: string | null; transferDate?: string | null; proofFileId?: string | null; customerId?: number | null; notes?: string | null;
  }) => api<IncomingTransfer>('/incoming-transfers', { method: 'POST', body: input }),
  confirm: (id: number, acceptCredit = false) =>
    api<IncomingTransfer>(`/incoming-transfers/${id}/confirm`, { method: 'POST', query: acceptCredit ? { acceptCredit: true } : undefined }),
  reject: (id: number, reason: string) => api<IncomingTransfer>(`/incoming-transfers/${id}/reject`, { method: 'POST', body: { reason } }),
};

export const receiptsApi = {
  list: (params: VoucherListParams) => api<PagedResult<Voucher>>('/receipt-vouchers', { query: { ...params } }),
  get: (id: number) => api<Voucher>(`/receipt-vouchers/${id}`),
  create: (input: {
    idempotencyKey: string; purpose: ReceiptPurpose; customerId?: number | null; payerName?: string | null; payerPhone?: string | null;
    amount: number; financialAccountId: number; reference?: string | null; notes?: string | null; attachmentFileId?: string | null; confirmDuplicate?: boolean;
    /** The day the money came in (yyyy-mm-dd; today when left out). */
    date?: string | null;
  }) => api<Voucher>('/receipt-vouchers', { method: 'POST', body: input }),
  void: (id: number, reason: string) => api<Voucher>(`/receipt-vouchers/${id}/void`, { method: 'POST', body: { reason } }),
};

export const paymentsApi = {
  list: (params: VoucherListParams) => api<PagedResult<Voucher>>('/payment-vouchers', { query: { ...params } }),
  get: (id: number) => api<Voucher>(`/payment-vouchers/${id}`),
  create: (input: {
    idempotencyKey: string; purpose: PaymentPurpose; supplierId?: number | null; customerId?: number | null; beneficiaryName?: string | null;
    amount: number; financialAccountId: number; reference?: string | null; notes?: string | null; attachmentFileId?: string | null; confirmDuplicate?: boolean;
    /** Owner's expenses and supplier advances only: the day it was paid (yyyy-mm-dd). */
    date?: string | null;
    /** A supplier payment ahead of the goods: may be more than the store owes them. */
    advance?: boolean;
  }) => api<Voucher>('/payment-vouchers', { method: 'POST', body: input }),
  void: (id: number, reason: string) => api<Voucher>(`/payment-vouchers/${id}/void`, { method: 'POST', body: { reason } }),
  /** «مصاريف صاحب العمل» over a period: how many and how much. */
  ownerTotal: (from?: string, to?: string, owner?: string) =>
    api<{ count: number; total: number; byOwner?: { name: string; count: number; total: number }[] }>('/payment-vouchers/owner-total', { query: { from, to, owner } }),
};

export const expensesApi = {
  list: (params: VoucherListParams) => api<PagedResult<ExpenseItem>>('/expenses', { query: { ...params } }),
  create: (input: ExpenseInput) => api<ExpenseItem>('/expenses', { method: 'POST', body: input }),
  /** «تعديل»: the old one is voided and the corrected one recorded, together. */
  replace: (id: number, input: ExpenseInput) => api<ExpenseItem>(`/expenses/${id}/replace`, { method: 'POST', body: input }),
  void: (id: number, reason: string) => api<ExpenseItem>(`/expenses/${id}/void`, { method: 'POST', body: { reason } }),
  categories: () => api<ExpenseCategory[]>('/expenses/categories'),
  saveCategory: (id: number | null, input: { name: string; isActive: boolean }) =>
    id ? api<ExpenseCategory>(`/expenses/categories/${id}`, { method: 'PUT', body: input }) : api<ExpenseCategory>('/expenses/categories', { method: 'POST', body: input }),
};

/** Private files (transfer proofs, attachments) need the auth header, so <img> cannot load them directly. */
export const fetchPrivateFile = (id: string) => apiBlobUrl(`/files/${id}`);

// ------------------------------------------------------------------ a customer who is also a supplier («مقاصة»)

export interface PartyOffset {
  id: number; number: string; date: string; amount: number; notes: string | null; status: 'Posted' | 'Voided';
  createdByName: string | null; voidedAt: string | null; voidReason: string | null; voidedByName: string | null;
}
export interface PartyCandidate { id: number; code: string; name: string; phone: string | null; balance: number; linked: boolean }
/**
 * The link between a customer and a supplier who are the same person. customerBalance: their debt to the store (negative = theirs);
 * supplierBalance: what the store owes them (negative = they owe). net = supplier − customer (positive: the store owes them overall).
 * offsetMax: what a «مقاصة» can cancel now. candidates: records of the other kind with the same phone or name (not linked yet).
 */
export interface PartyLink {
  customerId: number | null; customerCode: string | null; customerName: string | null; customerBalance: number;
  supplierId: number | null; supplierCode: string | null; supplierName: string | null; supplierBalance: number;
  net: number; offsetMax: number; candidates: PartyCandidate[]; offsets: PartyOffset[];
}

export const partiesApi = {
  forCustomer: (id: number) => api<PartyLink>(`/parties/customer/${id}`),
  forSupplier: (id: number) => api<PartyLink>(`/parties/supplier/${id}`),
  /** While adding a supplier (of customers) or a customer (of suppliers): the same person on the other side? */
  matches: (of: 'customers' | 'suppliers', name: string, phone: string) => api<PartyCandidate[]>('/parties/matches', { query: { of, name, phone } }),
  /** Both: link them. One: create the other from it (same name, phone, address) and link. */
  link: (customerId: number | null, supplierId: number | null) => api<PartyLink>('/parties/link', { method: 'POST', body: { customerId, supplierId } }),
  unlink: (supplierId: number) => api<PartyLink>(`/parties/supplier/${supplierId}/unlink`, { method: 'POST' }),
  offset: (input: { idempotencyKey: string; supplierId: number; amount: number; date?: string | null; notes?: string | null }) =>
    api<PartyLink>('/parties/offsets', { method: 'POST', body: input }),
  voidOffset: (id: number, reason: string) => api<PartyLink>(`/parties/offsets/${id}/void`, { method: 'POST', body: { reason } }),
};
