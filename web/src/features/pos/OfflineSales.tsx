import { useEffect } from 'react';
import { Link, useLocation } from 'react-router';
import { useQueryClient } from '@tanstack/react-query';
import { CloudOff, CloudUpload, RotateCcw, Trash2 } from 'lucide-react';
import { useOnline } from '@/app/pwa';
import { useAuth } from '@/auth/AuthProvider';
import { P } from '@/auth/permissions';
import { Button } from '@/components/ui/Button';
import { Card, EmptyState, PageHeader } from '@/components/ui/Feedback';
import { useConfirm } from '@/components/ui/Confirm';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { formatDateTime, formatMoney, formatQuantity } from '@/lib/format';
import { applyOfflineChanges, discardQueued, refreshOfflineData, retryQueued, snapshotAge, syncQueue, useOfflineState, type QueuedSale } from '@/lib/offline';

// Full copy now and then; changes (stock, prices, balances) every few seconds at the till, so the copy is current when
// the connection drops there; elsewhere in the app once a minute is enough (and keeps the server's load low).
const REFRESH_EVERY = 30 * 60_000;
const CHANGES_AT_TILL = 5_000;
const CHANGES_ELSEWHERE = 60_000;
const SYNC_EVERY = 15_000;

/** True when the till must work from the device's copy: no connection, or the server could not be reached at start. */
export function useIsOffline() {
  const { status } = useAuth();
  return !useOnline() || status === 'offline';
}

/**
 * Keeps the device's copy fresh and sends queued sales. Mounted once in the app layout (and in the offline shell).
 * Offline, it also lends the saved accounts and settings to the screens that read them, so checkout still opens.
 */
export function OfflineSync() {
  const { status, user, can } = useAuth();
  const online = useOnline();
  const queryClient = useQueryClient();
  const { loaded, snapshot } = useOfflineState();
  const canSell = can(P.SalesCreate);
  const ready = status === 'authenticated' && online && canSell && !!user;
  const atTill = useLocation().pathname.startsWith('/pos');

  // A fresh copy now if missing, old or someone else's; then only the changes every few seconds.
  useEffect(() => {
    if (!ready || !loaded) return;
    const refresh = () => void refreshOfflineData(user).catch(() => undefined);
    const update = () => { if (document.visibilityState === 'visible') void applyOfflineChanges(user).catch(() => undefined); };
    const fullAge = snapshot?.fullAt ? Date.now() - Date.parse(snapshot.fullAt) : Infinity;
    if (!snapshot || snapshot.user.id !== user.id || !snapshot.cursor || fullAge > REFRESH_EVERY) refresh();
    else update();
    const full = setInterval(refresh, REFRESH_EVERY);
    const changes = setInterval(update, atTill ? CHANGES_AT_TILL : CHANGES_ELSEWHERE);
    document.addEventListener('visibilitychange', update);
    return () => {
      clearInterval(full);
      clearInterval(changes);
      document.removeEventListener('visibilitychange', update);
    };
    // Re-run only on session/connection changes, not every time the copy is refreshed.
  }, [ready, loaded, user?.id, atTill]);

  // Send queued sales the moment the connection returns, then every few seconds while any wait.
  useEffect(() => {
    if (!ready || !loaded) return;
    const sync = async () => {
      if ((await syncQueue(user.id)) > 0) {
        for (const k of ['sales', 'sales-summary', 'products', 'customers', 'notifications', 'inventory-summary']) void queryClient.invalidateQueries({ queryKey: [k] });
        void applyOfflineChanges(user).catch(() => undefined);
      }
    };
    void sync();
    const timer = setInterval(() => void sync(), SYNC_EVERY);
    return () => clearInterval(timer);
  }, [ready, loaded, user, queryClient]);

  // Offline only: checkout reads accounts and settings through the usual queries. Marked as old (updatedAt 0) so the
  // live lists replace them as soon as the connection returns; online, the server's lists are always used.
  const offline = useIsOffline();
  useEffect(() => {
    if (!snapshot || !offline) return;
    if (!queryClient.getQueryData(['lookups'])) queryClient.setQueryData(['lookups'], snapshot.lookups, { updatedAt: 0 });
    if (!queryClient.getQueryData(['settings'])) queryClient.setQueryData(['settings'], snapshot.settings, { updatedAt: 0 });
  }, [snapshot, offline, queryClient]);

  return null;
}

/** Top-bar chip while this user has sales waiting to be sent. */
export function QueuedSalesChip() {
  const { user } = useAuth();
  const { queue } = useOfflineState();
  const mine = queue.filter((q) => q.userId === user?.id);
  if (mine.length === 0) return null;
  const failed = mine.some((q) => q.error);
  return (
    <Link to="/pos/queue" className={cn('inline-flex h-9 items-center gap-1.5 rounded-lg px-2.5 text-xs font-semibold',
      failed ? 'bg-red-50 text-danger' : 'bg-amber-50 text-amber-800')}>
      {failed ? <CloudOff className="size-4" /> : <CloudUpload className="size-4" />}
      {mine.length} {failed ? 'فاتورة لم تُرسل' : 'بانتظار الإرسال'}
    </Link>
  );
}

