import { useState, type ReactNode } from 'react';
import { Check, Copy, TriangleAlert } from 'lucide-react';
import { Card } from '@/components/ui/Feedback';
import { cn } from '@/lib/cn';

/** `danger`: a mistake that changes the books (stock counted twice, costs or debts wrong) — red, so it is read first. */
export function Section({ title, children, danger }: { title: string; children: ReactNode; danger?: boolean }) {
  return (
    <Card className={cn('space-y-3 p-5 text-[15px] leading-7', danger && 'border-2 border-danger bg-red-50/60')}>
      <h2 className={cn('flex items-center gap-2 text-lg font-bold', danger && 'text-danger')}>
        {danger && <TriangleAlert className="size-5 shrink-0" aria-hidden />}
        {title}
      </h2>
      {children}
    </Card>
  );
}

/** A sentence to paste as-is, with a copy button (the field it goes into is in another screen). */
export function CopyNote({ label, text }: { label: string; text: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="space-y-2 rounded-xl border border-danger/40 bg-surface p-3">
      <p className="text-sm font-semibold">{label}</p>
      <div className="flex flex-wrap items-center gap-2">
        <p className="min-w-0 flex-1 rounded-lg bg-red-50 px-3 py-2 font-bold text-danger">«{text}»</p>
        <button type="button" className="inline-flex h-10 items-center gap-1.5 rounded-lg border border-line px-3 text-sm font-medium hover:bg-canvas"
          onClick={() => void navigator.clipboard?.writeText(text).then(() => { setCopied(true); setTimeout(() => setCopied(false), 2000); }, () => undefined)}>
          {copied ? <Check className="size-4 text-success" aria-hidden /> : <Copy className="size-4" aria-hidden />}
          {copied ? 'نُسخت' : 'نسخ'}
        </button>
      </div>
    </div>
  );
}

export function Table({ head, rows }: { head: string[]; rows: ReactNode[][] }) {
  return (
    <div className="overflow-x-auto rounded-xl border border-line">
      <table className="w-full text-sm">
        <thead className="bg-canvas text-muted">
          <tr>{head.map((h) => <th key={h} className="px-3 py-2 text-start font-semibold">{h}</th>)}</tr>
        </thead>
        <tbody className="divide-y divide-line">
          {rows.map((cells, i) => (
            <tr key={i} className="align-top">
              {cells.map((c, j) => <td key={j} className="px-3 py-2.5">{c}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
