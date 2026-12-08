using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Application.Finance;
using Qwader.Domain.Catalog;
using Qwader.Domain.Finance;
using Qwader.Domain.Identity;
using Qwader.Domain.Inventory;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Application.Reports;

public sealed record NamedAmount(string Name, decimal Amount);

/// <summary>One account over the period: OpeningBalance + In − Out = ClosingBalance, always.</summary>
public sealed record AccountBalanceDto(int AccountId, string Name, decimal In, decimal Out, decimal ClosingBalance, decimal OpeningBalance = 0);

/// <summary>
/// One period, every figure. Fields the caller may not see are null:
/// cost/profit need Reports.Profit; money, debts and expenses need Reports.Financial.
/// </summary>
public sealed record PeriodReportDto(
    DateOnly From, DateOnly To,
    // sales
    int InvoiceCount, decimal GrossSales, decimal Discounts, decimal Returns, decimal NetSales, decimal AverageInvoice,
    // profit
    decimal? CostOfSales, decimal? DamagedReturnsCost, decimal? GrossProfit, decimal? InventoryLosses,
    decimal? Expenses, decimal? NetOperatingProfit, IReadOnlyList<NamedAmount>? ExpensesByCategory,
    // money
    decimal? CashIn, decimal? CashOut, decimal? NetCashFlow,
    IReadOnlyList<NamedAmount>? InByCategory, IReadOnlyList<NamedAmount>? OutByCategory,
    IReadOnlyList<AccountBalanceDto>? Accounts,
    decimal? NewDebt, decimal? Collections, int PendingTransferCount, decimal? PendingTransferAmount,
    // position (as of now)
    decimal? Receivables, decimal? Payables, decimal? InventoryValue,
    // TotalExpenses («المصروفات») = operating expenses only (salaries, repairs, running costs);
    // NetOperatingProfit («صافي الربح») = GrossProfit («إجمالي الربح» = NetSales − cost of goods sold) − TotalExpenses.
    // Stock damaged/lost (InventoryLosses) and found/counted over (InventoryGains) change the capital held in stock, not the profit:
    // the store's choice. They are reported next to InventoryValue.
    decimal? InventoryGains = null, decimal? TotalExpenses = null,
    /// <summary>Discounts suppliers gave on whole purchase invoices in the period («خصم مكتسب من الموردين»): added to the net profit.</summary>
    decimal? PurchaseDiscounts = null);

/// <summary>Where (part of) an invoice's money went: an account, a later collection, the customer's own credit.</summary>
public sealed record InvoicePaymentPart(string Account, decimal Amount);

/// <summary>
/// One sale invoice of the period: its total, what came back, what was paid and where to, what is still owed, and its profit
/// (with «عرض الأرباح»). Status: «مدفوعة», «جزئي», «آجل» or «بانتظار التحقق» (a transfer not confirmed yet).
/// </summary>
public sealed record InvoiceReportRow(
    int Id, string Number, DateTime Date, string CustomerName, bool IsWalkIn, string Salesperson,
    decimal Total, decimal Returned, decimal Paid, decimal Remaining, decimal PendingTransfers, string Status, decimal? Profit,
    IReadOnlyList<InvoicePaymentPart> Payments);

/// <summary>Which invoices of the period the report lists.</summary>
public enum InvoiceReportFilter { All, Owed, Paid, Pending }

/// <summary>
/// The invoices of a period: totals over the whole period (Count…Profit, ByAccount = how much went into each place),
/// totals of the invoices the filter/search kept (Matched…), and one page of them (Rows; payments read for that page only).
/// </summary>
/// <summary>
/// «حركة الفلوس» (home screen): money that actually came in and went out in the period. Received (sales paid, debts collected,
/// customers' advances, less refunds) + other income − paid to suppliers (less their refunds) − the store's expenses (salaries and
/// advances included) − other payments = the store's net; − the owners' withdrawals = what is left. Transfers between the store's
/// accounts, opening balances and capital added are not in it; a voided document and its reversal cancel out.
/// </summary>
public sealed record CashSummaryDto(DateOnly From, DateOnly To, decimal Received, decimal OtherIncome, decimal SupplierPayments,
    decimal Expenses, decimal OtherPayments, decimal StoreNet, decimal OwnerWithdrawals, decimal Remaining, decimal CapitalAdded);

public sealed record InvoiceReportDto(
    DateOnly From, DateOnly To, int Count, decimal Total, decimal Returned, decimal Paid, decimal Remaining, decimal PendingTransfers,
    decimal? Profit, IReadOnlyList<InvoicePaymentPart> ByAccount,
    int Matched, decimal MatchedTotal, decimal MatchedReturned, decimal MatchedPaid, decimal MatchedRemaining, decimal? MatchedProfit,
    IReadOnlyList<InvoiceReportRow> Rows, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Matched / (double)PageSize));
}

public sealed record DailyRowDto(DateOnly Day, int Invoices, decimal NetSales, decimal? GrossProfit, decimal? Expenses, decimal? Received);

public sealed record ProductReportRow(int ProductId, string Sku, string Name, string CategoryName, decimal Quantity, decimal Revenue, decimal? Cost, decimal? Profit, decimal? MarginPercent);

