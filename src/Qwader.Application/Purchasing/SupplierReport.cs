using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Domain.Finance;
using Qwader.Domain.Purchasing;

namespace Qwader.Application.Purchasing;

public sealed record SupplierReportLine(int ProductId, string Name, string? Sku, string Unit, decimal Quantity, decimal UnitCost, decimal LineDiscount,
    decimal LineTotal, decimal ReturnedQuantity);

public sealed record SupplierReportPaid(string Account, decimal Amount);

public sealed record SupplierReportReturn(int Id, string Number, DateTime Date, decimal Total);

/// <summary>A payment voucher tied to the invoice (transport, unloading…): an expense of the store, not a payment to the supplier.</summary>
public sealed record SupplierReportExpense(int PaymentVoucherId, string Number, DateTime Date, string Category, string Description, string Account,
    decimal Amount, bool Voided);

public sealed record SupplierReportInvoice(int Id, string Number, DateTime Date, string? SupplierInvoiceNo, bool Voided, string? VoidReason,
    decimal Subtotal, decimal Discount, bool DiscountIsIncome, decimal Total, decimal PaidAmount,
    IReadOnlyList<SupplierReportLine> Lines, IReadOnlyList<SupplierReportPaid> PaidWhenBuying, IReadOnlyList<SupplierReportReturn> Returns,
    IReadOnlyList<SupplierReportExpense> Expenses);

/// <param name="VoucherId">The payment voucher; null for money paid when buying (<paramref name="PurchaseInvoiceId"/>).</param>
public sealed record SupplierReportPayment(int? VoucherId, int? PurchaseInvoiceId, DateTime Date, string Number, string Kind, string Account, decimal Amount,
    bool Voided, string? Notes);

/// <summary>
/// Everything about a supplier over a period: what was bought, returned and paid and what is still owed (adding up to their
/// balance), each purchase invoice with its lines, payments when buying, returns and the vouchers tied to it, the payments,
/// and the statement. The supplier page's «التفاصيل» tab and the Excel files are built from it.
/// </summary>
public sealed record SupplierReportDto(int SupplierId, string Name, string Code, string? Phone, DateOnly? From, DateOnly To,
    decimal OpeningBalance, decimal OldBalance, decimal Bought, decimal Returned, decimal Paid, decimal Refunded, decimal Closing,
    IReadOnlyList<SupplierReportInvoice> Invoices, IReadOnlyList<SupplierReportPayment> Payments, StatementDto Statement)
{
    public IEnumerable<SupplierReportInvoice> Posted => Invoices.Where(i => !i.Voided);
}

/// <summary>One supplier's totals over the period (as in their own report); <paramref name="OldBalance"/> is the balance from before the system.</summary>
public sealed record SupplierTotalsDto(int SupplierId, string Name, string Code, string? Phone, int Invoices, decimal OpeningBalance, decimal OldBalance,
    decimal Bought, decimal Returned, decimal Paid, decimal Refunded, decimal Closing);

/// <summary>«تقرير الموردين»: the suppliers chosen (or all of them that have anything), one line each. Figures add up across and down.</summary>
public sealed record SuppliersReportDto(DateOnly? From, DateOnly To, IReadOnlyList<SupplierTotalsDto> Suppliers)
{
    /// <summary>Still owed to suppliers.</summary>
    public decimal Owed => Suppliers.Where(s => s.Closing > 0).Sum(s => s.Closing);
    /// <summary>With suppliers for us (paid ahead).</summary>
    public decimal Ahead => -Suppliers.Where(s => s.Closing < 0).Sum(s => s.Closing);
}

public interface ISupplierReportService
{
    /// <param name="supplierIds">Empty: every supplier with a balance or anything in the period.</param>
    Task<SuppliersReportDto> TotalsAsync(IReadOnlyCollection<int> supplierIds, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<SupplierReportDto> ReportAsync(int supplierId, DateOnly? from, DateOnly? to, CancellationToken ct = default);
}

public sealed class SupplierReportService(IAppDbContext db, ISupplierService suppliers, IClock clock) : ISupplierReportService
{
    private sealed record Entry(int SupplierId, DateTime Date, SupplierEntryType Type, string SourceType, int? SourceId, decimal Debit, decimal Credit);

