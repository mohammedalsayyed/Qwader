import { useState } from 'react';
import { Link } from 'react-router';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRight, Link2, Plus, Unlink } from 'lucide-react';
import { partiesApi, type PartyLink, type PartyOffset } from '@/api/finance';
import { customersApi, type CustomerListItem } from '@/api/sales';
import { suppliersApi, type SupplierListItem } from '@/api/stock';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { Button } from '@/components/ui/Button';
import { useConfirm } from '@/components/ui/Confirm';
import { Badge, Card } from '@/components/ui/Feedback';
import { Field, Input, TextArea } from '@/components/ui/Field';
import { Picker } from '@/components/ui/Picker';
import { Sheet } from '@/components/ui/Sheet';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatMoney, localToday } from '@/lib/format';
import { useDebouncedValue, useIdempotencyKey } from '@/lib/hooks';
import { parseNumber } from '@/lib/numbers';

type Kind = 'customer' | 'supplier';

/** Everything showing a balance of either side is stale after a link or an offset. */
const STALE = ['party-link', 'customer', 'customers', 'customer-statement', 'supplier', 'suppliers', 'supplier-statement', 'supplier-report', 'sale', 'sales'];

export function usePartyLink(kind: Kind, id: number, enabled = true) {
  return useQuery({
    queryKey: ['party-link', kind, id],
    queryFn: () => (kind === 'customer' ? partiesApi.forCustomer(id) : partiesApi.forSupplier(id)),
    enabled,
  });
}

/**
 * On a customer's or a supplier's page: the same person on the other side. Not linked — «هو كمان مورد/عميل» (link one suggested by
 * phone or name, pick another, or create it). Linked — what they owe as a customer, what the store owes them as a supplier, the net,
 * and «مقاصة» to cancel the smaller out of both without money.
 */
export function PartyLinkCard({ kind, id, name, walkIn }: { kind: Kind; id: number; name: string; walkIn?: boolean }) {
  const { can } = useAuth();
  const manage = can(P.PartiesOffset);
  const query = usePartyLink(kind, id, !walkIn);
  const [linking, setLinking] = useState(false);
  const [offsetting, setOffsetting] = useState(false);
  const link = query.data;
  if (walkIn || !link) return null;
  const linked = link.customerId != null && link.supplierId != null;
  const other = kind === 'customer' ? 'مورد' : 'عميل';

  if (!linked) {
    if (!manage) return null;
    return (
      <>
        <Card className="flex flex-wrap items-center justify-between gap-2 px-4 py-3">
          <p className="text-sm text-muted">
            {link.candidates.length > 0
              ? <>يمكن أن يكون <b className="text-ink">{name}</b> نفس ال{other} «{link.candidates[0].name}»</>
              : <>هل {name} {other} كمان؟ اربط الحسابين لترى الصافي وتعمل مقاصة.</>}
          </p>
          <Button variant="outline" size="sm" onClick={() => setLinking(true)}><Link2 className="size-4" /> هو كمان {other}</Button>
        </Card>
        {linking && <LinkSheet kind={kind} id={id} name={name} link={link} onClose={() => setLinking(false)} />}
      </>
    );
  }

  const net = link.net;
  return (
    <Card className="space-y-3 p-4">
      <div className="flex items-center justify-between gap-2">
        <h2 className="flex items-center gap-1.5 font-bold"><ArrowLeftRight className="size-4 text-brand-600" /> حسابه كعميل وكمورد</h2>
        <UnlinkButton link={link} manage={manage} />
      </div>
      <div className="grid grid-cols-3 gap-2 text-center">
        <Side to={`/customers/${link.customerId}`} label={link.customerBalance >= 0 ? 'عليه كعميل' : 'له كعميل'} value={link.customerBalance}
          tone={link.customerBalance > 0 ? 'text-danger' : link.customerBalance < 0 ? 'text-success' : ''} current={kind === 'customer'} code={link.customerCode} />
        <Side to={`/suppliers/${link.supplierId}`} label={link.supplierBalance >= 0 ? 'له كمورد (علينا)' : 'عليه كمورد'} value={link.supplierBalance}
          tone={link.supplierBalance > 0 ? 'text-success' : link.supplierBalance < 0 ? 'text-danger' : ''} current={kind === 'supplier'} code={link.supplierCode} />
        <div className="rounded-control bg-brand-50 p-2">
          <p className="text-xs text-muted">الصافي</p>
          <p className={cn('tabular font-bold', net > 0.004 ? 'text-success' : net < -0.004 ? 'text-danger' : '')}>{formatMoney(Math.abs(net))}</p>
          <p className="text-xs font-semibold">{net > 0.004 ? 'علينا له' : net < -0.004 ? 'عليه لنا' : 'متساوي'}</p>
        </div>
      </div>
      {link.offsetMax > 0.004 && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-control bg-amber-50 p-3 text-sm">
          <span>عليه {formatMoney(link.customerBalance)} كعميل وله {formatMoney(link.supplierBalance)} كمورد: مقاصة حتى <b className="tabular">{formatMoney(link.offsetMax)}</b> بدون مصاري.</span>
          {manage && <Button size="sm" onClick={() => setOffsetting(true)}><ArrowLeftRight className="size-4" /> مقاصة</Button>}
        </div>
      )}
      {link.offsets.length > 0 && <OffsetList offsets={link.offsets} manage={manage} />}
      {offsetting && <OffsetSheet link={link} onClose={() => setOffsetting(false)} />}
    </Card>
  );
}

