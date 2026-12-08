using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Domain.Finance;
using Qwader.Domain.Identity;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Application.Sales;

/// <summary>What kind of money received («المبالغ المستلمة»).</summary>
public enum ReceivedKind
{
    /// <summary>Paid when selling.</summary>
    Sale = 1,
    /// <summary>A debt collected later (a receipt voucher or a confirmed transfer).</summary>
    Debt = 2,
    /// <summary>A customer's advance.</summary>
    Deposit = 3,
    /// <summary>Money given back to a customer: less.</summary>
    Refund = 4,
}

public sealed record ReceivedGroupDto(ReceivedKind Kind, string Name, int Count, decimal Amount);

/// <param name="LinkType">"sale", "receipt" or "payment": which document <paramref name="LinkId"/> is.</param>
/// <param name="Amount">Negative for money given back.</param>
public sealed record ReceivedRowDto(long Id, DateTime Date, ReceivedKind Kind, string? Number, string? LinkType, int? LinkId,
    int? CustomerId, string? CustomerName, string Account, decimal Amount, string? Note);

public sealed record ReceivedDetailsDto(DateOnly From, DateOnly To, bool OwnSalesOnly, decimal Total, IReadOnlyList<ReceivedGroupDto> Groups,
    IReadOnlyList<AccountAmountDto> ByAccount, PagedResult<ReceivedRowDto> Rows);

public sealed record DebtCustomerDto(int CustomerId, string Name, string? Phone, int Invoices, decimal Remaining, decimal CurrentBalance);

/// <param name="Remaining">Total − paid when selling − collected since.</param>
/// <param name="Returned">Goods returned against the debt: not in <paramref name="Remaining"/>, as on the home screen's card.</param>
public sealed record DebtInvoiceDto(int Id, string Number, DateTime Date, int CustomerId, string CustomerName, string? Salesperson,
    decimal Total, decimal PaidAtSale, decimal Collected, decimal Returned, decimal PendingTransfers, decimal Remaining);

public sealed record DebtDetailsDto(DateOnly From, DateOnly To, bool OwnSalesOnly, decimal Total, int Count, decimal Returned,
    IReadOnlyList<DebtCustomerDto> Customers, PagedResult<DebtInvoiceDto> Rows);

/// <param name="CustomerId">Null for a walk-in customer.</param>
/// <param name="RefundAccount">The account the money was given back from (<see cref="ReturnSettlement.Refund"/>); null when it came off
/// the customer's account (their debt, or credit «له» beyond it).</param>
public sealed record ReturnRowDto(int Id, string Number, DateTime Date, int SaleInvoiceId, string InvoiceNumber, DateTime InvoiceDate,
    int? CustomerId, string CustomerName, decimal Total, ReturnSettlement Settlement, string? RefundAccount, string? Reason, string? CreatedBy,
    IReadOnlyList<SaleReturnLineDto>? Lines = null);

/// <param name="Refunded">Of <paramref name="Total"/>: money given back from an account.</param>
/// <param name="OnAccount">Of <paramref name="Total"/>: taken off the customer's account (no money moved).</param>
public sealed record ReturnsDetailsDto(DateOnly From, DateOnly To, bool OwnSalesOnly, decimal Total, int Count, decimal Refunded, decimal OnAccount,
    PagedResult<ReturnRowDto> Rows);

/// <param name="Source">What paid it: «رصيد سابق»، «مرتجع INV-…» or the receipt's number.</param>
public sealed record ReconcileItemDto(int SaleInvoiceId, string InvoiceNumber, string CustomerName, string Source, decimal Amount);

