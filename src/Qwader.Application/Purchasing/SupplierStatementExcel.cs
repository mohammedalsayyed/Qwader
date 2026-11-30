using Qwader.Application.Abstractions;
using Qwader.Application.Settings;

namespace Qwader.Application.Purchasing;

public interface ISupplierStatementExcel
{
    /// <summary>
    /// The supplier's report (<see cref="ISupplierReportService"/>) as Excel: several sheets — «الملخص», «فواتير الشراء» (the list, then
    /// each invoice in its own section: صنف | عدد | سعر | إجمالي), «كشف الحساب», «الدفعات» — or everything on one printed sheet
    /// under the store's name (<paramref name="singleSheet"/>).
    /// </summary>
    Task<(byte[] File, string FileName)> BuildAsync(int supplierId, DateOnly? from, DateOnly? to, CancellationToken ct = default, bool singleSheet = false);

    /// <summary>
    /// «تقرير الموردين» as Excel, for the suppliers chosen (none = all that have anything): the totals of each, then each one's
    /// details — all on one sheet, or a sheet for each supplier.
    /// </summary>
    Task<(byte[] File, string FileName)> BuildManyAsync(IReadOnlyCollection<int> supplierIds, DateOnly? from, DateOnly? to, bool singleSheet, CancellationToken ct = default);
}

public sealed class SupplierStatementExcel(ISupplierReportService reports, ISettingsService settings, IExcelService excel, IClock clock) : ISupplierStatementExcel
{
    public async Task<(byte[] File, string FileName)> BuildAsync(int supplierId, DateOnly? from, DateOnly? to, CancellationToken ct = default, bool singleSheet = false)
    {
        var r = await reports.ReportAsync(supplierId, from, to, ct);
        var period = Period(r.From, r.To);
        var posted = r.Posted.ToList();
        var sections = new Sections(r, clock);

        List<ExcelRow> Heading(string title)
        {
            var rows = new List<ExcelRow> { ExcelRow.Title(title), ExcelRow.Data("المورد", r.Name), ExcelRow.Data("رقم المورد", r.Code) };
            if (!string.IsNullOrWhiteSpace(r.Phone)) rows.Add(ExcelRow.Data("الجوال", r.Phone));
            rows.Add(ExcelRow.Data("الفترة", period));
            rows.Add(ExcelRow.Data("تاريخ الكشف", $"{clock.ToLocal(clock.UtcNow):yyyy-MM-dd HH:mm}"));
            rows.Add(ExcelRow.Blank);
            return rows;
        }
        if (singleSheet)
        {
            // One printed sheet: the store's name on top, then the summary, the invoices list, each invoice, the payments and the statement.
            var rows = await BrandAsync(ct);
            rows.AddRange(Heading($"كشف حساب مورد — {r.Name}"));
            rows.Add(ExcelRow.Section("الملخص"));
            rows.AddRange(sections.Summary());
            rows.Add(ExcelRow.Blank);
            rows.Add(ExcelRow.Section($"فواتير الشراء ({posted.Count})"));
            rows.AddRange(sections.InvoiceList());
            rows.Add(ExcelRow.Blank);
            foreach (var inv in r.Invoices) { rows.AddRange(sections.Invoice(inv)); rows.Add(ExcelRow.Blank); }
            rows.Add(ExcelRow.Section("الدفعات للمورد"));
            rows.AddRange(sections.Payments());
            rows.Add(ExcelRow.Blank);
            rows.Add(ExcelRow.Section("كشف الحساب (كل الحركات)"));
            rows.AddRange(sections.Ledger());
            rows.Add(ExcelRow.Blank);
            rows.Add(ExcelRow.Note(ClosingNote));
            return (excel.WriteSheets([new ExcelSheet("كشف المورد", [48, 14, 18, 18, 16], rows, Report: true)]),
                $"supplier-{r.Code}-{r.To:yyyyMMdd}-sheet.xlsx");
        }

        var summary = Heading($"كشف حساب المورد: {r.Name}");
        summary.AddRange(sections.Summary());
        summary.Add(ExcelRow.Blank);
        summary.Add(ExcelRow.Note("التفاصيل في الأوراق: «فواتير الشراء» (قائمة الفواتير ثم كل فاتورة في قسم)، «كشف الحساب»، «الدفعات». " + ClosingNote));
        var invoiceRows = new List<ExcelRow> { ExcelRow.Title($"فواتير الشراء من {r.Name} — {period}") };
        invoiceRows.AddRange(sections.InvoiceList());
        invoiceRows.Add(ExcelRow.Blank);
        foreach (var inv in r.Invoices) { invoiceRows.AddRange(sections.Invoice(inv)); invoiceRows.Add(ExcelRow.Blank); }
        var ledger = new List<ExcelRow> { ExcelRow.Title($"كشف حساب المورد: {r.Name} — {period}") };
        ledger.AddRange(sections.Ledger());
        var payments = new List<ExcelRow> { ExcelRow.Title($"الدفعات للمورد: {r.Name} — {period}") };
        payments.AddRange(sections.Payments());

        return (excel.WriteSheets(
        [
            new ExcelSheet("الملخص", [34, 22], summary),
            new ExcelSheet("فواتير الشراء", [48, 14, 18, 16, 18], invoiceRows),
            new ExcelSheet("كشف الحساب", [48, 14, 18, 18, 16], ledger),
            new ExcelSheet("الدفعات", [14, 20, 40, 20, 16], payments),
        ]), $"supplier-{r.Code}-{r.To:yyyyMMdd}.xlsx");
    }