function Side({ to, label, value, tone, current, code }: { to: string; label: string; value: number; tone: string; current: boolean; code: string | null }) {
  const body = (
    <>
      <p className="text-xs text-muted">{label}</p>
      <p className={cn('tabular font-bold', tone)}>{formatMoney(Math.abs(value))}</p>
      <p className="ltr text-xs text-muted">{code}</p>
    </>
  );
  return current
    ? <div className="rounded-control bg-canvas p-2">{body}</div>
    : <Link to={to} className="rounded-control bg-canvas p-2 ring-brand-300 hover:ring-2">{body}</Link>;
}

function UnlinkButton({ link, manage }: { link: PartyLink; manage: boolean }) {
  const confirm = useConfirm();
  const toast = useToast();
  const queryClient = useQueryClient();
  const unlink = useMutation({
    mutationFn: () => partiesApi.unlink(link.supplierId!),
    onSuccess: () => { for (const k of STALE) void queryClient.invalidateQueries({ queryKey: [k] }); toast.success('فُصل الربط'); },
    onError: (e) => toast.error(errorMessage(e)),
  });
  if (!manage) return null;
  return (
    <button type="button" className="flex items-center gap-1 text-xs text-muted hover:text-danger" disabled={unlink.isPending}
      onClick={async () => {
        if (await confirm({ title: 'فصل الربط', message: `يبقى العميل «${link.customerName}» والمورد «${link.supplierName}» حسابين منفصلين. لا يتغير أي رصيد.`, confirmLabel: 'فصل' }))
          unlink.mutate();
      }}>
      <Unlink className="size-3.5" /> فصل
    </button>
  );
}

function OffsetList({ offsets, manage }: { offsets: PartyOffset[]; manage: boolean }) {
  const [voiding, setVoiding] = useState<PartyOffset | null>(null);
  return (
    <div>
      <p className="mb-1 text-sm font-semibold">المقاصات</p>
      <ul className="divide-y divide-line rounded-control border border-line text-sm">
        {offsets.map((o) => (
          <li key={o.id} className={cn('flex items-center justify-between gap-2 px-3 py-2', o.status === 'Voided' && 'opacity-60')}>
            <div className="min-w-0">
              <p className="ltr text-start font-semibold">{o.number}</p>
              <p className="text-xs text-muted">{formatDate(o.date)}{o.createdByName && ` · سجّلها ${o.createdByName}`}</p>
              {o.notes && <p className="text-xs text-muted">{o.notes}</p>}
              {o.status === 'Voided' && <p className="text-xs text-danger">ملغاة{o.voidedByName && ` — ${o.voidedByName}`}: {o.voidReason}</p>}
            </div>
            <div className="flex shrink-0 items-center gap-2">
              <span className={cn('tabular font-bold', o.status === 'Voided' && 'line-through')}>{formatMoney(o.amount)}</span>
              {o.status === 'Voided' ? <Badge tone="danger">ملغاة</Badge>
                : manage && <Button size="sm" variant="ghost" className="text-danger" onClick={() => setVoiding(o)}>إلغاء</Button>}
            </div>
          </li>
        ))}
      </ul>
      {voiding && <VoidOffsetSheet offset={voiding} onClose={() => setVoiding(null)} />}
    </div>
  );
}

