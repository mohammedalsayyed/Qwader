import { Suspense, useEffect, useState, type ReactNode } from 'react';
import { Spinner } from '@/components/ui/Feedback';
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router';
import { Banknote, BellRing, ChevronDown, Download, KeyRound, LogOut, Menu, PanelRightClose, PanelRightOpen, Search, ShoppingCart, UserCircle2 } from 'lucide-react';
import { IosInstallSheet, OfflineBanner, useInstall } from '@/app/pwa';
import { Credit } from './Credit';
import { TestBanner } from './TestBanner';
import { ACCESS_CHANGED, useAuth } from '@/auth/AuthProvider';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useToast } from '@/components/ui/Toast';
import { api } from '@/api/client';
import { ProfitLockProvider } from '@/features/profit/ProfitLock';
import { payrollApi } from '@/api/payroll';
import { cn } from '@/lib/cn';
import { Sheet } from '@/components/ui/Sheet';
import { BOTTOM_TABS, NAV_GROUP_LABELS, NAV_ITEMS, type NavItem } from './navigation';
import { GlobalSearchButton, NotificationsButton, ThemeButton } from './TopBarTools';
import { OfflineSync, QueuedSalesChip } from '@/features/pos/OfflineSales';

const STORE_NAME = 'معرض قويدر';

function useVisibleNav() {
  const { can } = useAuth();
  const visible = (anyOf: NavItem['anyOf'], allOf: NavItem['allOf'] = []) =>
    (anyOf.length === 0 || can(...anyOf)) && allOf.every((p) => can(p));
  return {
    items: NAV_ITEMS.filter((i) => visible(i.anyOf, i.allOf)),
    tabs: BOTTOM_TABS.filter((t) => visible(t.anyOf)),
  };
}

function groupItems(items: NavItem[]) {
  return (Object.keys(NAV_GROUP_LABELS) as NavItem['group'][])
    .map((g) => ({ group: g, label: NAV_GROUP_LABELS[g], items: items.filter((i) => i.group === g) }))
    .filter((g) => g.items.length > 0);
}

export function AppLayout() {
  const [moreOpen, setMoreOpen] = useState(false);
  const { items, tabs } = useVisibleNav();
  const location = useLocation();
  useAccessChanges();
  const groups = groupItems(items);

  const tabPaths = new Set(tabs.map((t) => t.to));
  const moreActive = !tabPaths.has(location.pathname) && !tabs.some((t) => t.to !== '/' && location.pathname.startsWith(t.to));

  return (
    <ProfitLockProvider>
    <div className="min-h-dvh lg:flex">
      {/* Desktop: fixed sidebar */}
      <Sidebar groups={groups} />

      <div className="flex min-w-0 flex-1 flex-col">
        <OfflineSync />
        <TestBanner />
        <OfflineBanner />
        <TopBar />
        {/* The till uses the whole width (its third column lists the invoices put aside); other pages keep a reading width. */}
        <main className={cn('mx-auto w-full flex-1 px-4 pt-4 pb-page lg:px-8 lg:pb-10 print:p-0', location.pathname.startsWith('/pos') ? 'max-w-[1700px]' : 'max-w-6xl')}>
          <Suspense fallback={<Spinner />}>
            <Outlet />
          </Suspense>
        </main>
      </div>

      {/* Phone/tablet: bottom tab bar, the till in the middle */}
      <BottomBar tabs={tabs} moreActive={moreActive} onMore={() => setMoreOpen(true)} />
      <MoreSheet open={moreOpen} groups={groups} onClose={() => setMoreOpen(false)} />
    </div>
    </ProfitLockProvider>
  );
}

type Group = ReturnType<typeof groupItems>[number];

/** Remembered on this device only: a convenience, not data. */
function useStored<T>(key: string, initial: T): [T, (v: T) => void] {
  const [value, setValue] = useState<T>(() => {
    try { const raw = localStorage.getItem(key); return raw == null ? initial : (JSON.parse(raw) as T); } catch { return initial; }
  });
  const set = (v: T) => { setValue(v); try { localStorage.setItem(key, JSON.stringify(v)); } catch { /* private mode */ } };
  return [value, set];
}

const isActive = (to: string, path: string) => (to === '/' ? path === '/' : path === to || path.startsWith(to + '/'));

/**
 * The computer's sidebar: groups that fold (the one holding the open page stays open), the open page marked in the brand
 * colour, and a narrow mode with icons only; both remembered on this device.
 */
