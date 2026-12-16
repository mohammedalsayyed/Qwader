import { domToCanvas } from 'modern-screenshot';
import { useToast } from '@/components/ui/Toast';

/**
 * Printing and PDF for the A4 documents (invoice, quote, voucher, statement, reports).
 *
 * The app installed from the home screen (Android and iPhone alike) has no print window: `window.print()` does nothing there.
 * So «طباعة» there makes the same A4 page as a PDF and opens the share menu (a printer, WhatsApp, Files…); in the browser it is
 * the print window as before. «PDF» makes the file on any device.
 *
 * The page is what the print would show: the element marked `data-print-doc` (the A4 layout of a document) or the page's
 * <main>, with the `print:` classes applied (what is hidden on paper is left out, what only paper shows is shown).
 */

/** The app installed on a phone or tablet (opened from its icon on the home screen, not in the browser). */
export function isInstalledApp(): boolean {
  const standalone = matchMedia('(display-mode: standalone), (display-mode: fullscreen), (display-mode: minimal-ui)').matches
    || (navigator as Navigator & { standalone?: boolean }).standalone === true;
  const mobile = /Android|iPhone|iPad|iPod/i.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
  return standalone && mobile;
}

/** «طباعة»: the print window; in the installed app, the PDF in the share menu. */
export async function printPage(fileName: string): Promise<void> {
  if (!isInstalledApp()) {
    window.print();
    return;
  }
  await sharePdf(fileName);
}

/** The page as a PDF: shared (a printer, WhatsApp, saving…) where the device can, otherwise downloaded. */
export async function sharePdf(fileName: string): Promise<void> {
  const name = `${fileName.replace(/[\\/:*?"<>|]+/g, '-').trim()}.pdf`;
  const blob = await withOverlay(renderPdf);
  const file = new File([blob], name, { type: 'application/pdf' });
  if (!navigator.canShare?.({ files: [file] })) return download(blob, name);
  try {
    await navigator.share({ files: [file], title: fileName });
  } catch (e) {
    if ((e as Error).name === 'AbortError') return; // closed by the user
    // The phone allows the share menu only right after a tap, and drawing the page took longer (or it was opened by
    // ?print=1 with no tap): one more tap on «مشاركة / طباعة» opens it with the file ready.
    if ((e as Error).name === 'NotAllowedError') return askToShare(file, fileName, blob);
    download(blob, name);
  }
}

function download(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob);
  const a = Object.assign(document.createElement('a'), { href: url, download: name });
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}

/** «الملف جاهز»: a button that opens the share menu (a tap of its own), or closes. */
function askToShare(file: File, title: string, blob: Blob) {
  const box = document.createElement('div');
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-label', 'ملف PDF جاهز');
  box.dir = 'rtl';
  Object.assign(box.style, {
    position: 'fixed', inset: '0', zIndex: '9999', display: 'flex', alignItems: 'center', justifyContent: 'center',
    background: 'rgba(0,0,0,0.45)', font: '16px "IBM Plex Sans Arabic", sans-serif',
  } satisfies Partial<CSSStyleDeclaration>);
  const card = document.createElement('div');
  Object.assign(card.style, {
    background: '#fff', color: '#0f172a', borderRadius: '16px', padding: '20px', width: 'min(22rem, calc(100vw - 2rem))',
    display: 'flex', flexDirection: 'column', gap: '12px', textAlign: 'center',
  } satisfies Partial<CSSStyleDeclaration>);
  const text = document.createElement('p');
  text.textContent = 'ملف PDF جاهز';
  text.style.fontWeight = '600';
  const button = (label: string, primary: boolean) => {
    const b = document.createElement('button');
    b.type = 'button';
    b.textContent = label;
    Object.assign(b.style, {
      height: '48px', borderRadius: '12px', font: 'inherit', fontWeight: '700', cursor: 'pointer',
      background: primary ? '#073060' : '#fff', color: primary ? '#fff' : '#073060', border: '1px solid #073060',
    } satisfies Partial<CSSStyleDeclaration>);
    return b;
  };
  const share = button('مشاركة / طباعة', true);
  const close = button('إغلاق', false);
  share.onclick = () => {
    box.remove();
    navigator.share({ files: [file], title }).catch((e: Error) => {
      if (e.name !== 'AbortError') download(blob, file.name);
    });
  };
  close.onclick = () => box.remove();
  card.append(text, share, close);
  box.append(card);
  document.body.appendChild(box);
  share.focus();
}

// ------------------------------------------------------------------ the A4 page

