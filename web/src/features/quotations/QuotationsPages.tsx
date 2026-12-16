import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, ArrowRight, Ban, FileDown, FileText, Plus, Printer, Receipt, Share2 } from 'lucide-react';
import { QUOTATION_STATE, quotationsApi, type Quotation, type QuotationState } from '@/api/sales';
import type { Settings } from '@/api/endpoints';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { Button } from '@/components/ui/Button';
import { Checkbox, Field, TextArea } from '@/components/ui/Field';
import { Badge, Card, EmptyState, ErrorState, FilterChips, PageHeader, Pagination, SearchInput, Spinner } from '@/components/ui/Feedback';
import { InfoList } from '@/components/ui/Layout';
import { Sheet } from '@/components/ui/Sheet';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatDateTime, formatMoney, formatQuantity } from '@/lib/format';
import { usePrintActions } from '@/lib/printPdf';
import { useDebouncedValue } from '@/lib/hooks';
import { useStoreSettings } from '@/lib/queries';
import { amountInWords } from '@/lib/tafqeet';
import { quotationText } from '@/features/pos/CheckoutSheet';

const PAGE_SIZE = 25;

/** «عروض الأسعار»: every quote, open ones first in mind — which still hold, which expired, which became invoices. */
export function QuotationsPage() {
  const { can } = useAuth();
  const navigate = useNavigate();
  const [search, setSearch] = useState('');
  const [state, setState] = useState<QuotationState | ''>('open');
  const [page, setPage] = useState(1);
  const term = useDebouncedValue(search.trim());
  const query = useQuery({
    queryKey: ['quotations', { term, state, page }],
    queryFn: () => quotationsApi.list({ search: term, state, page, pageSize: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  });

  return (
    <>
      <PageHeader title="عروض الأسعار" subtitle="عروض للزبائن: لا تُخصم من المخزون ولا فلوس فيها، وتحجز بضاعتها حتى انتهاء صلاحيتها"
        actions={can(P.SalesCreate) && <Button onClick={() => navigate('/pos?new=quote')}><Plus className="size-5" /> عرض سعر جديد</Button>} />
      <div className="mb-3 space-y-3">
        <SearchInput value={search} onChange={(v) => { setSearch(v); setPage(1); }} placeholder="رقم العرض أو اسم الزبون أو جواله" />
        <FilterChips value={state} onChange={(v) => { setState(v); setPage(1); }}
          options={[{ value: 'open', label: 'القائمة' }, { value: 'expired', label: 'المنتهية' }, { value: 'converted', label: 'تحوّلت لفواتير' },
            { value: 'voided', label: 'الملغاة' }, { value: '', label: 'الكل' }]} />
      </div>

      {query.isPending ? (
        <Spinner />
      ) : query.isError ? (
        <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} />
      ) : query.data.items.length === 0 ? (
        <EmptyState icon={<FileText className="size-10" />} title="لا توجد عروض أسعار"
          description="من شاشة البيع: اختر «عرض سعر» أو علّم «عرض سعر (مش فاتورة)» عند الدفع." />
      ) : (
        <>
          <ul className={cn('grid grid-cols-1 gap-2 md:grid-cols-2', query.isPlaceholderData && 'opacity-60')}>
            {query.data.items.map((q) => (
              <li key={q.id}>
                <Link to={`/quotations/${q.id}`} className="block rounded-card border border-line bg-surface p-4 hover:border-brand-200">
                  <div className="flex items-start justify-between gap-2">
                    <div className="min-w-0">
                      <p className="truncate font-semibold">{q.customerName}</p>
                      <p className="text-xs text-muted"><span className="ltr inline-block">{q.number}</span> · {formatDateTime(q.date)}</p>
                      <p className="text-xs text-muted">{q.itemCount} بند · {q.salespersonName}</p>
                    </div>
                    <span className="flex shrink-0 flex-col items-end gap-1">
                      <Badge tone={QUOTATION_STATE[q.state].tone}>{QUOTATION_STATE[q.state].label}</Badge>
                      {q.shortLines > 0 && <Badge tone="danger">الكمية ما عادت تكفي</Badge>}
                    </span>
                  </div>
                  <div className="mt-2 flex items-end justify-between gap-2">
                    <span className="text-xs text-muted">
                      {q.state === 'converted' ? <>فاتورة <span className="ltr inline-block">{q.saleNumber}</span></>
                        : q.state === 'voided' ? '' : `صالح حتى ${formatDate(q.validUntil)}`}
                    </span>
                    <span className={cn('tabular text-lg font-bold', q.state === 'voided' && 'text-muted line-through')}>{formatMoney(q.total)}</span>
                  </div>
                </Link>
              </li>
            ))}
          </ul>
          <Pagination page={query.data.page} totalPages={query.data.totalPages} totalCount={query.data.totalCount} pageSize={PAGE_SIZE} onChange={setPage} />
        </>
      )}
    </>
  );
}

export function QuotationDetailPage() {
  const id = Number(useParams().id);
  const [params, setParams] = useSearchParams();
  const { can } = useAuth();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const settings = useStoreSettings();
  const [voiding, setVoiding] = useState(false);
  const [converting, setConverting] = useState(false);
  // «خيارات الطباعة» before printing: whether «صالح حتى» shows on the page.
  const [printOptions, setPrintOptions] = useState(false);
  const [showValidity, setShowValidity] = useState(true);
  const query = useQuery({ queryKey: ['quotation', id], queryFn: () => quotationsApi.get(id) });
  const printing = usePrintActions();

  // «طباعة» from the till opens this page with ?print=1.
  useEffect(() => {
    if (params.get('print') === '1' && query.data && settings.data) {
      setParams({}, { replace: true });
      setPrintOptions(true);
    }
  }, [params, query.data, settings.data, setParams]);

  if (query.isPending) return <Spinner />;
  if (query.isError) return <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} />;
  const q = query.data;
  const open = q.state === 'open' || q.state === 'expired';
  const short = q.lines.filter((l) => l.shortage > 0);
  const pricesChanged = q.lines.some((l) => Math.abs(l.currentPrice - l.unitPrice) > 0.004);

  const share = async () => {
    const text = quotationText(q, settings.data?.storeName);
    if (navigator.share) {
      try { await navigator.share({ title: `عرض سعر ${q.number}`, text }); return; } catch { /* fall back */ }
    }
    window.open(`https://wa.me/?text=${encodeURIComponent(text)}`, '_blank', 'noopener');
  };

  return (
    <div className="mx-auto max-w-3xl">
      <div className="space-y-4 print:hidden">
        <button type="button" onClick={() => navigate(-1)} className="flex h-10 items-center gap-1 text-sm text-muted">
          <ArrowRight className="size-4" /> رجوع
        </button>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div>
            <p className="text-sm font-semibold text-brand-700">عرض سعر</p>
            <h1 className="ltr text-xl font-bold">{q.number}</h1>
            <p className="text-sm text-muted">{formatDateTime(q.date)} · {q.salespersonName}</p>
          </div>
          <Badge tone={QUOTATION_STATE[q.state].tone}>{QUOTATION_STATE[q.state].label}</Badge>
        </div>

        <div className="flex flex-wrap gap-2">
          <Button variant="outline" onClick={() => setPrintOptions(true)}><Printer className="size-4" /> طباعة / PDF</Button>
          <Button variant="outline" onClick={() => void share()}><Share2 className="size-4" /> مشاركة</Button>
          {open && can(P.SalesCreate) && <Button onClick={() => setConverting(true)}><Receipt className="size-4" /> حوّله لفاتورة</Button>}
          {open && q.canVoid && <Button variant="outline" onClick={() => setVoiding(true)}><Ban className="size-4 text-danger" /> إلغاء العرض</Button>}
        </div>

        {q.state === 'open' && short.length > 0 && (
          <p role="alert" className="flex items-start gap-2 rounded-xl bg-red-50 p-3 text-sm text-danger">
            <AlertTriangle className="mt-0.5 size-5 shrink-0" />
            <span>الكمية ما عادت تكفي: {short.map((l) => `«${l.productName}» ناقص ${formatQuantity(l.shortage)} ${l.baseUnitName}`).join('، ')}</span>
          </p>
        )}
        {q.state === 'expired' && (
          <p className="rounded-xl bg-amber-50 p-3 text-sm text-amber-900">
            انتهت صلاحية العرض في {formatDate(q.validUntil)}: البضاعة لم تعد محجوزة له. ما زال ممكنًا تحويله لفاتورة بأسعاره أو بأسعار اليوم.
          </p>
        )}
        {q.state === 'converted' && q.saleInvoiceId && (
          <Card className="flex flex-wrap items-center justify-between gap-2 border-brand-200 bg-brand-50 p-4 text-sm">
            <span>تحوّل لفاتورة <b className="ltr inline-block">{q.saleNumber}</b>{q.convertedAt && ` في ${formatDateTime(q.convertedAt)}`}</span>
            <Button size="sm" variant="outline" onClick={() => navigate(`/sales/${q.saleInvoiceId}`)}>فتح الفاتورة</Button>
          </Card>
        )}
        {q.state === 'voided' && (
          <p className="rounded-xl bg-red-50 p-3 text-sm text-danger">
            ملغى{q.voidedByName && ` — ألغاه ${q.voidedByName}`}{q.voidedAt && ` في ${formatDateTime(q.voidedAt)}`}: {q.voidReason}
          </p>
        )}

        <Card className="p-4">
          <InfoList items={[
            { label: 'الزبون', value: q.customerName },
            { label: 'الجوال', value: <span className="ltr inline-block">{q.customerPhone}</span> },
            { label: 'صالح حتى', value: formatDate(q.validUntil) },
            { label: 'نوع السعر', value: q.priceTier === 'Wholesale' ? 'جملة' : 'مفرق' },
            !!q.notes && { label: 'ملاحظات', value: q.notes },
          ]} />
        </Card>

        <Card className="divide-y divide-line">
          {q.lines.map((l) => (
            <div key={l.id} className="p-3">
              <p className="font-semibold leading-snug">{l.productName}</p>
              <div className="mt-1 flex flex-wrap items-end justify-between gap-2 text-sm">
                <span className="text-muted">
                  {formatQuantity(l.quantity)} {l.unitName} × <span className="tabular">{formatMoney(l.unitPrice)}</span>
                  {l.lineDiscount > 0 && <> · خصم <span className="tabular">{formatMoney(l.lineDiscount)}</span></>}
                </span>
                <span className="tabular font-bold">{formatMoney(l.lineTotal)}</span>
              </div>
              <p className="mt-0.5 flex flex-wrap gap-x-3 text-xs text-muted">
                <span>المتوفر الآن {formatQuantity(l.stock)} {l.baseUnitName}</span>
                {open && Math.abs(l.currentPrice - l.unitPrice) > 0.004 && (
                  <span className="font-semibold text-warning">سعر اليوم {formatMoney(l.currentPrice)}</span>
                )}
                {q.state === 'open' && l.shortage > 0 && <span className="font-semibold text-danger">ناقص {formatQuantity(l.shortage)} {l.baseUnitName}</span>}
              </p>
            </div>
          ))}
          <div className="space-y-1 p-3">
            {q.lineDiscountTotal + q.invoiceDiscount > 0 && (
              <p className="flex justify-between text-sm text-muted"><span>الخصم</span><span className="tabular">{formatMoney(q.lineDiscountTotal + q.invoiceDiscount)}</span></p>
            )}
            <p className="flex items-end justify-between"><span className="font-semibold">الإجمالي</span><span className="tabular text-2xl font-bold">{formatMoney(q.total)}</span></p>
          </div>
        </Card>
      </div>

      <PrintableQuotation q={q} store={settings.data} showValidity={showValidity} />

      {printOptions && (
        <Sheet open onClose={() => setPrintOptions(false)} title="خيارات الطباعة"
          footer={
            <div className="flex gap-2">
              <Button block size="lg" onClick={() => { setPrintOptions(false); setTimeout(() => printing.print(`عرض سعر ${q.number}`), 300); }}>
                <Printer className="size-5" /> طباعة</Button>
              <Button block size="lg" variant="outline" onClick={() => { setPrintOptions(false); setTimeout(() => printing.pdf(`عرض سعر ${q.number}`), 300); }}>
                <FileDown className="size-5" /> PDF</Button>
            </div>}>
          <Checkbox checked={showValidity} onChange={setShowValidity} label={`إظهار «صالح حتى ${formatDate(q.validUntil)}» على العرض`} />
          <p className="text-xs leading-5 text-muted">بدونها لا يظهر تاريخ الصلاحية على الورقة، وتبقى جملة «هذا عرض سعر وليس فاتورة». الصلاحية نفسها لا تتغير.</p>
        </Sheet>
      )}

      {voiding && <VoidQuotationSheet q={q} onClose={() => setVoiding(false)} onDone={(x) => {
        queryClient.setQueryData(['quotation', id], x);
        void queryClient.invalidateQueries({ queryKey: ['quotations'] });
      }} />}
      {converting && <ConvertSheet q={q} pricesChanged={pricesChanged} onClose={() => setConverting(false)}
        onPick={(prices) => navigate(`/pos?quote=${q.id}&prices=${prices}`)} />}
    </div>
  );
}