function VoidOffsetSheet({ offset, onClose }: { offset: PartyOffset; onClose: () => void }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState('');
  const voidIt = useMutation({
    mutationFn: () => partiesApi.voidOffset(offset.id, reason.trim()),
    onSuccess: () => { for (const k of STALE) void queryClient.invalidateQueries({ queryKey: [k] }); toast.success(`أُلغيت المقاصة ${offset.number}`); onClose(); },
    onError: (e) => toast.error(errorMessage(e)),
  });
  return (
    <Sheet open onClose={onClose} title={`إلغاء ${offset.number}`}
      footer={<Button block size="lg" variant="danger" loading={voidIt.isPending} disabled={!reason.trim()} onClick={() => voidIt.mutate()}>تأكيد الإلغاء</Button>}>
      <div className="space-y-3">
        <p className="text-sm leading-6 text-muted">يرجع دينه كعميل والمستحق له كمورد كما كانا ({formatMoney(offset.amount)} لكل منهما)، وتبقى المقاصة ظاهرة بحالة «ملغاة».</p>
        <Field label="سبب الإلغاء" required>{(fid) => <TextArea id={fid} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />}</Field>
      </div>
    </Sheet>
  );
}

/** «مقاصة»: the amount (at most the smaller of the two balances), the day, a note. */
export function OffsetSheet({ link, onClose, onDone }: { link: PartyLink; onClose: () => void; onDone?: () => void }) {
  const toast = useToast();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const [key] = useIdempotencyKey();
  const [amount, setAmount] = useState(String(link.offsetMax));
  const [date, setDate] = useState(localToday());
  const [notes, setNotes] = useState('');
  const [error, setError] = useState<string | null>(null);
  const n = parseNumber(amount);
  const valid = !!n && !Number.isNaN(n) && n > 0 && n <= link.offsetMax + 0.009;

  const save = useMutation({
    mutationFn: () => partiesApi.offset({ idempotencyKey: key, supplierId: link.supplierId!, amount: n!, date, notes: notes.trim() || null }),
    onSuccess: (saved) => {
      for (const k of STALE) void queryClient.invalidateQueries({ queryKey: [k] });
      toast.success(`تمت المقاصة ${saved.offsets[0]?.number ?? ''} بمبلغ ${formatMoney(n)}`);
      onDone?.();
      onClose();
    },
    onError: (e) => setError(errorMessage(e)),
  });

  const submit = async () => {
    if (!valid) { setError(`أدخل مبلغًا من 0 إلى ${formatMoney(link.offsetMax)}`); return; }
    const ok = await confirm({
      title: 'تأكيد المقاصة',
      message: `ينزل دين «${link.customerName}» كعميل ${formatMoney(n)}، وينزل المستحق له كمورد ${formatMoney(n)}. لا تتحرك مصاري في أي حساب.`,
      confirmLabel: 'مقاصة',
    });
    if (ok) save.mutate();
  };

  return (
    <Sheet open onClose={onClose} dirty={notes !== ''} title={`مقاصة — ${link.customerName}`}
      footer={<Button block size="lg" loading={save.isPending} onClick={() => void submit()}>تسجيل المقاصة</Button>}>
      <div className="space-y-4">
        <div className="grid grid-cols-2 gap-2 text-center text-sm">
          <div className="rounded-control bg-canvas p-2"><p className="text-xs text-muted">عليه كعميل</p><p className="tabular font-bold text-danger">{formatMoney(link.customerBalance)}</p></div>
          <div className="rounded-control bg-canvas p-2"><p className="text-xs text-muted">له كمورد (علينا)</p><p className="tabular font-bold text-success">{formatMoney(link.supplierBalance)}</p></div>
        </div>
        <div className="grid grid-cols-[1fr_auto] gap-3">
          <Field label="مبلغ المقاصة (₪)" required hint={`الأكثر ${formatMoney(link.offsetMax)}`}>
            {(fid, h) => <Input id={fid} aria-describedby={h} inputMode="decimal" className="ltr text-lg" value={amount} onChange={(e) => { setAmount(e.target.value); setError(null); }} />}
          </Field>
          <Field label="التاريخ" className="w-40">
            {(fid) => <Input id={fid} type="date" max={localToday()} value={date} onChange={(e) => setDate(e.target.value || localToday())} />}
          </Field>
        </div>
        <Field label="ملاحظة" hint="مثلًا: بضاعة استلمناها منه مقابل دينه">
          {(fid) => <Input id={fid} value={notes} maxLength={500} onChange={(e) => setNotes(e.target.value)} />}
        </Field>
        {valid && (
          <div className="rounded-control bg-canvas p-3 text-sm leading-7">
            <p>بعد المقاصة: عليه كعميل <b className="tabular">{formatMoney(link.customerBalance - n!)}</b> · له كمورد <b className="tabular">{formatMoney(link.supplierBalance - n!)}</b></p>
            <p className="text-xs text-muted">تسدّد ديونه القديمة أولًا ثم أقدم فواتيره المفتوحة، وتظهر في كشف حسابه كعميل وكمورد. ليست قبضًا ولا صرفًا.</p>
          </div>
        )}
        {error && <p role="alert" className="text-sm text-danger">{error}</p>}
      </div>
    </Sheet>
  );
}