/// <summary>
/// From «المبيعات» to «المبالغ المستلمة» for one period, from the same figures as the home screen's cards:
/// NetSales + Returns = Invoices; Invoices − NewDebt − FromCredit − CollectedLater = PaidAtSale (+ Other, unexplained, normally 0);
/// PaidAtSale + DebtCollected + Deposits − Refunded = Received.
/// </summary>
/// <param name="Returns">Returns made in the period, both kinds (taken off the sales; money given back is in <paramref name="Refunded"/>).</param>
/// <param name="FromCredit">Of the period's invoices: paid from the customer's credit (old balance «له», a return on account) — no money.</param>
/// <param name="CollectedLater">Of the period's invoices: paid later by a receipt (its money is in <paramref name="DebtCollected"/> when in the period).</param>
/// <param name="Other">Money paid at the sale that is not of the period's invoices as they stand (paid on another day than the invoice's…).</param>
public sealed record SalesReconcileDto(DateOnly From, DateOnly To, bool OwnSalesOnly,
    decimal NetSales, decimal Returns, int ReturnCount, decimal Invoices, int InvoiceCount, decimal NewDebt,
    decimal FromCredit, decimal CollectedLater, decimal PaidAtSale, decimal Other,
    decimal DebtCollected, decimal Deposits, decimal Refunded, decimal Received,
    IReadOnlyList<ReconcileItemDto> CreditItems, IReadOnlyList<ReconcileItemDto> CollectedItems);

public interface ISalesMoneyDetails
{
    /// <summary>Why «المبيعات» and «المبالغ المستلمة» differ, step by step, from the home screen's own summary.</summary>
    Task<SalesReconcileDto> ReconcileAsync(SalesSummaryDto summary, CancellationToken ct = default);
    /// <summary>The returns made in the period («بعد مرتجعات» on the home screen's sales card), whatever the invoice's date.</summary>
    Task<ReturnsDetailsDto> ReturnsAsync(DateOnly? from, DateOnly? to, PagedRequest paging, CancellationToken ct = default);
    /// <summary>What «المبالغ المستلمة» on the home screen is made of.</summary>
    Task<ReceivedDetailsDto> ReceivedAsync(DateOnly? from, DateOnly? to, ReceivedKind? kind, PagedRequest paging, CancellationToken ct = default);
    /// <summary>The invoices «ديون جديدة» on the home screen comes from, and whose they are.</summary>
    Task<DebtDetailsDto> DebtAsync(DateOnly? from, DateOnly? to, int? customerId, PagedRequest paging, CancellationToken ct = default);
}

public sealed class SalesMoneyDetails(IAppDbContext db, ICurrentUser currentUser, IClock clock) : ISalesMoneyDetails
{
    private bool OwnOnly => !currentUser.HasPermission(Permissions.SalesViewAll) && !currentUser.HasPermission(Permissions.ReportsSales);

    /// <summary>
    /// Money kept from selling: payments at the sale, debt collected and customers' advances, less money given back on returns (on
    /// the day it was given). A voided document and its reversing entry cancel out: neither is money received.
    /// The home screen's card and its details are both built from this.
    /// </summary>
    public static IQueryable<AccountTransaction> Received(IAppDbContext db, DateTime startUtc, DateTime endUtc, bool ownOnly, int? userId)
    {
        var reversals = db.AccountTransactions.Where(r => r.Category == AccountTransactionCategory.Reversal);
        var received = db.AccountTransactions.AsNoTracking().Where(t => t.Date >= startUtc && t.Date < endUtc
            && ((t.Direction == MoneyDirection.In
                    && (t.Category == AccountTransactionCategory.SaleReceipt || t.Category == AccountTransactionCategory.DebtCollection
                        || t.Category == AccountTransactionCategory.CustomerDeposit))
                || (t.Direction == MoneyDirection.Out && t.Category == AccountTransactionCategory.SaleRefund))
            && !reversals.Any(r => r.SourceType == t.SourceType && r.SourceId == t.SourceId && r.FinancialAccountId == t.FinancialAccountId));
        return ownOnly ? received.Where(t => t.UserId == userId) : received;
    }

    private static ReceivedKind KindOf(AccountTransactionCategory category) => category switch
    {
        AccountTransactionCategory.SaleReceipt => ReceivedKind.Sale,
        AccountTransactionCategory.DebtCollection => ReceivedKind.Debt,
        AccountTransactionCategory.CustomerDeposit => ReceivedKind.Deposit,
        _ => ReceivedKind.Refund,
    };

    private static string Name(ReceivedKind kind) => kind switch
    {
        ReceivedKind.Sale => "مبيعات (مدفوع عند البيع)",
        ReceivedKind.Debt => "تحصيل ديون",
        ReceivedKind.Deposit => "دفعات مقدمة من العملاء",
        _ => "مبالغ أُعيدت للزبائن",
    };

