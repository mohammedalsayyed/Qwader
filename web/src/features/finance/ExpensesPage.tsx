import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, Paperclip, Pencil, Plus, Settings2, Wallet } from 'lucide-react';
import { expensesApi, type ExpenseItem } from '@/api/finance';
import { Button } from '@/components/ui/Button';
import { Field, Input, Select, Switch, TextArea } from '@/components/ui/Field';
import { Badge, EmptyState, ErrorState, PageHeader, Pagination, Spinner } from '@/components/ui/Feedback';
import { DateRangeFilter, resolveRange, type DateRangeValue } from '@/components/ui/DateRange';
import { Stat } from '@/components/ui/Layout';
import { Sheet } from '@/components/ui/Sheet';
import { useToast } from '@/components/ui/Toast';
import { AccountChips, AttachmentPicker } from '@/components/finance/FinanceBits';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatMoney, localDay, localToday } from '@/lib/format';
import { useIdempotencyKey } from '@/lib/hooks';
import { parseNumber } from '@/lib/numbers';
import { useLookups } from '@/lib/queries';
import { defaultPicked, expenseFilter, kindsOf, PAGE_TITLES, type ExpensePageKind } from './expenseKinds';

/**
 * «المصروفات»: every kind but the rent and the maintenance as it opens (several kinds can be ticked); with `kind`, the menu's
 * «مصروفات الإيجار» / «مصروفات الصيانة»: that kind only (all the store's kinds named so).
 */
export function ExpensesPage({ kind }: { kind?: ExpensePageKind }) {
  const [params, setParams] = useSearchParams();
  const lookups = useLookups();
  const [range, setRange] = useState<DateRangeValue>({ preset: 'thisMonth', ...resolveRange('thisMonth') });
  const categories = lookups.data?.expenseCategories ?? [];
  const shownKinds = kindsOf(kind, categories);
  // Null until the user ticks something: the page's own default, also once the kinds have loaded.
  const [ticked, setTicked] = useState<number[] | null>(null);
  const picked = ticked ?? defaultPicked(kind, categories);
  const filter = expenseFilter(kind, categories, picked);
  const [page, setPage] = useState(1);
  const [voiding, setVoiding] = useState<ExpenseItem | null>(null);
  const [editing, setEditing] = useState<ExpenseItem | null>(null);
  const [managing, setManaging] = useState(false);
  const creating = params.get('new') === '1';
  const setCreating = (open: boolean) => setParams(open ? { new: '1' } : {}, { replace: true });

  const query = useQuery({
    queryKey: ['expenses', { range, filter, page }],
    queryFn: () => expensesApi.list({ from: range.from, to: range.to, ...filter, page, pageSize: 25, includeVoided: true }),
    enabled: !!lookups.data && shownKinds.length > 0,
    placeholderData: keepPreviousData,
  });
  const total = query.data?.items.filter((e) => e.status === 'Posted').reduce((s, e) => s + e.amount, 0) ?? 0;

  return (
    <>
      <PageHeader title={kind ? PAGE_TITLES[kind] : 'المصروفات'} actions={<div className="flex gap-2"><Button variant="outline" onClick={() => setManaging(true)}><Settings2 className="size-4" /> الأنواع</Button><span className="hidden lg:block"><Button onClick={() => setCreating(true)}><Plus className="size-5" /> مصروف جديد</Button></span></div>} />
      <div className="mb-3 space-y-3">
        <DateRangeFilter value={range} onChange={(r) => { setRange(r); setPage(1); }} />
        {/* A page of one kind needs no choice; «المصروفات», and a kind with several names, do. */}
        {(!kind || shownKinds.length > 1) && (
          <KindPicker kinds={shownKinds} picked={picked} pageDefault={kind ? null : defaultPicked(kind, categories)}
            onChange={(ids) => { setTicked(ids); setPage(1); }} />
        )}
      </div>
      {query.data && <div className="mb-3"><Stat label="مجموع المصروفات المعروضة" value={formatMoney(total)} /></div>}
      {lookups.isPending ? <Spinner />
        : kind && shownKinds.length === 0 ? (
          <EmptyState icon={<Wallet className="size-10" />} title={`لا يوجد نوع مصروف باسم «${kind === 'rent' ? 'إيجار' : 'صيانة'}»`}
            description="أضفه من «الأنواع» في هذه الصفحة، ثم سجّل المصروف عليه." />
        )
        : picked.length === 0 ? <EmptyState icon={<Wallet className="size-10" />} title="اختر نوعًا واحدًا على الأقل" />
        : query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> :
        query.data.items.length === 0 ? <EmptyState icon={<Wallet className="size-10" />} title="لا توجد مصروفات في هذه الفترة" /> : (
          <>
            <ul className={cn('divide-y divide-line rounded-card border border-line bg-surface', query.isPlaceholderData && 'opacity-60')}>
              {query.data.items.map((e) => (
                <li key={e.id} className="flex items-start justify-between gap-3 p-3">
                  <div className="min-w-0">
                    <p className="font-semibold">{e.categoryName}{e.attachmentFileId && <Paperclip className="ms-1 inline size-4 text-muted" />}</p>
                    <p className="text-sm">{e.description}</p>
                    {(e.purchaseInvoiceId || e.saleInvoiceId) && (
                      <Link to={e.purchaseInvoiceId ? `/purchases/${e.purchaseInvoiceId}` : `/sales/${e.saleInvoiceId}`} className="text-xs text-brand-700 underline">
                        على {e.purchaseInvoiceId ? 'فاتورة الشراء' : 'فاتورة البيع'} <span className="ltr inline-block">{e.purchaseInvoiceNumber ?? e.saleInvoiceNumber}</span>
                      </Link>
                    )}
                    <p className="text-xs text-muted">
                      {formatDate(e.date)} · {e.accountName} · <Link to={`/payments/${e.paymentVoucherId}`} className="ltr inline-block text-brand-700 underline">{e.paymentVoucherNumber}</Link>
                    </p>
                    {e.status === 'Voided' && <p className="text-xs text-muted"><Badge tone="danger">ملغى</Badge> {e.voidReason}</p>}
                  </div>
                  <div className="flex shrink-0 flex-col items-end gap-1">
                    <span className={cn('tabular font-bold', e.status === 'Voided' && 'text-muted line-through')}>{formatMoney(e.amount)}</span>
                    {e.status === 'Posted' && (
                      <div className="flex gap-4">
                        <button type="button" onClick={() => setEditing(e)} className="flex h-9 items-center gap-1 text-xs font-semibold text-brand-700"><Pencil className="size-3.5" /> تعديل</button>
                        <button type="button" onClick={() => setVoiding(e)} className="flex h-9 items-center gap-1 text-xs text-danger"><Ban className="size-3.5" /> إلغاء</button>
                      </div>
                    )}
                  </div>
                </li>
              ))}
            </ul>
            <Pagination page={query.data.page} totalPages={query.data.totalPages} totalCount={query.data.totalCount} pageSize={25} onChange={setPage} />
          </>
        )}
      <Button size="lg" onClick={() => setCreating(true)} className="fixed bottom-fab end-4 z-30 rounded-full shadow-lg lg:hidden">
        <Plus className="size-5" /> مصروف جديد
      </Button>
      {creating && <NewExpenseSheet defaultCategoryId={kind ? shownKinds[0]?.id : undefined} onClose={() => setCreating(false)} />}
      {editing && <NewExpenseSheet expense={editing} onClose={() => setEditing(null)} />}
      {voiding && <VoidExpenseSheet expense={voiding} onClose={() => setVoiding(null)} />}
      {managing && <CategoriesSheet onClose={() => setManaging(false)} />}
    </>
  );
}

