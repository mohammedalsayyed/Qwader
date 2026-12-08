import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { ChevronDown } from 'lucide-react';
import { salesApi, type ReceivedKind, type ReconcileItem, type SalesReconcile } from '@/api/sales';
import { cn } from '@/lib/cn';
import { formatMoney } from '@/lib/format';

export type ReconcileOpen = { sheet: 'returns' } | { sheet: 'debt' } | { sheet: 'received'; kind?: ReceivedKind };

/**
 * «من المبيعات إلى المستلم»: why the sales and the money received differ in the period, step by step, from the same figures as the
 * cards above. Rows whose figure is zero are left out (the totals always show); a row with documents opens them.
 */
export function Reconcile({ from, to, ready, openable, onOpen }: {
  from?: string; to?: string; ready: boolean; openable: boolean; onOpen: (o: ReconcileOpen) => void;
}) {
  const q = useQuery({ queryKey: ['sales-reconcile', from, to], queryFn: () => salesApi.reconcile(from, to), refetchInterval: 60_000,
    enabled: ready, placeholderData: keepPreviousData });
  if (q.isError) return null;
  const r: SalesReconcile | undefined = q.data;
  const m = (v: number) => (r ? formatMoney(v) : '…');
  const open = (o: ReconcileOpen) => (openable ? () => onOpen(o) : undefined);

  return (
    <div className="mt-3 overflow-hidden rounded-card border border-line bg-surface">
      <h3 className="border-b border-line px-4 py-2.5 text-sm font-bold">
        من المبيعات إلى المستلم
        <span className="block text-xs font-normal text-muted">ليش المبيعات غير المبالغ المستلمة</span>
      </h3>
      <ul className="divide-y divide-line text-sm">
        <Total label="المبيعات" value={m(r?.netSales ?? 0)} />
        {!!r?.returns && (
          <Step sign="+" label={`المرتجعات (${r.returnCount})`} hint="نزلت من المبيعات؛ المصاري اللي رجعت للزبائن تحت" value={m(r.returns)}
            onClick={open({ sheet: 'returns' })} />
        )}
        <Total label={`فواتير الفترة${r ? ` (${r.invoiceCount})` : ''}`} value={m(r?.invoices ?? 0)} soft />
        {!!r?.newDebt && (
          <Step sign="−" label="ديون جديدة" hint="لسا ما اندفعت" value={m(r.newDebt)} onClick={open({ sheet: 'debt' })} />
        )}
        {!!r?.fromCredit && (
          <Expand sign="−" label="مسدود من رصيد الزبون" hint="رصيد سابق، مرتجع على الحساب، أو مقاصة — مش مصاري" value={m(r.fromCredit)} items={r.creditItems} />
        )}
        {!!r?.collectedLater && (
          <Expand sign="−" label="مسدود بسند قبض بعد البيع" hint="مصاريه محسوبة في «تحصيل ديون» يوم دفعه" value={m(r.collectedLater)} items={r.collectedItems} />
        )}
        {!!r?.other && (
          <Step sign={r.other > 0 ? '+' : '−'} label="فرق" hint="دفعات بيوم غير يوم فاتورتها، أو فاتورة مستعادة" value={m(Math.abs(r.other))} danger
            onClick={open({ sheet: 'received', kind: 'Sale' })} />
        )}
        <Total label="مدفوع عند البيع" value={m(r?.paidAtSale ?? 0)} soft onClick={open({ sheet: 'received', kind: 'Sale' })} />
        {!!r?.debtCollected && (
          <Step sign="+" label="تحصيل ديون" hint="سندات قبض وحوالات مؤكدة" value={m(r.debtCollected)} onClick={open({ sheet: 'received', kind: 'Debt' })} />
        )}
        {!!r?.deposits && (
          <Step sign="+" label="دفعات مقدمة" value={m(r.deposits)} onClick={open({ sheet: 'received', kind: 'Deposit' })} />
        )}
        {!!r?.refunded && (
          <Step sign="−" label="مصاري رجعت لزبائن" hint="مرتجع نقدي" value={m(r.refunded)} onClick={open({ sheet: 'received', kind: 'Refund' })} />
        )}
        <Total label="المبالغ المستلمة" value={m(r?.received ?? 0)} onClick={open({ sheet: 'received' })} />
      </ul>
    </div>
  );
}

function Row({ children, onClick, className }: { children: ReactNode; onClick?: () => void; className?: string }) {
  return (
    <li>
      <button type="button" disabled={!onClick} onClick={onClick}
        className={cn('flex w-full items-center justify-between gap-3 px-4 py-2.5 text-start enabled:hover:bg-brand-50 disabled:cursor-default', className)}>
        {children}
      </button>
    </li>
  );
}

function Label({ label, hint }: { label: string; hint?: string }) {
  return (
    <span>
      <span className="font-semibold">{label}</span>
      {hint && <span className="block text-xs text-muted">{hint}</span>}
    </span>
  );
}

function Amount({ sign, value, className }: { sign?: string; value: string; className?: string }) {
  return (
    <span className={cn('tabular shrink-0 font-semibold', className)} dir="ltr">
      {sign && <span className="text-muted">{sign} </span>}{value}
    </span>
  );
}

function Step({ sign, label, hint, value, onClick, danger }: { sign: '+' | '−'; label: string; hint?: string; value: string; onClick?: () => void; danger?: boolean }) {
  return (
    <Row onClick={onClick} className={danger ? 'text-danger' : undefined}>
      <Label label={label} hint={hint} />
      <Amount sign={sign} value={value} />
    </Row>
  );
}

/** A subtotal: «فواتير الفترة» and «مدفوع عند البيع» lighter, «المبيعات» and «المبالغ المستلمة» full. */
function Total({ label, value, soft, onClick }: { label: string; value: string; soft?: boolean; onClick?: () => void }) {
  return (
    <Row onClick={onClick} className={soft ? 'bg-canvas' : 'bg-brand-50'}>
      <span className="font-bold">{soft ? '= ' : ''}{label}</span>
      <Amount value={value} className={soft ? 'font-bold' : 'text-base font-bold'} />
    </Row>
  );
}

/** A step made of invoices: opens to list them, each invoice a link. */
function Expand({ sign, label, hint, value, items }: { sign: '+' | '−'; label: string; hint?: string; value: string; items: ReconcileItem[] }) {
  const [open, setOpen] = useState(false);
  return (
    <li>
      <button type="button" onClick={() => setOpen((o) => !o)} aria-expanded={open}
        className="flex w-full items-center justify-between gap-3 px-4 py-2.5 text-start hover:bg-brand-50">
        <span className="flex items-start gap-1.5">
          <ChevronDown className={cn('mt-0.5 size-4 shrink-0 text-muted transition', open && 'rotate-180')} aria-hidden />
          <Label label={`${label} (${items.length})`} hint={hint} />
        </span>
        <Amount sign={sign} value={value} />
      </button>
      {open && (
        <ul className="space-y-1 bg-canvas px-4 pt-1 pb-3">
          {items.map((i, n) => (
            <li key={n} className="flex items-center justify-between gap-3 rounded-lg bg-surface px-3 py-2 text-[13px]">
              <span className="min-w-0">
                <Link to={`/sales/${i.saleInvoiceId}`} className="font-semibold text-brand-700 underline">{i.invoiceNumber}</Link>
                <span className="block truncate text-xs text-muted">{i.customerName} · {i.source}</span>
              </span>
              <span className="tabular shrink-0 font-semibold" dir="ltr">{formatMoney(i.amount)}</span>
            </li>
          ))}
        </ul>
      )}
    </li>
  );
}
