import { useState } from 'react';
import { Link } from 'react-router';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { salesApi, type DebtInvoice, type ReceivedKind, type ReceivedRow, type ReturnRow } from '@/api/sales';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { EmptyState, ErrorState, FilterChips, Pagination, Spinner } from '@/components/ui/Feedback';
import { Sheet } from '@/components/ui/Sheet';
import { cn } from '@/lib/cn';
import { ReturnLines } from '@/features/sales/ReturnLines';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';

interface SheetProps { from?: string; to?: string; title: string; onClose: () => void }

const LINK = 'font-semibold text-brand-700 underline';

/** «المبالغ المستلمة», opened: how much from sales, from debts collected, from advances, what was given back — and each one. */
export function ReceivedSheet({ from, to, title, onClose, initialKind }: SheetProps & { initialKind?: ReceivedKind }) {
  const [kind, setKind] = useState<ReceivedKind | 'all'>(initialKind ?? 'all');
  const [page, setPage] = useState(1);
  const query = useQuery({
    queryKey: ['received-details', from, to, kind, page],
    queryFn: () => salesApi.receivedDetails({ from, to, kind: kind === 'all' ? undefined : kind, page, pageSize: 30 }),
    placeholderData: keepPreviousData,
  });
  const d = query.data;
  const pick = (k: ReceivedKind | 'all') => { setKind(k); setPage(1); };
  return (
    <Sheet open onClose={onClose} size="lg" title={`المبالغ المستلمة — ${title}`}>
      {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> : d && (
        <div className={cn('space-y-4', query.isFetching && 'opacity-60')}>
          <ul className="divide-y divide-line overflow-hidden rounded-card border border-line text-sm">
            {d.groups.map((g) => (
              <li key={g.kind}>
                <button type="button" onClick={() => pick(kind === g.kind ? 'all' : g.kind)}
                  className={cn('flex w-full items-center justify-between gap-3 px-4 py-2.5 text-start hover:bg-brand-50', kind === g.kind && 'bg-brand-50')}>
                  <span><span className="font-semibold">{g.name}</span><span className="block text-xs text-muted">{g.count} حركة</span></span>
                  <span className={cn('tabular shrink-0 font-bold', g.amount < 0 && 'text-danger')} dir="ltr">{formatMoney(g.amount)}</span>
                </button>
              </li>
            ))}
            <li className="flex justify-between gap-3 bg-success/10 px-4 py-3 font-bold text-success">
              <span>المجموع{d.ownSalesOnly && ' (ما استلمته أنت)'}</span><span className="tabular" dir="ltr">{formatMoney(d.total)}</span>
            </li>
          </ul>

          {d.byAccount.length > 0 && (
            <div>
              <p className="mb-1 text-sm font-semibold">وين دخلت</p>
              <ul className="divide-y divide-line rounded-card border border-line text-sm">
                {d.byAccount.map((a) => (
                  <li key={a.accountId} className="flex justify-between gap-3 px-4 py-2"><span>{a.accountName}</span><span className="tabular font-semibold" dir="ltr">{formatMoney(a.amount)}</span></li>
                ))}
              </ul>
            </div>
          )}

          <FilterChips<ReceivedKind | 'all'> value={kind} onChange={pick}
            options={[{ value: 'all', label: 'الكل' }, ...d.groups.map((g) => ({ value: g.kind, label: g.name }))]} />
          {d.rows.items.length === 0 ? <EmptyState title="لا توجد مبالغ مستلمة في هذه الفترة" /> : (
            <ul className="divide-y divide-line rounded-card border border-line">
              {d.rows.items.map((r) => <ReceivedItem key={r.id} row={r} />)}
            </ul>
          )}
          <Pagination page={d.rows.page} totalPages={d.rows.totalPages} totalCount={d.rows.totalCount} pageSize={d.rows.pageSize} onChange={setPage} />
        </div>
      )}
    </Sheet>
  );
}

const KIND_LABEL: Record<ReceivedKind, string> = { Sale: 'من بيع', Debt: 'تحصيل دين', Deposit: 'دفعة مقدمة', Refund: 'أُعيد للزبون' };

function ReceivedItem({ row: r }: { row: ReceivedRow }) {
  const { can } = useAuth();
  // Only links this user can open.
  const to = r.linkId == null ? null
    : r.linkType === 'sale' ? (can(P.SalesCreate, P.SalesViewAll) ? `/sales/${r.linkId}` : null)
    : can(P.VouchersCreate, P.ReportsFinancial) ? (r.linkType === 'receipt' ? `/receipts/${r.linkId}` : r.linkType === 'payment' ? `/payments/${r.linkId}` : null) : null;
  return (
    <li className="flex items-start justify-between gap-3 px-4 py-2.5 text-sm">
      <span className="min-w-0">
        {r.number && (to ? <Link to={to} className={cn('ltr inline-block', LINK)}>{r.number}</Link> : <span className="ltr inline-block font-semibold">{r.number}</span>)}
        <span className="ms-2 text-xs text-muted">{KIND_LABEL[r.kind]}</span>
        {r.customerName && (
          <span className="block">
            {r.customerId && can(P.CustomersManage, P.SalesCreate) ? <Link to={`/customers/${r.customerId}`} className="text-brand-700 hover:underline">{r.customerName}</Link> : r.customerName}
          </span>
        )}
        <span className="block text-xs text-muted">{formatDateTime(r.date)} · {r.account}{r.note ? ` · ${r.note}` : ''}</span>
      </span>
      <span className={cn('tabular shrink-0 font-bold', r.amount < 0 && 'text-danger')} dir="ltr">{formatMoney(r.amount)}</span>
    </li>
  );
}