/**
 * Several kinds at once: each chip turns its kind on or off. «الكل» ticks them all; on «المصروفات», «بدون الإيجار والصيانة»
 * goes back to how the page opens.
 */
function KindPicker({ kinds, picked, pageDefault, onChange }: {
  kinds: { id: number; name: string }[]; picked: number[]; pageDefault: number[] | null; onChange: (ids: number[]) => void;
}) {
  const set = new Set(picked);
  const all = kinds.every((c) => set.has(c.id));
  const atDefault = !!pageDefault && pageDefault.length === picked.length && pageDefault.every((id) => set.has(id));
  const chip = (label: string, on: boolean, onClick: () => void, key: string | number) => (
    <button key={key} type="button" aria-pressed={on} onClick={onClick}
      className={cn('h-10 shrink-0 rounded-full border px-4 text-sm font-medium transition',
        on ? 'border-brand-700 bg-brand-700 text-white' : 'border-line bg-surface text-ink')}>
      {label}
    </button>
  );
  return (
    <div className="space-y-1">
      <div role="group" aria-label="أنواع المصروفات" className="-mx-4 flex gap-2 overflow-x-auto px-4 pb-1 [scrollbar-width:none] lg:flex-wrap">
        {chip('الكل', all, () => onChange(all ? [] : kinds.map((c) => c.id)), 'all')}
        {kinds.map((c) => chip(c.name, set.has(c.id), () => onChange(set.has(c.id) ? picked.filter((id) => id !== c.id) : [...picked, c.id]), c.id))}
      </div>
      {pageDefault && !atDefault && (
        <button type="button" onClick={() => onChange(pageDefault)} className="h-9 text-sm font-semibold text-brand-700 underline">
          بدون الإيجار والصيانة (كما تفتح الصفحة)
        </button>
      )}
    </div>
  );
}