public sealed record GroupReportRow(int Id, string Name, int Count, decimal Quantity, decimal Revenue, decimal? Cost, decimal? Profit);

public sealed record BalanceRow(int Id, string Code, string Name, string? Phone, decimal Balance, DateTime? LastActivity);

/// <param name="Value">Quantity × average cost (what the stock cost).</param>
/// <param name="SaleValue">Quantity × retail price (what it sells for).</param>
/// <param name="GroupId">The category's general category («الصنف العام»), null for none.</param>
public sealed record InventoryValueRow(int CategoryId, string CategoryName, int ProductCount, decimal Quantity, decimal Value,
    decimal SaleValue = 0, int? GroupId = null, string? GroupName = null);

public enum ProductSort
{
    Revenue = 1,
    Quantity = 2,
    Profit = 3,
}

public interface IReportService
{
    Task<PeriodReportDto> PeriodAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<DailyRowDto>> DailyAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<ProductReportRow>> ProductsAsync(DateOnly from, DateOnly to, ProductSort sort, int take, CancellationToken ct = default, int? categoryId = null);
    Task<IReadOnlyList<GroupReportRow>> CategoriesAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<GroupReportRow>> SalespeopleAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<BalanceRow>> ReceivablesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<BalanceRow>> PayablesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<InventoryValueRow>> InventoryValueAsync(CancellationToken ct = default);
    /// <summary>«فواتير المبيعات»: every sale invoice of the period (not voided) — paid, where to, owed, profit.</summary>
    /// <param name="pageSize">0 = every invoice (the Excel file).</param>
    Task<InvoiceReportDto> InvoicesAsync(DateOnly from, DateOnly to, InvoiceReportFilter filter = InvoiceReportFilter.All, string? search = null,
        int page = 1, int pageSize = 50, CancellationToken ct = default);
    /// <summary>«حركة الفلوس» on the home screen (its own permission).</summary>
    Task<CashSummaryDto> CashSummaryAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
}

public sealed class ReportService(IAppDbContext db, ICurrentUser currentUser, IClock clock) : IReportService
{
    private static readonly StockMovementType[] LossTypes = [StockMovementType.Damaged, StockMovementType.Lost, StockMovementType.CountDecrease, StockMovementType.ArchiveWriteOff];

    /// <summary>
    /// Surpluses are usually stock that was never entered (or entered through a count instead of a purchase);
    /// counting them as profit would inflate it by the value of the goods, so they are reported apart.
    /// </summary>
    private static readonly StockMovementType[] GainTypes = [StockMovementType.Found, StockMovementType.CountIncrease];

    /// <summary>Movements that move money between the store's own pockets or set its starting point: not cash flow.</summary>
    private static readonly AccountTransactionCategory[] NotCashFlow =
        [AccountTransactionCategory.OpeningBalance, AccountTransactionCategory.TransferIn, AccountTransactionCategory.TransferOut];

    private const string SalaryCategory = "الرواتب";

    /// <summary>Settled salaries' advance part: an expense on the settlement's day (the money left earlier, as an advance).</summary>
    private IQueryable<Domain.Payroll.PayrollSettlement> SettledAdvancesQuery(DateTime start, DateTime end) =>
        db.PayrollSettlements.AsNoTracking()
            .Where(s => s.Date >= start && s.Date < end && s.Status == VoucherStatus.Posted && s.AdvanceExpense > 0);

    /// <summary>Profit figures (gross, net, per product…): «عرض الأرباح».</summary>
    private bool Profit => currentUser.HasPermission(Permissions.ProfitView);
    /// <summary>Cost figures (cost of goods sold, stock value, shrinkage at cost…): «عرض التكلفة».</summary>
    private bool Cost => currentUser.HasPermission(Permissions.ProductsViewCost);
    private bool Financial => currentUser.HasPermission(Permissions.ReportsFinancial);

    private (DateTime Start, DateTime End) Range(DateOnly from, DateOnly to)
    {
        if (to < from) throw new ValidationFailedException("to", "تاريخ النهاية قبل تاريخ البداية");
        if (to.DayNumber - from.DayNumber > 3660) throw new ValidationFailedException("from", "الفترة طويلة جدًا (أكثر من 10 سنوات)");
        return clock.LocalDaysToUtcRange(from, to);
    }

    // ------------------------------------------------------------------ period summary

    public async Task<PeriodReportDto> PeriodAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var (start, end) = Range(from, to);

