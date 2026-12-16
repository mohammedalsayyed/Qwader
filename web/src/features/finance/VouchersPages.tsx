import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowRight, Ban, FileDown, HandCoins, Paperclip, Plus, Printer, ReceiptText, UserPlus } from 'lucide-react';
import { paymentsApi, receiptsApi, type PaymentPurpose, type ReceiptPurpose, type Voucher } from '@/api/finance';
import { ApiError } from '@/api/client';
import { customersApi, type CustomerListItem } from '@/api/sales';
import { suppliersApi, type SupplierListItem } from '@/api/stock';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { Button } from '@/components/ui/Button';
import { Field, Input, TextArea } from '@/components/ui/Field';
import { Badge, Card, EmptyState, ErrorState, PageHeader, Pagination, SearchInput, Spinner } from '@/components/ui/Feedback';
import { DateRangeFilter, resolveRange, type DateRangeValue } from '@/components/ui/DateRange';
import { InfoList, StickyActions } from '@/components/ui/Layout';
import { Picker } from '@/components/ui/Picker';
import { Sheet, enterSaves } from '@/components/ui/Sheet';
import { useConfirm } from '@/components/ui/Confirm';
import { useToast } from '@/components/ui/Toast';
import { AccountChips, AttachmentPicker, PrintableVoucher, PrivateFileThumb } from '@/components/finance/FinanceBits';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDateTime, formatMoney, localToday } from '@/lib/format';
import { usePrintActions } from '@/lib/printPdf';
import { useDebouncedValue, useIdempotencyKey, useUnsavedChangesWarning } from '@/lib/hooks';
import { parseNumber } from '@/lib/numbers';
import { useLookups, useStoreSettings } from '@/lib/queries';
import { amountInWords } from '@/lib/tafqeet';
import { OwnerChips } from './OwnerExpensesPage';
import { OffsetSheet, usePartyLink } from '@/features/parties/PartyLinkCard';

type Kind = 'receipt' | 'payment';
const KIND = {
  receipt: { title: 'سندات القبض', one: 'سند قبض', path: '/receipts', api: receiptsApi, icon: HandCoins, party: 'الدافع' },
  payment: { title: 'سندات الصرف', one: 'سند صرف', path: '/payments', api: paymentsApi, icon: ReceiptText, party: 'المستفيد' },
} as const;

// ------------------------------------------------------------------ list

export function VouchersPage({ kind }: { kind: Kind }) {
  const meta = KIND[kind];
  const { can } = useAuth();
  const navigate = useNavigate();
  const [search, setSearch] = useState('');
  const [range, setRange] = useState<DateRangeValue>({ preset: 'thisMonth', ...resolveRange('thisMonth') });
  const [page, setPage] = useState(1);
  const term = useDebouncedValue(search.trim());
  const query = useQuery({
    queryKey: [kind, { term, range, page }],
    queryFn: () => meta.api.list({ search: term, from: range.from, to: range.to, page, pageSize: 25, includeVoided: true }),
    placeholderData: keepPreviousData,
  });
  const total = query.data?.items.filter((v) => v.status === 'Posted').reduce((s, v) => s + v.amount, 0) ?? 0;

  return (
    <>
      <PageHeader title={meta.title} actions={<div className="hidden lg:flex">{can(P.VouchersCreate) && <Button onClick={() => navigate(`${meta.path}/new`)}><Plus className="size-5" /> {meta.one} جديد</Button>}</div>} />
      <div className="mb-3 space-y-3">
        <SearchInput value={search} onChange={(v) => { setSearch(v); setPage(1); }} placeholder={`رقم السند أو اسم ${meta.party} أو المرجع`} />
        <DateRangeFilter value={range} onChange={(r) => { setRange(r); setPage(1); }} />
      </div>
      {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> :
        query.data.items.length === 0 ? <EmptyState icon={<meta.icon className="size-10" />} title="لا توجد سندات في هذه الفترة" /> : (
          <>
            <p className="mb-2 text-sm text-muted">مجموع هذه الصفحة: <b className="tabular">{formatMoney(total)}</b></p>
            <ul className={cn('grid grid-cols-1 gap-2 md:grid-cols-2', query.isPlaceholderData && 'opacity-60')}>
              {query.data.items.map((v) => (
                <li key={v.id}>
                  <Link to={`${meta.path}/${v.id}`} className="block rounded-card border border-line bg-surface p-4 hover:border-brand-200">
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0">
                        <p className="truncate font-semibold">{v.partyName}{v.attachmentFileId && <Paperclip className="ms-1 inline size-4 text-muted" />}</p>
                        <p className="text-xs text-muted"><span className="ltr inline-block">{v.number}</span> · {formatDateTime(v.date)}</p>
                        <p className="text-xs text-muted">{v.expenseCategoryName ?? v.purposeName} · {v.accountName}</p>
                      </div>
                      <span className={cn('tabular shrink-0 text-lg font-bold', v.status === 'Voided' && 'text-muted line-through')}>{formatMoney(v.amount)}</span>
                    </div>
                    {v.status === 'Voided' && <div className="mt-1"><Badge tone="danger">ملغى</Badge></div>}
                  </Link>
                </li>
              ))}
            </ul>
            <Pagination page={query.data.page} totalPages={query.data.totalPages} totalCount={query.data.totalCount} pageSize={25} onChange={setPage} />
          </>
        )}
      {can(P.VouchersCreate) && (
        <Button size="lg" onClick={() => navigate(`${meta.path}/new`)} className="fixed bottom-fab end-4 z-30 rounded-full shadow-lg lg:hidden">
          <Plus className="size-5" /> {meta.one} جديد
        </Button>
      )}
    </>
  );
}

