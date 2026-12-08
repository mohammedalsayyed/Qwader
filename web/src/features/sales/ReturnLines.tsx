import type { ReturnLine } from '@/api/sales';
import { cn } from '@/lib/cn';
import { formatMoney, formatQuantity } from '@/lib/format';

/** The products of one return: name × quantity (unit), its value, and «تالف» when it did not go back on the shelf. */
export function ReturnLines({ lines, className }: { lines?: ReturnLine[]; className?: string }) {
  if (!lines?.length) return null;
  return (
    <ul className={cn('space-y-0.5 text-xs', className)}>
      {lines.map((l, i) => (
        <li key={i} className="flex items-center justify-between gap-3">
          <span className="min-w-0">
            <span className="font-semibold">{l.productName}</span>
            <span className="text-muted"> × <span className="tabular">{formatQuantity(l.quantity)}</span> {l.unit}</span>
            {l.condition === 'Damaged' && <span className="ms-1.5 rounded bg-danger/10 px-1 text-danger">تالف</span>}
          </span>
          <span className="tabular shrink-0 text-muted" dir="ltr">{formatMoney(l.total)}</span>
        </li>
      ))}
    </ul>
  );
}