        // Voided invoices are treated as never having happened.
        var sales = db.SaleInvoices.AsNoTracking().Where(s => s.Date >= start && s.Date < end && s.Status != SaleStatus.Voided);
        var s = await sales.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(),
            Gross = g.Sum(x => x.GrossTotal),
            Discounts = g.Sum(x => x.LineDiscountTotal + x.InvoiceDiscount),
            Net = g.Sum(x => x.Total),
            // Collected later (a confirmed transfer, a receipt) settles the debt too.
            Paid = g.Sum(x => x.PaidAmount + x.CollectedAmount),
            Cost = g.Sum(x => x.TotalCost),
        }).FirstOrDefaultAsync(ct);

        // Returns count in the period they happen, whatever the invoice date.
        var returnLines = db.SaleReturnLines.AsNoTracking().Where(l => l.SaleReturn.Date >= start && l.SaleReturn.Date < end);
        var r = await returnLines.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Sum(l => l.LineTotal),
            SellableCost = g.Where(l => l.Condition == ReturnCondition.Sellable).Sum(l => l.Quantity * l.UnitCost),
            DamagedCost = g.Where(l => l.Condition == ReturnCondition.Damaged).Sum(l => l.Quantity * l.UnitCost),
        }).FirstOrDefaultAsync(ct);

        var gross = s?.Gross ?? 0;
        var discounts = s?.Discounts ?? 0;
        var returns = r?.Total ?? 0;
        var netSales = gross - discounts - returns;
        var count = s?.Count ?? 0;

        decimal? cogs = null, damaged = null, grossProfit = null, losses = null, expenses = null, netProfit = null, gains = null, totalExpenses = null,
            purchaseDiscounts = null;
        IReadOnlyList<NamedAmount>? expensesByCategory = null;
        if (Profit || Cost)
        {
            var costOfSales = CostMath.RoundMoney((s?.Cost ?? 0) - (r?.SellableCost ?? 0));
            cogs = Cost ? costOfSales : null;
            damaged = Cost ? CostMath.RoundMoney(r?.DamagedCost ?? 0) : null;
            grossProfit = Profit ? netSales - costOfSales : null;
            // Shrinkage: damaged, lost and count shortages cost money.
            losses = CostMath.RoundMoney(await db.StockMovements.AsNoTracking()
                .Where(m => m.OccurredAt >= start && m.OccurredAt < end && LossTypes.Contains(m.Type))
                .SumAsync(m => (decimal?)(-m.Quantity * m.UnitCost), ct) ?? 0);
            gains = CostMath.RoundMoney(await db.StockMovements.AsNoTracking()
                .Where(m => m.OccurredAt >= start && m.OccurredAt < end && GainTypes.Contains(m.Type))
                .SumAsync(m => (decimal?)(m.Quantity * m.UnitCost), ct) ?? 0);
            if (!Cost) { losses = null; gains = null; }
        }
        if (Profit || Financial)
        {
            var expenseRows = await db.Expenses.AsNoTracking().Where(e => e.Date >= start && e.Date < end && e.Status == VoucherStatus.Posted)
                .GroupBy(e => e.Category.Name).Select(g => new NamedAmount(g.Key, g.Sum(e => e.Amount))).ToListAsync(ct);
            // Advances are owed by the employee until a settlement takes them: then they are salary, on that day.
            var settledAdvances = await SettledAdvancesQuery(start, end).SumAsync(s => (decimal?)s.AdvanceExpense, ct) ?? 0;
            if (settledAdvances > 0)
            {
                var salaries = expenseRows.FirstOrDefault(e => e.Name == SalaryCategory);
                expenseRows = expenseRows.Where(e => e != salaries)
                    .Append(new NamedAmount(SalaryCategory, (salaries?.Amount ?? 0) + settledAdvances)).ToList();
            }
            expensesByCategory = expenseRows.OrderByDescending(e => e.Amount).ToList();
            expenses = expenseRows.Sum(e => e.Amount);
            if (Profit)
            {
                purchaseDiscounts = await db.PurchaseInvoices.AsNoTracking()
                    .Where(p => p.DiscountIsIncome && p.Status == Domain.Purchasing.PurchaseStatus.Posted && p.Date >= start && p.Date < end)
                    .SumAsync(p => (decimal?)p.Discount, ct) ?? 0;
                netProfit = grossProfit - expenses + purchaseDiscounts;
                totalExpenses = expenses;
            }
        }

        decimal? cashIn = null, cashOut = null, newDebt = null, collections = null, pendingAmount = null, receivables = null, payables = null;
        IReadOnlyList<NamedAmount>? inByCategory = null, outByCategory = null;
        IReadOnlyList<AccountBalanceDto>? accounts = null;
        var pendingCount = 0;
        if (Financial)
        {
            // A voided document and its reversing entry cancel out: neither is money that came in or went out.
            var reversals = db.AccountTransactions.Where(r => r.Category == AccountTransactionCategory.Reversal);
            var flows = await db.AccountTransactions.AsNoTracking()
                .Where(t => t.Date >= start && t.Date < end && !NotCashFlow.Contains(t.Category) && t.Category != AccountTransactionCategory.Reversal
                    && !reversals.Any(r => r.SourceType == t.SourceType && r.SourceId == t.SourceId && r.FinancialAccountId == t.FinancialAccountId))
                .GroupBy(t => new { t.Direction, t.Category })
                .Select(g => new { g.Key.Direction, g.Key.Category, Amount = g.Sum(t => t.Amount) })
                .ToListAsync(ct);
            cashIn = flows.Where(f => f.Direction == MoneyDirection.In).Sum(f => f.Amount);
            cashOut = flows.Where(f => f.Direction == MoneyDirection.Out).Sum(f => f.Amount);
            inByCategory = flows.Where(f => f.Direction == MoneyDirection.In).OrderByDescending(f => f.Amount)
                .Select(f => new NamedAmount(FinanceNames.Category(f.Category), f.Amount)).ToList();
            outByCategory = flows.Where(f => f.Direction == MoneyDirection.Out).OrderByDescending(f => f.Amount)
                .Select(f => new NamedAmount(FinanceNames.Category(f.Category), f.Amount)).ToList();
            collections = flows.Where(f => f.Category == AccountTransactionCategory.DebtCollection && f.Direction == MoneyDirection.In).Sum(f => f.Amount);
            newDebt = (s?.Net ?? 0) - (s?.Paid ?? 0);

            // Per account: the balance at the start of the period, money in/out during it (every movement: opening balances,
            // transfers, advances…) and the balance at its end, so that start + in − out = end. A voided document and its
            // reversal are left out only when both fall inside the period (they cancel out); one dated before the period is
            // already in the starting balance, so its reversal inside the period counts as a movement.
            var inPeriod = db.AccountTransactions.Where(x => x.Date >= start && x.Date < end);
            var moves = await db.AccountTransactions.AsNoTracking()
                .Where(t => t.Date >= start && t.Date < end
                    && !(t.Category != AccountTransactionCategory.Reversal
                        && inPeriod.Any(r => r.Category == AccountTransactionCategory.Reversal && r.SourceType == t.SourceType && r.SourceId == t.SourceId && r.FinancialAccountId == t.FinancialAccountId))
                    && !(t.Category == AccountTransactionCategory.Reversal
                        && inPeriod.Any(o => o.Category != AccountTransactionCategory.Reversal && o.SourceType == t.SourceType && o.SourceId == t.SourceId && o.FinancialAccountId == t.FinancialAccountId)))
                .GroupBy(t => t.FinancialAccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    In = g.Where(t => t.Direction == MoneyDirection.In).Sum(t => (decimal?)t.Amount) ?? 0,
                    Out = g.Where(t => t.Direction == MoneyDirection.Out).Sum(t => (decimal?)t.Amount) ?? 0,
                }).ToListAsync(ct);
            var closings = await db.AccountTransactions.AsNoTracking().Where(t => t.Date < end)
                .GroupBy(t => t.FinancialAccountId)
                .Select(g => new { AccountId = g.Key, Closing = g.Sum(t => t.Direction == MoneyDirection.In ? t.Amount : -t.Amount) })
                .ToListAsync(ct);
            var perAccount = closings.Select(c => new
            {
                c.AccountId,
                In = moves.FirstOrDefault(m => m.AccountId == c.AccountId)?.In ?? 0,
                Out = moves.FirstOrDefault(m => m.AccountId == c.AccountId)?.Out ?? 0,
                c.Closing,
            }).ToList();
            var accountNames = await db.FinancialAccounts.AsNoTracking().Where(a => a.IsActive || perAccount.Select(p => p.AccountId).Contains(a.Id))
                .OrderBy(a => a.Type).ThenBy(a => a.Id).Select(a => new { a.Id, a.Name }).ToListAsync(ct);
            accounts = accountNames.Select(a =>
            {
                var p = perAccount.FirstOrDefault(x => x.AccountId == a.Id);
                var closing = p?.Closing ?? 0;
                return new AccountBalanceDto(a.Id, a.Name, p?.In ?? 0, p?.Out ?? 0, closing, closing - (p?.In ?? 0) + (p?.Out ?? 0));
            }).ToList();

            var pending = await db.IncomingTransfers.AsNoTracking().Where(t => t.Status == TransferStatus.Pending)
                .GroupBy(_ => 1).Select(g => new { Count = g.Count(), Amount = g.Sum(t => t.Amount) }).FirstOrDefaultAsync(ct);
            pendingCount = pending?.Count ?? 0;
            pendingAmount = pending?.Amount ?? 0;
            receivables = await db.Customers.Where(c => c.Balance > 0).SumAsync(c => (decimal?)c.Balance, ct) ?? 0;
            payables = await db.Suppliers.Where(x => x.Balance > 0).SumAsync(x => (decimal?)x.Balance, ct) ?? 0;
        }

        decimal? inventoryValue = Cost
            ? CostMath.RoundMoney(await db.StockBalances.AsNoTracking().SumAsync(b => (decimal?)(b.Quantity * b.Product.AverageCost), ct) ?? 0)
            : null;

        return new PeriodReportDto(from, to, count, gross, discounts, returns, netSales, count == 0 ? 0 : CostMath.RoundMoney(netSales / count), // after returns, like the sales figure beside it
            cogs, damaged, grossProfit, losses, expenses, netProfit, expensesByCategory,
            cashIn, cashOut, cashIn - cashOut, inByCategory, outByCategory, accounts,
            newDebt, collections, pendingCount, pendingAmount, receivables, payables, inventoryValue, gains, totalExpenses, PurchaseDiscounts: purchaseDiscounts);
    }

    // ------------------------------------------------------------------ home screen: money in and out

    public async Task<CashSummaryDto> CashSummaryAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var (start, end) = Range(from, to);
        // As in the cash flow: a voided document and its reversing entry are neither money in nor out.
        var reversals = db.AccountTransactions.Where(r => r.Category == AccountTransactionCategory.Reversal);
        var flows = await db.AccountTransactions.AsNoTracking()
            .Where(t => t.Date >= start && t.Date < end && !NotCashFlow.Contains(t.Category) && t.Category != AccountTransactionCategory.Reversal
                && !reversals.Any(r => r.SourceType == t.SourceType && r.SourceId == t.SourceId && r.FinancialAccountId == t.FinancialAccountId))
            .GroupBy(t => new { t.Direction, t.Category })
            .Select(g => new { g.Key.Direction, g.Key.Category, Amount = g.Sum(t => t.Amount) })
            .ToListAsync(ct);
        decimal Sum(MoneyDirection direction, params AccountTransactionCategory[] categories) =>
            flows.Where(f => f.Direction == direction && categories.Contains(f.Category)).Sum(f => f.Amount);

        var received = Sum(MoneyDirection.In, AccountTransactionCategory.SaleReceipt, AccountTransactionCategory.DebtCollection, AccountTransactionCategory.CustomerDeposit)
            - Sum(MoneyDirection.Out, AccountTransactionCategory.SaleRefund);
        var otherIncome = Sum(MoneyDirection.In, AccountTransactionCategory.OtherIncome);
        var suppliers = Sum(MoneyDirection.Out, AccountTransactionCategory.SupplierPayment) - Sum(MoneyDirection.In, AccountTransactionCategory.SupplierRefund);
        var expenses = Sum(MoneyDirection.Out, AccountTransactionCategory.Expense, AccountTransactionCategory.EmployeeAdvance);
        var otherPayments = Sum(MoneyDirection.Out, AccountTransactionCategory.OtherPayment);
        var storeNet = received + otherIncome - suppliers - expenses - otherPayments;
        var owners = Sum(MoneyDirection.Out, AccountTransactionCategory.OwnerWithdrawal);
        return new CashSummaryDto(from, to, received, otherIncome, suppliers, expenses, otherPayments, storeNet, owners, storeNet - owners,
            Sum(MoneyDirection.In, AccountTransactionCategory.CapitalContribution));
    }

    // ------------------------------------------------------------------ daily series

    public async Task<IReadOnlyList<DailyRowDto>> DailyAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to.DayNumber - from.DayNumber > 400) throw new ValidationFailedException("from", "اختر فترة لا تزيد عن 400 يوم للعرض اليومي");
        var (start, end) = Range(from, to);

        var sales = await db.SaleInvoices.AsNoTracking().Where(s => s.Date >= start && s.Date < end && s.Status != SaleStatus.Voided)
            .Select(s => new { s.Date, s.Total, s.TotalCost }).ToListAsync(ct);
        var returns = await db.SaleReturnLines.AsNoTracking().Where(l => l.SaleReturn.Date >= start && l.SaleReturn.Date < end)
            .Select(l => new { l.SaleReturn.Date, l.LineTotal, SellableCost = l.Condition == ReturnCondition.Sellable ? l.Quantity * l.UnitCost : 0 }).ToListAsync(ct);
        var expenses = Profit || Financial
            ? (await db.Expenses.AsNoTracking().Where(e => e.Date >= start && e.Date < end && e.Status == VoucherStatus.Posted).Select(e => new { e.Date, e.Amount }).ToListAsync(ct))
                .Concat(await SettledAdvancesQuery(start, end).Select(s => new { s.Date, Amount = s.AdvanceExpense }).ToListAsync(ct)).ToList()
            : [];
        // Money received: sales, collections and other income, less refunds on returns. A voided document and its reversing
        // entry cancel out (as on the home screen and in the cash flow): a receipt voided later is not money received.
        var reversalEntries = db.AccountTransactions.Where(r => r.Category == AccountTransactionCategory.Reversal);
        var received = Financial
            ? await db.AccountTransactions.AsNoTracking().Where(t => t.Date >= start && t.Date < end
                    && ((t.Direction == MoneyDirection.In && (t.Category == AccountTransactionCategory.SaleReceipt
                            || t.Category == AccountTransactionCategory.DebtCollection || t.Category == AccountTransactionCategory.OtherIncome
                            || t.Category == AccountTransactionCategory.CustomerDeposit))
                        || (t.Direction == MoneyDirection.Out && t.Category == AccountTransactionCategory.SaleRefund))
                    && !reversalEntries.Any(r => r.SourceType == t.SourceType && r.SourceId == t.SourceId && r.FinancialAccountId == t.FinancialAccountId))
                .Select(t => new { t.Date, Amount = t.Direction == MoneyDirection.In ? t.Amount : -t.Amount }).ToListAsync(ct)
            : [];

        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(clock.ToLocal(utc));
        var rows = new List<DailyRowDto>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var daySales = sales.Where(x => Day(x.Date) == day).ToList();
            var dayReturns = returns.Where(x => Day(x.Date) == day).ToList();
            var net = daySales.Sum(x => x.Total) - dayReturns.Sum(x => x.LineTotal);
            var cost = daySales.Sum(x => x.TotalCost) - dayReturns.Sum(x => x.SellableCost);
            rows.Add(new DailyRowDto(day, daySales.Count, net,
                Profit ? CostMath.RoundMoney(net - cost) : null,
                Profit || Financial ? expenses.Where(x => Day(x.Date) == day).Sum(x => x.Amount) : null,
                Financial ? received.Where(x => Day(x.Date) == day).Sum(x => x.Amount) : null));
        }
        return rows;
    }

    // ------------------------------------------------------------------ products & groups

    private async Task<List<(int ProductId, int CategoryId, int SalespersonId, decimal Qty, decimal Revenue, decimal Cost, int InvoiceId)>> LineFactsAsync(
        DateTime start, DateTime end, CancellationToken ct)
    {
        var sold = await db.SaleInvoiceLines.AsNoTracking()
            .Where(l => l.SaleInvoice.Date >= start && l.SaleInvoice.Date < end && l.SaleInvoice.Status != SaleStatus.Voided)
            .Select(l => new { l.ProductId, l.Product.CategoryId, l.SaleInvoice.SalespersonId, Quantity = l.Quantity * l.UnitFactor, l.NetTotal, Cost = l.Quantity * l.UnitCost,
                // A fully returned invoice sold nothing in the end: it is not counted as an invoice.
                SaleInvoiceId = l.SaleInvoice.Status == SaleStatus.Returned ? 0 : l.SaleInvoiceId })
            .ToListAsync(ct);
        var returned = await db.SaleReturnLines.AsNoTracking()
            .Where(l => l.SaleReturn.Date >= start && l.SaleReturn.Date < end)
            .Select(l => new { l.ProductId, l.SaleInvoiceLine.Product.CategoryId, l.SaleReturn.SaleInvoice.SalespersonId, Quantity = l.Quantity * l.SaleInvoiceLine.UnitFactor, l.LineTotal,
                Cost = l.Condition == ReturnCondition.Sellable ? l.Quantity * l.UnitCost : 0 })
            .ToListAsync(ct);

        return sold.Select(x => (x.ProductId, x.CategoryId, x.SalespersonId, x.Quantity, x.NetTotal, x.Cost, x.SaleInvoiceId))
            .Concat(returned.Select(x => (x.ProductId, x.CategoryId, x.SalespersonId, -x.Quantity, -x.LineTotal, -x.Cost, 0)))
            .ToList();
    }

    public async Task<IReadOnlyList<ProductReportRow>> ProductsAsync(DateOnly from, DateOnly to, ProductSort sort, int take, CancellationToken ct = default, int? categoryId = null)
    {
        var (start, end) = Range(from, to);
        var facts = await LineFactsAsync(start, end, ct);
        if (categoryId is { } category)
        {
            var inCategory = (await db.Products.AsNoTracking().Where(p => p.CategoryId == category).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            facts = facts.Where(f => inCategory.Contains(f.ProductId)).ToList();
        }
        var grouped = facts.GroupBy(f => f.ProductId)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(f => f.Qty), Revenue = g.Sum(f => f.Revenue), Cost = g.Sum(f => f.Cost) })
            .Where(g => g.Qty != 0 || g.Revenue != 0)
            .ToList();
        var ordered = (sort switch
        {
            ProductSort.Quantity => grouped.OrderByDescending(g => g.Qty),
            ProductSort.Profit when Profit => grouped.OrderByDescending(g => g.Revenue - g.Cost),
            _ => grouped.OrderByDescending(g => g.Revenue),
        }).Take(Math.Clamp(take, 1, 500)).ToList();

        var ids = ordered.Select(o => o.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Sku, p.Name, p.Size, p.Color, p.Model, Category = p.Category.Name }).ToDictionaryAsync(p => p.Id, ct);

        return ordered.Select(o =>
        {
            var p = products[o.ProductId];
            var profit = CostMath.RoundMoney(o.Revenue - o.Cost);
            return new ProductReportRow(o.ProductId, p.Sku, Product.BuildDisplayName(p.Name, p.Size, p.Color, p.Model), p.Category, o.Qty, o.Revenue,
                Cost ? CostMath.RoundMoney(o.Cost) : null, Profit ? profit : null,
                Profit && o.Revenue != 0 ? Math.Round(profit / o.Revenue * 100, 1) : null);
        }).ToList();
    }

    public async Task<IReadOnlyList<GroupReportRow>> CategoriesAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var (start, end) = Range(from, to);
        var facts = await LineFactsAsync(start, end, ct);
        var names = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return facts.GroupBy(f => f.CategoryId)
            .Select(g => new GroupReportRow(g.Key, names.GetValueOrDefault(g.Key, "—"), g.Select(f => f.ProductId).Distinct().Count(),
                g.Sum(f => f.Qty), g.Sum(f => f.Revenue),
                Cost ? CostMath.RoundMoney(g.Sum(f => f.Cost)) : null, Profit ? CostMath.RoundMoney(g.Sum(f => f.Revenue - f.Cost)) : null))
            .OrderByDescending(r => Profit ? r.Profit : r.Revenue)
            .ToList();
    }

    public async Task<IReadOnlyList<GroupReportRow>> SalespeopleAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var (start, end) = Range(from, to);
        var facts = await LineFactsAsync(start, end, ct);
        // Invoice-level discounts are already inside each line's NetTotal, so revenue here matches net sales.
        var names = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return facts.GroupBy(f => f.SalespersonId)
            .Select(g => new GroupReportRow(g.Key, names.GetValueOrDefault(g.Key, "—"), g.Where(f => f.InvoiceId != 0).Select(f => f.InvoiceId).Distinct().Count(),
                g.Sum(f => f.Qty), g.Sum(f => f.Revenue),
                Cost ? CostMath.RoundMoney(g.Sum(f => f.Cost)) : null, Profit ? CostMath.RoundMoney(g.Sum(f => f.Revenue - f.Cost)) : null))
            .OrderByDescending(r => r.Revenue)
            .ToList();
    }

    // ------------------------------------------------------------------ positions

    public async Task<IReadOnlyList<BalanceRow>> ReceivablesAsync(CancellationToken ct = default) =>
        await db.Customers.AsNoTracking().Where(c => c.Balance != 0).OrderByDescending(c => c.Balance)
            .Select(c => new BalanceRow(c.Id, c.Code, c.Name, c.Phone, c.Balance,
                db.CustomerLedgerEntries.Where(e => e.CustomerId == c.Id).Max(e => (DateTime?)e.Date)))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<BalanceRow>> PayablesAsync(CancellationToken ct = default) =>
        await db.Suppliers.AsNoTracking().Where(s => s.Balance != 0).OrderByDescending(s => s.Balance)
            .Select(s => new BalanceRow(s.Id, s.Code, s.Name, s.Phone, s.Balance,
                db.SupplierLedgerEntries.Where(e => e.SupplierId == s.Id).Max(e => (DateTime?)e.Date)))
            .ToListAsync(ct);

    public async Task<InvoiceReportDto> InvoicesAsync(DateOnly from, DateOnly to, InvoiceReportFilter filter = InvoiceReportFilter.All, string? search = null,
        int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        var (start, end) = Range(from, to);
        var inPeriod = db.SaleInvoices.Where(s => s.Date >= start && s.Date < end && s.Status != SaleStatus.Voided);
        var periodIds = inPeriod.Select(s => s.Id);

        // One light row per invoice of the period (figures only, in one query): enough for the totals, the filter and the search.
        var all = (await inPeriod.AsNoTracking()
            .OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
            .Select(s => new
            {
                s.Id, s.Number, s.Date, s.CustomerName, s.Customer.IsWalkIn,
                Salesperson = db.Users.Where(u => u.Id == s.SalespersonId).Select(u => u.FullName).FirstOrDefault(),
                s.Total, s.PaidAmount, s.CollectedAmount, s.TotalCost,
                // Returns not cancelled (the query filter leaves those out): all of them, and those taken off the customer's debt.
                Returned = db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id).Sum(r => (decimal?)r.Total) ?? 0,
                ReturnedOnDebt = db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0,
                ReturnedCost = db.SaleReturnLines.Where(l => l.SaleReturn.SaleInvoiceId == s.Id && l.Condition == ReturnCondition.Sellable)
                    .Sum(l => (decimal?)(l.Quantity * l.UnitCost)) ?? 0,
                Waiting = db.IncomingTransfers.Where(t => t.SaleInvoiceId == s.Id && t.Status == TransferStatus.Pending).Sum(t => (decimal?)t.Amount) ?? 0,
            })
            .ToListAsync(ct))
            .Select(r =>
            {
                var paid = r.PaidAmount + r.CollectedAmount;
                var remaining = Math.Max(0, r.Total - paid - r.ReturnedOnDebt);
                var status = remaining <= 0.004m ? "مدفوعة" : r.Waiting > 0.004m && remaining - r.Waiting <= 0.004m ? "بانتظار التحقق" : paid > 0.004m ? "جزئي" : "آجل";
                decimal? profit = Profit ? CostMath.RoundMoney(r.Total - r.Returned - (r.TotalCost - r.ReturnedCost)) : null;
                return new InvoiceReportRow(r.Id, r.Number, r.Date, r.CustomerName, r.IsWalkIn, r.Salesperson ?? "", r.Total, r.Returned, paid, remaining,
                    r.Waiting, status, profit, []);
            })
            .ToList();

        var term = search?.Trim();
        var matched = all.Where(r => filter switch
            {
                InvoiceReportFilter.Owed => r.Remaining > 0,
                InvoiceReportFilter.Paid => r.Status == "مدفوعة",
                InvoiceReportFilter.Pending => r.PendingTransfers > 0,
                _ => true,
            })
            .Where(r => string.IsNullOrEmpty(term) || r.Number.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.CustomerName.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Salesperson.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToList();
        page = Math.Max(1, page);
        var rows = pageSize <= 0 ? matched : matched.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        // Where the money went — per account over the whole period, and per invoice for the rows shown.
        var byAccount = (await PaymentPartsAsync(periodIds, ct)).GroupBy(p => p.Account)
            .Select(g => new InvoicePaymentPart(g.Key, g.Sum(p => p.Amount))).OrderByDescending(p => p.Amount).ToList();
        var shownIds = rows.Select(r => r.Id).ToList();
        var parts = pageSize <= 0 ? await PaymentPartsAsync(periodIds, ct) : await PaymentPartsAsync(db.SaleInvoices.Where(s => shownIds.Contains(s.Id)).Select(s => s.Id), ct);
        var byInvoice = parts.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key,
            g => (IReadOnlyList<InvoicePaymentPart>)g.GroupBy(p => p.Account).Select(a => new InvoicePaymentPart(a.Key, a.Sum(x => x.Amount))).ToList());
        rows = rows.Select(r => r with { Payments = byInvoice.GetValueOrDefault(r.Id) ?? [] }).ToList();

        return new InvoiceReportDto(from, to, all.Count, all.Sum(r => r.Total), all.Sum(r => r.Returned), all.Sum(r => r.Paid),
            all.Sum(r => r.Remaining), all.Sum(r => r.PendingTransfers), Profit ? all.Sum(r => r.Profit ?? 0) : null, byAccount,
            matched.Count, matched.Sum(r => r.Total), matched.Sum(r => r.Returned), matched.Sum(r => r.Paid), matched.Sum(r => r.Remaining),
            Profit ? matched.Sum(r => r.Profit ?? 0) : null, rows, page, pageSize);
    }

    /// <summary>
    /// Where the money of these invoices went: paid at the till per account, collected later per receipt's account,
    /// the customer's old credit, and transfers still waiting for verification.
    /// </summary>
    private async Task<List<(int InvoiceId, string Account, decimal Amount)>> PaymentPartsAsync(IQueryable<int> invoiceIds, CancellationToken ct)
    {
        var parts = new List<(int InvoiceId, string Account, decimal Amount)>();
        parts.AddRange((await db.SalePayments.AsNoTracking().Where(p => invoiceIds.Contains(p.SaleInvoiceId))
            .Select(p => new { p.SaleInvoiceId, p.FinancialAccount.Name, p.Amount }).ToListAsync(ct))
            .Select(p => (p.SaleInvoiceId, p.Name, p.Amount)));
        parts.AddRange((await db.ReceiptAllocations.AsNoTracking().Where(a => a.SaleInvoiceId != null && invoiceIds.Contains(a.SaleInvoiceId.Value))
            .Select(a => new { Id = a.SaleInvoiceId!.Value, Name = db.ReceiptVouchers.Where(v => v.Id == a.ReceiptVoucherId).Select(v => v.FinancialAccount.Name).FirstOrDefault(), a.Amount })
            .ToListAsync(ct))
            .Select(a => (a.Id, $"{a.Name} (تحصيل لاحق)", a.Amount)));
        parts.AddRange((await db.OpeningCreditAllocations.AsNoTracking().Where(a => invoiceIds.Contains(a.SaleInvoiceId))
            .Select(a => new { a.SaleInvoiceId, a.Amount }).ToListAsync(ct))
            .Select(a => (a.SaleInvoiceId, "رصيد سابق للعميل", a.Amount)));
        parts.AddRange((await db.ReturnCreditAllocations.AsNoTracking().Where(a => invoiceIds.Contains(a.SaleInvoiceId))
            .Select(a => new { a.SaleInvoiceId, Source = db.SaleInvoices.Where(s => s.Id == a.SourceSaleInvoiceId).Select(s => s.Number).FirstOrDefault(), a.Amount }).ToListAsync(ct))
            .Select(a => (a.SaleInvoiceId, $"رصيد العميل من مرتجع {a.Source}", a.Amount)));
        parts.AddRange((await db.OffsetAllocations.AsNoTracking().Where(a => a.SaleInvoiceId != null && invoiceIds.Contains(a.SaleInvoiceId.Value))
            .Select(a => new { Id = a.SaleInvoiceId!.Value, Number = db.PartyOffsets.Where(o => o.Id == a.PartyOffsetId).Select(o => o.Number).FirstOrDefault(), a.Amount })
            .ToListAsync(ct))
            .Select(a => (a.Id, $"مقاصة {a.Number} (من حسابه كمورد)", a.Amount)));
        parts.AddRange((await db.IncomingTransfers.AsNoTracking()
            .Where(t => t.SaleInvoiceId != null && invoiceIds.Contains(t.SaleInvoiceId.Value) && t.Status == TransferStatus.Pending)
            .Select(t => new { Id = t.SaleInvoiceId!.Value, t.FinancialAccount.Name, t.Amount }).ToListAsync(ct))
            .Select(t => (t.Id, $"{t.Name} (بانتظار التحقق)", t.Amount)));
        return parts;
    }

    public async Task<IReadOnlyList<InventoryValueRow>> InventoryValueAsync(CancellationToken ct = default)
    {
        var rows = await db.Products.AsNoTracking().Where(p => !p.IsArchived)
            .Select(p => new
            {
                p.CategoryId, Category = p.Category.Name, p.Category.GroupId, Group = p.Category.Group != null ? p.Category.Group.Name : null,
                Qty = p.StockBalances.Sum(b => (decimal?)b.Quantity) ?? 0, p.AverageCost, p.RetailPrice,
            })
            .ToListAsync(ct);
        // By general category (those without one last), then the biggest value first.
        return rows.GroupBy(r => new { r.CategoryId, r.Category, r.GroupId, r.Group })
            .Select(g => new InventoryValueRow(g.Key.CategoryId, g.Key.Category, g.Count(), g.Sum(r => r.Qty),
                Cost ? CostMath.RoundMoney(g.Sum(r => r.Qty * r.AverageCost)) : 0,
                CostMath.RoundMoney(g.Sum(r => r.Qty * r.RetailPrice)), g.Key.GroupId, g.Key.Group))
            .OrderBy(r => r.GroupId == null).ThenBy(r => r.GroupName).ThenByDescending(r => r.Value).ThenBy(r => r.CategoryName)
            .ToList();
    }
}