/** A4 with the print's 12 mm margins, in CSS pixels (96 per inch) and PDF points (72 per inch). */
const PAGE_W_PT = 595.28;
const PAGE_H_PT = 841.89;
const MARGIN_PT = 34.02; // 12 mm
const CONTENT_W_PX = Math.round(((PAGE_W_PT - 2 * MARGIN_PT) * 96) / 72); // 703
const CONTENT_H_PX = ((PAGE_H_PT - 2 * MARGIN_PT - 14) * 96) / 72; // room left for the page number

/** What a `print:` class becomes on the PDF page (written out so Tailwind keeps these classes). */
const PRINT_CLASSES: Record<string, string> = {
  'print:block': 'block',
  'print:flex': 'flex',
  'print:p-0': 'p-0',
  'print:overflow-visible': 'overflow-visible',
  'print:no-underline': 'no-underline',
};

function asPrinted(root: HTMLElement) {
  for (const el of [root, ...root.querySelectorAll<HTMLElement>('*')]) {
    const classes = (el.getAttribute('class') ?? '').split(/\s+/);
    if (classes.includes('print:hidden')) {
      el.remove();
      continue;
    }
    const shown = classes.filter((c) => PRINT_CLASSES[c]);
    if (shown.length === 0) continue;
    // Shown on paper: what hides it on the screen goes.
    if (shown.some((c) => c === 'print:block' || c === 'print:flex'))
      for (const c of classes) if (c === 'hidden' || c.endsWith(':hidden')) el.classList.remove(c);
    for (const c of shown) el.classList.add(PRINT_CLASSES[c]);
  }
}

async function renderPdf(): Promise<Blob> {
  const source = document.querySelector<HTMLElement>('[data-print-doc]') ?? document.querySelector<HTMLElement>('main');
  if (!source) throw new Error('لا يوجد ما يُطبع في هذه الصفحة');
  const clone = source.cloneNode(true) as HTMLElement;
  asPrinted(clone);
  clone.style.margin = '0';
  clone.style.padding = '0';
  clone.style.maxWidth = 'none';

  const holder = document.createElement('div');
  holder.dir = 'rtl';
  Object.assign(holder.style, {
    position: 'fixed', top: '0', left: '-20000px', width: `${CONTENT_W_PX}px`, padding: '0 6px', boxSizing: 'border-box', background: '#fff', color: '#000',
  } satisfies Partial<CSSStyleDeclaration>);
  holder.appendChild(clone);

  // Paper is white: the night theme is left for the moment the page is drawn (the overlay covers the screen meanwhile).
  const root = document.documentElement;
  const theme = root.dataset.theme;
  delete root.dataset.theme;
  document.body.appendChild(holder);
  try {
    await document.fonts.ready;
    await Promise.all([...holder.querySelectorAll('img')].map((img) => img.decode().catch(() => undefined)));
    const height = holder.scrollHeight;
    // Sharp text, within what a phone's canvas allows (the iPhone's: about 16 million pixels in all).
    const scale = Math.max(0.6, Math.min(2, 30_000 / Math.max(height, 1), Math.sqrt(16_000_000 / (CONTENT_W_PX * Math.max(height, 1)))));
    const canvas = await domToCanvas(holder, { scale, backgroundColor: '#ffffff', width: CONTENT_W_PX, height });
    return await toPdf(canvas, scale);
  } finally {
    holder.remove();
    if (theme) root.dataset.theme = theme;
  }
}

/** A row with no ink (all near white): a page may end there without cutting a line of text in two. */
function blankRow(ctx: CanvasRenderingContext2D, width: number, y: number) {
  const row = ctx.getImageData(0, y, width, 1).data;
  for (let i = 0; i < row.length; i += 8) if (row[i] < 235 || row[i + 1] < 235 || row[i + 2] < 235) return false;
  return true;
}

async function toPdf(canvas: HTMLCanvasElement, scale: number): Promise<Blob> {
  const ctx = canvas.getContext('2d', { willReadFrequently: true })!;
  const pageHeight = Math.floor(CONTENT_H_PX * scale);
  const cuts: [number, number][] = [];
  for (let y = 0; y < canvas.height;) {
    let end = Math.min(y + pageHeight, canvas.height);
    if (end < canvas.height) {
      // Back up to the nearest blank row (up to a quarter of a page), so lines are not cut.
      for (let b = end; b > end - pageHeight / 4; b--) if (blankRow(ctx, canvas.width, b)) { end = b; break; }
    }
    cuts.push([y, end]);
    y = end;
  }

  const pages: { jpeg: Uint8Array; width: number; height: number }[] = [];
  for (const [from, to] of cuts) {
    const page = document.createElement('canvas');
    page.width = canvas.width;
    page.height = to - from;
    const p = page.getContext('2d')!;
    p.fillStyle = '#fff';
    p.fillRect(0, 0, page.width, page.height);
    p.drawImage(canvas, 0, from, canvas.width, page.height, 0, 0, canvas.width, page.height);
    const blob = await new Promise<Blob>((ok, fail) => page.toBlob((b) => (b ? ok(b) : fail(new Error('تعذّر تجهيز الصفحة'))), 'image/jpeg', 0.92));
    pages.push({ jpeg: new Uint8Array(await blob.arrayBuffer()), width: page.width, height: page.height });
  }
  return buildPdf(pages);
}