/** «حوّله لفاتورة»: with the quote's prices or today's — the seller decides, valid or expired. */
function ConvertSheet({ q, pricesChanged, onClose, onPick }: {
  q: Quotation; pricesChanged: boolean; onClose: () => void; onPick: (prices: 'quote' | 'today') => void;
}) {
  const today = q.lines.reduce((t, l) => t + l.currentPrice * l.quantity, 0);
  return (
    <Sheet open onClose={onClose} title={`تحويل ${q.number} لفاتورة`}>
      <div className="space-y-3">
        <p className="text-sm leading-6 text-muted">
          تُفتح شاشة البيع بمنتجات العرض وزبونه؛ راجع وعدّل إن لزم، ثم «الدفع». عند الاعتماد يصير العرض «تحوّل لفاتورة».
        </p>
        <button type="button" onClick={() => onPick('quote')}
          className="flex w-full items-center justify-between gap-3 rounded-xl border border-brand-300 bg-brand-50 p-4 text-start">
          <span><b>بأسعار العرض</b><span className="block text-xs text-muted">كما كُتبت للزبون (مع خصوماتها)</span></span>
          <span className="tabular text-lg font-bold">{formatMoney(q.total)}</span>
        </button>
        <button type="button" onClick={() => onPick('today')}
          className="flex w-full items-center justify-between gap-3 rounded-xl border border-line p-4 text-start">
          <span><b>بأسعار اليوم</b><span className="block text-xs text-muted">{pricesChanged ? 'تغيّرت أسعار بعض المنتجات منذ العرض' : 'نفس أسعار العرض (بدون خصوماته)'}</span></span>
          <span className="tabular text-lg font-bold">{formatMoney(today)}</span>
        </button>
      </div>
    </Sheet>
  );
}

