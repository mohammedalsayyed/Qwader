using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qwader.Application.Common;
using Qwader.Application.Finance;
using Qwader.Application.Reports;
using Qwader.Application.Sales;
using Qwader.Domain.Finance;
using Qwader.Domain.Sales;
using Qwader.Infrastructure.Persistence;

namespace Qwader.IntegrationTests;

/// <summary>A sale dated on an earlier day, and «تعديل» of an expense (void + the corrected one, on its own day).</summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentDateTests(ApiFactory factory) : IAsyncLifetime
{
    private DateTime startedAt;

    /// <summary>The store «started» 30 days ago, so earlier days are accepted.</summary>
    public async Task InitializeAsync()
    {
        await factory.LoginAsync();
        startedAt = await DbAsync(db => db.Users.Where(u => u.UserName == "admin").Select(u => u.CreatedAt).FirstAsync());
        await SetStartAsync(DateTime.UtcNow.AddDays(-30));
    }

    public Task DisposeAsync() => SetStartAsync(startedAt);

    private Task SetStartAsync(DateTime at) =>
        DbAsync(db => db.Users.Where(u => u.UserName == "admin").ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedAt, at)));

    private async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Hebron");
    private static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone));
    private static DateOnly Today => Day(DateTime.UtcNow);

    private static async Task<int> AccountAsync(HttpClient client, decimal funds)
    {
        var id = (await (await client.PostAsJsonAsync("/api/financial-accounts",
            new SaveAccountRequest(TestData.Unique("صندوق تواريخ"), FinancialAccountType.Cash, null, null, null))).ReadAsync<AccountDto>()).Id;
        if (funds > 0) await client.FundAsync(id, funds);
        return id;
    }

    private static async Task<decimal> BalanceAsync(HttpClient client, int account) =>
        (await (await client.GetAsync($"/api/financial-accounts/{account}")).ReadAsync<AccountDto>()).CurrentBalance;

    [Fact]
    public async Task A_sale_dated_earlier_puts_its_goods_money_and_debt_on_that_day()
    {
        var admin = await factory.LoginAsync();
        var cash = await AccountAsync(admin, 0);
        var product = await admin.CreateProductAsync(retail: 50);
        var supplier = await admin.CreateSupplierAsync();
        await admin.PurchaseAsync(supplier.Id, [new(product.Id, 10, 20)]);
        var day = Today.AddDays(-3);
        async Task<BalanceSheetDto> Sheet(DateOnly d) => await (await admin.GetAsync($"/api/reports/balance-sheet?date={d:yyyy-MM-dd}")).ReadAsync<BalanceSheetDto>();
        var (differenceThen, differenceNow) = ((await Sheet(day)).Difference, (await Sheet(Today)).Difference);

        var sale = await (await admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, null, "زبون قديم",
            "059" + Random.Shared.Next(1000000, 9999999), 0, [new(product.Id, 2, 50)], [new(cash, 60)], null, Date: day))).ReadAsync<SaleDetailDto>();

        Day(sale.Date).Should().Be(day);
        (await DbAsync(db => db.StockMovements.Where(m => m.SourceType == "SaleInvoice" && m.SourceId == sale.Id).Select(m => m.OccurredAt).ToListAsync()))
            .Should().ContainSingle().And.OnlyContain(d => Day(d) == day);
        (await DbAsync(db => db.AccountTransactions.Where(m => m.SourceType == "SaleInvoice" && m.SourceId == sale.Id).Select(m => m.Date).ToListAsync()))
            .Should().ContainSingle().And.OnlyContain(d => Day(d) == day);
        (await DbAsync(db => db.CustomerLedgerEntries.Where(m => m.SourceType == "SaleInvoice" && m.SourceId == sale.Id).Select(m => m.Date).ToListAsync()))
            .Should().HaveCount(2).And.OnlyContain(d => Day(d) == day);
        (await admin.GetProductAsync(product.Id)).Quantity.Should().Be(8);
        (await BalanceAsync(admin, cash)).Should().Be(60);
        // The balance sheet counts the sale, its goods and its money on the same day.
        (await Sheet(day)).Difference.Should().Be(differenceThen);
        (await Sheet(Today)).Difference.Should().Be(differenceNow);

        // Corrected to another day: every trace of it moves there; the old one is undone on its own day.
        var other = Today.AddDays(-5);
        var edited = await (await admin.PostAsJsonAsync($"/api/sales/{sale.Id}/replace", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, sale.CustomerId, null,
            null, 0, [new(product.Id, 2, 50)], [new(cash, 60)], null, Date: other))).ReadAsync<SaleDetailDto>();
        Day(edited.Date).Should().Be(other);
        (await DbAsync(db => db.AccountTransactions.Where(t => t.SourceType == "SaleInvoice" && t.SourceId == sale.Id).Select(t => t.Date).ToListAsync()))
            .Should().HaveCount(2).And.OnlyContain(d => Day(d) == day);
        (await Sheet(day)).Difference.Should().Be(differenceThen);
        (await Sheet(Today)).Difference.Should().Be(differenceNow);

        // Edited without a date, it stays on its day.
        var again = await (await admin.PostAsJsonAsync($"/api/sales/{edited.Id}/replace", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, sale.CustomerId, null,
            null, 0, [new(product.Id, 1, 50)], [new(cash, 50)], null))).ReadAsync<SaleDetailDto>();
        again.Date.Should().Be(edited.Date);
        (await BalanceAsync(admin, cash)).Should().Be(50);
        (await admin.GetProductAsync(product.Id)).Quantity.Should().Be(9);
    }

    [Fact]
    public async Task A_sale_is_not_dated_in_the_future_or_before_the_store_started()
    {
        var admin = await factory.LoginAsync();
        var cash = await AccountAsync(admin, 0);
        var product = await admin.CreateProductAsync(retail: 50);
        var supplier = await admin.CreateSupplierAsync();
        await admin.PurchaseAsync(supplier.Id, [new(product.Id, 10, 20)]);
        CreateSaleRequest Sale(DateOnly? date, DateTime? offlineAt = null) => new(Guid.NewGuid(), PriceTier.Retail, null, null, null, 0,
            [new(product.Id, 1, 50)], [new(cash, 50)], null, offlineAt, Date: date);

        (await admin.PostAsJsonAsync("/api/sales", Sale(Today.AddDays(1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("/api/sales", Sale(Today.AddDays(-60)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // Today's date is the sale's moment, as with no date.
        var now = await (await admin.PostAsJsonAsync("/api/sales", Sale(Today))).ReadAsync<SaleDetailDto>();
        now.Date.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));
        // Sold without internet (already happened): a day that is not accepted never loses the sale; it is left for review.
        var offline = await (await admin.PostAsJsonAsync("/api/sales", Sale(Today.AddDays(-60), DateTime.UtcNow.AddHours(-1)))).ReadAsync<SaleDetailDto>();
        Day(offline.Date).Should().BeOnOrAfter(Today.AddDays(-1));
        offline.ReviewNote.Should().Contain("التاريخ المختار");
    }

    [Fact]
    public async Task Editing_an_expense_corrects_its_account_amount_and_day()
    {
        var admin = await factory.LoginAsync();
        var (cash, bank) = (await AccountAsync(admin, 500), await AccountAsync(admin, 500));
        var category = (await admin.LookupsAsync()).ExpenseCategories.First().Id;
        var day = Today.AddDays(-4);
        var expense = await (await admin.PostAsJsonAsync("/api/expenses",
            new CreateExpenseRequest(Guid.NewGuid(), category, "كهرباء", 200, cash, day, null))).ReadAsync<ExpenseDto>();
        Day(expense.Date).Should().Be(day);

        // Wrong account and amount; the day was right.
        var request = new CreateExpenseRequest(Guid.NewGuid(), category, "كهرباء المحل", 150, bank, day, null);
        var edited = await (await admin.PostAsJsonAsync($"/api/expenses/{expense.Id}/replace", request)).ReadAsync<ExpenseDto>();
        (edited.Amount, edited.FinancialAccountId, edited.Description, edited.Date).Should().Be((150m, bank, "كهرباء المحل", expense.Date));
        (await BalanceAsync(admin, cash)).Should().Be(500);
        (await BalanceAsync(admin, bank)).Should().Be(350);
        // The money came back on the expense's own day: today's cash is not touched.
        (await DbAsync(db => db.AccountTransactions.Where(t => t.FinancialAccountId == cash && t.SourceId == expense.PaymentVoucherId && t.SourceType == "PaymentVoucher")
            .Select(t => t.Date).ToListAsync())).Should().HaveCount(2).And.OnlyContain(d => Day(d) == day);

        // The same request again (a retry) is the same expense; the old one is voided, says what replaced it, and is not edited again.
        (await (await admin.PostAsJsonAsync($"/api/expenses/{expense.Id}/replace", request)).ReadAsync<ExpenseDto>()).Id.Should().Be(edited.Id);
        var old = (await (await admin.GetAsync($"/api/expenses?accountId={cash}&includeVoided=true")).ReadAsync<PagedResult<ExpenseDto>>()).Items.Should().ContainSingle().Subject;
        old.Status.Should().Be(VoucherStatus.Voided);
        old.VoidReason.Should().Contain(edited.Number);
        (await admin.PostAsJsonAsync($"/api/expenses/{expense.Id}/replace", request with { IdempotencyKey = Guid.NewGuid() })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);

        // More than the account holds: refused, and nothing changed.
        (await admin.PostAsJsonAsync($"/api/expenses/{edited.Id}/replace", request with { IdempotencyKey = Guid.NewGuid(), Amount = 501 })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BalanceAsync(admin, bank)).Should().Be(350);
        (await admin.PostAsJsonAsync($"/api/expenses/{edited.Id}/replace", request with { IdempotencyKey = Guid.NewGuid(), Date = Today.AddDays(1) })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        // Only its day was wrong.
        var moved = await (await admin.PostAsJsonAsync($"/api/expenses/{edited.Id}/replace", request with { IdempotencyKey = Guid.NewGuid(), Date = Today })).ReadAsync<ExpenseDto>();
        Day(moved.Date).Should().Be(Today);
        (await BalanceAsync(admin, bank)).Should().Be(350);
    }

    [Fact]
    public async Task An_edited_expense_stays_on_its_invoice()
    {
        var admin = await factory.LoginAsync();
        var cash = await AccountAsync(admin, 500);
        var category = (await admin.LookupsAsync()).ExpenseCategories.First().Id;
        var product = await admin.CreateProductAsync(retail: 50);
        var purchase = await admin.PurchaseAsync((await admin.CreateSupplierAsync()).Id, [new(product.Id, 10, 20)]);
        var transport = await (await admin.PostAsJsonAsync("/api/expenses", new CreateExpenseRequest(Guid.NewGuid(), category, "مواصلات", 40, cash,
            null, null, PurchaseInvoiceId: purchase.Id))).ReadAsync<ExpenseDto>();

        var edited = await (await admin.PostAsJsonAsync($"/api/expenses/{transport.Id}/replace",
            new CreateExpenseRequest(Guid.NewGuid(), category, "مواصلات", 45, cash, null, null))).ReadAsync<ExpenseDto>();
        (edited.PurchaseInvoiceId, edited.PurchaseInvoiceNumber).Should().Be((purchase.Id, purchase.Number));
        (await BalanceAsync(admin, cash)).Should().Be(455);
    }
}
