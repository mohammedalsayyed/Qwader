import { useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { ArrowRight, Check, ChevronDown, FileSpreadsheet, Truck, X } from 'lucide-react';
import { suppliersApi, type SupplierTotals } from '@/api/stock';
import { Button } from '@/components/ui/Button';
import { DateRangeFilter, resolveRange, type DateRangeValue, type RangePreset } from '@/components/ui/DateRange';
import { Card, EmptyState, ErrorState, PageHeader, SearchInput, Spinner } from '@/components/ui/Feedback';
import { Stat } from '@/components/ui/Layout';
import { Sheet } from '@/components/ui/Sheet';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatMoney } from '@/lib/format';
import { useDebouncedValue } from '@/lib/hooks';
import { SupplierReportView } from './SupplierDetails';

const PRESETS: RangePreset[] = ['today', 'last7', 'thisMonth', 'lastMonth', 'custom', 'all'];
interface Chosen { id: number; name: string }

/**
 * «تقرير الموردين»: every supplier (or those chosen) over a period — bought, returned, paid, still owed — each one opening its
 * details (invoices, products, payments); and the same as Excel, on one sheet or a sheet for each supplier.
 */
export function SuppliersReportPage() {
  const navigate = useNavigate();
  const [range, setRange] = useState<DateRangeValue>({ preset: 'thisMonth', ...resolveRange('thisMonth') });
  const [chosen, setChosen] = useState<Chosen[]>([]);
  const [picking, setPicking] = useState(false);
  const [open, setOpen] = useState<number[]>([]);
  const [exporting, setExporting] = useState<'sheet' | 'book' | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const ready = range.preset !== 'custom' || (!!range.from && !!range.to);
  const ids = chosen.map((c) => c.id);
  const query = useQuery({
    queryKey: ['suppliers-report', ids.join(','), range.from, range.to],
    queryFn: () => suppliersApi.totals(ids, range.from, range.to),
    placeholderData: keepPreviousData,
    enabled: ready,
  });
  const download = async (kind: 'sheet' | 'book') => {
    setExporting(kind);
    setExportError(null);
    try { await suppliersApi.exportTotals(ids, range.from, range.to, kind === 'sheet'); } catch (e) { setExportError(errorMessage(e)); } finally { setExporting(null); }
  };
  const rows = query.data?.suppliers ?? [];
  const sum = (f: (s: SupplierTotals) => number) => rows.reduce((t, s) => t + f(s), 0);
  const empty = rows.length === 0;

  return (
    <div className="space-y-4">
      <button type="button" onClick={() => navigate('/suppliers')} className="flex h-10 items-center gap-1 text-sm text-muted"><ArrowRight className="size-4" /> الموردون</button>
      <PageHeader title="تقرير الموردين" subtitle="ماذا اشترينا من كل مورد، وكم دفعنا، وكم بقي له — خلال الفترة التي تختارها" />

      <Card className="space-y-3 p-4">
        <DateRangeFilter value={range} onChange={setRange} presets={PRESETS} />
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="outline" size="sm" onClick={() => setPicking(true)}><Truck className="size-4" /> {chosen.length ? 'تغيير الموردين' : 'اختيار موردين'}</Button>
          {chosen.length === 0 ? <span className="text-sm text-muted">كل الموردين</span> : (
            <>
              {chosen.map((c) => (
                <span key={c.id} className="flex items-center gap-1 rounded-full border border-line bg-canvas py-1 pe-1 ps-3 text-sm font-semibold">
                  {c.name}
                  <button type="button" aria-label={`إزالة ${c.name}`} className="rounded-full p-1 text-muted hover:text-danger" onClick={() => setChosen(chosen.filter((x) => x.id !== c.id))}><X className="size-4" /></button>
                </span>
              ))}
              <button type="button" className="text-sm font-semibold text-brand-700 hover:underline" onClick={() => setChosen([])}>كل الموردين</button>
            </>
          )}
        </div>
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" size="sm" disabled={!ready || empty} loading={exporting === 'sheet'} onClick={() => void download('sheet')}><FileSpreadsheet className="size-4" /> Excel (ورقة واحدة للطباعة)</Button>
          <Button variant="outline" size="sm" disabled={!ready || empty} loading={exporting === 'book'} onClick={() => void download('book')}><FileSpreadsheet className="size-4" /> Excel (ورقة لكل مورد)</Button>
        </div>
        {exportError && <p role="alert" className="text-sm text-danger">{exportError}</p>}
      </Card>

      {!ready ? <p className="text-sm text-muted">اختر تاريخ البداية والنهاية.</p> : query.isPending ? <Spinner /> : query.isError ? (
        <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} />
      ) : (
        <div className={cn('space-y-4', query.isFetching && 'opacity-60')}>
          <div className="grid grid-cols-2 gap-2 lg:grid-cols-4">
            <Stat label="المشتريات" value={formatMoney(sum((s) => s.bought))} hint={`${sum((s) => s.invoices)} فاتورة`} />
            <Stat label="المردودات" value={formatMoney(sum((s) => s.returned))} />
            <Stat label="المدفوع" value={formatMoney(sum((s) => s.paid - s.refunded))} />
            <Stat label="الباقي للموردين علينا" value={formatMoney(query.data.owed)} tone={query.data.owed > 0 ? 'danger' : 'default'}
              hint={query.data.ahead > 0 ? `ولنا عند موردين ${formatMoney(query.data.ahead)}` : 'حتى نهاية الفترة'} />
          </div>
          {empty ? <EmptyState icon={<Truck className="size-10" />} title="لا حركات ولا أرصدة للموردين في هذه الفترة" /> : (
            <ul className="space-y-2">
              {rows.map((s) => {
                const isOpen = open.includes(s.supplierId);
                return (
                  <li key={s.supplierId} className="overflow-hidden rounded-card border border-line bg-surface">
                    <button type="button" aria-expanded={isOpen} className="flex w-full items-center gap-3 p-4 text-start hover:bg-brand-50"
                      onClick={() => setOpen(isOpen ? open.filter((x) => x !== s.supplierId) : [...open, s.supplierId])}>
                      <span className="min-w-0 flex-1">
                        <span className="block font-bold">{s.name}</span>
                        <span className="block text-sm text-muted">
                          {[s.openingBalance + s.oldBalance !== 0 && `سابق ${formatMoney(s.openingBalance + s.oldBalance)}`, `اشترينا ${formatMoney(s.bought)} (${s.invoices} فاتورة)`,
                            s.returned !== 0 && `رجّعنا ${formatMoney(s.returned)}`, `دفعنا ${formatMoney(s.paid)}`, s.refunded !== 0 && `استرددنا ${formatMoney(s.refunded)}`].filter(Boolean).join(' · ')}
                        </span>
                      </span>
                      <span className="shrink-0 text-end">
                        <span className="block text-xs text-muted">{s.closing > 0 ? 'الباقي له' : s.closing < 0 ? 'لنا عنده' : 'الباقي'}</span>
                        <span className={cn('tabular font-bold', s.closing > 0 ? 'text-danger' : s.closing < 0 && 'text-success')}>{formatMoney(Math.abs(s.closing))}</span>
                      </span>
                      <ChevronDown className={cn('size-5 shrink-0 text-muted transition', isOpen && 'rotate-180')} aria-hidden />
                    </button>
                    {isOpen && <OneSupplier id={s.supplierId} from={range.from} to={range.to} />}
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      )}
      {picking && <SupplierPicker chosen={chosen} onClose={() => setPicking(false)} onDone={(c) => { setChosen(c); setPicking(false); }} />}
    </div>
  );
}

function OneSupplier({ id, from, to }: { id: number; from?: string; to?: string }) {
  const query = useQuery({ queryKey: ['supplier-report', id, from, to], queryFn: () => suppliersApi.report(id, from, to) });
  return (
    <div className="space-y-3 border-t border-line bg-canvas p-3">
      <Link to={`/suppliers/${id}`} className="text-sm font-semibold text-brand-700 underline">فتح صفحة المورد</Link>
      {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> : <SupplierReportView r={query.data} fetching={false} />}
    </div>
  );
}

function SupplierPicker({ chosen, onClose, onDone }: { chosen: Chosen[]; onClose: () => void; onDone: (chosen: Chosen[]) => void }) {
  const [picked, setPicked] = useState(chosen);
  const [search, setSearch] = useState('');
  const term = useDebouncedValue(search.trim());
  const query = useQuery({ queryKey: ['suppliers', 'picker', term], queryFn: () => suppliersApi.list({ search: term, page: 1, pageSize: 100 }), placeholderData: keepPreviousData });
  const toggle = (c: Chosen) => setPicked(picked.some((x) => x.id === c.id) ? picked.filter((x) => x.id !== c.id) : [...picked, c]);
  return (
    <Sheet open onClose={onClose} title="اختيار الموردين" size="lg" footer={
      <div className="grid grid-cols-2 gap-2">
        <Button block onClick={() => onDone(picked)}>{picked.length ? `عرض ${picked.length} مورد` : 'عرض كل الموردين'}</Button>
        <Button block variant="outline" disabled={!picked.length} onClick={() => setPicked([])}>إلغاء التحديد</Button>
      </div>
    }>
      <div className="space-y-3">
        <SearchInput value={search} onChange={setSearch} placeholder="ابحث بالاسم أو الجوال أو الكود" />
        {query.isPending ? <Spinner /> : query.isError ? <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} /> : query.data.items.length === 0 ? (
          <EmptyState title="لا يوجد موردون مطابقون" />
        ) : (
          <ul className="divide-y divide-line rounded-card border border-line">
            {query.data.items.map((s) => {
              const on = picked.some((x) => x.id === s.id);
              return (
                <li key={s.id}>
                  <button type="button" role="checkbox" aria-checked={on} onClick={() => toggle({ id: s.id, name: s.name })} className="flex min-h-12 w-full items-center gap-3 px-3 py-2 text-start hover:bg-brand-50">
                    <span className={cn('grid size-6 shrink-0 place-items-center rounded-md border', on ? 'border-brand-600 bg-brand-600 text-white' : 'border-line')}>{on && <Check className="size-4" aria-hidden />}</span>
                    <span className="min-w-0 flex-1 truncate font-semibold">{s.name}</span>
                    <span className="tabular text-sm text-muted">{formatMoney(s.balance)}</span>
                  </button>
                </li>
              );
            })}
          </ul>
        )}
        {query.data && query.data.totalCount > query.data.items.length && <p className="text-xs text-muted">يظهر أول {query.data.items.length} مورد؛ ابحث بالاسم لإيجاد غيرهم.</p>}
      </div>
    </Sheet>
  );
}