    public async Task<ReceivedDetailsDto> ReceivedAsync(DateOnly? from, DateOnly? to, ReceivedKind? kind, PagedRequest paging, CancellationToken ct = default)
    {
        var start = from ?? clock.LocalToday;
        var end = to ?? start;
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(start, end);
        var ownOnly = OwnOnly;
        var query = Received(db, startUtc, endUtc, ownOnly, currentUser.UserId);

        var sums = await query.GroupBy(t => new { t.Category, t.FinancialAccountId })
            .Select(g => new { g.Key.Category, AccountId = g.Key.FinancialAccountId, Count = g.Count(), Amount = g.Sum(t => t.Direction == MoneyDirection.In ? t.Amount : -t.Amount) })
            .ToListAsync(ct);
        var groups = sums.GroupBy(s => KindOf(s.Category)).OrderBy(g => g.Key)
            .Select(g => new ReceivedGroupDto(g.Key, Name(g.Key), g.Sum(x => x.Count), g.Sum(x => x.Amount))).ToList();
        var accountIds = sums.Select(s => s.AccountId).Distinct().ToList();
        var accounts = await db.FinancialAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var byAccount = sums.GroupBy(s => s.AccountId).Select(g => new AccountAmountDto(g.Key, accounts[g.Key], g.Sum(x => x.Amount)))
            .Where(a => a.Amount != 0).OrderByDescending(a => a.Amount).ToList();

        var rowsQuery = kind switch
        {
            ReceivedKind.Sale => query.Where(t => t.Category == AccountTransactionCategory.SaleReceipt),
            ReceivedKind.Debt => query.Where(t => t.Category == AccountTransactionCategory.DebtCollection),
            ReceivedKind.Deposit => query.Where(t => t.Category == AccountTransactionCategory.CustomerDeposit),
            ReceivedKind.Refund => query.Where(t => t.Category == AccountTransactionCategory.SaleRefund),
            _ => query,
        };
        var page = await rowsQuery.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id)
            .Select(t => new { t.Id, t.Date, t.Category, t.Direction, t.Amount, t.SourceType, t.SourceId, t.SourceNumber, t.Description, t.FinancialAccountId })
            .ToPagedAsync(paging, ct);

        // Whose money it is and what it paid, for this page only.
        List<int> Ids(params string[] types) => page.Items.Where(t => types.Contains(t.SourceType) && t.SourceId != null).Select(t => t.SourceId!.Value).Distinct().ToList();
        var returnIds = Ids("SaleReturn");
        var returns = await db.SaleReturns.IgnoreQueryFilters().AsNoTracking().Where(r => returnIds.Contains(r.Id))
            .Select(r => new { r.Id, r.SaleInvoiceId, InvoiceNumber = r.SaleInvoice.Number }).ToDictionaryAsync(r => r.Id, ct);
        var receiptIds = Ids("ReceiptVoucher");
        var receipts = await db.ReceiptVouchers.AsNoTracking().Where(v => receiptIds.Contains(v.Id))
            .Select(v => new { v.Id, v.CustomerId, v.PayerName }).ToDictionaryAsync(v => v.Id, ct);
        var paidInvoices = (await db.ReceiptAllocations.AsNoTracking().Where(a => receiptIds.Contains(a.ReceiptVoucherId))
                .Select(a => new { a.ReceiptVoucherId, a.Amount, Number = db.SaleInvoices.Where(s => s.Id == a.SaleInvoiceId).Select(s => s.Number).FirstOrDefault() }).ToListAsync(ct))
            .ToLookup(a => a.ReceiptVoucherId);
        var transfers = (await db.IncomingTransfers.AsNoTracking().Where(t => t.ReceiptVoucherId != null && receiptIds.Contains(t.ReceiptVoucherId.Value))
            .Select(t => new { Id = t.ReceiptVoucherId!.Value, t.Number }).ToListAsync(ct)).ToLookup(t => t.Id, t => t.Number);
        var paymentIds = Ids("PaymentVoucher");
        var payments = await db.PaymentVouchers.AsNoTracking().Where(v => paymentIds.Contains(v.Id))
            .Select(v => new { v.Id, v.CustomerId, v.BeneficiaryName }).ToDictionaryAsync(v => v.Id, ct);
        var saleIds = Ids("SaleInvoice", "SaleRestore").Concat(returns.Values.Select(r => r.SaleInvoiceId)).Distinct().ToList();
        var sales = await db.SaleInvoices.AsNoTracking().Where(s => saleIds.Contains(s.Id))
            .Select(s => new { s.Id, s.CustomerId, s.CustomerName, s.Customer.IsWalkIn }).ToDictionaryAsync(s => s.Id, ct);

