import { useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, CloudOff, FileText, Pause, Plus, Printer, Save, Share2, ShoppingCart, Trash2, UserRound, X } from 'lucide-react';
import { ApiError } from '@/api/client';
import { customersApi, quotationsApi, salesApi, type CreateSaleInput, type CustomerListItem, type Quotation, type Sale } from '@/api/sales';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { Button, IconButton } from '@/components/ui/Button';
import { Checkbox, Field, Input, Select, TextArea } from '@/components/ui/Field';
import { Picker } from '@/components/ui/Picker';
import { Sheet } from '@/components/ui/Sheet';
import { useConfirm } from '@/components/ui/Confirm';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatMoney, formatQuantity, localToday } from '@/lib/format';
import { parseNumber, round2 } from '@/lib/numbers';
import { useDebouncedValue, useUnsavedChangesWarning } from '@/lib/hooks';
import { useLookups, useStoreSettings } from '@/lib/queries';
import { queueSale, searchCustomers, useOfflineState } from '@/lib/offline';
import { lineTotal, overStock, type Cart, type CartCustomer } from './cart';
import { AccountLogo } from '@/components/finance/FinanceBits';

type CustomerMode = 'walkin' | 'customer';
interface PaymentRow {
  key: string;
  accountId: string;
  amount: string;
  reference: string;
}