function Sidebar({ groups }: { groups: Group[] }) {
  const { user } = useAuth();
  const { pathname } = useLocation();
  const [narrow, setNarrow] = useStored('nav-narrow', false);
  const [folded, setFolded] = useStored<string[]>('nav-folded', []);
  const toggle = (g: string) => setFolded(folded.includes(g) ? folded.filter((x) => x !== g) : [...folded, g]);
  const initials = (user?.fullName ?? '').trim().split(/\s+/).slice(0, 2).map((w) => w[0]).join(' ');
  return (
    <aside className={cn('sticky top-0 hidden h-dvh shrink-0 flex-col border-e border-line bg-surface transition-[width] duration-200 lg:flex print:hidden',
      narrow ? 'w-[76px]' : 'w-[264px]')}>
      <Link to="/" className={cn('flex h-16 shrink-0 items-center gap-3 border-b border-line', narrow ? 'justify-center px-2' : 'px-4')} title={STORE_NAME}>
        <span className="grid size-10 shrink-0 place-items-center overflow-hidden rounded-xl bg-white ring-1 ring-line">
          <img src="/brand/mark.png" alt="" className="h-6 w-auto" width={400} height={200} />
        </span>
        {!narrow && (
          <span className="min-w-0 leading-tight">
            <span className="block truncate font-bold">{STORE_NAME}</span>
            <span className="block truncate text-xs text-muted">للأدوات والأجهزة المنزلية</span>
          </span>
        )}
      </Link>

      <nav className="flex-1 overflow-y-auto px-3 py-3" aria-label="القائمة الرئيسية">
        {groups.map((g, i) => {
          const holdsActive = g.items.some((it) => isActive(it.to, pathname));
          const open = narrow || holdsActive || !folded.includes(g.group);
          return (
            <div key={g.group} className={cn(i > 0 && (narrow ? 'mt-2 border-t border-line pt-2' : 'mt-3'))}>
              {!narrow && (
                <button type="button" onClick={() => toggle(g.group)} aria-expanded={open} disabled={holdsActive}
                  className="flex h-8 w-full items-center justify-between rounded-lg px-3 text-[11px] font-bold tracking-wide text-muted uppercase hover:text-ink disabled:hover:text-muted">
                  {g.label}
                  {!holdsActive && <ChevronDown className={cn('size-4 transition-transform', !open && 'rotate-90')} aria-hidden />}
                </button>
              )}
              {open && <div className="space-y-0.5">{g.items.map((item) => <SideLink key={item.to} item={item} narrow={narrow} />)}</div>}
            </div>
          );
        })}
      </nav>

      <div className="shrink-0 space-y-2 border-t border-line p-3">
        <div className={cn('flex items-center gap-2', narrow && 'flex-col')}>
          <span className="grid size-9 shrink-0 place-items-center rounded-full bg-brand-600 text-sm font-bold text-white" aria-hidden>{initials || '؟'}</span>
          {!narrow && (
            <span className="min-w-0 flex-1 leading-tight">
              <span className="block truncate text-sm font-semibold">{user?.fullName}</span>
              <span className="ltr block truncate text-xs text-muted">{user?.userName}</span>
            </span>
          )}
          <button type="button" onClick={() => setNarrow(!narrow)} className="grid size-9 shrink-0 place-items-center rounded-lg text-muted hover:bg-canvas hover:text-ink"
            aria-label={narrow ? 'توسيع القائمة' : 'تصغير القائمة'} title={narrow ? 'توسيع القائمة' : 'تصغير القائمة'}>
            {narrow ? <PanelRightOpen className="size-5" /> : <PanelRightClose className="size-5" />}
          </button>
        </div>
        {!narrow && <Credit className="text-[11px] leading-4 text-muted" />}
      </div>
    </aside>
  );
}

function SideLink({ item, narrow }: { item: NavItem; narrow: boolean }) {
  return (
    <NavLink
      to={item.to}
      end={item.to === '/'}
      title={narrow ? item.label : undefined}
      aria-label={narrow ? item.label : undefined}
      className={({ isActive: active }) =>
        cn(
          'group relative flex h-10 items-center gap-3 rounded-xl text-[14.5px] font-medium transition',
          narrow ? 'justify-center' : 'px-3',
          active ? 'bg-brand-600 text-white shadow-sm' : 'text-ink hover:bg-canvas',
        )
      }
    >
      {({ isActive: active }) => (
        <>
          <item.icon className={cn('size-[19px] shrink-0', active ? 'text-white' : 'text-muted group-hover:text-brand-700')} aria-hidden />
          {!narrow && <span className="truncate">{item.label}</span>}
        </>
      )}
    </NavLink>
  );
}