        var rows = page.Items.Select(t =>
        {
            string? link = null, customer = null, note = t.Description;
            int? linkId = t.SourceId, customerId = null;
            switch (t.SourceType)
            {
                case "SaleInvoice" or "SaleRestore" or "SaleReturn":
                    link = "sale";
                    if (t.SourceType == "SaleReturn" && t.SourceId is { } rid && returns.TryGetValue(rid, out var ret))
                    {
                        linkId = ret.SaleInvoiceId;
                        note = $"مرتجع من الفاتورة {ret.InvoiceNumber}";
                    }
                    if (linkId is { } sid && sales.TryGetValue(sid, out var sale)) (customer, customerId) = (sale.CustomerName, sale.IsWalkIn ? null : sale.CustomerId);
                    break;
                case "ReceiptVoucher":
                    link = "receipt";
                    if (t.SourceId is { } vid && receipts.TryGetValue(vid, out var receipt))
                    {
                        (customer, customerId) = (receipt.PayerName, receipt.CustomerId);
                        var parts = paidInvoices[vid].Select(a => $"{(a.Number is null ? "رصيد سابق" : $"الفاتورة {a.Number}")} ({a.Amount:0.##})").ToList();
                        note = string.Join(" · ", new[] { transfers[vid].FirstOrDefault() is { } n ? $"حوالة {n}" : null, parts.Count > 0 ? "سداد: " + string.Join("، ", parts) : null }
                            .Where(x => x is not null));
                    }
                    break;
                case "PaymentVoucher":
                    link = "payment";
                    if (t.SourceId is { } pid && payments.TryGetValue(pid, out var payment)) (customer, customerId) = (payment.BeneficiaryName, payment.CustomerId);
                    break;
            }
            return new ReceivedRowDto(t.Id, t.Date, KindOf(t.Category), t.SourceNumber, link, linkId, customerId, customer, accounts[t.FinancialAccountId],
                t.Direction == MoneyDirection.In ? t.Amount : -t.Amount, string.IsNullOrWhiteSpace(note) ? null : note);
        }).ToList();

