using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qwader.Application.Customers;
using Qwader.Application.Finance;
using Qwader.Application.Purchasing;
using Qwader.Application.Sales;
using Qwader.Domain.Finance;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;
using Qwader.Infrastructure.Persistence;

namespace Qwader.IntegrationTests;

/// <summary>
/// A return «على الحساب» worth more than its invoice still owed leaves the customer credit, and that credit pays their other open
/// invoices as an advance would: the invoices show what the customer really owes. As on production (customer 386, 6/12):
/// 350 paid 150, then a 400 pressure cooker paid 250, then the 350 returned — owed nothing, yet the cooker showed 150 owed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReturnCreditTests(ApiFactory factory)
{
    private sealed record Setup(HttpClient Admin, int CustomerId, int ProductId, int Cash);

    private async Task<Setup> SetupAsync()
    {
        var admin = await factory.LoginAsync();
        var customer = await (await admin.PostAsJsonAsync("/api/customers", new SaveCustomerRequest(TestData.Unique("عميل مرتجع"), $"059{Random.Shared.Next(1000000, 9999999)}", null, null))).ReadAsync<CustomerDto>();
        var product = await admin.CreateProductAsync(retail: 50, openingQuantity: 100, openingCost: 10);
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        return new Setup(admin, customer.Id, product.Id, cash);
    }

    private static async Task<SaleDetailDto> SaleAsync(Setup s, decimal total, decimal paid) =>
        await (await s.Admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, s.CustomerId, null, null, 0,
            [new(s.ProductId, 1, total)], paid > 0 ? [new(s.Cash, paid)] : [], null))).ReadAsync<SaleDetailDto>();

    private static async Task<SaleDetailDto> ReturnAllAsync(Setup s, SaleDetailDto sale) =>
        await (await s.Admin.PostAsJsonAsync($"/api/sales/{sale.Id}/returns", new SaleReturnRequest(Guid.NewGuid(), ReturnSettlement.ReduceBalance, null, null,
            [new(sale.Lines[0].Id, 1)]))).ReadAsync<SaleDetailDto>();

    private static async Task<SaleDetailDto> GetAsync(Setup s, int id) => await (await s.Admin.GetAsync($"/api/sales/{id}")).ReadAsync<SaleDetailDto>();
    private static async Task<decimal> BalanceAsync(Setup s) => (await (await s.Admin.GetAsync($"/api/customers/{s.CustomerId}")).ReadAsync<CustomerDto>()).Balance;
    private static async Task<decimal> CashAsync(Setup s) => (await (await s.Admin.GetAsync($"/api/financial-accounts/{s.Cash}")).ReadAsync<AccountDto>()).CurrentBalance;

    private async Task NoIntegrityIssuesAsync(Setup s, params int[] ids)
    {
        var integrity = await (await s.Admin.GetAsync("/api/settings/integrity")).ReadAsync<Application.Settings.IntegrityReport>();
        integrity.Checks.SelectMany(c => c.Issues).Where(i => ids.Any(id => i.Link == $"/sales/{id}")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_return_after_a_later_sale_pays_it_and_cancelling_the_return_owes_it_again()
    {
        var s = await SetupAsync();
        var first = await SaleAsync(s, 350, 150);
        var cooker = await SaleAsync(s, 400, 250);
        (await BalanceAsync(s)).Should().Be(350);

        var cash = await CashAsync(s);
        await ReturnAllAsync(s, first);

        (await BalanceAsync(s)).Should().Be(0);
        var paidCooker = await GetAsync(s, cooker.Id);
        (paidCooker.Remaining, paidCooker.PaidAmount).Should().Be((0m, 400m), "the 150 left over from the return pays it");
        (await GetAsync(s, first.Id)).Remaining.Should().Be(0);
        (await CashAsync(s)).Should().Be(cash, "no money moves");
        await NoIntegrityIssuesAsync(s, first.Id, cooker.Id);

        // Cancelling the return: the first invoice owes its 200 again and the credit no longer pays the cooker.
        // The invoice names what came back and who recorded it; so does the home screen's returns list.
        var ret = (await GetAsync(s, first.Id)).Returns.Single();
        ret.Lines.Should().ContainSingle().Which.Should().Match<SaleReturnLineDto>(l => l.Quantity == 1 && l.Total == 350 && l.Condition == ReturnCondition.Sellable
            && l.ProductName == first.Lines[0].ProductName);
        ret.CreatedBy.Should().NotBeNullOrEmpty();
        var listed = await (await s.Admin.GetAsync("/api/sales/returns-details?page=1&pageSize=100")).ReadAsync<ReturnsDetailsDto>();
        listed.Rows.Items.Single(r => r.Id == ret.Id).Lines.Should().ContainSingle(l => l.ProductName == first.Lines[0].ProductName);
        var returnId = ret.Id;
        (await s.Admin.PostAsJsonAsync($"/api/sales/{first.Id}/returns/{returnId}/void", new VoidRequest("اختبار"))).EnsureSuccessStatusCode();
        (await BalanceAsync(s)).Should().Be(350);
        (await GetAsync(s, first.Id)).Remaining.Should().Be(200);
        (await GetAsync(s, cooker.Id)).Remaining.Should().Be(150);
        await NoIntegrityIssuesAsync(s, first.Id, cooker.Id);
    }

    [Fact]
    public async Task A_return_before_a_credit_sale_pays_the_sale()
    {
        var s = await SetupAsync();
        var first = await SaleAsync(s, 350, 150);
        await ReturnAllAsync(s, first);
        (await BalanceAsync(s)).Should().Be(-150, "150 for the customer");

        var cooker = await SaleAsync(s, 400, 250);
        (cooker.Remaining, cooker.PaidAmount).Should().Be((0m, 400m));
        (await BalanceAsync(s)).Should().Be(0);

        // Voiding the cooker gives the 150 back to the customer: a new sale can take it again.
        (await s.Admin.PostAsJsonAsync($"/api/sales/{cooker.Id}/void", new VoidRequest("اختبار"))).EnsureSuccessStatusCode();
        (await BalanceAsync(s)).Should().Be(-150);
        var again = await SaleAsync(s, 100, 0);
        (again.Remaining, again.PaidAmount).Should().Be((0m, 100m));
        (await BalanceAsync(s)).Should().Be(-50);
        await NoIntegrityIssuesAsync(s, first.Id, again.Id);
    }

    [Fact]
    public async Task From_sales_to_money_received_adds_up_to_the_home_screen_cards()
    {
        var s = await SetupAsync();
        var first = await SaleAsync(s, 350, 150);
        await ReturnAllAsync(s, first);
        var cooker = await SaleAsync(s, 400, 250);

        var summary = await (await s.Admin.GetAsync("/api/sales/summary")).ReadAsync<SalesSummaryDto>();
        var r = await (await s.Admin.GetAsync("/api/sales/reconcile")).ReadAsync<SalesReconcileDto>();

        // The same figures as the cards, and each step adds up.
        (r.NetSales, r.NewDebt, r.Received, r.InvoiceCount).Should().Be((summary.NetSales, summary.NewDebt, summary.Received, summary.InvoiceCount));
        r.Invoices.Should().Be(r.NetSales + r.Returns);
        (r.Invoices - r.NewDebt - r.FromCredit - r.CollectedLater + r.Other).Should().Be(r.PaidAtSale);
        (r.PaidAtSale + r.DebtCollected + r.Deposits - r.Refunded).Should().Be(r.Received);

        // The cooker's 150 paid from the return shows with the invoice it came from.
        r.CreditItems.Should().ContainSingle(i => i.SaleInvoiceId == cooker.Id)
            .Which.Should().Match<ReconcileItemDto>(i => i.Amount == 150 && i.Source == $"مرتجع {first.Number}");
    }

    [Fact]
    public async Task An_invoice_left_owed_before_the_fix_can_be_paid_from_the_return_credit()
    {
        var s = await SetupAsync();
        var first = await SaleAsync(s, 350, 150);
        var cooker = await SaleAsync(s, 400, 250);
        await ReturnAllAsync(s, first);

        // As the data stands on production: the credit was never put on the cooker.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ReturnCreditAllocations.Where(a => a.SaleInvoiceId == cooker.Id).ExecuteDeleteAsync();
            await db.SaleInvoices.Where(x => x.Id == cooker.Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.CollectedAmount, 0m));
        }
        var owed = await GetAsync(s, cooker.Id);
        (owed.Remaining, owed.CreditAvailable).Should().Be((150m, 150m), "«سداد من رصيد العميل» is offered");

        var paid = await (await s.Admin.PostAsync($"/api/sales/{cooker.Id}/apply-credit", null)).ReadAsync<SaleDetailDto>();
        (paid.Remaining, paid.PaidAmount, paid.CreditAvailable).Should().Be((0m, 400m, 0m));
        (await BalanceAsync(s)).Should().Be(0);
        await NoIntegrityIssuesAsync(s, first.Id, cooker.Id);
    }
}