/** A PDF of one JPEG per A4 page (inside the margins, from the top), numbered «1 / 3» at the bottom when there are several. */
export function buildPdf(pages: { jpeg: Uint8Array; width: number; height: number }[]): Blob {
  const enc = new TextEncoder();
  const parts: Uint8Array[] = [];
  const offsets: number[] = [];
  let length = 0;
  const put = (x: string | Uint8Array) => {
    const b = typeof x === 'string' ? enc.encode(x) : x;
    parts.push(b);
    length += b.length;
  };
  const obj = (n: number, ...body: (string | Uint8Array)[]) => {
    offsets[n] = length;
    put(`${n} 0 obj\n`);
    body.forEach(put);
    put('\nendobj\n');
  };

  put(new Uint8Array([37, 80, 68, 70, 45, 49, 46, 52, 10, 37, 226, 227, 207, 211, 10])); // %PDF-1.4 + binary marker
  const pageObj = (i: number) => 4 + i * 3;
  obj(1, '<< /Type /Catalog /Pages 2 0 R >>');
  obj(2, `<< /Type /Pages /Count ${pages.length} /Kids [${pages.map((_, i) => `${pageObj(i)} 0 R`).join(' ')}] >>`);
  obj(3, '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>');
  const contentWidth = PAGE_W_PT - 2 * MARGIN_PT;
  pages.forEach((page, i) => {
    const h = (contentWidth * page.height) / page.width;
    const y = PAGE_H_PT - MARGIN_PT - h;
    const number = `${i + 1} / ${pages.length}`;
    const content = `q ${contentWidth.toFixed(2)} 0 0 ${h.toFixed(2)} ${MARGIN_PT} ${y.toFixed(2)} cm /Im${i} Do Q`
      + (pages.length > 1 ? `\nBT /F1 9 Tf 0.33 g ${(PAGE_W_PT / 2 - number.length * 2.5).toFixed(2)} 18 Td (${number}) Tj ET` : '');
    obj(pageObj(i), `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${PAGE_W_PT} ${PAGE_H_PT}] `
      + `/Resources << /XObject << /Im${i} ${pageObj(i) + 2} 0 R >> /Font << /F1 3 0 R >> >> /Contents ${pageObj(i) + 1} 0 R >>`);
    obj(pageObj(i) + 1, `<< /Length ${content.length} >>\nstream\n${content}\nendstream`);
    obj(pageObj(i) + 2, `<< /Type /XObject /Subtype /Image /Width ${page.width} /Height ${page.height} /ColorSpace /DeviceRGB `
      + `/BitsPerComponent 8 /Filter /DCTDecode /Length ${page.jpeg.length} >>\nstream\n`, page.jpeg, '\nendstream');
  });

  const count = 4 + pages.length * 3;
  const xref = length;
  put(`xref\n0 ${count}\n0000000000 65535 f \n`);
  for (let n = 1; n < count; n++) put(`${String(offsets[n]).padStart(10, '0')} 00000 n \n`);
  put(`trailer\n<< /Size ${count} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
  return new Blob(parts as BlobPart[], { type: 'application/pdf' });
}

/** «جاري تجهيز PDF…» over the screen while the page is drawn. */
async function withOverlay<T>(work: () => Promise<T>): Promise<T> {
  const overlay = document.createElement('div');
  overlay.setAttribute('role', 'status');
  overlay.textContent = 'جاري تجهيز PDF…';
  Object.assign(overlay.style, {
    position: 'fixed', inset: '0', zIndex: '9999', display: 'flex', alignItems: 'center', justifyContent: 'center',
    background: 'rgba(255,255,255,0.96)', color: '#073060', font: '600 18px "IBM Plex Sans Arabic", sans-serif',
  } satisfies Partial<CSSStyleDeclaration>);
  document.body.appendChild(overlay);
  try {
    return await work();
  } finally {
    overlay.remove();
  }
}

/** «طباعة» and «PDF» (by the file's name), with a message if the PDF could not be made. */
export function usePrintActions() {
  const toast = useToast();
  const run = (work: (name: string) => Promise<void>) => (fileName: string) => {
    work(fileName).catch((e) => toast.error(`تعذّر تجهيز PDF: ${(e as Error).message}`));
  };
  return { print: run(printPage), pdf: run(sharePdf) };
}