function VoidQuotationSheet({ q, onClose, onDone }: { q: Quotation; onClose: () => void; onDone: (q: Quotation) => void }) {
  const toast = useToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const save = useMutation({
    mutationFn: () => quotationsApi.void(q.id, reason.trim()),
    onSuccess: (x) => { onDone(x); toast.success('أُلغي عرض السعر، ولم تعد بضاعته محجوزة'); onClose(); },
    onError: (e) => setError(errorMessage(e)),
  });
  return (
    <Sheet open onClose={onClose} title={`إلغاء عرض السعر ${q.number}`}
      footer={<Button block size="lg" variant="danger" loading={save.isPending} onClick={() => (reason.trim() ? save.mutate() : setError('سبب الإلغاء مطلوب'))}>تأكيد الإلغاء</Button>}>
      <div className="space-y-3">
        <p className="text-sm leading-6 text-muted">لا مخزون ولا فلوس تتحرك. يبقى العرض ظاهرًا بحالة «ملغى»، وتتحرر بضاعته المحجوزة.</p>
        <Field label="سبب الإلغاء" required error={error}>
          {(fid, d) => <TextArea id={fid} aria-describedby={d} rows={2} value={reason} onChange={(e) => { setReason(e.target.value); setError(undefined); }} />}
        </Field>
      </div>
    </Sheet>
  );
}