    private const string ClosingNote = "الرصيد الموجب = علينا للمورد، والسالب = لنا عنده. الفواتير والسندات الملغاة لا تُحسب في المجاميع.";

    private static string Period(DateOnly? from, DateOnly to) =>
        from is null ? $"من البداية حتى {to:yyyy-MM-dd}" : $"من {from:yyyy-MM-dd} حتى {to:yyyy-MM-dd}";

    /// <summary>The store's name, address and phone at the top of a printed sheet.</summary>
    private async Task<List<ExcelRow>> BrandAsync(CancellationToken ct)
    {
        var store = await settings.GetAsync(ct);
        var rows = new List<ExcelRow> { ExcelRow.Brand(string.IsNullOrWhiteSpace(store.StoreName) ? "معرض قويدر" : store.StoreName) };
        var contact = string.Join(" · ", new[] { store.StoreAddress, store.StorePhone }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (contact.Length > 0) rows.Add(ExcelRow.Subtitle(contact));
        rows.Add(ExcelRow.Blank);
        return rows;
    }

    public async Task<(byte[] File, string FileName)> BuildManyAsync(IReadOnlyCollection<int> supplierIds, DateOnly? from, DateOnly? to, bool singleSheet, CancellationToken ct = default)
    {
        var totals = await reports.TotalsAsync(supplierIds, from, to, ct);
        var period = Period(totals.From, totals.To);
        var details = new List<SupplierReportDto>();
        foreach (var s in totals.Suppliers) details.Add(await reports.ReportAsync(s.SupplierId, from, to, ct));

        var rows = await BrandAsync(ct);
        rows.Add(ExcelRow.Title($"تقرير الموردين — {period}"));
        rows.Add(ExcelRow.Data("عدد الموردين", totals.Suppliers.Count));
        rows.Add(ExcelRow.Data("تاريخ التقرير", $"{clock.ToLocal(clock.UtcNow):yyyy-MM-dd HH:mm}"));
        rows.Add(ExcelRow.Blank);
        rows.Add(ExcelRow.Section("ملخص الموردين"));
        rows.Add(ExcelRow.Header("المورد", "الرصيد السابق", "المشتريات", "المردودات", "المدفوع", "الباقي"));
        // Before the period and before the system are both what was already there; refunds are taken off what was paid.
        rows.AddRange(totals.Suppliers.Select(s => ExcelRow.Data(s.Name, s.OpeningBalance + s.OldBalance, s.Bought, -s.Returned, s.Refunded - s.Paid, s.Closing)));
        rows.Add(ExcelRow.Total("المجموع", totals.Suppliers.Sum(s => s.OpeningBalance + s.OldBalance), totals.Suppliers.Sum(s => s.Bought),
            -totals.Suppliers.Sum(s => s.Returned), totals.Suppliers.Sum(s => s.Refunded - s.Paid), totals.Suppliers.Sum(s => s.Closing)));
        rows.Add(ExcelRow.Highlight("الباقي للموردين علينا", totals.Owed));
        if (totals.Ahead != 0) rows.Add(ExcelRow.Highlight("لنا عند الموردين (دفعنا أكثر)", totals.Ahead));
        rows.Add(ExcelRow.Blank);

        List<ExcelRow> One(SupplierReportDto r)
        {
            var sections = new Sections(r, clock);
            var block = new List<ExcelRow> { ExcelRow.Section("الملخص") };
            block.AddRange(sections.Summary());
            block.Add(ExcelRow.Blank);
            block.Add(ExcelRow.Section($"فواتير الشراء ({r.Posted.Count()})"));
            block.AddRange(sections.InvoiceList());
            block.Add(ExcelRow.Blank);
            foreach (var inv in r.Invoices) { block.AddRange(sections.Invoice(inv)); block.Add(ExcelRow.Blank); }
            block.Add(ExcelRow.Section("الدفعات للمورد"));
            block.AddRange(sections.Payments());
            block.Add(ExcelRow.Blank);
            block.Add(ExcelRow.Section("كشف الحساب (كل الحركات)"));
            block.AddRange(sections.Ledger());
            block.Add(ExcelRow.Blank);
            return block;
        }

        int[] widths = [48, 16, 18, 18, 18, 16];
        var name = $"suppliers-{totals.To:yyyyMMdd}";
        if (singleSheet)
        {
            foreach (var r in details)
            {
                rows.Add(ExcelRow.Title($"المورد: {r.Name} ({r.Code})"));
                rows.AddRange(One(r));
            }
            rows.Add(ExcelRow.Note(ClosingNote));
            return (excel.WriteSheets([new ExcelSheet("تقرير الموردين", widths, rows, Report: true)]), $"{name}-sheet.xlsx");
        }

        rows.Add(ExcelRow.Note("تفاصيل كل مورد في ورقة باسمه. " + ClosingNote));
        var sheets = new List<ExcelSheet> { new("ملخص الموردين", widths, rows, Report: true) };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ملخص الموردين" };
        foreach (var r in details)
        {
            var block = new List<ExcelRow> { ExcelRow.Title($"كشف حساب مورد — {r.Name} ({r.Code})"), ExcelRow.Subtitle(period), ExcelRow.Blank };
            block.AddRange(One(r));
            block.Add(ExcelRow.Note(ClosingNote));
            sheets.Add(new ExcelSheet(SheetName(r, used), widths, block, Report: true));
        }
        return (excel.WriteSheets(sheets), $"{name}.xlsx");
    }

    /// <summary>Excel's rules: 31 letters, none of []:*?/\\, no quote at either end, and no two alike (the code makes it so).</summary>
    private static string SheetName(SupplierReportDto r, HashSet<string> used)
    {
        var clean = new string(r.Name.Where(c => !"[]:*?/\\'".Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        var room = 31 - r.Code.Length - 1;
        var name = $"{(clean.Length > room ? clean[..room].Trim() : clean)} {r.Code}".Trim();
        for (var n = 2; !used.Add(name); n++) name = $"{r.Code} {n}";
        return name;
    }

    /// <summary>The parts of one supplier's report, as rows.</summary>
    private sealed class Sections(SupplierReportDto r, IClock clock)
    {
        private readonly List<SupplierReportInvoice> posted = r.Posted.ToList();
        private readonly List<SupplierReportPayment> counted = r.Payments.Where(p => !p.Voided).ToList();

        private DateOnly Day(DateTime utc) => DateOnly.FromDateTime(clock.ToLocal(utc));

        public List<ExcelRow> Summary()
        {
            var rows = new List<ExcelRow> { ExcelRow.Header("البند", "المبلغ (₪)") };
            if (r.From is not null) rows.Add(ExcelRow.Data("الرصيد قبل الفترة", r.OpeningBalance));
            if (r.OldBalance != 0) rows.Add(ExcelRow.Data("رصيد سابق (قبل النظام)", r.OldBalance));
            rows.Add(ExcelRow.Data("المشتريات (فواتير الشراء)", r.Bought));
            rows.Add(ExcelRow.Data("المردودات للمورد", -r.Returned));
            rows.Add(ExcelRow.Data("المدفوع للمورد", -r.Paid));
            if (r.Refunded != 0) rows.Add(ExcelRow.Data("استرداد من المورد", r.Refunded));
            rows.Add(ExcelRow.Highlight(r.Closing >= 0 ? "الباقي له علينا" : "لنا عنده (دفعنا أكثر)", Math.Abs(r.Closing)));
            return rows;
        }

        public List<ExcelRow> InvoiceList()
        {
            if (r.Invoices.Count == 0) return [ExcelRow.Note("لا توجد فواتير شراء في هذه الفترة.")];
            var rows = new List<ExcelRow> { ExcelRow.Header("الفاتورة", "التاريخ", "رقم فاتورة المورد", "الإجمالي", "مدفوع عند الشراء") };
            rows.AddRange(r.Invoices.Select(i => i.Voided
                ? ExcelRow.Data($"{i.Number} (ملغاة)", Day(i.Date), i.SupplierInvoiceNo, null, null)
                : ExcelRow.Data(i.Number, Day(i.Date), i.SupplierInvoiceNo, i.Total, i.PaidAmount == 0 ? null : i.PaidAmount)));
            rows.Add(ExcelRow.Total($"المجموع ({posted.Count} فاتورة)", null, null, posted.Sum(i => i.Total), posted.Sum(i => i.PaidAmount)));
            return rows;
        }

        public List<ExcelRow> Invoice(SupplierReportInvoice inv)
        {
            var rows = new List<ExcelRow>
            {
                ExcelRow.Title($"فاتورة {inv.Number} — {Day(inv.Date):yyyy-MM-dd}"
                    + (string.IsNullOrWhiteSpace(inv.SupplierInvoiceNo) ? "" : $" — فاتورة المورد {inv.SupplierInvoiceNo}") + (inv.Voided ? " — ملغاة" : "")),
            };
            if (inv.Voided) rows.Add(ExcelRow.Note($"ملغاة ولا تُحسب في المجاميع{(string.IsNullOrWhiteSpace(inv.VoidReason) ? "" : $": {inv.VoidReason}")}"));
            rows.Add(ExcelRow.Header("الصنف", "العدد", "السعر", "الإجمالي"));
            rows.AddRange(inv.Lines.Select(l => ExcelRow.Data(
                l.Name + (string.IsNullOrWhiteSpace(l.Sku) ? "" : $" ({l.Sku})") + $" — {l.Unit}" + (l.LineDiscount == 0 ? "" : $" — خصم {l.LineDiscount:0.##}"),
                l.Quantity, l.UnitCost, l.LineTotal)));
            rows.Add(ExcelRow.Total("المجموع", inv.Lines.Sum(l => l.Quantity), null, inv.Subtotal));
            if (inv.Discount != 0)
            {
                rows.Add(ExcelRow.Data(inv.DiscountIsIncome ? "خصم على الفاتورة (خصم مكتسب)" : "خصم على الفاتورة", null, null, -inv.Discount));
                rows.Add(ExcelRow.Total("إجمالي الفاتورة", null, null, inv.Total));
            }
            rows.AddRange(inv.PaidWhenBuying.Select(p => ExcelRow.Data($"مدفوع عند الشراء من {p.Account}", null, null, p.Amount)));
            rows.AddRange(inv.Returns.Select(x => ExcelRow.Data($"مردود {x.Number} بتاريخ {Day(x.Date):yyyy-MM-dd}", null, null, -x.Total)));
            rows.AddRange(inv.Expenses.Select(e => ExcelRow.Data(
                $"سند صرف {e.Number} مرتبط بالفاتورة — {e.Category}: {e.Description} (من {e.Account}){(e.Voided ? " — ملغى" : "")}", null, null, e.Voided ? null : e.Amount)));
            return rows;
        }

        public List<ExcelRow> Payments()
        {
            if (r.Payments.Count == 0) return [ExcelRow.Note("لا توجد دفعات في هذه الفترة.")];
            var rows = new List<ExcelRow> { ExcelRow.Header("التاريخ", "المستند", "النوع", "من حساب", "المبلغ") };
            rows.AddRange(r.Payments.Select(p => ExcelRow.Data(Day(p.Date), p.Number,
                p.Kind + (p.Voided ? " (ملغى)" : "") + (p.Notes is null ? "" : $" — {p.Notes}"), p.Account, p.Voided ? null : p.Amount)));
            rows.Add(ExcelRow.Total("مجموع الدفعات", null, null, null, counted.Sum(p => p.Amount)));
            return rows;
        }

        public List<ExcelRow> Ledger()
        {
            var rows = new List<ExcelRow>
            {
                ExcelRow.Header("البيان", "التاريخ", "علينا (مشتريات)", "دفعنا / رجّعنا", "الرصيد"),
                ExcelRow.Data("الرصيد قبل الفترة", null, null, null, r.Statement.OpeningBalance),
            };
            rows.AddRange(r.Statement.Lines.Select(l => ExcelRow.Data(
                l.Type + (string.IsNullOrWhiteSpace(l.Reference) ? "" : $" {l.Reference}") + (string.IsNullOrWhiteSpace(l.Description) ? "" : $" — {l.Description}"),
                Day(l.Date), l.Credit == 0 ? null : l.Credit, l.Debit == 0 ? null : l.Debit, l.Balance)));
            rows.Add(ExcelRow.Total("المجموع", null, r.Statement.TotalCredit, r.Statement.TotalDebit, r.Closing));
            return rows;
        }
    }
}