/** «ديون جديدة», opened: the period's invoices that were not fully paid, whose they are, and what was paid on each. */
export function DebtSheet({ from, to, title, onClose }: SheetProps) {
  const { can } = useAuth();
  const [customer, setCustomer] = useState<{ id: number; name: string } | null>(null);
  const [view, setView] = useState<'customers' | 'invoices'>('customers');
  const [page, setPage] = useState(1);
  const query = useQuery({
    queryKey: ['debt-details', from, to, customer?.id, page],
    queryFn: () => salesApi.debtDetails({ from, to, customerId: customer?.id, page, pageSize: 30 }),
    placeholderData: keepPreviousData,
  });
  const d = query.data;
  return (
    <Sheet open onClose={onClose} size="lg" title={`ديون جديدة — ${title}`}>
      {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> : d && (
        <div className={cn('space-y-4', query.isFetching && 'opacity-60')}>
          <div className="flex items-center justify-between gap-3 rounded-card bg-amber-50 px-4 py-3 font-bold text-amber-800">
            <span>باقي على {d.count} فاتورة{d.ownSalesOnly && ' من فواتيرك'}</span>
            <span className="tabular text-lg" dir="ltr">{formatMoney(d.total)}</span>
          </div>
          {d.returned > 0 && (
            <p className="text-sm text-muted">
              رُجّعت بضاعة خُصمت من الدين بقيمة {formatMoney(d.returned)} (غير مطروحة من الرقم أعلاه)، فالباقي فعليًا {formatMoney(d.total - d.returned)}.
            </p>
          )}
          <FilterChips value={view} onChange={(v) => { setView(v); setPage(1); setCustomer(null); }}
            options={[{ value: 'customers', label: `العملاء (${d.customers.length})` }, { value: 'invoices', label: `الفواتير (${d.count})` }]} />
          {d.count === 0 ? <EmptyState title="لا توجد ديون جديدة في هذه الفترة" /> : view === 'customers' ? (
            <ul className="divide-y divide-line rounded-card border border-line">
              {d.customers.map((c) => (
                <li key={c.customerId} className="flex items-start justify-between gap-3 px-4 py-2.5 text-sm">
                  <span className="min-w-0">
                    {can(P.CustomersManage, P.SalesCreate) ? <Link to={`/customers/${c.customerId}`} className={LINK}>{c.name}</Link> : <span className="font-semibold">{c.name}</span>}
                    <span className="block text-xs text-muted">{c.phone && <span className="ltr inline-block">{c.phone}</span>}{c.phone && ' · '}كل ما عليه الآن {formatMoney(c.currentBalance)}</span>
                    <button type="button" className="mt-1 text-xs font-semibold text-brand-700 hover:underline"
                      onClick={() => { setCustomer({ id: c.customerId, name: c.name }); setView('invoices'); setPage(1); }}>
                      عرض فواتيره ({c.invoices})
                    </button>
                  </span>
                  <span className="tabular shrink-0 font-bold text-danger" dir="ltr">{formatMoney(c.remaining)}</span>
                </li>
              ))}
            </ul>
          ) : (
            <>
              {customer && (
                <p className="flex items-center justify-between gap-2 text-sm">
                  <span>فواتير <b>{customer.name}</b> — باقي عليها <b className="tabular">{formatMoney(d.customers.find((c) => c.customerId === customer.id)?.remaining ?? 0)}</b></span>
                  <button type="button" className="font-semibold text-brand-700 hover:underline" onClick={() => { setCustomer(null); setPage(1); }}>كل الفواتير</button>
                </p>
              )}
              <ul className="divide-y divide-line rounded-card border border-line">{d.rows.items.map((i) => <DebtItem key={i.id} invoice={i} />)}</ul>
              <Pagination page={d.rows.page} totalPages={d.rows.totalPages} totalCount={d.rows.totalCount} pageSize={d.rows.pageSize} onChange={setPage} />
            </>
          )}
        </div>
      )}
    </Sheet>
  );
}