// ------------------------------------------------------------------ create

export function NewVoucherPage({ kind }: { kind: Kind }) {
  const meta = KIND[kind];
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { can } = useAuth();
  const toast = useToast();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const lookups = useLookups();
  // The business owners (settings): «إضافة رأس مال» / «مسحوبات شخصية» are one of theirs.
  const owners = useStoreSettings().data?.owners ?? [];
  const [key] = useIdempotencyKey();
  const presetCustomer = params.get('customerId') ? Number(params.get('customerId')) : undefined;
  const presetSupplier = params.get('supplierId') ? Number(params.get('supplierId')) : undefined;

  // «deposit» (receipts only): a customer's advance — any amount, it becomes their credit.
  // «owner»: the store's owner — capital added (receipt) or a personal withdrawal (payment), not income or an expense.
  const [purpose, setPurpose] = useState<'party' | 'other' | 'deposit' | 'owner'>('party');
  const [customer, setCustomer] = useState<CustomerListItem | null>(null);
  const [supplier, setSupplier] = useState<SupplierListItem | null>(null);
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [amount, setAmount] = useState('');
  // The day the money came in (every receipt), was paid to a supplier, or the owner took it («مسحوبات شخصية»); today by default.
  const [date, setDate] = useState(localToday());
  // A supplier payment ahead of the goods (they have not arrived): may be more than is owed.
  const [advance, setAdvance] = useState(params.get('advance') === '1');
  const supplierAdvance = kind === 'payment' && purpose === 'party' && advance;
  const datable = kind === 'receipt' || purpose === 'owner' || purpose === 'party';
  const [accountId, setAccountId] = useState<number | null>(null);
  const [reference, setReference] = useState('');
  const [notes, setNotes] = useState('');
  const [attachment, setAttachment] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  useUnsavedChangesWarning(amount !== '');
  // A message about the form goes away as soon as the user changes what it was about.
  useEffect(() => setErrors({}), [purpose, customer, supplier, name, phone, amount, accountId, reference]);

  // Preselect the customer/supplier when opened from their page.
  useQuery({
    queryKey: ['voucher-preset', presetCustomer, presetSupplier],
    enabled: !!(presetCustomer || presetSupplier),
    queryFn: async () => {
      if (presetCustomer) {
        const c = await customersApi.get(presetCustomer);
        setCustomer(c);
        if (c.balance > 0) setAmount(String(c.balance));
      } else if (presetSupplier) {
        const s = await suppliersApi.get(presetSupplier);
        setSupplier(s);
      }
      return true;
    },
  });

  const party = kind === 'receipt' ? customer : supplier;
  const partyBalance = party?.balance ?? 0;
  const accounts = lookups.data?.accounts ?? [];

  const save = useMutation({
    mutationFn: (confirmDuplicate: boolean) => {
      const base = {
        idempotencyKey: key, amount: parseNumber(amount)!, financialAccountId: accountId!, reference: reference.trim() || null,
        notes: notes.trim() || null, attachmentFileId: attachment, confirmDuplicate,
        date: datable ? date : null,
      };
      return kind === 'receipt'
        ? receiptsApi.create({ ...base,
          purpose: (purpose === 'party' ? 'DebtCollection' : purpose === 'deposit' ? 'CustomerDeposit' : purpose === 'owner' ? 'CapitalContribution' : 'OtherIncome') as ReceiptPurpose,
          customerId: purpose === 'party' || purpose === 'deposit' ? customer?.id : null,
          payerName: purpose === 'other' ? name.trim() : purpose === 'owner' ? name.trim() || 'صاحب المال' : null, payerPhone: phone.trim() || null })
        : paymentsApi.create({ ...base, purpose: (purpose === 'party' ? 'SupplierPayment' : purpose === 'owner' ? 'OwnerWithdrawal' : 'Other') as PaymentPurpose,
          supplierId: purpose === 'party' ? supplier?.id : null, advance: supplierAdvance,
          beneficiaryName: purpose === 'other' ? name.trim() : purpose === 'owner' ? name.trim() || 'صاحب المال' : null });
    },
    onSuccess: (v) => {
      for (const k of [kind, 'accounts', 'customers', 'customer', 'suppliers', 'supplier', 'sales-summary']) void queryClient.invalidateQueries({ queryKey: [k] });
      toast.success(`تم حفظ ${meta.one} ${v.number}`);
      navigate(`${meta.path}/${v.id}`, { replace: true });
    },
    onError: async (e) => {
      // Same payer, amount and account a few minutes ago: ask before recording what may be a double entry.
      if (e instanceof ApiError && e.status === 409) {
        if (await confirm({ title: 'سند مشابه مسجّل', message: e.message, confirmLabel: 'نعم، دفعة جديدة' })) save.mutate(true);
        return;
      }
      setErrors({ form: errorMessage(e) });
    },
  });

  const submit = () => {
    const e: Record<string, string> = {};
    if ((purpose === 'party' || purpose === 'deposit') && !party) e.party = kind === 'receipt' ? 'اختر العميل' : 'اختر المورد';
    if (purpose === 'other' && !name.trim()) e.name = `اسم ${meta.party} مطلوب`;
    if (purpose === 'owner' && owners.length > 0 && !owners.includes(name)) e.owner = 'اختر صاحب العمل';
    const n = parseNumber(amount);
    if (!n || Number.isNaN(n) || n <= 0) e.amount = 'أدخل مبلغًا صحيحًا';
    else if (purpose === 'party' && party && !supplierAdvance && n > partyBalance + 0.009)
      e.amount = partyBalance > 0 ? `المبلغ أكبر من ${kind === 'receipt' ? 'دين العميل' : 'المستحق للمورد'} (${formatMoney(partyBalance)})` : 'لا يوجد رصيد مستحق';
    if (!accountId) e.account = 'اختر الحساب';
    setErrors(e);
    if (Object.keys(e).length === 0) save.mutate(false);
  };

  const n = parseNumber(amount);

  return (
    <div className="mx-auto max-w-2xl space-y-4 pb-[calc(4rem+env(safe-area-inset-bottom))] lg:pb-0"
      onKeyDown={(e) => { enterSaves(e, e.currentTarget, e.currentTarget); }}>
      <button type="button" onClick={() => navigate(-1)} className="flex h-10 items-center gap-1 text-sm text-muted"><ArrowRight className="size-4" /> رجوع</button>
      <PageHeader title={`${meta.one} جديد`} />

      <Card className="space-y-4 p-5">
        <div className={cn('grid rounded-xl bg-black/5 p-1', kind === 'receipt' ? 'grid-cols-2 sm:grid-cols-4' : 'grid-cols-3')}>
          {(kind === 'receipt' ? (['party', 'deposit', 'other', 'owner'] as const) : (['party', 'other', 'owner'] as const)).map((p) => (
            <button key={p} type="button" aria-pressed={purpose === p} onClick={() => setPurpose(p)}
              className={cn('min-h-10 rounded-lg px-1 text-sm font-semibold leading-tight', purpose === p ? 'bg-surface shadow-sm' : 'text-muted')}>
              {p === 'party' ? (kind === 'receipt' ? 'تحصيل دين من عميل' : 'دفعة لمورد') : p === 'deposit' ? 'دفعة مقدمة / رصيد للعميل'
                : p === 'owner' ? (kind === 'receipt' ? 'إضافة رأس مال' : 'مسحوبات شخصية') : kind === 'receipt' ? 'إيراد آخر' : 'صرف آخر'}
            </button>
          ))}
        </div>
        {purpose === 'deposit' && (
          <p className="rounded-xl bg-brand-50 p-3 text-sm leading-6">
            مال يتركه العميل عندك (باقٍ لم يأخذه، أو دفعة على طلبية): يدخل الحساب، ويصبح <b>رصيدًا له («له»)</b> يُخصم تلقائيًا من مشترياته الآجلة القادمة،
            أو تعيده له من صفحته («إعادة رصيد»). إن كان عليه دين يُسدَّد منه أولًا.
          </p>
        )}

        {purpose === 'owner' && (
          <>
            <p className="rounded-xl bg-brand-50 p-3 text-sm leading-6">
              {kind === 'receipt'
                ? <>مال يضعه <b>صاحب المعرض</b> في المعرض: يزيد <b>رأس المال</b> في الميزانية العمومية — ليس إيرادًا ولا ربحًا.</>
                : <>مال يأخذه <b>صاحب المعرض</b> لنفسه: يُخصم من <b>حقوق الملكية</b> في الميزانية العمومية — ليس مصروفًا ولا يُنقص الربح.</>}
            </p>
            {owners.length > 0 ? (
              <OwnerChips owners={owners} value={name || null} onChange={setName} error={errors.owner} />
            ) : (
              <Field label="الاسم" hint="اتركه فارغًا ليُكتب «صاحب المال»">
                {(id, d) => <Input id={id} aria-describedby={d} value={name} placeholder="صاحب المال" onChange={(e) => setName(e.target.value)} />}
              </Field>
            )}
          </>
        )}
        {purpose === 'owner' ? null : purpose !== 'other' ? (
          kind === 'receipt' ? (
            <Field label="العميل" required error={errors.party}>
              {(id) => (
                <Picker<CustomerListItem> id={id} invalid={!!errors.party} valueLabel={customer ? customer.name : null} placeholder="ابحث بالاسم أو الجوال" title="اختيار العميل"
                  queryKey={purpose === 'deposit' ? 'deposit-customers' : 'receipt-customers'} search={async (q, signal) => (await customersApi.list({ search: q, pageSize: 20, withBalance: purpose !== 'deposit', excludeWalkIn: true }, signal)).items}
                  getKey={(c) => c.id} renderItem={(c) => <span className="flex justify-between gap-2"><span>{c.name} <span className="ltr text-xs text-muted">{c.phone}</span></span><BalanceTag balance={c.balance} /></span>}
                  onSelect={(c) => { setCustomer(c); if (!amount && purpose === 'party') setAmount(String(c.balance)); }} onClear={() => setCustomer(null)} />
              )}
            </Field>
          ) : (
            <Field label="المورد" required error={errors.party}>
              {(id) => (
                <Picker<SupplierListItem> id={id} invalid={!!errors.party} valueLabel={supplier ? supplier.name : null} placeholder="ابحث باسم المورد" title="اختيار المورد"
                  queryKey="payment-suppliers" search={async (q, signal) => (await suppliersApi.list({ search: q, pageSize: 20, withBalance: true }, signal)).items}
                  getKey={(s) => s.id} renderItem={(s) => <span className="flex justify-between gap-2"><span>{s.name}</span><span className="tabular text-danger">{formatMoney(s.balance)}</span></span>}
                  onSelect={setSupplier} onClear={() => setSupplier(null)} />
              )}
            </Field>
          )
        ) : (
          <div className="grid grid-cols-2 gap-3">
            <Field label={`اسم ${meta.party}`} required error={errors.name}>{(id) => <Input id={id} value={name} invalid={!!errors.name} onChange={(e) => setName(e.target.value)} />}</Field>
            {kind === 'receipt' && <Field label="الجوال">{(id) => <Input id={id} type="tel" inputMode="tel" className="ltr" value={phone} onChange={(e) => setPhone(e.target.value)} />}</Field>}
          </div>
        )}
        {purpose === 'deposit' && !customer && (
          <NewCustomerInline onCreated={(c) => { setCustomer(c); setErrors((e) => ({ ...e, party: '' })); }} />
        )}
        {purpose === 'deposit' && customer && (
          <p className="rounded-xl bg-canvas p-3 text-sm">رصيد العميل الآن: <BalanceTag balance={customer.balance} /></p>
        )}
        {purpose === 'party' && party && (
          <p className="rounded-xl bg-canvas p-3 text-sm">
            {kind === 'receipt' ? 'الدين الحالي على العميل' : partyBalance >= 0 ? 'المستحق للمورد (علينا)' : 'لنا عنده (دفعنا مقدمًا)'}: <b className="tabular">{formatMoney(Math.abs(partyBalance))}</b>
            {partyBalance > 0 && !supplierAdvance && <button type="button" className="ms-2 font-semibold text-brand-700 underline" onClick={() => setAmount(String(partyBalance))}>المبلغ كاملًا</button>}
          </p>
        )}
        {kind === 'payment' && purpose === 'party' && supplier && can(P.PartiesOffset) && (
          <OffsetSuggestion supplierId={supplier.id} onDone={async () => setSupplier(await suppliersApi.get(supplier.id))} />
        )}
        {kind === 'payment' && purpose === 'party' && supplier && (
          <label className="flex items-start gap-2 rounded-xl border border-line p-3 text-sm">
            <input type="checkbox" className="mt-1 size-4" checked={advance} onChange={(e) => setAdvance(e.target.checked)} />
            <span><b>دفعة مقدمة</b> — البضاعة لم تصل بعد: يُقبل مبلغ أكبر من المستحق، ويبقى الزائد «لنا عنده» حتى تصل البضاعة وتُسجَّل فاتورتها.</span>
          </label>
        )}

        <div className={cn('grid gap-3', datable && 'grid-cols-[1fr_auto]')}>
          <Field label="المبلغ (₪)" required error={errors.amount} hint={n && !Number.isNaN(n) ? amountInWords(n) : undefined}>
            {(id, h) => <Input id={id} aria-describedby={h} inputMode="decimal" className="ltr text-lg" invalid={!!errors.amount} value={amount} onChange={(e) => setAmount(e.target.value)} />}
          </Field>
          {datable && (
            <Field label="التاريخ" className="w-40">
              {(id) => <Input id={id} type="date" max={localToday()} value={date} onChange={(e) => setDate(e.target.value || localToday())} />}
            </Field>
          )}
        </div>
        <AccountChips label={kind === 'receipt' ? 'الحساب المستلم' : 'يُدفع من حساب'} accounts={accounts} value={accountId} onChange={setAccountId} error={errors.account} />
        <div className="grid grid-cols-2 gap-3">
          <Field label="المرجع" hint="رقم حوالة/شيك">{(id, h) => <Input id={id} aria-describedby={h} className="ltr" value={reference} onChange={(e) => setReference(e.target.value)} />}</Field>
          <Field label="البيان / الملاحظات">{(id) => <Input id={id} value={notes} onChange={(e) => setNotes(e.target.value)} />}</Field>
        </div>
        <AttachmentPicker label="مرفق (اختياري)" purpose="VoucherAttachment" value={attachment} onChange={setAttachment} />
      </Card>

      <StickyActions>
        {/* Beside the button that was pressed, so it is seen without scrolling up. */}
        {(errors.form ?? Object.values(errors)[0]) && (
          <p role="alert" className="mb-2 rounded-xl bg-red-50 p-3 text-sm text-danger">{errors.form ?? Object.values(errors)[0]}</p>
        )}
        <Button block size="lg" loading={save.isPending} onClick={submit}>حفظ {meta.one}</Button>
      </StickyActions>
    </div>
  );
}