/** Link to a suggested record, pick another, or create it from this one. */
function LinkSheet({ kind, id, name, link, onClose }: { kind: Kind; id: number; name: string; link: PartyLink; onClose: () => void }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const other = kind === 'customer' ? 'مورد' : 'عميل';
  const save = useMutation({
    mutationFn: (otherId: number | null) => kind === 'customer' ? partiesApi.link(id, otherId) : partiesApi.link(otherId, id),
    onSuccess: (saved, otherId) => {
      for (const k of STALE) void queryClient.invalidateQueries({ queryKey: [k] });
      toast.success(otherId == null
        ? `أُنشئ ${kind === 'customer' ? `المورد ${saved.supplierCode}` : `العميل ${saved.customerCode}`} وربط بـ ${name}`
        : `رُبط ${name} بـ ${kind === 'customer' ? saved.supplierName : saved.customerName}`);
      onClose();
    },
    onError: (e) => setError(errorMessage(e)),
  });

  return (
    <Sheet open onClose={onClose} title={`${name} — هو كمان ${other}`}>
      <div className="space-y-4">
        <p className="text-sm leading-6 text-muted">
          يبقى حسابه كعميل وحسابه كمورد كما هما، ويُربطان: ترى في الصفحتين كم عليه وكم له والصافي، وتقدر تعمل <b>مقاصة</b> بينهما بدون مصاري.
        </p>
        {link.candidates.length > 0 && (
          <div>
            <p className="mb-1.5 text-sm font-semibold">مقترح (نفس الهاتف أو الاسم)</p>
            <ul className="space-y-2">
              {link.candidates.map((c) => (
                <li key={c.id} className="flex items-center justify-between gap-2 rounded-control border border-line p-3 text-sm">
                  <span>{c.name} <span className="ltr text-xs text-muted">{c.code}{c.phone && ` · ${c.phone}`}</span></span>
                  <Button size="sm" loading={save.isPending && save.variables === c.id} onClick={() => save.mutate(c.id)}><Link2 className="size-4" /> ربط</Button>
                </li>
              ))}
            </ul>
          </div>
        )}
        <Field label={`أو اختر ${other}ًا موجودًا`}>
          {(fid) => kind === 'customer' ? (
            <Picker<SupplierListItem> id={fid} valueLabel={null} placeholder="ابحث باسم المورد" title="اختيار المورد" queryKey="link-suppliers"
              search={async (q, signal) => (await suppliersApi.list({ search: q, pageSize: 20 }, signal)).items}
              getKey={(s) => s.id} renderItem={(s) => <span>{s.name} <span className="ltr text-xs text-muted">{s.code}</span></span>}
              onSelect={(s) => save.mutate(s.id)} />
          ) : (
            <Picker<CustomerListItem> id={fid} valueLabel={null} placeholder="ابحث بالاسم أو الجوال" title="اختيار العميل" queryKey="link-customers"
              search={async (q, signal) => (await customersApi.list({ search: q, pageSize: 20, excludeWalkIn: true }, signal)).items}
              getKey={(c) => c.id} renderItem={(c) => <span>{c.name} <span className="ltr text-xs text-muted">{c.phone}</span></span>}
              onSelect={(c) => save.mutate(c.id)} />
          )}
        </Field>
        <Button block variant="outline" loading={save.isPending && save.variables == null} onClick={() => save.mutate(null)}>
          <Plus className="size-4" /> أنشئ {other}ًا جديدًا باسم «{name}»
        </Button>
        {error && <p role="alert" className="text-sm text-danger">{error}</p>}
      </div>
    </Sheet>
  );
}