/** What a queued sale holds (its lines and payments), so a refused one can be checked or made again by hand. */
function QueuedDetails({ sale }: { sale: QueuedSale }) {
  const { snapshot } = useOfflineState();
  const name = (id: number) => snapshot?.products.find((p) => p.id === id)?.displayName ?? `منتج رقم ${id}`;
  const account = (id: number) => snapshot?.lookups.accounts.find((a) => a.id === id)?.name ?? `حساب رقم ${id}`;
  const i = sale.input;
  return (
    <details className="mt-2 rounded-lg border border-line p-2.5 text-sm">
      <summary className="cursor-pointer font-semibold">تفاصيل الفاتورة</summary>
      <ul className="mt-2 space-y-1">
        {i.lines.map((l, n) => (
          <li key={n} className="flex justify-between gap-3">
            <span>{name(l.productId)}{l.productUnitId ? ' (وحدة إضافية)' : ''}</span>
            <span className="tabular shrink-0" dir="ltr">{formatQuantity(l.quantity)} × {formatMoney(l.unitPrice)}{l.lineDiscount ? ` − ${formatMoney(l.lineDiscount)}` : ''}</span>
          </li>
        ))}
        {i.invoiceDiscount > 0 && <li className="flex justify-between"><span>خصم الفاتورة</span><span className="tabular">{formatMoney(i.invoiceDiscount)}</span></li>}
        {i.payments.map((p, n) => (
          <li key={`p${n}`} className="flex justify-between text-muted"><span>دفعة إلى {account(p.accountId)}</span><span className="tabular">{formatMoney(p.amount)}</span></li>
        ))}
        {i.payments.length === 0 && <li className="text-muted">بدون دفعة (آجل)</li>}
      </ul>
    </details>
  );
}

/** Sales made without internet that are still on this device: waiting, or refused by the server with its reason. */
export function OfflineQueuePage() {
  const { user } = useAuth();
  const offline = useIsOffline();
  const toast = useToast();
  const confirm = useConfirm();
  const { queue, snapshot } = useOfflineState();
  const mine = queue.filter((q) => q.userId === user?.id);
  const age = snapshotAge(snapshot);

  const sendNow = async () => {
    if (!user) return;
    const sent = await syncQueue(user.id);
    toast.success(sent > 0 ? `تم إرسال ${sent} فاتورة` : 'لم يُرسل شيء — تحقق من الاتصال');
  };

  return (
    <div className="mx-auto max-w-2xl space-y-4">
      <PageHeader title="فواتير بدون إنترنت" />
      <Card className="space-y-1 p-4 text-sm">
        <p>الفواتير التي تُعمل بدون إنترنت تُحفظ على هذا الجهاز وتُرسل تلقائيًا عند عودة الاتصال، وتأخذ رقمها النهائي عندها.</p>
        <p className="text-muted">
          {snapshot ? `آخر تحديث لبيانات البيع: ${formatDateTime(snapshot.generatedAt)}` : 'لا توجد بيانات بيع محفوظة على هذا الجهاز بعد.'}
          {snapshot && !age.usable && ' — انتهت صلاحيتها، اتصل بالإنترنت لتحديثها.'}
        </p>
      </Card>
      {mine.length === 0 ? (
        <EmptyState icon={<CloudUpload className="size-10" />} title="لا توجد فواتير بانتظار الإرسال" />
      ) : (
        <>
          {!offline && <Button block variant="secondary" onClick={() => void sendNow()}><CloudUpload className="size-4" /> إرسال الآن</Button>}
          <ul className="space-y-2">
            {mine.map((q) => (
              <li key={q.key} className={cn('rounded-card border bg-surface p-4', q.error ? 'border-red-200' : 'border-line')}>
                <div className="flex items-start justify-between gap-3">
                  <div className="min-w-0">
                    <p className="ltr text-start font-bold">{q.number}</p>
                    <p className="text-sm text-muted">{q.customerName} · {formatDateTime(q.createdAt)}</p>
                  </div>
                  <span className="tabular shrink-0 font-bold">{formatMoney(q.total)}</span>
                </div>
                {q.error ? (
                  <>
                    <p className="mt-2 rounded-lg bg-red-50 p-2.5 text-sm text-danger">رفضها الخادم: {q.error}</p>
                    {q.error === 'يرجى تصحيح الحقول المشار إليها' && (
                      <p className="mt-1 text-xs text-muted">اضغط «إعادة المحاولة» ليظهر السبب بالتفصيل.</p>
                    )}
                    <QueuedDetails sale={q} />
                    <div className="mt-2 flex gap-2">
                      <Button size="sm" variant="secondary" onClick={() => void retryQueued(q.key).then(() => (offline ? undefined : sendNow()))}><RotateCcw className="size-4" /> إعادة المحاولة</Button>
                      <Button size="sm" variant="ghost" className="text-danger"
                        onClick={async () => {
                          if (await confirm({ title: 'حذف الفاتورة', message: `لن تُسجَّل الفاتورة ${q.number} في النظام. البضاعة والمبلغ لن يظهرا في الحسابات.`, confirmLabel: 'حذف', danger: true }))
                            await discardQueued(q.key);
                        }}>
                        <Trash2 className="size-4" /> حذف
                      </Button>
                    </div>
                  </>
                ) : (
                  <p className="mt-2 text-xs text-amber-800">بانتظار الإرسال</p>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );
}