/** The phone's bottom bar: the main screens, «بيع» raised in the middle when the user may sell, and «المزيد». */
function BottomBar({ tabs, moreActive, onMore }: { tabs: typeof BOTTOM_TABS; moreActive: boolean; onMore: () => void }) {
  const pos = tabs.find((t) => t.to === '/pos');
  const rest = tabs.filter((t) => t.to !== '/pos');
  const cells: ReactNode[] = rest.map((t) => (
    <NavLink key={t.to} to={t.to} end={t.to === '/'} className="flex h-16 flex-col items-center justify-center gap-0.5 text-[11px] font-semibold">
      {({ isActive: active }) => (
        <>
          <span className={cn('grid h-8 w-14 place-items-center rounded-full transition', active ? 'bg-brand-100 text-brand-800' : 'text-muted')}>
            <t.icon className="size-[22px]" aria-hidden />
          </span>
          <span className={active ? 'text-brand-800' : 'text-muted'}>{t.label}</span>
        </>
      )}
    </NavLink>
  ));
  cells.push(
    <button key="more" type="button" onClick={onMore} className="flex h-16 flex-col items-center justify-center gap-0.5 text-[11px] font-semibold">
      <span className={cn('grid h-8 w-14 place-items-center rounded-full transition', moreActive ? 'bg-brand-100 text-brand-800' : 'text-muted')}>
        <Menu className="size-[22px]" aria-hidden />
      </span>
      <span className={moreActive ? 'text-brand-800' : 'text-muted'}>المزيد</span>
    </button>,
  );
  if (pos) {
    cells.splice(Math.ceil(cells.length / 2), 0, (
      <NavLink key="pos" to="/pos" className="relative flex h-16 flex-col items-center justify-end pb-1.5 text-[11px] font-bold" aria-label="بيع">
        {({ isActive: active }) => (
          <>
            <span className={cn('absolute -top-5 grid size-14 place-items-center rounded-full text-white shadow-lg ring-4 ring-surface transition',
              active ? 'bg-accent-700' : 'bg-accent-600')}>
              <ShoppingCart className="size-6" aria-hidden />
            </span>
            <span className="text-accent-700">بيع</span>
          </>
        )}
      </NavLink>
    ));
  }
  return (
    <nav className="pb-safe fixed inset-x-0 bottom-0 z-40 border-t border-line bg-surface/95 shadow-[0_-4px_16px_rgba(0,0,0,0.06)] backdrop-blur lg:hidden print:hidden"
      aria-label="التنقل السريع">
      <div className="mx-auto grid max-w-lg" style={{ gridTemplateColumns: `repeat(${cells.length}, minmax(0, 1fr))` }}>{cells}</div>
    </nav>
  );
}

/** «المزيد» on the phone: every section, found by typing, as an app launcher grouped by subject. */
function MoreSheet({ open, groups, onClose }: { open: boolean; groups: Group[]; onClose: () => void }) {
  const [q, setQ] = useState('');
  const { pathname } = useLocation();
  const term = q.trim();
  const shown = groups.map((g) => ({ ...g, items: term ? g.items.filter((i) => i.label.includes(term)) : g.items })).filter((g) => g.items.length > 0);
  const close = () => { setQ(''); onClose(); };
  return (
    <Sheet open={open} onClose={close} title="كل الأقسام" size="lg">
      <label className="relative mb-4 block">
        <Search className="pointer-events-none absolute inset-y-0 start-3 my-auto size-5 text-muted" aria-hidden />
        <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="ابحث عن قسم…" aria-label="ابحث عن قسم"
          className="h-11 w-full rounded-xl border border-line bg-canvas ps-10 pe-3 text-[15px] outline-none focus:border-brand-500 focus:bg-surface" />
      </label>
      {shown.length === 0 && <p className="py-8 text-center text-sm text-muted">لا يوجد قسم بهذا الاسم</p>}
      {shown.map((g) => (
        <section key={g.group} className="mb-5">
          <h3 className="mb-2 px-1 text-xs font-bold text-muted">{g.label}</h3>
          <div className="grid grid-cols-4 gap-x-1 gap-y-3 rounded-2xl bg-canvas p-3">
            {g.items.map((item) => {
              const active = isActive(item.to, pathname);
              return (
                <Link key={item.to} to={item.to} onClick={close} className="flex flex-col items-center gap-1.5 text-center">
                  <span className={cn('grid size-12 place-items-center rounded-2xl shadow-sm ring-1 transition',
                    active ? 'bg-brand-600 text-white ring-brand-600' : 'bg-surface text-brand-700 ring-line')}>
                    <item.icon className="size-[22px]" aria-hidden />
                  </span>
                  <span className={cn('text-[11.5px] leading-tight font-medium', active && 'font-bold text-brand-800')}>{item.label}</span>
                </Link>
              );
            })}
          </div>
        </section>
      ))}
      <Credit className="mt-2 border-t border-line pt-4 text-muted" />
    </Sheet>
  );
}