/**
 * While adding a supplier (of = customers) or a customer (of = suppliers): the same person may already be on the other side —
 * same phone, or a name that contains what was typed. With the permission, «هو نفسه» links the new record to it as it is saved;
 * without it, a note only, so the person is not added twice by mistake.
 */
export function OtherSideMatches({ of, name, phone, value, onChange }: {
  of: 'customers' | 'suppliers'; name: string; phone: string; value: number | null; onChange: (id: number | null) => void;
}) {
  const { can } = useAuth();
  const manage = can(P.PartiesOffset);
  const q = useDebouncedValue({ name: name.trim(), phone: phone.trim() }, 350);
  const query = useQuery({
    queryKey: ['party-matches', of, q.name, q.phone],
    queryFn: () => partiesApi.matches(of, q.name, q.phone),
    enabled: q.name.length >= 3 || q.phone.replace(/\D/g, '').length >= 7,
    placeholderData: keepPreviousData,
  });
  const matches = query.data ?? [];
  if (!query.isFetched || matches.length === 0) return null;
  const kind = of === 'customers' ? 'عميل' : 'مورد';
  return (
    <div className="space-y-2 rounded-control border border-brand-200 bg-brand-50 p-3 text-sm">
      <p className="font-semibold">موجود عندك ك{kind}{matches.length > 1 ? ' (أسماء مشابهة)' : ''}:</p>
      {matches.map((m) => (
        <div key={m.id} className="flex flex-wrap items-center justify-between gap-2">
          <span>
            {m.name} <span className="ltr text-xs text-muted">{m.code}{m.phone && ` · ${m.phone}`}</span>
            {m.balance !== 0 && <span className="ms-1 text-xs text-muted">— {of === 'customers' ? (m.balance > 0 ? 'عليه' : 'له') : (m.balance > 0 ? 'علينا له' : 'لنا عنده')} {formatMoney(Math.abs(m.balance))}</span>}
          </span>
          {m.linked ? <Badge tone="neutral">مربوط من قبل</Badge>
            : manage && (
              <label className={cn('flex min-h-9 cursor-pointer items-center gap-2 rounded-control border px-2.5 font-semibold',
                value === m.id ? 'border-brand-600 bg-surface text-brand-700' : 'border-line bg-surface')}>
                <input type="checkbox" className="size-4" checked={value === m.id} onChange={(e) => onChange(e.target.checked ? m.id : null)} />
                هو نفسه: اربطه بهذا ال{kind}
              </label>
            )}
        </div>
      ))}
      {!manage && <p className="text-xs text-muted">إذا كان نفس الشخص، يربطهما من يملك صلاحية «ربط العميل بالمورد».</p>}
    </div>
  );
}