// ------------------------------------------------------------------ detail

export function VoucherDetailPage({ kind }: { kind: Kind }) {
  const meta = KIND[kind];
  const id = Number(useParams().id);
  const { can } = useAuth();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const settings = useStoreSettings();
  const [voiding, setVoiding] = useState(false);
  const [reason, setReason] = useState('');
  const query = useQuery({ queryKey: [kind, 'one', id], queryFn: () => meta.api.get(id) });
  const printing = usePrintActions();
  const voidIt = useMutation({
    mutationFn: () => meta.api.void(id, reason.trim()),
    onSuccess: (v: Voucher) => {
      queryClient.setQueryData([kind, 'one', id], v);
      for (const k of [kind, 'accounts', 'customers', 'customer', 'suppliers', 'supplier']) void queryClient.invalidateQueries({ queryKey: [k] });
      toast.success('تم إلغاء السند وعكس أثره');
      setVoiding(false);
    },
    onError: (e) => toast.error(errorMessage(e)),
  });

  if (query.isPending) return <Spinner />;
  if (query.isError) return <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} />;
  const v = query.data;
  const canVoid = can(P.VouchersVoid) && v.status === 'Posted' && !v.incomingTransferId && v.purpose !== 'Expense' && v.purpose !== 'EmployeeAdvance';

  return (
    <div className="mx-auto max-w-2xl">
      <div className="space-y-4 print:hidden">
        <button type="button" onClick={() => navigate(meta.path)} className="flex h-10 items-center gap-1 text-sm text-muted"><ArrowRight className="size-4" /> {meta.title}</button>
        <div className="flex items-start justify-between gap-2">
          <div>
            <p className="text-sm text-muted">{meta.one}</p>
            <h1 className="ltr text-xl font-bold">{v.number}</h1>
          </div>
          {v.status === 'Voided' ? <Badge tone="danger">ملغى</Badge> : <Badge tone="success">معتمد</Badge>}
        </div>
        {v.status === 'Voided' && <p className="rounded-xl bg-red-50 p-3 text-sm text-danger">أُلغي في {formatDateTime(v.voidedAt)} — {v.voidReason}</p>}
        <Card className="p-5 text-center">
          <p className="tabular text-3xl font-bold">{formatMoney(v.amount)}</p>
          <p className="mt-1 text-sm text-muted">{amountInWords(v.amount)}</p>
        </Card>
        <Card className="px-4">
          <InfoList items={[
            { label: meta.party, value: v.customerId ? <Link to={`/customers/${v.customerId}`} className="text-brand-700 underline">{v.partyName}</Link> : v.supplierId ? <Link to={`/suppliers/${v.supplierId}`} className="text-brand-700 underline">{v.partyName}</Link> : v.partyName },
            v.partyPhone && { label: 'الجوال', value: <span className="ltr">{v.partyPhone}</span> },
            { label: 'النوع', value: v.expenseCategoryName ? `مصروف — ${v.expenseCategoryName}` : v.purposeName },
            { label: kind === 'receipt' ? 'الحساب المستلم' : 'دُفع من', value: v.accountName },
            v.reference && { label: 'المرجع', value: <span className="ltr">{v.reference}</span> },
            v.notes && { label: 'البيان', value: v.notes },
            { label: 'التاريخ', value: formatDateTime(v.date) },
            { label: 'المستخدم', value: v.createdByName },
            !!v.saleInvoiceId && { label: 'الفاتورة', value: <Link to={`/sales/${v.saleInvoiceId}`} className="text-brand-700 underline">عرض الفاتورة</Link> },
          ]} />
        </Card>
        {v.attachmentFileId && <PrivateFileThumb fileId={v.attachmentFileId} large />}
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" onClick={() => printing.print(`${kind === 'receipt' ? 'سند قبض' : 'سند صرف'} ${v.number}`)}><Printer className="size-4" /> طباعة</Button>
          <Button variant="outline" onClick={() => printing.pdf(`${kind === 'receipt' ? 'سند قبض' : 'سند صرف'} ${v.number}`)}><FileDown className="size-4" /> PDF</Button>
          {canVoid && <Button variant="outline" onClick={() => setVoiding(true)}><Ban className="size-4 text-danger" /> إلغاء السند</Button>}
        </div>
      </div>
      <PrintableVoucher kind={kind} voucher={v} store={settings.data} />
      {voiding && (
        <Sheet open onClose={() => setVoiding(false)} title={`إلغاء ${v.number}`}
          footer={<Button block size="lg" variant="danger" loading={voidIt.isPending} disabled={!reason.trim()} onClick={() => voidIt.mutate()}>تأكيد الإلغاء</Button>}>
          <div className="space-y-3">
            <p className="text-sm leading-6 text-muted">سيُعكس أثر السند على الحساب{v.customerId ? ' ودين العميل' : v.supplierId ? ' والمستحق للمورد' : ''}، ويبقى ظاهرًا بحالة «ملغى».</p>
            <Field label="سبب الإلغاء" required>{(id) => <TextArea id={id} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />}</Field>
          </div>
        </Sheet>
      )}
    </div>
  );
}