/** The A4 page handed to the customer: the store, who it is for, the goods and prices, «صالح حتى», and that it is not an invoice. */
function PrintableQuotation({ q, store, showValidity }: { q: Quotation; store?: Settings; showValidity: boolean }) {
  return (
    <article data-print-doc className="hidden text-[13px] text-black print:block">
      <header className="flex items-start justify-between border-b-2 border-black pb-3">
        <div className="flex items-center gap-4">
          <img src="/brand/mark.png" alt="" className="h-16 w-auto [print-color-adjust:exact]" width={400} height={200} />
          <div>
            <p className="text-xl font-bold">{store?.storeName}</p>
            {store?.storeAddress && <p>{store.storeAddress}</p>}
            {store?.storePhone && <p className="ltr text-end">{store.storePhone}</p>}
          </div>
        </div>
        <div className="text-end">
          <p className="text-2xl font-bold">عرض سعر</p>
          <p className="ltr">{q.number}</p>
          <p>التاريخ: {formatDate(q.date)}</p>
          {showValidity && <p className="font-bold">صالح حتى: {formatDate(q.validUntil)}</p>}
          {q.state === 'voided' && <p className="font-bold">ملغى</p>}
        </div>
      </header>
      <p className="my-3 text-[14px]">
        السيد/ة: <b>{q.customerName}</b> — جوال: <span className="ltr inline-block">{q.customerPhone}</span>
      </p>
      <table className="w-full border-collapse">
        <thead>
          <tr className="border-y border-black">
            <th className="py-1.5 text-start">#</th>
            <th className="py-1.5 text-start">الصنف</th>
            <th className="py-1.5 text-center">الكمية</th>
            <th className="py-1.5 text-center">السعر</th>
            <th className="py-1.5 text-center">الخصم</th>
            <th className="py-1.5 text-end">المجموع</th>
          </tr>
        </thead>
        <tbody>
          {q.lines.map((l, i) => (
            <tr key={l.id} className="border-b border-gray-300 break-inside-avoid">
              <td className="py-1.5">{i + 1}</td>
              <td className="py-1.5">{l.productName}</td>
              <td className="tabular py-1.5 text-center">{formatQuantity(l.quantity)} {l.unitName}</td>
              <td className="tabular py-1.5 text-center">{formatMoney(l.unitPrice)}</td>
              <td className="tabular py-1.5 text-center">{l.lineDiscount > 0 ? formatMoney(l.lineDiscount) : '—'}</td>
              <td className="tabular py-1.5 text-end">{formatMoney(l.lineTotal)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="ms-auto mt-3 w-64 space-y-1">
        {q.invoiceDiscount > 0 && <p className="flex justify-between"><span>خصم</span><span className="tabular">{formatMoney(q.invoiceDiscount)}</span></p>}
        <p className="flex justify-between border-t border-black pt-1 text-base font-bold"><span>الإجمالي</span><span className="tabular">{formatMoney(q.total)}</span></p>
      </div>
      <p className="mt-3 rounded border border-black p-2">{amountInWords(q.total)}</p>
      {q.notes && <p className="mt-3"><b>ملاحظات:</b> {q.notes}</p>}
      <section className="mt-4 break-inside-avoid rounded-lg border-2 border-black p-3 text-[14px] leading-7">
        <p className="font-bold">هذا عرض سعر وليس فاتورة.</p>
        <p>{showValidity && `الأسعار سارية حتى ${formatDate(q.validUntil)}، و`}الكميات حسب المتوفر عند الشراء.</p>
      </section>
      {store?.invoiceFooter && <p className="mt-8 text-center">{store.invoiceFooter}</p>}
      <p className="mt-2 text-center text-[11px] text-gray-500">الموظف: {q.salespersonName}</p>
    </article>
  );
}
