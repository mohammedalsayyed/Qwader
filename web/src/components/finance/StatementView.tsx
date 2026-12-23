import { Fragment, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { FileDown, FileSpreadsheet, Printer } from 'lucide-react';
import type { Statement, StatementItem, StatementLine } from '@/api/stock';
import { Button } from '@/components/ui/Button';
import { DateRangeFilter, type DateRangeValue } from '@/components/ui/DateRange';
import { Checkbox } from '@/components/ui/Field';
import { EmptyState, ErrorState, Spinner } from '@/components/ui/Feedback';
import { cn } from '@/lib/cn';
import { errorMessage } from '@/lib/forms';
import { formatDate, formatMoney, formatQuantity } from '@/lib/format';
import { usePrintActions } from '@/lib/printPdf';

function sourceLink(sourceType: string, sourceId: number | null): string | null {
  if (!sourceId) return null;
  if (sourceType === 'PurchaseInvoice') return `/purchases/${sourceId}`;
  if (sourceType === 'SaleInvoice') return `/sales/${sourceId}`;
  return null;
}

/** How the statement's columns and balance read for one side (a supplier, a customer). */
export interface StatementWords {
  /** The column that adds to the balance: «علينا (فاتورة)» for a supplier. */
  increase: string;
  /** The column that takes from it: «دفعنا». */
  decrease: string;
  /** The last row: «الباقي له». */
  owed: string;
  /** A balance below zero, written as a positive amount after it: «لنا عنده». */
  negative: string;
}

/**
 * A party's statement as a notebook page: every invoice and payment in order, with what is owed after each one, and under each
 * invoice what it was made of. A table on a wide page (and on paper), cards on a phone. Used for suppliers and customers.
 */
export function StatementView({
  queryKey,
  load,
  debitLabel,
  creditLabel,
  balanceHint,
  increases = 'credit',
  words,
  exportExcel,
  exportExcelSheet,
}: {
  queryKey: unknown[];
  load: (from?: string, to?: string) => Promise<Statement>;
  debitLabel: string;
  creditLabel: string;
  balanceHint?: string;
  /** The side that adds to the balance: a customer's purchases (debit), what the store owes a supplier (credit). */
  increases?: 'debit' | 'credit';
  words: StatementWords;
  /** «Excel»: the statement of the period chosen as a workbook. */
  exportExcel?: (from?: string, to?: string) => Promise<void>;
  /** A second file: everything on one printed sheet under the store's name. */
  exportExcelSheet?: (from?: string, to?: string) => Promise<void>;
}) {
  const [exporting, setExporting] = useState<'book' | 'sheet' | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const [details, setDetails] = useState(true);
  const printing = usePrintActions();
  const [range, setRange] = useState<DateRangeValue>({ preset: 'all' });
  const run = async (kind: 'book' | 'sheet', exporter: (from?: string, to?: string) => Promise<void>) => {
    setExporting(kind);
    setExportError(null);
    try { await exporter(range.from, range.to); } catch (e) { setExportError(errorMessage(e)); } finally { setExporting(null); }
  };
  const query = useQuery({
    queryKey: [...queryKey, range.from, range.to],
    queryFn: () => load(range.from, range.to),
    placeholderData: keepPreviousData,
  });

  const up = (l: StatementLine) => (increases === 'credit' ? l.credit : l.debit);
  const down = (l: StatementLine) => (increases === 'credit' ? l.debit : l.credit);
  const balance = (b: number) => (b < -0.004 ? `${words.negative} ${formatMoney(-b)}` : formatMoney(b));

  return (
    // The PDF is the statement itself, from its title (not the party's page around it).
    <div data-print-doc className="@container space-y-3">
      <div className="space-y-2 print:hidden">
        <DateRangeFilter value={range} onChange={setRange} />
        {(exportExcel || exportExcelSheet) && (
          <div className="flex flex-wrap gap-2">
            {exportExcelSheet && (
              <Button variant="outline" size="sm" loading={exporting === 'sheet'} onClick={() => void run('sheet', exportExcelSheet)}>
                <FileSpreadsheet className="size-4" /> Excel (ورقة واحدة للطباعة)
              </Button>
            )}
            {exportExcel && (
              <Button variant="outline" size="sm" loading={exporting === 'book'} onClick={() => void run('book', exportExcel)}>
                <FileSpreadsheet className="size-4" /> Excel (عدة أوراق)
              </Button>
            )}
          </div>
        )}
        {exportError && <p role="alert" className="text-sm text-danger">{exportError}</p>}
      </div>
      {query.isPending ? (
        <Spinner />
      ) : query.isError ? (
        <ErrorState message={errorMessage(query.error)} onRetry={() => void query.refetch()} />
      ) : (
        <div className={cn('space-y-3', query.isFetching && 'opacity-60')}>
          <h2 className="hidden text-lg font-bold print:block">
            كشف حساب: {query.data.partyName} {query.data.from ? `من ${formatDate(query.data.from)}` : ''} إلى {formatDate(query.data.to)}
          </h2>
          <div className="grid grid-cols-2 gap-2 @xl:grid-cols-4">
            <Summary label="الرصيد الافتتاحي" value={balance(query.data.openingBalance)} />
            <Summary label={debitLabel} value={formatMoney(query.data.totalDebit)} />
            <Summary label={creditLabel} value={formatMoney(query.data.totalCredit)} />
            <Summary label="الرصيد الختامي" value={balance(query.data.closingBalance)} strong />
          </div>
          {balanceHint && <p className="text-xs text-muted">{balanceHint}</p>}

          {query.data.lines.length === 0 ? (
            <EmptyState title="لا توجد حركات في هذه الفترة" />
          ) : (
            <>
              {query.data.lines.some((l) => l.items?.length) && (
                <div className="print:hidden">
                  <Checkbox checked={details} onChange={setDetails} label="إظهار تفاصيل كل فاتورة (الأصناف)" />
                </div>
              )}

              {/* Wide page and paper: the notebook's table. */}
              <table className="hidden w-full border-collapse overflow-hidden rounded-card border border-line bg-surface text-sm @2xl:table">
                <thead className="bg-canvas text-muted">
                  <tr>
                    <Th>التاريخ</Th>
                    <Th>البيان</Th>
                    <Th end>{words.increase}</Th>
                    <Th end>{words.decrease}</Th>
                    <Th end>الرصيد بعدها</Th>
                  </tr>
                </thead>
                <tbody>
                  <tr className="border-t border-line bg-canvas/60">
                    <td className="px-3 py-2" />
                    <td className="px-3 py-2 font-semibold">رصيد بداية الفترة</td>
                    <td /><td />
                    <Td end strong>{balance(query.data.openingBalance)}</Td>
                  </tr>
                  {query.data.lines.map((l, i) => (
                    <Fragment key={i}>
                      <tr className="break-inside-avoid border-t border-line align-top">
                        <Td nowrap>{formatDate(l.date)}</Td>
                        <td className="px-3 py-2"><What line={l} /></td>
                        <Td end className="text-danger">{up(l) > 0 && formatMoney(up(l))}</Td>
                        <Td end className="text-success">{down(l) > 0 && formatMoney(down(l))}</Td>
                        <Td end strong>{balance(l.balance)}</Td>
                      </tr>
                      {details && !!l.items?.length && (
                        <tr className="break-inside-avoid">
                          <td />
                          <td colSpan={4} className="px-3 pb-3"><Items items={l.items} /></td>
                        </tr>
                      )}
                    </Fragment>
                  ))}
                </tbody>
                <tfoot>
                  <tr className="border-t-2 border-ink/30 bg-brand-50 font-bold">
                    <td />
                    <td className="px-3 py-2.5">{words.owed}</td>
                    <Td end>{formatMoney(increases === 'credit' ? query.data.totalCredit : query.data.totalDebit)}</Td>
                    <Td end>{formatMoney(increases === 'credit' ? query.data.totalDebit : query.data.totalCredit)}</Td>
                    <Td end className="text-base">{balance(query.data.closingBalance)}</Td>
                  </tr>
                </tfoot>
              </table>

              {/* Phone: one card for each line, the balance after it large. */}
              <ul className="divide-y divide-line rounded-card border border-line bg-surface @2xl:hidden">
                {query.data.lines.map((l, i) => (
                  <li key={i} className="space-y-2 p-3 break-inside-avoid">
                    <div className="flex items-start justify-between gap-3">
                      <div className="min-w-0">
                        <What line={l} />
                        <p className="text-xs text-muted">{formatDate(l.date)}</p>
                      </div>
                      <div className="shrink-0 text-end">
                        {up(l) > 0 && <p className="tabular font-semibold text-danger">+{formatMoney(up(l))}</p>}
                        {down(l) > 0 && <p className="tabular font-semibold text-success">−{formatMoney(down(l))}</p>}
                      </div>
                    </div>
                    {details && !!l.items?.length && <Items items={l.items} />}
                    <p className="flex justify-between rounded-lg bg-canvas px-3 py-1.5 text-sm">
                      <span className="text-muted">الرصيد بعدها</span>
                      <b className="tabular">{balance(l.balance)}</b>
                    </p>
                  </li>
                ))}
                <li className="flex justify-between bg-brand-50 p-3 font-bold">
                  <span>{words.owed}</span>
                  <span className="tabular">{balance(query.data.closingBalance)}</span>
                </li>
              </ul>
            </>
          )}
          <div className="flex flex-wrap gap-2 print:hidden">
            <Button variant="outline" onClick={() => printing.print(`كشف حساب ${query.data.partyName}`)}>
              <Printer className="size-4" /> طباعة الكشف
            </Button>
            <Button variant="outline" onClick={() => printing.pdf(`كشف حساب ${query.data.partyName}`)}>
              <FileDown className="size-4" /> PDF
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}

/** What the line is: its kind, the document's number (opening it), and its note. */
function What({ line }: { line: StatementLine }) {
  const link = sourceLink(line.sourceType, line.sourceId);
  return (
    <div className="min-w-0">
      <p className="font-semibold">
        {line.type}
        {line.reference && <> {link
          ? <Link to={link} className="ltr ms-1 inline-block text-sm font-medium text-brand-700 underline print:no-underline">{line.reference}</Link>
          : <span className="ltr ms-1 inline-block text-sm font-medium text-muted">{line.reference}</span>}</>}
      </p>
      {line.description && <p className="text-xs text-muted">{line.description}</p>}
    </div>
  );
}

/** An invoice's items: name, quantity × price = total; a discount on the whole invoice last. */
function Items({ items }: { items: StatementItem[] }) {
  return (
    <table className="w-full rounded-lg bg-canvas text-xs">
      <thead className="text-muted">
        <tr>
          <th className="px-2 py-1 text-start font-semibold">الصنف</th>
          <th className="px-2 py-1 text-end font-semibold">الكمية</th>
          <th className="px-2 py-1 text-end font-semibold">السعر</th>
          <th className="px-2 py-1 text-end font-semibold">المجموع</th>
        </tr>
      </thead>
      <tbody>
        {items.map((it, i) => (
          <tr key={i} className="border-t border-line/70">
            <td className="px-2 py-1">{it.name}</td>
            <td className="tabular px-2 py-1 text-end whitespace-nowrap">{it.quantity ? `${formatQuantity(it.quantity)}${it.unit ? ` ${it.unit}` : ''}` : ''}</td>
            <td className="tabular px-2 py-1 text-end whitespace-nowrap">{it.quantity ? formatMoney(it.price) : ''}</td>
            <td className={cn('tabular px-2 py-1 text-end whitespace-nowrap', it.total < 0 && 'text-success')}>
              {it.total < 0 ? `−${formatMoney(-it.total)}` : formatMoney(it.total)}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function Th({ children, end }: { children: ReactNode; end?: boolean }) {
  return <th className={cn('px-3 py-2 font-semibold', end ? 'text-end' : 'text-start')}>{children}</th>;
}

function Td({ children, end, strong, nowrap, className }: { children?: ReactNode; end?: boolean; strong?: boolean; nowrap?: boolean; className?: string }) {
  return <td className={cn('tabular px-3 py-2', end && 'text-end whitespace-nowrap', strong && 'font-bold', nowrap && 'whitespace-nowrap', className)}>{children}</td>;
}

function Summary({ label, value, strong }: { label: string; value: string; strong?: boolean }) {
  return (
    <div className="rounded-xl border border-line bg-surface p-3">
      <p className="text-xs text-muted">{label}</p>
      <p className={cn('tabular', strong ? 'text-lg font-bold' : 'font-semibold')}>{value}</p>
    </div>
  );
}