function DebtItem({ invoice: i }: { invoice: DebtInvoice }) {
  const { can } = useAuth();
  const parts = [
    `الفاتورة ${formatMoney(i.total)}`,
    i.paidAtSale > 0 ? `دفع عند البيع ${formatMoney(i.paidAtSale)}` : 'لم يدفع عند البيع',
    i.collected > 0 && `دفع لاحقًا ${formatMoney(i.collected)}`,
    i.returned > 0 && `رجّع بضاعة بقيمة ${formatMoney(i.returned)}`,
    i.pendingTransfers > 0 && `حوالة بانتظار التحقق ${formatMoney(i.pendingTransfers)}`,
  ].filter(Boolean).join(' · ');
  return (
    <li className="flex items-start justify-between gap-3 px-4 py-2.5 text-sm">
      <span className="min-w-0">
        {can(P.SalesCreate, P.SalesViewAll) ? <Link to={`/sales/${i.id}`} className={cn('ltr inline-block', LINK)}>{i.number}</Link> : <span className="ltr inline-block font-semibold">{i.number}</span>}
        <span className="block">{i.customerName}</span>
        <span className="block text-xs text-muted">{formatDate(i.date)}{i.salesperson ? ` · البائع ${i.salesperson}` : ''}</span>
        <span className="block text-xs text-muted">{parts}</span>
      </span>
      <span className="tabular shrink-0 font-bold text-danger" dir="ltr">{formatMoney(i.remaining)}</span>
    </li>
  );
}

/**
 * «بعد مرتجعات», opened: the returns made in the period (taken off the sales of the period they happen in, whatever the
 * invoice's date), the invoice each came from, and how it was settled.
 */
export function ReturnsSheet({ from, to, title, onClose }: SheetProps) {
  const [page, setPage] = useState(1);
  const query = useQuery({
    queryKey: ['returns-details', from, to, page],
    queryFn: () => salesApi.returnsDetails({ from, to, page, pageSize: 30 }),
    placeholderData: keepPreviousData,
  });
  const d = query.data;
  return (
    <Sheet open onClose={onClose} size="lg" title={`المرتجعات — ${title}`}>
      {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> : d && (
        <div className={cn('space-y-4', query.isFetching && 'opacity-60')}>
          <ul className="divide-y divide-line overflow-hidden rounded-card border border-line text-sm">
            <li className="flex justify-between gap-3 px-4 py-2.5"><span>أُعيدت للزبائن مصاري من الحسابات</span><span className="tabular font-semibold" dir="ltr">{formatMoney(d.refunded)}</span></li>
            <li className="flex justify-between gap-3 px-4 py-2.5">
              <span>على حساب الزبون<span className="block text-xs text-muted">نزلت من دينه، أو صارت رصيدًا له — بدون حركة مصاري</span></span>
              <span className="tabular font-semibold" dir="ltr">{formatMoney(d.onAccount)}</span>
            </li>
            <li className="flex justify-between gap-3 bg-red-50 px-4 py-3 font-bold text-danger">
              <span>المجموع — {d.count} مرتجع{d.ownSalesOnly && ' من فواتيرك'}</span><span className="tabular" dir="ltr">{formatMoney(d.total)}</span>
            </li>
          </ul>
          <p className="text-xs leading-5 text-muted">
            المرتجع يُطرح من مبيعات اليوم الذي حصل فيه، حتى لو كانت فاتورته من يوم سابق — لذلك قد لا تظهر الفاتورة في قائمة فواتير هذه الفترة.
          </p>
          {d.rows.items.length === 0 ? <EmptyState title="لا توجد مرتجعات في هذه الفترة" /> : (
            <ul className="divide-y divide-line rounded-card border border-line">
              {d.rows.items.map((r) => <ReturnItem key={r.id} row={r} />)}
            </ul>
          )}
          <Pagination page={d.rows.page} totalPages={d.rows.totalPages} totalCount={d.rows.totalCount} pageSize={d.rows.pageSize} onChange={setPage} />
        </div>
      )}
    </Sheet>
  );
}

function ReturnItem({ row: r }: { row: ReturnRow }) {
  const { can } = useAuth();
  const how = r.settlement === 'Refund' ? `أُعيدت مصاري من ${r.refundAccount ?? 'حساب'}` : 'على حساب الزبون (من دينه أو رصيد له)';
  return (
    <li className="flex items-start justify-between gap-3 px-4 py-2.5 text-sm">
      <span className="min-w-0">
        <span className="ltr inline-block font-semibold">{r.number}</span>
        <span className="ms-2 text-xs text-muted">{formatDateTime(r.date)}</span>
        <span className="block">
          {r.customerId && can(P.CustomersManage, P.SalesCreate) ? <Link to={`/customers/${r.customerId}`} className="text-brand-700 hover:underline">{r.customerName}</Link> : r.customerName}
        </span>
        <span className="block text-xs text-muted">
          من الفاتورة{' '}
          {can(P.SalesCreate, P.SalesViewAll) ? <Link to={`/sales/${r.saleInvoiceId}`} className={cn('ltr inline-block', LINK)}>{r.invoiceNumber}</Link> : <span className="ltr inline-block">{r.invoiceNumber}</span>}
          {' '}بتاريخ {formatDate(r.invoiceDate)}
        </span>
        <ReturnLines lines={r.lines} className="my-1" />
        <span className="block text-xs text-muted">{how}{r.createdBy ? ` · سجّله ${r.createdBy}` : ''}{r.reason ? ` · ${r.reason}` : ''}</span>
      </span>
      <span className="tabular shrink-0 font-bold text-danger" dir="ltr">{formatMoney(r.total)}</span>
    </li>
  );
}