/** The invoice an expense is a cost of (from the invoice's page). */
export interface ExpenseInvoice {
  kind: 'purchase' | 'sale';
  id: number;
  number: string;
}

/** A new expense; or, with <code>expense</code>, editing it: the old one is voided and the corrected one recorded, together. */
export function NewExpenseSheet({ onClose, invoice, expense, defaultCategoryId }: {
  onClose: () => void; invoice?: ExpenseInvoice; expense?: ExpenseItem;
  /** A new expense from «مصروفات الإيجار» / «الصيانة» starts on that kind. */
  defaultCategoryId?: number;
}) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const lookups = useLookups();
  const [key] = useIdempotencyKey();
  const [categoryId, setCategoryId] = useState(expense ? String(expense.expenseCategoryId) : defaultCategoryId ? String(defaultCategoryId) : '');
  const [description, setDescription] = useState(expense?.description ?? '');
  const [amount, setAmount] = useState(expense ? String(expense.amount) : '');
  // Cash is the default once the account list is available (it may still be loading when the sheet opens).
  const [pickedAccount, setAccountId] = useState<number | null>(expense?.financialAccountId ?? null);
  const accountId = pickedAccount ?? lookups.data?.accounts.find((a) => a.type === 'Cash')?.id ?? null;
  // Today; an expense being edited opens on its own day, so correcting its amount does not move it.
  const day = expense ? localDay(expense.date) : localToday();
  const [date, setDate] = useState(day);
  const [attachment, setAttachment] = useState<string | null>(expense?.attachmentFileId ?? null);
  const [errors, setErrors] = useState<Record<string, string>>({});

  const save = useMutation({
    mutationFn: () => {
      const input = {
        idempotencyKey: key, expenseCategoryId: Number(categoryId), description: description.trim(), amount: parseNumber(amount)!, financialAccountId: accountId!, date, attachmentFileId: attachment,
        purchaseInvoiceId: invoice?.kind === 'purchase' ? invoice.id : null, saleInvoiceId: invoice?.kind === 'sale' ? invoice.id : null,
      };
      return expense ? expensesApi.replace(expense.id, input) : expensesApi.create(input);
    },
    onSuccess: (e) => {
      for (const k of ['expenses', 'accounts', 'payment', 'balance-sheet']) void queryClient.invalidateQueries({ queryKey: [k] });
      toast.success(expense ? `عُدّل المصروف — رقمه الجديد ${e.number}` : `تم تسجيل المصروف ${e.number}`);
      onClose();
    },
    onError: (e) => setErrors({ form: errorMessage(e) }),
  });

  const submit = () => {
    const e: Record<string, string> = {};
    if (!categoryId) e.category = 'اختر نوع المصروف';
    if (!description.trim()) e.description = 'اكتب وصف المصروف';
    const n = parseNumber(amount);
    if (!n || Number.isNaN(n) || n <= 0) e.amount = 'أدخل مبلغًا صحيحًا';
    if (!accountId) e.account = 'اختر الحساب';
    if (expense && Number(categoryId) === expense.expenseCategoryId && description.trim() === expense.description && n === expense.amount
      && accountId === expense.financialAccountId && date === day && attachment === expense.attachmentFileId) e.form = 'لم تغيّر شيئًا بعد';
    setErrors(e);
    if (Object.keys(e).length === 0) save.mutate();
  };

  return (
    <Sheet open onClose={onClose} title={expense ? `تعديل المصروف ${expense.number}` : invoice ? `سند صرف لفاتورة ${invoice.kind === 'purchase' ? 'الشراء' : 'البيع'} ${invoice.number}` : 'مصروف جديد'} size="lg"
      footer={<Button block size="lg" loading={save.isPending} onClick={submit}>{expense ? 'حفظ التعديل' : 'حفظ المصروف'}</Button>}>
      <div className="space-y-4">
        {errors.form && <p role="alert" className="rounded-xl bg-red-50 p-3 text-sm text-danger">{errors.form}</p>}
        {expense && (
          <p className="rounded-xl bg-brand-50 p-3 text-sm leading-6">
            صحّح ما تريد (الحساب، المبلغ، التاريخ…). عند الحفظ يعود {formatMoney(expense.amount)} إلى «{expense.accountName}»، ويُسجَّل المصروف الصحيح بدله؛ والقديم يبقى في القائمة «ملغى».
          </p>
        )}
        {invoice && !expense && (
          <p className="rounded-xl bg-brand-50 p-3 text-sm leading-6">
            مصروف على الفاتورة <b className="ltr inline-block">{invoice.number}</b> ({invoice.kind === 'purchase' ? 'مواصلات البضاعة، تحميل…' : 'توصيل، تغليف…'}):
            يخرج من الحساب، ويُحسب مصروفًا يقلّل الربح، ويظهر على صفحة الفاتورة.
          </p>
        )}
        <Field label="نوع المصروف" required error={errors.category}>
          {(id) => (
            <Select id={id} value={categoryId} invalid={!!errors.category} onChange={(e) => setCategoryId(e.target.value)}>
              <option value="">اختر…</option>
              {expense && lookups.data && !lookups.data.expenseCategories.some((c) => c.id === expense.expenseCategoryId)
                && <option value={expense.expenseCategoryId}>{expense.categoryName}</option>}
              {lookups.data?.expenseCategories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </Select>
          )}
        </Field>
        <Field label="الوصف" required error={errors.description}>{(id) => <Input id={id} value={description} invalid={!!errors.description} placeholder={invoice ? (invoice.kind === 'purchase' ? 'مثال: مواصلات البضاعة من المورد' : 'مثال: توصيل الغسالة للزبون') : 'مثال: فاتورة كهرباء شهر 10'} onChange={(e) => setDescription(e.target.value)} />}</Field>
        <div className="grid grid-cols-2 gap-3">
          <Field label="المبلغ (₪)" required error={errors.amount}>{(id) => <Input id={id} inputMode="decimal" className="ltr text-lg" value={amount} invalid={!!errors.amount} onChange={(e) => setAmount(e.target.value)} />}</Field>
          <Field label="التاريخ">{(id) => <Input id={id} type="date" max={localToday()} value={date} onChange={(e) => setDate(e.target.value || day)} />}</Field>
        </div>
        <AccountChips label="دُفع من حساب" accounts={lookups.data?.accounts ?? []} value={accountId} onChange={setAccountId} error={errors.account} />
        <AttachmentPicker label="صورة الفاتورة / الإيصال (اختياري)" purpose="ExpenseAttachment" value={attachment} onChange={setAttachment} />
      </div>
    </Sheet>
  );
}