        return new ReceivedDetailsDto(start, end, ownOnly, byAccount.Sum(a => a.Amount), groups, byAccount,
            new PagedResult<ReceivedRowDto>(rows, page.Page, page.PageSize, page.TotalCount));
    }

    public async Task<SalesReconcileDto> ReconcileAsync(SalesSummaryDto summary, CancellationToken ct = default)
    {
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(summary.From, summary.To);
        var ownOnly = summary.OwnSalesOnly;
        var me = currentUser.UserId;

        // The same invoices and returns as the summary's cards.
        var invoices = db.SaleInvoices.AsNoTracking().Where(s => s.Date >= startUtc && s.Date < endUtc && s.Status != SaleStatus.Voided);
        if (ownOnly) invoices = invoices.Where(s => s.SalespersonId == me);
        var returns = db.SaleReturns.AsNoTracking().Where(r => r.Date >= startUtc && r.Date < endUtc);
        if (ownOnly) returns = returns.Where(r => r.SaleInvoice.SalespersonId == me);
        var returnCount = await returns.CountAsync(ct);
        var invoiceIds = invoices.Select(s => s.Id);

        var received = await Received(db, startUtc, endUtc, ownOnly, me).GroupBy(t => t.Category)
            .Select(g => new { Category = g.Key, Amount = g.Sum(t => t.Direction == MoneyDirection.In ? t.Amount : -t.Amount) }).ToListAsync(ct);
        decimal Got(AccountTransactionCategory c) => received.Where(r => r.Category == c).Sum(r => r.Amount);

        // What paid the period's invoices after the sale, each with its source.
        var opening = await db.OpeningCreditAllocations.AsNoTracking().Where(a => invoiceIds.Contains(a.SaleInvoiceId))
            .Select(a => new { a.SaleInvoiceId, Source = "رصيد سابق", a.Amount }).ToListAsync(ct);
        var fromReturns = await db.ReturnCreditAllocations.AsNoTracking().Where(a => invoiceIds.Contains(a.SaleInvoiceId))
            .Select(a => new { a.SaleInvoiceId, Source = "مرتجع " + db.SaleInvoices.Where(s => s.Id == a.SourceSaleInvoiceId).Select(s => s.Number).FirstOrDefault(), a.Amount })
            .ToListAsync(ct);
        var offsets = await db.OffsetAllocations.AsNoTracking().Where(a => a.SaleInvoiceId != null && invoiceIds.Contains(a.SaleInvoiceId.Value))
            .Select(a => new { SaleInvoiceId = a.SaleInvoiceId!.Value, Source = "مقاصة " + db.PartyOffsets.Where(o => o.Id == a.PartyOffsetId).Select(o => o.Number).FirstOrDefault(), a.Amount })
            .ToListAsync(ct);
        var receipts = await db.ReceiptAllocations.AsNoTracking().Where(a => a.SaleInvoiceId != null && invoiceIds.Contains(a.SaleInvoiceId.Value))
            .Select(a => new { SaleInvoiceId = a.SaleInvoiceId!.Value, Source = db.ReceiptVouchers.Where(v => v.Id == a.ReceiptVoucherId).Select(v => v.Number).FirstOrDefault() ?? "", a.Amount })
            .ToListAsync(ct);
        var ids = opening.Concat(fromReturns).Concat(offsets).Concat(receipts).Select(a => a.SaleInvoiceId).Distinct().ToList();
        var names = await db.SaleInvoices.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.Number, s.CustomerName }).ToDictionaryAsync(s => s.Id, ct);
        List<ReconcileItemDto> Items(IEnumerable<(int SaleInvoiceId, string Source, decimal Amount)> rows) => rows
            .Select(a => new ReconcileItemDto(a.SaleInvoiceId, names[a.SaleInvoiceId].Number, names[a.SaleInvoiceId].CustomerName, a.Source, a.Amount))
            .OrderBy(i => i.InvoiceNumber).ToList();
        var creditItems = Items(opening.Concat(fromReturns).Concat(offsets).Select(a => (a.SaleInvoiceId, a.Source, a.Amount)));
        var collectedItems = Items(receipts.Select(a => (a.SaleInvoiceId, a.Source, a.Amount)));

        var invoicesTotal = summary.NetSales + summary.Returns;
        var fromCredit = creditItems.Sum(i => i.Amount);
        var collectedLater = collectedItems.Sum(i => i.Amount);
        var paidAtSale = Got(AccountTransactionCategory.SaleReceipt);
        var other = paidAtSale - (invoicesTotal - summary.NewDebt - fromCredit - collectedLater);

        return new SalesReconcileDto(summary.From, summary.To, ownOnly, summary.NetSales, summary.Returns, returnCount, invoicesTotal, summary.InvoiceCount,
            summary.NewDebt, fromCredit, collectedLater, paidAtSale, other,
            Got(AccountTransactionCategory.DebtCollection), Got(AccountTransactionCategory.CustomerDeposit), -Got(AccountTransactionCategory.SaleRefund),
            summary.Received, creditItems, collectedItems);
    }

    public async Task<ReturnsDetailsDto> ReturnsAsync(DateOnly? from, DateOnly? to, PagedRequest paging, CancellationToken ct = default)
    {
        var start = from ?? clock.LocalToday;
        var end = to ?? start;
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(start, end);
        var ownOnly = OwnOnly;
        var me = currentUser.UserId;
        // The same returns as the sales card: made in the period (a cancelled one is left out by the query filter), the seller's own for staff.
        var returns = db.SaleReturns.AsNoTracking().Where(r => r.Date >= startUtc && r.Date < endUtc);
        if (ownOnly) returns = returns.Where(r => r.SaleInvoice.SalespersonId == me);

        var sums = await returns.GroupBy(r => r.Settlement).Select(g => new { Settlement = g.Key, Count = g.Count(), Total = g.Sum(r => r.Total) }).ToListAsync(ct);
        var rows = await returns.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id)
            .Select(r => new ReturnRowDto(r.Id, r.Number, r.Date, r.SaleInvoiceId, r.SaleInvoice.Number, r.SaleInvoice.Date,
                r.SaleInvoice.Customer.IsWalkIn ? null : r.SaleInvoice.CustomerId, r.SaleInvoice.CustomerName, r.Total, r.Settlement,
                db.FinancialAccounts.Where(a => a.Id == r.RefundAccountId).Select(a => a.Name).FirstOrDefault(), r.Reason,
                db.Users.Where(u => u.Id == r.CreatedById).Select(u => u.FullName).FirstOrDefault(),
                r.Lines.OrderBy(l => l.Id).Select(l => new SaleReturnLineDto(l.SaleInvoiceLine.ProductName,
                    l.SaleInvoiceLine.UnitName ?? l.SaleInvoiceLine.Product.Unit.Name, l.Quantity, l.LineTotal, l.Condition)).ToList()))
            .ToPagedAsync(paging, ct);

        return new ReturnsDetailsDto(start, end, ownOnly, sums.Sum(s => s.Total), sums.Sum(s => s.Count),
            sums.Where(s => s.Settlement == ReturnSettlement.Refund).Sum(s => s.Total),
            sums.Where(s => s.Settlement != ReturnSettlement.Refund).Sum(s => s.Total), rows);
    }

    public async Task<DebtDetailsDto> DebtAsync(DateOnly? from, DateOnly? to, int? customerId, PagedRequest paging, CancellationToken ct = default)
    {
        var start = from ?? clock.LocalToday;
        var end = to ?? start;
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(start, end);
        var ownOnly = OwnOnly;
        var me = currentUser.UserId;
        // The same invoices and the same sum as the card: total − paid when selling − collected since.
        var owed = db.SaleInvoices.AsNoTracking().Where(s => s.Date >= startUtc && s.Date < endUtc && s.Status != SaleStatus.Voided
            && s.Total - s.PaidAmount - s.CollectedAmount != 0);
        if (ownOnly) owed = owed.Where(s => s.SalespersonId == me);

        var customers = await owed.GroupBy(s => s.CustomerId)
            .Select(g => new { CustomerId = g.Key, Count = g.Count(), Remaining = g.Sum(s => s.Total - s.PaidAmount - s.CollectedAmount) }).ToListAsync(ct);
        var customerIds = customers.Select(c => c.CustomerId).ToList();
        var info = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.Phone, c.Balance }).ToDictionaryAsync(c => c.Id, ct);
        var returned = await db.SaleReturns.AsNoTracking().Where(r => r.Settlement == ReturnSettlement.ReduceBalance && owed.Any(s => s.Id == r.SaleInvoiceId))
            .SumAsync(r => (decimal?)r.Total, ct) ?? 0;

        var rows = await (customerId is { } only ? owed.Where(s => s.CustomerId == only) : owed)
            .OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
            .Select(s => new DebtInvoiceDto(s.Id, s.Number, s.Date, s.CustomerId, s.CustomerName,
                db.Users.Where(u => u.Id == s.SalespersonId).Select(u => u.FullName).FirstOrDefault(), s.Total, s.PaidAmount, s.CollectedAmount,
                db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0,
                db.IncomingTransfers.Where(t => t.SaleInvoiceId == s.Id && t.Status == TransferStatus.Pending).Sum(t => (decimal?)t.Amount) ?? 0,
                s.Total - s.PaidAmount - s.CollectedAmount))
            .ToPagedAsync(paging, ct);

        return new DebtDetailsDto(start, end, ownOnly, customers.Sum(c => c.Remaining), customers.Sum(c => c.Count), returned,
            customers.OrderByDescending(c => c.Remaining).Select(c => new DebtCustomerDto(c.CustomerId, info[c.CustomerId].Name, info[c.CustomerId].Phone,
                c.Count, c.Remaining, info[c.CustomerId].Balance)).ToList(), rows);
    }
}