export function CheckoutSheet({ cart, subtotal, lineDiscounts, offline = false, canSellOffline = false, onClose, onDone, onCustomer, onDate, onHold, onQuote, onQuoteDone }: {
  cart: Cart;
  subtotal: number;
  /** Discounts already given on lines; with `subtotal` they make the gross the discount limit is measured against. */
  lineDiscounts: number;
  /** No connection: the sale is kept on the device and sent later. */
  offline?: boolean;
  /** The device has a recent enough copy of the products to sell from. */
  canSellOffline?: boolean;
  onClose: () => void;
  onDone: (sale: Sale, change: number) => void;
  /** The customer as typed or chosen, kept with the invoice. */
  onCustomer?: (customer: CartCustomer) => void;
  /** «تاريخ الفاتورة» chosen by the seller (null: today, or the edited invoice's own day), kept with the invoice. */
  onDate?: (date: string | null) => void;
  /** «تعليق الفاتورة»: puts the invoice aside, with its customer. */
  onHold?: () => void;
  /** The «عرض سعر» box: the invoice becomes a quote (or a sale again). */
  onQuote?: (quote: boolean) => void;
  /** A quote saved. */
  onQuoteDone?: (quote: Quotation) => void;
}) {
  const confirm = useConfirm();
  const quote = !!cart.quote;
  const [validDays, setValidDays] = useState('7');
  const [quoteNotes, setQuoteNotes] = useState('');
  const { can, user } = useAuth();
  const { snapshot } = useOfflineState();
  const queryClient = useQueryClient();
  const lookups = useLookups();
  const settings = useStoreSettings();
  const accounts = lookups.data?.accounts ?? [];
  const cashId = String(accounts.find((a) => a.type === 'Cash')?.id ?? accounts[0]?.id ?? '');
  const canDiscount = can(P.SalesDiscount, P.SalesPriceOverride);
  useUnsavedChangesWarning(true); // an app update waits until checkout is finished

  // «عميل (اسم وجوال)» first, so the name and phone get asked for; left empty, the sale goes to «زبون نقدي».
  // Editing an invoice: everything starts as it was on it (customer, discount, payments).
  const editing = cart.editing ?? null;
  const editPaid = editing ? round2(editing.payments.reduce((s, p) => s + p.amount, 0)) : 0;
  // A customer already given to this invoice (before it was put aside, or before this window was closed) comes back as it was.
  const kept = cart.customer ?? null;
  const [mode, setMode] = useState<CustomerMode>(kept?.mode ?? (editing && !editing.customer && !editing.walkInName ? 'walkin' : 'customer'));
  const [customer, setCustomer] = useState<CustomerListItem | null>(
    kept ? (kept.customer ? { ...kept.customer, isActive: true, isWalkIn: false } : null)
      : editing?.customer ? { ...editing.customer, isActive: true, isWalkIn: false } : null);
  const [newName, setNewName] = useState(kept ? kept.name : editing?.walkInName ?? '');
  const [newPhone, setNewPhone] = useState(kept ? kept.phone : editing?.walkInPhone ?? '');
  // Kept with the invoice as it changes, so putting it aside (here or from the till) keeps the customer's name.
  useEffect(() => {
    onCustomer?.({ mode, customer: customer && { id: customer.id, name: customer.name, phone: customer.phone, code: customer.code, balance: customer.balance }, name: newName, phone: newPhone });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode, customer, newName, newPhone]);
  // The discount starts with the total's agorot in it, so the seller sees them: kept, they come off the invoice; cleared, the
  // customer pays them. When editing, on top of the invoice's own discount.
  const [discount, setDiscount] = useState(() => {
    const typed = editing?.invoiceDiscount ?? 0;
    const agorot = round2(subtotal - typed - Math.floor(subtotal - typed + 0.0001));
    const start = round2(typed + agorot);
    return start > 0 ? String(start) : '';
  });
  // A phone typed for a new customer that is already registered brings their name (and the sale goes to them).
  const [knownByPhone, setKnownByPhone] = useState<CustomerListItem | null>(null);
  const typedPhone = useDebouncedValue(newPhone.replace(/\D/g, ''), 300);
  useEffect(() => {
    setKnownByPhone(null);
    if (typedPhone.length < 9) return;
    let stale = false;
    const same = (phone: string | null | undefined) => !!phone && phone.replace(/\D/g, '').replace(/^0+/, '') === typedPhone.replace(/^0+/, '');
    (async () => {
      const found = offline
        ? (snapshot ? searchCustomers(snapshot, typedPhone).map((c) => ({ ...c, isActive: true, isWalkIn: false })) : [])
        : (await customersApi.list({ search: typedPhone, pageSize: 10, isActive: true })).items;
      const match = found.find((c) => !c.isWalkIn && same(c.phone));
      if (stale || !match) return;
      setKnownByPhone(match);
      setNewName(match.name);
    })().catch(() => undefined);
    return () => { stale = true; };
  }, [typedPhone, offline, snapshot]);

  // «حفظ العميل»: registers the new customer now and selects them, so they stay even if this window is closed.
  const saveCustomer = useMutation({
    mutationFn: () => customersApi.create({ name: newName.trim(), phone: newPhone.trim() || null, isActive: true }),
    onSuccess: (c) => {
      setCustomer({ id: c.id, code: c.code, name: c.name, phone: c.phone, balance: c.balance, isActive: true, isWalkIn: false });
      setNewName(''); setNewPhone(''); setKnownByPhone(null); setError(undefined);
      void queryClient.invalidateQueries({ queryKey: ['customers'] });
    },
    onError: (e) => setError(errorMessage(e)),
  });
  // One payment of the whole total: the simple form; anything else (debt left, several accounts): the split form.
  const editSplit = !!editing && !(editing.payments.length === 1 && Math.abs(editPaid - subtotal + editing.invoiceDiscount) < 0.005);
  const [split, setSplit] = useState(editSplit);
  // Until the user picks one, the cash account is the default (also once the account list arrives after opening).
  const [pickedAccount, setFullAccount] = useState(editing && !editSplit ? String(editing.payments[0].accountId) : '');
  const fullAccount = pickedAccount || cashId;
  const fullAccountType = accounts.find((a) => String(a.id) === fullAccount)?.type;
  const [fullRef, setFullRef] = useState('');
  const [tendered, setTendered] = useState('');
  const [rows, setRows] = useState<PaymentRow[]>(editSplit
    ? editing!.payments.map((p) => ({ key: crypto.randomUUID(), accountId: String(p.accountId), amount: String(p.amount), reference: p.reference ?? '' }))
    : []);
  const [error, setError] = useState<string>();
  // The day of the sale and its payment: today, or the edited invoice's own day, until the seller chooses another.
  const today = localToday();
  const usualDay = editing?.day ?? today;
  const saleDay = cart.date ?? usualDay;

  const discountN = parseNumber(discount) ?? 0;
  // The invoice is what the discount box leaves: nothing more comes off by itself.
  const total = round2(subtotal - (Number.isNaN(discountN) ? 0 : discountN));
  // The agorot of the total: taking them off needs no discount permission and is not counted toward the limit.
  const agorot = round2(subtotal - Math.floor(subtotal + 0.0001));
  const agorotOff = Math.min(Number.isNaN(discountN) ? 0 : discountN, agorot);
  // As the server counts it: line and invoice discounts against the lines at their (possibly changed) prices.
  const gross = subtotal + lineDiscounts;
  const discountPercent = gross > 0 ? round2(((gross - total - agorotOff) / gross) * 100) : 0;
  const maxDiscount = settings.data?.maxDiscountPercent ?? 0;
  // Over the store's limit: refused for sellers; allowed (but said out loud) for those who may sell under the limits.
  const overLimit = maxDiscount > 0 && discountPercent > maxDiscount + 0.001;
  const mayExceed = can(P.SalesPriceOverride);
  // Store setting: a transfer taken at the till either waits for verification (stays debt) or counts at once.
  const transfersPending = settings.data?.saleTransfersPending ?? true;
  const isTransfer = (accountId: string) => accounts.find((a) => String(a.id) === accountId)?.type !== 'Cash';

  const payments = useMemo(() => {
    if (!split) return [{ accountId: Number(fullAccount), amount: total, reference: fullRef.trim() || null, pending: transfersPending && fullAccountType !== 'Cash' }].filter((p) => p.amount > 0);
    return rows
      .map((r) => ({ accountId: Number(r.accountId), amount: parseNumber(r.amount) ?? 0, reference: r.reference.trim() || null, pending: transfersPending && isTransfer(r.accountId) }))
      .filter((p) => p.amount > 0);
  }, [split, fullAccount, fullRef, transfersPending, fullAccountType, accounts, rows, total]);
  const paid = round2(payments.filter((p) => !p.pending).reduce((s, p) => s + (Number.isNaN(p.amount) ? 0 : p.amount), 0));
  const pendingPaid = round2(payments.filter((p) => p.pending).reduce((s, p) => s + (Number.isNaN(p.amount) ? 0 : p.amount), 0));
  const remaining = round2(total - paid - pendingPaid);
  const tenderedN = parseNumber(tendered);
  const change = !split && fullAccountType === 'Cash' && tenderedN !== undefined && !Number.isNaN(tenderedN) ? round2(tenderedN - total) : 0;
  const hasCustomer = mode === 'customer' && (customer !== null || (newName.trim() !== '' && newPhone.trim() !== ''));

  const input = (): CreateSaleInput => ({
    idempotencyKey: cart.key,
    priceTier: cart.tier,
    customerId: mode === 'customer' ? customer?.id ?? null : null,
    customerName: mode === 'customer' && !customer ? newName.trim() : null,
    customerPhone: mode === 'customer' && !customer ? newPhone.trim() : null,
    invoiceDiscount: round2(Number.isNaN(discountN) ? 0 : discountN),
    lines: cart.lines.map((l) => ({ productId: l.productId, quantity: l.quantity, unitPrice: l.unitPrice, lineDiscount: l.lineDiscount, productUnitId: l.productUnitId })),
    payments,
    quotationId: cart.fromQuote?.id ?? null,
    // Only another day than the usual one: the server records «today» with its time.
    date: saleDay === usualDay ? null : saleDay,
  });

  /** Keeps the sale on the device; the receipt shows a temporary number until it is sent. */
  const saveOffline = async (): Promise<Sale> => {
    const q = await queueSale({
      key: cart.key, userId: user!.id, input: { ...input(), soldOfflineAt: new Date().toISOString() }, total,
      customerName: mode === 'customer' ? customer?.name ?? newName.trim() : 'زبون نقدي',
    });
    // Just what the «تم البيع» sheet shows; id 0 marks a sale the server has not seen yet.
    return {
      id: 0, number: q.number, total, invoiceDiscount: round2(discountN), remaining: Math.max(0, round2(total - paid)), customerName: q.customerName,
      lines: cart.lines.map((l) => ({ productName: l.name, quantity: l.quantity, unitName: l.unitName, unitFactor: l.factor, lineTotal: lineTotal(l) })),
    } as unknown as Sale;
  };

  const submit = useMutation({
    mutationFn: async () => {
      if (editing && offline) throw new Error('تعديل الفاتورة يحتاج اتصالًا بالإنترنت');
      if (cart.fromQuote && offline) throw new Error('البيع من عرض سعر يحتاج اتصالًا بالإنترنت');
      if (offline) return saveOffline();
      try {
        // Editing: the old invoice is voided and this one made, together.
        if (editing) return await salesApi.replace(editing.saleId, { ...input(), notes: editing.notes });
        return await salesApi.create(input());
      } catch (e) {
        // The connection dropped while sending: keep it on the device (same key, so it is never saved twice).
        if (e instanceof ApiError && e.isNetwork && canSellOffline) return saveOffline();
        throw e;
      }
    },
    onSuccess: (sale) => {
      for (const k of ['products', 'pos-search', 'sales', 'sales-summary', 'customers', 'notifications', 'inventory-summary'])
        void queryClient.invalidateQueries({ queryKey: [k] });
      onDone(sale, Math.max(0, change));
    },
    // The cart and this form stay as they are, so the user can fix the problem and retry with the same key.
    onError: (e) => setError(errorMessage(e)),
  });

  const saveQuote = useMutation({
    mutationFn: () => {
      const i = input();
      return quotationsApi.create({
        idempotencyKey: cart.key, priceTier: cart.tier,
        customerName: customer ? customer.name : newName.trim(), customerPhone: customer ? customer.phone ?? '' : newPhone.trim(),
        invoiceDiscount: i.invoiceDiscount, lines: i.lines, notes: quoteNotes.trim() || null, validDays: Number(validDays),
      });
    },
    onSuccess: (q) => { void queryClient.invalidateQueries({ queryKey: ['quotations'] }); onQuoteDone?.(q); },
    onError: (e) => setError(errorMessage(e)),
  });

  const confirmQuote = () => {
    setError(undefined);
    if (offline) return setError('عرض السعر يحتاج اتصالًا بالإنترنت');
    const name = customer ? customer.name : newName.trim();
    const phone = customer ? customer.phone ?? '' : newPhone.trim();
    if (mode !== 'customer' || !name || !phone) return setError('عرض السعر يحتاج اسم الزبون ورقم جواله');
    const days = Number(validDays);
    if (!Number.isInteger(days) || days < 0 || days > 365) return setError('مدة الصلاحية من 0 إلى 365 يومًا');
    if (Number.isNaN(discountN) || discountN < 0 || discountN > subtotal) return setError('الخصم غير صحيح');
    if (!canDiscount && discountN > agorot + 0.001) return setError(`ليست لديك صلاحية خصم؛ يمكنك خصم الأعشار فقط (${formatMoney(agorot)})`);
    if (overLimit && !mayExceed) return setError(`الخصم (${discountPercent}%) يتجاوز الحد المسموح (${maxDiscount}%)`);
    saveQuote.mutate();
  };

  /**
   * Goods an open quote holds for another customer: the seller is told which quote and may go on (the server writes it in the
   * audit log). Not checked without internet (the quotes are on the server).
   */
  const reservationsAllow = async () => {
    if (offline) return true;
    let held;
    try {
      held = await quotationsApi.reservations([...new Set(cart.lines.map((l) => l.productId))], cart.fromQuote?.id);
    } catch {
      return true; // the check is a warning; the sale does not wait on it
    }
    const clashes = held.map((r) => {
      const wanted = cart.lines.filter((l) => l.productId === r.productId).reduce((t, l) => t + l.quantity * l.factor, 0);
      return { r, wanted, left: r.stock - wanted };
    }).filter((x) => x.left + 0.0005 < x.r.reserved);
    if (clashes.length === 0) return true;
    const text = clashes.map(({ r }) =>
      `«${r.productName}»: المتوفر ${formatQuantity(r.stock)} ${r.baseUnitName}، ومحجوز ${formatQuantity(r.reserved)} في ${r.quotes
        // The number kept left to right on one line (an isolate, and hyphens that do not break).
        .map((q) => `عرض ⁦${q.number.replace(/-/g, '‑')}⁩ لـ${q.customerName} (${formatQuantity(q.quantity)}، صالح حتى ${formatDate(q.validUntil)})`).join(' و')}`).join(' — ');
    return confirm({ title: 'في عرض سعر قائم', message: `${text}. إذا بعت الآن لن يكفي الباقي لعرض السعر. هل تريد الاستمرار؟`, confirmLabel: 'استمر بالبيع' });
  };

  const confirmSale = async () => {
    setError(undefined);
    if (quote) return confirmQuote();
    const over = overStock(cart.lines);
    if (over.length > 0 && !offline)
      return setError(`الكمية أكثر من المتوفر: ${over.map((o) => `«${o.name}» (المتوفر ${formatQuantity(o.stock)} ${o.unitName})`).join('، ')} — عدّلها، أو احفظها كعرض سعر`);
    if (offline && !canSellOffline) return setError('لا يمكن البيع بدون إنترنت: بيانات المنتجات على هذا الجهاز قديمة أو غير موجودة');
    if (saleDay > today) return setError('لا يمكن أن يكون تاريخ الفاتورة في المستقبل');
    if (Number.isNaN(discountN) || discountN < 0 || discountN > subtotal) return setError('الخصم غير صحيح');
    if (!canDiscount && discountN > agorot + 0.001) return setError(`ليست لديك صلاحية خصم؛ يمكنك خصم الأعشار فقط (${formatMoney(agorot)})`);
    if (overLimit && !mayExceed) return setError(`الخصم (${discountPercent}%) يتجاوز الحد المسموح (${maxDiscount}%)`);
    if (payments.some((p) => Number.isNaN(p.amount))) return setError('أحد المبالغ غير صحيح');
    if (payments.some((p) => !p.accountId)) return setError('اختر الحساب لكل دفعة');
    if (pendingPaid > 0 && !hasCustomer) return setError('الحوالة بانتظار التحقق تبقى دينًا حتى تأكيدها: اختر العميل أو اكتب اسمه وجواله');
    if (paid + pendingPaid > total) return setError('المدفوع أكبر من الإجمالي؛ سجّل قيمة الفاتورة فقط واحسب الباقي للزبون');
    if (remaining > 0 && !hasCustomer) return setError('المبلغ غير مكتمل: للبيع الآجل اختر العميل أو اكتب اسمه ورقم جواله');
    if (!split && fullAccountType === 'Cash' && tenderedN !== undefined && !Number.isNaN(tenderedN) && tenderedN < total)
      return setError('المبلغ المستلم أقل من الإجمالي؛ استخدم «دفع جزئي أو بأكثر من حساب»');
    if (!(await reservationsAllow())) return;
    submit.mutate();
  };

  return (
    <Sheet open onClose={onClose} title={quote ? 'حفظ عرض سعر' : 'إتمام البيع'} size="lg" submitOnEnter={false}
      footer={
        <div className="space-y-2">
          {error && <p role="alert" className="rounded-xl bg-red-50 p-3 text-sm font-medium text-danger">{error}</p>}
          <div className="flex items-center justify-between text-sm">
            <span>{quote ? 'إجمالي العرض' : 'الإجمالي'} <b className="tabular text-xl">{formatMoney(total)}</b></span>
            {quote ? null : pendingPaid > 0 ? <span className="font-semibold text-amber-700">بانتظار التحقق: {formatMoney(pendingPaid)}</span>
              : remaining > 0 ? (
                // A customer with credit (old balance «له», an advance): it pays what is left, no money moves.
                mode === 'customer' && customer && customer.balance < -0.004
                  ? <span className="font-semibold text-success">من رصيد العميل: {formatMoney(Math.min(remaining, -customer.balance))}
                    {remaining + customer.balance > 0.004 && <span className="text-danger"> · آجل: {formatMoney(round2(remaining + customer.balance))}</span>}</span>
                  : <span className="font-semibold text-danger">آجل: {formatMoney(remaining)}</span>)
              : change > 0 ? <span className="font-semibold text-success">الباقي للزبون: {formatMoney(change)}</span> : null}
          </div>
          {offline && <p className="flex items-center gap-1.5 text-xs text-amber-800"><CloudOff className="size-4" /> بدون إنترنت: تُحفظ على الجهاز وتُرسل عند عودة الاتصال</p>}
          <div className="flex gap-2">
            {onHold && (
              <Button size="lg" variant="outline" disabled={submit.isPending} onClick={onHold} className="shrink-0">
                <Pause className="size-5" /> تعليق الفاتورة
              </Button>
            )}
            <Button block size="lg" variant="accent" loading={submit.isPending || saveQuote.isPending} onClick={() => void confirmSale()}>
              {quote ? <><FileText className="size-5" /> حفظ عرض السعر</> : <><CheckCircle2 className="size-5" /> اعتماد الفاتورة</>}
            </Button>
          </div>
        </div>
      }>
      <div className="space-y-5">
        {/* Customer */}
        <section>
          <h3 className="mb-2 text-sm font-semibold text-muted">العميل</h3>
          <div className="mb-3 grid grid-cols-2 rounded-xl bg-black/5 p-1">
            {(['walkin', 'customer'] as const).map((m) => (
              <button key={m} type="button" aria-pressed={mode === m} onClick={() => setMode(m)} disabled={quote && m === 'walkin'}
                className={cn('h-10 rounded-lg text-sm font-semibold', mode === m ? 'bg-surface shadow-sm' : 'text-muted')}>
                {m === 'walkin' ? 'زبون نقدي' : 'عميل (اسم وجوال)'}
              </button>
            ))}
          </div>
          {mode === 'customer' && (
            customer ? (
              <div className="flex items-center gap-3 rounded-xl border border-line p-3">
                <UserRound className="size-6 text-brand-700" />
                <div className="min-w-0 flex-1">
                  <p className="truncate font-semibold">{customer.name}</p>
                  <p className="ltr text-sm text-muted">{customer.phone}</p>
                  {customer.balance > 0 && <p className="text-xs text-warning">عليه سابقًا: {formatMoney(customer.balance)}</p>}
                  {customer.balance < 0 && (
                    <p className="text-xs font-semibold text-success">
                      له رصيد عندك: {formatMoney(-customer.balance)} — إذا اشترى بالآجل يُخصم الدين من رصيده تلقائيًا
                    </p>
                  )}
                </div>
                <IconButton label="تغيير العميل" onClick={() => setCustomer(null)}><X className="size-5" /></IconButton>
              </div>
            ) : (
              <div className="space-y-3">
                <Picker<CustomerListItem>
                  valueLabel={null}
                  placeholder="ابحث عن عميل مسجّل بالاسم أو الجوال"
                  title="اختيار عميل"
                  queryKey={offline ? 'pos-customers-offline' : 'pos-customers'}
                  search={async (q, signal) => offline
                    ? (snapshot ? searchCustomers(snapshot, q).map((c) => ({ ...c, isActive: true, isWalkIn: false })) : [])
                    : (await customersApi.list({ search: q, pageSize: 20, isActive: true }, signal)).items.filter((c) => !c.isWalkIn)}
                  getKey={(c) => c.id}
                  renderItem={(c) => (
                    <div className="flex items-center justify-between gap-2">
                      <div className="min-w-0"><p className="truncate font-semibold">{c.name}</p><p className="ltr text-xs text-muted">{c.phone ?? c.code}</p></div>
                      {c.balance > 0 && <span className="tabular shrink-0 text-sm text-danger">عليه {formatMoney(c.balance)}</span>}
                      {c.balance < 0 && <span className="tabular shrink-0 text-sm text-success">له {formatMoney(-c.balance)}</span>}
                    </div>
                  )}
                  onSelect={setCustomer}
                />
                <p className="text-center text-xs text-muted">أو عميل جديد</p>
                <div className="grid grid-cols-2 gap-2">
                  <Input aria-label="اسم العميل" placeholder="الاسم" value={newName} onChange={(e) => setNewName(e.target.value)} />
                  <Input aria-label="رقم الجوال" placeholder="رقم الجوال" type="tel" inputMode="tel" className="ltr" value={newPhone} onChange={(e) => setNewPhone(e.target.value)} />
                </div>
                {knownByPhone ? (
                  <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl bg-green-50 p-2.5 text-sm text-success">
                    <span>عميل مسجّل بهذا الرقم: <b>{knownByPhone.name}</b></span>
                    <Button size="sm" variant="secondary" onClick={() => { setCustomer(knownByPhone); setNewName(''); setNewPhone(''); setKnownByPhone(null); }}>اختياره</Button>
                  </div>
                ) : newName.trim() && newPhone.trim() && !offline && (
                  <Button size="sm" variant="secondary" loading={saveCustomer.isPending} onClick={() => saveCustomer.mutate()}>
                    <Save className="size-4" /> حفظ العميل
                  </Button>
                )}
                <p className="text-xs text-muted">إذا كان رقم الجوال مسجلًا من قبل تُضاف الفاتورة لنفس العميل. اتركهما فارغين للبيع كـ«زبون نقدي».</p>
              </div>
            )
          )}
        </section>

        {/* Discount */}
        {(canDiscount || agorot > 0) && (
          <section>
            <Field label="خصم على الفاتورة (₪)"
              hint={[agorot > 0 && `فيه أعشار الفاتورة (${formatMoney(agorot)}): اتركها لتُخصم، أو امسح الخصم لتبقى على الفاتورة`,
                canDiscount && maxDiscount && `الحد المسموح ${maxDiscount}% — الخصم الحالي ${discountPercent}%`].filter(Boolean).join(' · ') || undefined}>
              {(id, h) => <Input id={id} aria-describedby={h} inputMode="decimal" className="ltr" value={discount} invalid={overLimit && !mayExceed}
                onChange={(e) => { setDiscount(e.target.value); setError(undefined); }} />}
            </Field>
            {overLimit && (mayExceed ? (
              <p className="mt-2 rounded-lg bg-amber-50 p-2.5 text-xs leading-5 text-amber-800">
                الخصم ({discountPercent}%) أكبر من الحد المسموح ({maxDiscount}%). مسموح لك بصلاحيتك، ويُسجَّل في سجل التدقيق.
              </p>
            ) : (
              <p className="mt-2 rounded-lg bg-red-50 p-2.5 text-xs leading-5 text-danger">الخصم ({discountPercent}%) أكبر من الحد المسموح ({maxDiscount}%) — لن تُقبل الفاتورة.</p>
            ))}
          </section>
        )}

        {/* Products sold without a cost: a warning only, the sale goes on. */}
        {cart.lines.some((l) => l.noCost) && (
          <p className="rounded-xl bg-amber-50 p-3 text-sm leading-6 text-amber-800">
            <b>تنبيه:</b> تكلفة {cart.lines.filter((l) => l.noCost).map((l) => `«${l.name}»`).join('، ')} صفر (لم يُدخَل سعر الشراء).
            يكمل البيع عادي، لكن ربح هذه المنتجات لن يكون صحيحًا حتى يُدخَل سعر شرائها.
          </p>
        )}

        {quote && (
          <section className="grid grid-cols-[8rem_1fr] gap-3">
            <Field label="صالح لمدة (يوم)" hint={Number.isInteger(Number(validDays)) && validDays !== '' ? `حتى ${formatDate(addDays(Number(validDays)))}` : undefined}>
              {(id, h) => <Input id={id} aria-describedby={h} inputMode="numeric" className="ltr text-lg" value={validDays} onChange={(e) => setValidDays(e.target.value.replace(/[^0-9]/g, ''))} />}
            </Field>
            <Field label="ملاحظات على العرض (اختياري)">
              {(id) => <TextArea id={id} rows={2} value={quoteNotes} maxLength={500} onChange={(e) => setQuoteNotes(e.target.value)} />}
            </Field>
          </section>
        )}

        {/* Payment */}
        {!quote && <section>
          <h3 className="mb-2 text-sm font-semibold text-muted">الدفع</h3>
          {!split ? (
            <div className="space-y-3">
              <div className="grid grid-cols-3 gap-2" role="radiogroup" aria-label="الحساب المستلم">
                {accounts.map((a) => (
                  <button key={a.id} type="button" role="radio" aria-checked={fullAccount === String(a.id)} onClick={() => setFullAccount(String(a.id))}
                    className={cn('flex min-h-12 items-center justify-center gap-1.5 rounded-xl border px-2 text-sm font-semibold leading-tight',
                      fullAccount === String(a.id) ? 'border-brand-700 bg-brand-50 text-brand-800' : 'border-line')}>
                    <AccountLogo fileId={a.logoFileId} type={a.type} size="sm" />
                    <span>{a.name}</span>
                  </button>
                ))}
              </div>
              {fullAccountType === 'Cash' ? (
                <Field label="المبلغ المستلم من الزبون (لحساب الباقي)">
                  {(id) => <Input id={id} inputMode="decimal" className="ltr text-lg" placeholder={String(total)} value={tendered} onChange={(e) => setTendered(e.target.value)} />}
                </Field>
              ) : (
                <>
                  <Field label="رقم مرجع الحوالة / العملية">
                    {(id) => <Input id={id} className="ltr" value={fullRef} onChange={(e) => setFullRef(e.target.value)} />}
                  </Field>
                  <TransferNote pending={transfersPending} />
                </>
              )}
              <button type="button" onClick={() => { setSplit(true); setRows([{ key: crypto.randomUUID(), accountId: fullAccount, amount: '', reference: '' }]); }}
                className="h-10 text-sm font-semibold text-brand-700 underline">
                دفع جزئي (آجل) أو بأكثر من حساب
              </button>
            </div>
          ) : (
            <div className="space-y-2">
              {rows.map((r, i) => (
                <div key={r.key} className="rounded-xl border border-line p-3">
                  <div className="grid grid-cols-[1fr_7rem_auto] items-end gap-2">
                    <Select aria-label="الحساب" value={r.accountId} onChange={(e) => setRows((rs) => rs.map((x) => (x.key === r.key ? { ...x, accountId: e.target.value } : x)))}>
                      {accounts.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                    </Select>
                    <Input aria-label="المبلغ" inputMode="decimal" className="ltr" placeholder="0" value={r.amount}
                      onChange={(e) => setRows((rs) => rs.map((x) => (x.key === r.key ? { ...x, amount: e.target.value } : x)))} />
                    <IconButton label="حذف الدفعة" disabled={rows.length === 1 && i === 0} onClick={() => setRows((rs) => rs.filter((x) => x.key !== r.key))}>
                      <Trash2 className="size-5 text-danger" />
                    </IconButton>
                  </div>
                  {accounts.find((a) => String(a.id) === r.accountId)?.type !== 'Cash' && (
                    <>
                      <Input aria-label="رقم المرجع" placeholder="رقم مرجع الحوالة (اختياري)" className="ltr mt-2"
                        value={r.reference} onChange={(e) => setRows((rs) => rs.map((x) => (x.key === r.key ? { ...x, reference: e.target.value } : x)))} />
                      <div className="mt-2"><TransferNote pending={transfersPending} /></div>
                    </>
                  )}
                </div>
              ))}
              <div className="flex flex-wrap gap-2">
                <Button variant="secondary" size="sm" onClick={() => setRows((rs) => [...rs, { key: crypto.randomUUID(), accountId: cashId, amount: remaining > 0 ? String(remaining) : '', reference: '' }])}>
                  <Plus className="size-4" /> دفعة أخرى
                </Button>
                <Button variant="ghost" size="sm" onClick={() => setSplit(false)}>دفع كامل بحساب واحد</Button>
              </div>
              <p className="text-sm">
                المدفوع: <b className="tabular">{formatMoney(paid)}</b> — المتبقي على العميل:{' '}
                <b className={cn('tabular', remaining > 0 && 'text-danger')}>{formatMoney(Math.max(0, remaining))}</b>
              </p>
            </div>
          )}
        </section>}
        {/* Usually left as they are (a sale, today): side by side at the end. «عرض سعر» moves no stock and no money. */}
        <div className="grid grid-cols-2 items-start gap-3">
          {!editing && !cart.fromQuote && (
            <section className={cn('rounded-xl border p-3', quote ? 'border-brand-300 bg-brand-50' : 'border-line')}>
              <Checkbox checked={quote} disabled={offline} onChange={(v) => { onQuote?.(v); if (v) setMode('customer'); setError(undefined); }}
                label="عرض سعر (مش فاتورة)" />
              <p className="text-xs leading-5 text-muted">
                {offline ? 'عرض السعر يحتاج اتصالًا بالإنترنت.'
                  : quote ? 'لا يُخصم من المخزون ولا تُسجَّل فلوس ولا دين. تُحجز البضاعة للزبون حتى انتهاء صلاحية العرض، ويُطبع على A4.'
                  : 'علّمها لتحفظ الفاتورة كعرض سعر للزبون بدل البيع.'}
              </p>
            </section>
          )}
          {!quote && (
            <Field label="تاريخ الفاتورة والدفع"
              hint={saleDay !== usualDay ? `تُسجَّل الفاتورة والدفع والمخزون بتاريخ ${formatDate(`${saleDay}T12:00:00`)}`
                : editing && saleDay !== today ? 'تاريخ الفاتورة الأصلية — غيّره إذا كان غلط' : 'اليوم — غيّره إذا كان البيع في يوم سابق'}>
              {(id, h) => <Input id={id} aria-describedby={h} type="date" max={today} value={saleDay}
                className={cn(saleDay !== usualDay && 'border-amber-400! bg-amber-50!')}
                onChange={(e) => { onDate?.(e.target.value && e.target.value !== usualDay ? e.target.value : null); setError(undefined); }} />}
            </Field>
          )}
        </div>
      </div>
    </Sheet>
  );
}

/** Today + n days, as yyyy-mm-dd (local). */
function addDays(n: number) {
  const d = new Date();
  d.setDate(d.getDate() + n);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/** After «حفظ عرض السعر»: its number, print it (A4), share it, or open it. */
export function QuoteDoneSheet({ quote, onClose }: { quote: Quotation; onClose: () => void }) {
  const navigate = useNavigate();
  const settings = useStoreSettings();
  const share = async () => {
    const text = quotationText(quote, settings.data?.storeName);
    if (navigator.share) {
      try { await navigator.share({ title: `عرض سعر ${quote.number}`, text }); return; } catch { /* fall back */ }
    }
    window.open(`https://wa.me/?text=${encodeURIComponent(text)}`, '_blank', 'noopener');
  };
  const short = quote.lines.filter((l) => l.shortage > 0);
  return (
    <Sheet open onClose={onClose} title="تم حفظ عرض السعر"
      footer={
        <div className="space-y-2">
          <div className="grid grid-cols-2 gap-2">
            <Button variant="outline" size="lg" onClick={() => navigate(`/quotations/${quote.id}?print=1`)}><Printer className="size-5" /> طباعة</Button>
            <Button variant="outline" size="lg" onClick={() => void share()}><Share2 className="size-5" /> مشاركة</Button>
          </div>
          <Button block size="lg" onClick={onClose}><ShoppingCart className="size-5" /> بيع جديد</Button>
        </div>
      }>
      <div className="py-2 text-center">
        <FileText className="mx-auto size-14 text-brand-700" />
        <p className="mt-2 text-sm text-muted">رقم عرض السعر</p>
        <p className="ltr text-center text-xl font-bold">{quote.number}</p>
        <p className="mt-1">{quote.customerName} · <span className="ltr inline-block">{quote.customerPhone}</span></p>
        <p className="tabular mt-3 text-3xl font-bold">{formatMoney(quote.total)}</p>
        <p className="mt-2 text-sm text-muted">صالح حتى {formatDate(quote.validUntil)}</p>
        {short.length > 0 && (
          <p className="mt-3 rounded-xl bg-amber-50 p-3 text-sm text-amber-900">
            المتاح لا يكفي: {short.map((l) => `«${l.productName}» ناقص ${formatQuantity(l.shortage)} ${l.baseUnitName}`).join('، ')}
          </p>
        )}
      </div>
    </Sheet>
  );
}

/** The quote as text, to send on WhatsApp. */
export function quotationText(q: Quotation, storeName?: string) {
  return [
    storeName ?? 'معرض قويدر',
    `عرض سعر رقم ${q.number}`,
    `إلى: ${q.customerName}`,
    '',
    ...q.lines.map((l) => `• ${l.productName}: ${formatQuantity(l.quantity)} ${l.unitName} × ${formatMoney(l.unitPrice)} = ${formatMoney(l.lineTotal)}`),
    '',
    q.lineDiscountTotal + q.invoiceDiscount > 0 ? `الخصم: ${formatMoney(q.lineDiscountTotal + q.invoiceDiscount)}` : null,
    `الإجمالي: ${formatMoney(q.total)}`,
    `صالح حتى: ${formatDate(q.validUntil)}`,
    'هذا عرض سعر وليس فاتورة.',
  ].filter((x) => x != null).join('\n');
}

/** Every non-cash payment is recorded as a transfer; the store setting decides whether it waits for verification. */
function TransferNote({ pending }: { pending: boolean }) {
  return pending ? (
    <p className="rounded-lg bg-amber-50 p-2.5 text-xs leading-5 text-amber-800">
      تُسجَّل حوالة <b>بانتظار التحقق</b> وتبقى دينًا على العميل حتى تأكيدها من شاشة الحوالات — لذلك اكتب اسم العميل وجواله.
    </p>
  ) : (
    <p className="rounded-lg bg-brand-50 p-2.5 text-xs leading-5 text-brand-800">تُسجَّل الحوالة <b>مؤكدة</b> وتُحسب مدفوعة فورًا.</p>
  );
}

export function SaleDoneSheet({ sale, change, onClose }: { sale: Sale; change: number; onClose: () => void }) {
  const navigate = useNavigate();
  const settings = useStoreSettings();
  const text = [
    settings.data?.storeName ?? 'معرض قويدر',
    `فاتورة رقم ${sale.number}`,
    ...sale.lines.map((l) => `• ${l.productName} × ${l.quantity}${(l.unitFactor ?? 1) !== 1 ? ` ${l.unitName}` : ''} = ${formatMoney(l.lineTotal)}`),
    sale.invoiceDiscount > 0 ? `خصم: ${formatMoney(sale.invoiceDiscount)}` : null,
    `الإجمالي: ${formatMoney(sale.total)}`,
    sale.remaining > 0 ? `المتبقي: ${formatMoney(sale.remaining)}` : null,
    settings.data?.invoiceFooter ?? null,
  ].filter(Boolean).join('\n');

  const share = async () => {
    if (navigator.share) {
      try {
        await navigator.share({ title: `فاتورة ${sale.number}`, text });
        return;
      } catch {
        /* cancelled: fall through to WhatsApp */
      }
    }
    window.open(`https://wa.me/?text=${encodeURIComponent(text)}`, '_blank', 'noopener');
  };

  // id 0: kept on this device until the connection returns; it can be printed from «الفواتير» once sent.
  const queued = sale.id === 0;
  return (
    <Sheet open onClose={onClose} title={queued ? 'تم البيع — بدون إنترنت' : 'تم البيع'}
      footer={
        <div className="space-y-2">
          {queued ? (
            <Button block variant="outline" size="lg" onClick={() => void share()}><Share2 className="size-5" /> مشاركة</Button>
          ) : (
            <div className="grid grid-cols-2 gap-2">
              <Button variant="outline" size="lg" onClick={() => navigate(`/sales/${sale.id}?print=1`)}><Printer className="size-5" /> طباعة</Button>
              <Button variant="outline" size="lg" onClick={() => void share()}><Share2 className="size-5" /> مشاركة</Button>
            </div>
          )}
          <Button block size="lg" onClick={onClose}><ShoppingCart className="size-5" /> بيع جديد</Button>
        </div>
      }>
      <div className="py-2 text-center">
        <CheckCircle2 className="mx-auto size-14 text-success" />
        <p className="mt-2 text-sm text-muted">{queued ? 'رقم مؤقت' : 'رقم الفاتورة'}</p>
        <p className="ltr text-center text-xl font-bold">{sale.number}</p>
        <p className="tabular mt-3 text-3xl font-bold">{formatMoney(sale.total)}</p>
        {change > 0 && <p className="mt-2 rounded-xl bg-green-50 p-3 text-lg font-bold text-success">الباقي للزبون: {formatMoney(change)}</p>}
        {sale.remaining > 0 && <p className="mt-2 rounded-xl bg-amber-50 p-3 font-semibold text-amber-800">آجل على {sale.customerName}: {formatMoney(sale.remaining)}</p>}
        {queued && <p className="mt-3 rounded-xl bg-amber-50 p-3 text-sm text-amber-900">حُفظت الفاتورة على هذا الجهاز وتُرسل تلقائيًا عند عودة الإنترنت، فتأخذ رقمها النهائي ويمكن طباعتها من «الفواتير».</p>}
      </div>
    </Sheet>
  );
}