function VoidExpenseSheet({ expense, onClose }: { expense: ExpenseItem; onClose: () => void }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState('');
  const save = useMutation({
    mutationFn: () => expensesApi.void(expense.id, reason.trim()),
    onSuccess: () => { for (const k of ['expenses', 'accounts']) void queryClient.invalidateQueries({ queryKey: [k] }); toast.success('تم إلغاء المصروف وإعادة المبلغ للحساب'); onClose(); },
    onError: (e) => toast.error(errorMessage(e)),
  });
  return (
    <Sheet open onClose={onClose} title={`إلغاء ${expense.number}`}
      footer={<Button block size="lg" variant="danger" loading={save.isPending} disabled={!reason.trim()} onClick={() => save.mutate()}>تأكيد الإلغاء</Button>}>
      <div className="space-y-3">
        <p className="text-sm text-muted">سيعود {formatMoney(expense.amount)} إلى «{expense.accountName}» ويُلغى سند الصرف المرتبط.</p>
        <Field label="سبب الإلغاء" required>{(id) => <TextArea id={id} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />}</Field>
      </div>
    </Sheet>
  );
}

function CategoriesSheet({ onClose }: { onClose: () => void }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: ['expense-categories'], queryFn: expensesApi.categories });
  const [name, setName] = useState('');
  const save = useMutation({
    mutationFn: (v: { id: number | null; name: string; isActive: boolean }) => expensesApi.saveCategory(v.id, { name: v.name, isActive: v.isActive }),
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: ['expense-categories'] }); void queryClient.invalidateQueries({ queryKey: ['lookups'] }); setName(''); },
    onError: (e) => toast.error(errorMessage(e)),
  });
  return (
    <Sheet open onClose={onClose} title="أنواع المصروفات">
      <div className="space-y-3">
        <div className="flex gap-2">
          <Input aria-label="نوع جديد" placeholder="نوع جديد، مثال: إنترنت" value={name} onChange={(e) => setName(e.target.value)} />
          <Button disabled={!name.trim()} loading={save.isPending} onClick={() => save.mutate({ id: null, name: name.trim(), isActive: true })}><Plus className="size-4" /> إضافة</Button>
        </div>
        {query.isPending ? <Spinner /> : (
          <ul className="divide-y divide-line">
            {query.data?.map((c) => (
              <li key={c.id} className="py-1">
                <Switch label={c.name} description={`${c.expenseCount} مصروف`} checked={c.isActive} onChange={(on) => save.mutate({ id: c.id, name: c.name, isActive: on })} />
              </li>
            ))}
          </ul>
        )}
      </div>
    </Sheet>
  );
}