function TopBar() {
  const { user, logout } = useAuth();
  // «بياناتي المالية» is offered only to someone on the payroll (not, say, the system administrator).
  const myPayroll = useQuery({ queryKey: ['payroll', 'me'], queryFn: payrollApi.mine, staleTime: 5 * 60_000, enabled: !!user });
  const [menuOpen, setMenuOpen] = useState(false);
  const [iosHelp, setIosHelp] = useState(false);
  const install = useInstall();
  const navigate = useNavigate();

  return (
    <header className="sticky top-0 z-30 flex h-[calc(4rem+env(safe-area-inset-top))] items-center pt-[env(safe-area-inset-top)] justify-between gap-2 border-b border-line bg-surface/95 px-4 backdrop-blur lg:px-8 print:hidden">
      <Link to="/" className="flex min-w-0 items-center gap-2 lg:hidden">
        <img src="/brand/mark.png" alt="" className="h-8 w-auto shrink-0" width={400} height={200} />
        <span className="truncate font-bold whitespace-nowrap">{STORE_NAME}</span>
      </Link>

      <div className="hidden lg:block"><GlobalSearchButton /></div>
      <div className="flex items-center gap-1">
      <QueuedSalesChip />
      <div className="lg:hidden"><GlobalSearchButton /></div>
      <ThemeButton />
      <NotificationsButton />
      <button
        type="button"
        onClick={() => setMenuOpen(true)}
        className="flex h-11 items-center gap-2 rounded-xl px-2 hover:bg-black/5"
        aria-label="الحساب الشخصي"
      >
        <UserCircle2 className="size-7 text-brand-700" aria-hidden />
        <span className="hidden max-w-40 truncate text-sm font-medium sm:block">{user?.fullName}</span>
      </button>
      </div>

      <Sheet open={menuOpen} onClose={() => setMenuOpen(false)} title="الحساب الشخصي">
        <div className="mb-4 rounded-2xl bg-canvas p-4">
          <p className="font-bold">{user?.fullName}</p>
          <p className="ltr text-sm text-muted">{user?.userName}</p>
        </div>
        <button
          type="button"
          className="flex h-12 w-full items-center gap-3 rounded-xl px-3 text-start hover:bg-canvas"
          onClick={() => {
            setMenuOpen(false);
            navigate('/account/change-password');
          }}
        >
          <KeyRound className="size-5 text-muted" /> تغيير كلمة المرور
        </button>
        <button
          type="button"
          className="flex h-12 w-full items-center gap-3 rounded-xl px-3 text-start hover:bg-canvas"
          onClick={() => {
            setMenuOpen(false);
            navigate('/account/notifications');
          }}
        >
          <BellRing className="size-5 text-muted" /> الإشعارات على هذا الجهاز
        </button>
        {myPayroll.data && (
          <button
            type="button"
            className="flex h-12 w-full items-center gap-3 rounded-xl px-3 text-start hover:bg-canvas"
            onClick={() => {
              setMenuOpen(false);
              navigate('/account/payroll');
            }}
          >
            <Banknote className="size-5 text-muted" /> بياناتي المالية
          </button>
        )}
        {install.available && (
          <button
            type="button"
            className="flex h-12 w-full items-center gap-3 rounded-xl px-3 text-start hover:bg-canvas"
            onClick={() => {
              setMenuOpen(false);
              if (install.needsIosInstructions) setIosHelp(true);
              else void install.prompt();
            }}
          >
            <Download className="size-5 text-muted" /> تثبيت التطبيق على هذا الجهاز
          </button>
        )}
        <button
          type="button"
          className="flex h-12 w-full items-center gap-3 rounded-xl px-3 text-start text-danger hover:bg-red-50"
          onClick={() => void logout()}
        >
          <LogOut className="size-5" /> تسجيل الخروج
        </button>
      </Sheet>
      {iosHelp && <IosInstallSheet onClose={() => setIosHelp(false)} />}
    </header>
  );
}

/**
 * An administrator changed this user's permissions while the app was open: the server refused the old ones, the app took the
 * new ones; here the screens follow — back to the home screen (the page open may no longer be allowed), every list read again
 * (costs and profits shown or hidden as now allowed), and a note.
 */
function useAccessChanges() {
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  useEffect(() => {
    const changed = () => {
      navigate('/', { replace: true });
      void queryClient.invalidateQueries();
      toast.info('تم تحديث صلاحياتك');
    };
    window.addEventListener(ACCESS_CHANGED, changed);
    // A light check every 20 seconds while the app is on screen, so a change shows without waiting for the next action.
    const timer = setInterval(() => {
      if (document.visibilityState === 'visible' && navigator.onLine) void api('/health').catch(() => undefined);
    }, 20_000);
    return () => {
      window.removeEventListener(ACCESS_CHANGED, changed);
      clearInterval(timer);
    };
  }, [navigate, queryClient, toast]);
}