    /// <summary>
    /// Net (credit − debit) by kind. A reversal (a voided document) counts against the kind it reverses, so a voided invoice and its
    /// reversal cancel out and the kinds add up to the balance. A debit reversal undoes a credit (a purchase, a refund, an old
    /// balance); a credit reversal undoes a debit (a payment, a return).
    /// </summary>
    private static Func<SupplierEntryType, decimal> NetByKind(IReadOnlyCollection<Entry> all, DateTime startUtc, DateTime endUtc)
    {
        // An offset («مقاصة») pays them as a payment does, without money: it counts with the payments.
        static SupplierEntryType Kind(SupplierEntryType t) => t == SupplierEntryType.Offset ? SupplierEntryType.Payment : t;
        var originals = all.Where(o => o.Type != SupplierEntryType.Reversal)
            .GroupBy(o => (o.SupplierId, o.SourceType, o.SourceId, IsCredit: o.Credit > 0)).ToDictionary(g => g.Key, g => Kind(g.First().Type));
        var net = all.Where(e => e.Date >= startUtc && e.Date < endUtc)
            .GroupBy(e => e.Type != SupplierEntryType.Reversal ? Kind(e.Type)
                : originals.TryGetValue((e.SupplierId, e.SourceType, e.SourceId, e.Debit > 0), out var kind) ? kind
                : e.Debit > 0 ? SupplierEntryType.Purchase : SupplierEntryType.Payment)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Credit - e.Debit));
        return kind => net.GetValueOrDefault(kind);
    }

    public async Task<SuppliersReportDto> TotalsAsync(IReadOnlyCollection<int> supplierIds, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var end = to ?? clock.LocalToday;
        if (from > end) throw new ValidationFailedException("to", "تاريخ النهاية قبل تاريخ البداية");
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(from ?? new DateOnly(2000, 1, 1), end);
        var chosen = supplierIds.Count > 0;
        var list = await db.Suppliers.AsNoTracking().Where(s => !chosen || supplierIds.Contains(s.Id)).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.Code, s.Phone }).ToListAsync(ct);
        var entries = (await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.Date < endUtc && (!chosen || supplierIds.Contains(e.SupplierId)))
                .Select(e => new Entry(e.SupplierId, e.Date, e.Type, e.SourceType, e.SourceId, e.Debit, e.Credit)).ToListAsync(ct))
            .ToLookup(e => e.SupplierId);
        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Where(p => p.Status == PurchaseStatus.Posted && p.Date >= startUtc && p.Date < endUtc && (!chosen || supplierIds.Contains(p.SupplierId)))
            .GroupBy(p => p.SupplierId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        var rows = list.Select(s =>
        {
            var mine = entries[s.Id].ToList();
            var net = NetByKind(mine, startUtc, endUtc);
            return new SupplierTotalsDto(s.Id, s.Name, s.Code, s.Phone, invoices.GetValueOrDefault(s.Id),
                from is null ? 0 : mine.Where(e => e.Date < startUtc).Sum(e => e.Credit - e.Debit),
                net(SupplierEntryType.Opening), net(SupplierEntryType.Purchase), -net(SupplierEntryType.Return), -net(SupplierEntryType.Payment),
                net(SupplierEntryType.Refund), mine.Sum(e => e.Credit - e.Debit));
        // All suppliers: those with nothing in the period and no balance would only be empty lines.
        }).Where(r => chosen || r.Closing != 0 || r.Invoices > 0 || entries[r.SupplierId].Any(e => e.Date >= startUtc)).ToList();
        return new SuppliersReportDto(from, end, rows);
    }

    public async Task<SupplierReportDto> ReportAsync(int supplierId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("المورد غير موجود");
        var statement = await suppliers.StatementAsync(supplierId, from, to, ct);
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(from ?? new DateOnly(2000, 1, 1), statement.To);

        var all = await db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == supplierId)
            .Select(e => new Entry(e.SupplierId, e.Date, e.Type, e.SourceType, e.SourceId, e.Debit, e.Credit)).ToListAsync(ct);
        var net = NetByKind(all, startUtc, endUtc);

        var invoices = await db.PurchaseInvoices.AsNoTracking()
            .Where(p => p.SupplierId == supplierId && p.Status != PurchaseStatus.Draft && p.Date >= startUtc && p.Date < endUtc)
            .OrderBy(p => p.Date).ThenBy(p => p.Id)
            .Select(p => new
            {
                p.Id, p.Number, p.Date, p.Status, p.SupplierInvoiceNo, p.Subtotal, p.Discount, p.DiscountIsIncome, p.Total, p.PaidAmount, p.VoidReason,
                OldAccount = p.PaymentAccount != null ? p.PaymentAccount.Name : null,
                Lines = p.Lines.OrderBy(l => l.Id).Select(l => new SupplierReportLine(l.ProductId, l.Product.Name, l.Product.Sku, l.UnitName ?? l.Product.Unit.Name,
                    l.Quantity, l.UnitCost, l.LineDiscount, l.LineTotal, l.ReturnedQuantity)).ToList(),
                Payments = p.Payments.Select(x => new SupplierReportPaid(x.FinancialAccount.Name, x.Amount)).ToList(),
            }).ToListAsync(ct);
        var ids = invoices.Select(i => i.Id).ToList();
        var returns = await db.PurchaseReturns.AsNoTracking().Where(r => ids.Contains(r.PurchaseInvoiceId)).OrderBy(r => r.Date)
            .Select(r => new { r.PurchaseInvoiceId, Row = new SupplierReportReturn(r.Id, r.Number, r.Date, r.Total) }).ToListAsync(ct);
        var expenses = await db.Expenses.AsNoTracking().Where(e => e.PurchaseInvoiceId != null && ids.Contains(e.PurchaseInvoiceId.Value)).OrderBy(e => e.Date)
            .Select(e => new
            {
                InvoiceId = e.PurchaseInvoiceId!.Value,
                Row = new SupplierReportExpense(e.PaymentVoucherId, e.PaymentVoucher.Number, e.Date, e.Category.Name, e.Description, e.FinancialAccount.Name,
                    e.Amount, e.Status == VoucherStatus.Voided),
            }).ToListAsync(ct);

        var rows = invoices.Select(i => new SupplierReportInvoice(i.Id, i.Number, i.Date, i.SupplierInvoiceNo, i.Status == PurchaseStatus.Voided, i.VoidReason,
            i.Subtotal, i.Discount, i.DiscountIsIncome, i.Total, i.PaidAmount, i.Lines,
            // Older invoices kept one payment account on the invoice itself.
            i.Payments.Count > 0 ? i.Payments : i.PaidAmount > 0 ? [new SupplierReportPaid(i.OldAccount ?? "—", i.PaidAmount)] : [],
            returns.Where(r => r.PurchaseInvoiceId == i.Id).Select(r => r.Row).ToList(),
            expenses.Where(e => e.InvoiceId == i.Id).Select(e => e.Row).ToList())).ToList();

        var vouchers = await db.PaymentVouchers.AsNoTracking()
            .Where(v => v.SupplierId == supplierId && v.Date >= startUtc && v.Date < endUtc)
            .Select(v => new { v.Id, v.Date, v.Number, Account = v.FinancialAccount.Name, v.Amount, v.Status, v.Reference, v.Notes }).ToListAsync(ct);
        var payments = vouchers.Select(v => new SupplierReportPayment(v.Id, null, v.Date, v.Number, "سند صرف", v.Account, v.Amount, v.Status == VoucherStatus.Voided,
                string.Join(" · ", new[] { v.Reference, v.Notes }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } n ? n : null))
            .Concat(rows.Where(i => !i.Voided).SelectMany(i => i.PaidWhenBuying.Select(x =>
                new SupplierReportPayment(null, i.Id, i.Date, i.Number, "مدفوع عند الشراء", x.Account, x.Amount, false, null))))
            .Concat(await db.PartyOffsets.AsNoTracking().Where(o => o.SupplierId == supplierId && o.Date >= startUtc && o.Date < endUtc)
                .Select(o => new SupplierReportPayment(null, null, o.Date, o.Number, "مقاصة مع حسابه كعميل", "—", o.Amount, o.Status == VoucherStatus.Voided, o.Notes))
                .ToListAsync(ct))
            .OrderBy(p => p.Date).ToList();

        return new SupplierReportDto(supplier.Id, supplier.Name, supplier.Code, supplier.Phone, from, statement.To,
            statement.OpeningBalance, net(SupplierEntryType.Opening), net(SupplierEntryType.Purchase), -net(SupplierEntryType.Return),
            -net(SupplierEntryType.Payment), net(SupplierEntryType.Refund), statement.ClosingBalance, rows, payments, statement);
    }
}