/** A customer's balance in words: «عليه» what they owe (red), «له» what the store owes them (green), or nothing. */
function BalanceTag({ balance }: { balance: number }) {
  if (balance > 0.004) return <span className="tabular shrink-0 font-semibold text-danger">عليه {formatMoney(balance)}</span>;
  if (balance < -0.004) return <span className="tabular shrink-0 font-semibold text-success">له {formatMoney(-balance)}</span>;
  return <span className="tabular shrink-0 text-muted">{formatMoney(0)}</span>;
}

/**
 * A customer not yet registered, added from the voucher: name and phone. A phone already registered brings that customer's
 * name and offers to pick them instead of adding a second one.
 */
function NewCustomerInline({ onCreated }: { onCreated: (c: CustomerListItem) => void }) {
  const queryClient = useQueryClient();
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [known, setKnown] = useState<CustomerListItem | null>(null);
  const [error, setError] = useState<string>();
  const typed = useDebouncedValue(phone.replace(/\D/g, ''), 300);
  useEffect(() => {
    setKnown(null);
    if (typed.length < 9) return;
    let stale = false;
    const same = (p: string | null | undefined) => !!p && p.replace(/\D/g, '').replace(/^0+/, '') === typed.replace(/^0+/, '');
    customersApi.list({ search: typed, pageSize: 10, isActive: true })
      .then((r) => {
        const match = r.items.find((c) => !c.isWalkIn && same(c.phone));
        if (stale || !match) return;
        setKnown(match);
        setName(match.name);
      })
      .catch(() => undefined);
    return () => { stale = true; };
  }, [typed]);
  const save = useMutation({
    mutationFn: () => customersApi.create({ name: name.trim(), phone: phone.trim() || null, isActive: true }),
    onSuccess: (c) => {
      void queryClient.invalidateQueries({ queryKey: ['customers'] });
      onCreated({ id: c.id, code: c.code, name: c.name, phone: c.phone, balance: c.balance, isActive: true, isWalkIn: false });
    },
    onError: (e) => setError(errorMessage(e)),
  });
  return (
    <div className="space-y-2 rounded-xl border border-dashed border-line p-3">
      <p className="text-sm font-medium">أو عميل جديد</p>
      <div className="grid grid-cols-2 gap-2">
        <Input aria-label="اسم العميل الجديد" placeholder="الاسم" value={name} onChange={(e) => { setName(e.target.value); setError(undefined); }} />
        <Input aria-label="جوال العميل الجديد" placeholder="رقم الجوال" type="tel" inputMode="tel" className="ltr" value={phone}
          onChange={(e) => { setPhone(e.target.value); setError(undefined); }} />
      </div>
      {error && <p role="alert" className="text-sm text-danger">{error}</p>}
      {known ? (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg bg-green-50 p-2 text-sm text-success">
          <span>عميل مسجّل بهذا الرقم: <b>{known.name}</b></span>
          <Button size="sm" variant="secondary" onClick={() => onCreated(known)}>اختياره</Button>
        </div>
      ) : (
        <Button size="sm" variant="secondary" disabled={!name.trim() || !phone.trim()} loading={save.isPending} onClick={() => save.mutate()}>
          <UserPlus className="size-4" /> حفظ العميل واختياره
        </Button>
      )}
    </div>
  );
}

/**
 * Paying a supplier who is also a customer and owes the store: «عليه X كعميل — بدك تعمل مقاصة؟». The offset cancels the smaller of the
 * two without money; what is left owed to the supplier is then paid as usual.
 */
function OffsetSuggestion({ supplierId, onDone }: { supplierId: number; onDone: () => void }) {
  const link = usePartyLink('supplier', supplierId).data;
  const [open, setOpen] = useState(false);
  if (!link || link.customerId == null || link.offsetMax <= 0.004) return null;
  return (
    <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-amber-300 bg-amber-50 p-3 text-sm">
      <span>«{link.customerName}» <b>عليه {formatMoney(link.customerBalance)} كعميل</b>. بدك تعمل مقاصة ({formatMoney(link.offsetMax)}) قبل الدفع؟</span>
      <Button size="sm" variant="secondary" onClick={() => setOpen(true)}>مقاصة</Button>
      {open && <OffsetSheet link={link} onClose={() => setOpen(false)} onDone={onDone} />}
    </div>
  );
}
