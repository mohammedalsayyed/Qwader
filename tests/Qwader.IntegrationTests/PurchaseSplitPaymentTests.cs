using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Finance;
using Qwader.Application.Purchasing;
using Qwader.Domain.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qwader.Infrastructure.Persistence;

namespace Qwader.IntegrationTests;

/// <summary>A purchase paid from more than one account (part cash, part bank): each account pays its part, and a void or an edit gives each part back.</summary>
[Collection(ApiCollection.Name)]
public sealed class PurchaseSplitPaymentTests(ApiFactory factory)
{
    [Fact]
    public async Task Each_account_pays_its_part_and_gets_it_back_on_void_and_edit()
    {
        var admin = await factory.LoginAsync();
        async Task<int> NewAccount(string name, FinancialAccountType type) =>
            (await (await admin.PostAsJsonAsync("/api/financial-accounts",
                new SaveAccountRequest(TestData.Unique(name), type, null, null, null))).ReadAsync<AccountDto>()).Id;
        async Task<decimal> Balance(int id) => (await (await admin.GetAsync($"/api/financial-accounts/{id}")).ReadAsync<AccountDto>()).CurrentBalance;
        async Task<decimal> Owed(int id) => (await (await admin.GetAsync($"/api/suppliers/{id}")).ReadAsync<SupplierDto>()).Balance;

        var cash = await NewAccount("صندوق شراء", FinancialAccountType.Cash);
        var bank = await NewAccount("بنك شراء", FinancialAccountType.Bank);
        await admin.FundAsync(cash, 500);
        await admin.FundAsync(bank, 500);
        var supplier = await admin.CreateSupplierAsync();
        var product = await admin.CreateProductAsync();
        PurchaseLineInput[] lines = [new(product.Id, 10, 30)]; // 300

        SavePurchaseRequest Request(params PurchasePaymentInput[] payments) =>
            new(Guid.NewGuid(), supplier.Id, null, null, null, 0, 0, null, null, lines, true, payments);

        // 100 cash + 150 bank of 300: 50 left owed.
        var invoice = await (await admin.PostAsJsonAsync("/api/purchases", Request(new(cash, 100), new(bank, 150)))).ReadAsync<PurchaseDetailDto>();
        invoice.PaidAmount.Should().Be(250);
        invoice.Remaining.Should().Be(50);
        invoice.Payments.Should().BeEquivalentTo([new { AccountId = cash, Amount = 100m }, new { AccountId = bank, Amount = 150m }], o => o.ExcludingMissingMembers());
        (await Balance(cash)).Should().Be(400);
        (await Balance(bank)).Should().Be(350);
        (await Owed(supplier.Id)).Should().Be(50);

        // Edit: now 200 cash + 100 bank (paid in full) — the old parts come back, the new ones go out.
        var edited = await (await admin.PostAsJsonAsync($"/api/purchases/{invoice.Id}/replace", Request(new(cash, 200), new(bank, 100)))).ReadAsync<PurchaseDetailDto>();
        edited.Remaining.Should().Be(0);
        (await Balance(cash)).Should().Be(300);
        (await Balance(bank)).Should().Be(400);
        (await Owed(supplier.Id)).Should().Be(0);

        // Void: every part back to its account.
        (await admin.PostAsJsonAsync($"/api/purchases/{edited.Id}/void", new VoidRequest("اختبار"))).EnsureSuccessStatusCode();
        (await Balance(cash)).Should().Be(500);
        (await Balance(bank)).Should().Be(500);
        (await Owed(supplier.Id)).Should().Be(0);

        // More than the invoice, or more than an account holds, is refused and moves nothing.
        (await admin.PostAsJsonAsync("/api/purchases", Request(new(cash, 200), new(bank, 200)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("/api/purchases", Request(new(cash, 50), new(bank, 250)) with { Lines = [new(product.Id, 100, 30)] }))
            .IsSuccessStatusCode.Should().BeTrue("3000 owed, 300 paid within the funds");
        (await admin.PostAsJsonAsync("/api/purchases", Request(new PurchasePaymentInput(cash, 1000)) with { Lines = [new(product.Id, 100, 30)] }))
            .IsSuccessStatusCode.Should().BeFalse("the cash box holds 450");
        (await Balance(cash)).Should().Be(450);
        (await Balance(bank)).Should().Be(250);
    }

    [Fact]
    public async Task The_old_single_account_request_still_works()
    {
        var admin = await factory.LoginAsync();
        var cash = (await (await admin.PostAsJsonAsync("/api/financial-accounts",
            new SaveAccountRequest(TestData.Unique("صندوق قديم"), FinancialAccountType.Cash, null, null, null))).ReadAsync<AccountDto>()).Id;
        await admin.FundAsync(cash, 100);
        var supplier = await admin.CreateSupplierAsync();
        var product = await admin.CreateProductAsync();

        var invoice = await admin.PurchaseAsync(supplier.Id, [new(product.Id, 2, 30)], paid: 60, accountId: cash);
        invoice.PaymentAccountId.Should().Be(cash);
        invoice.Payments.Should().ContainSingle().Which.Amount.Should().Be(60);
        (await (await admin.PostAsJsonAsync($"/api/purchases/{invoice.Id}/void", new VoidRequest("اختبار"))).ReadAsync<PurchaseDetailDto>()).Status
            .Should().Be(Domain.Purchasing.PurchaseStatus.Voided);
        (await (await admin.GetAsync($"/api/financial-accounts/{cash}")).ReadAsync<AccountDto>()).CurrentBalance.Should().Be(100);
    }

    [Fact]
    public async Task Editing_an_old_invoice_moves_no_money_on_today()
    {
        var admin = await factory.LoginAsync();
        // The store «started» on the system a month ago, so the invoice can be three days old.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var monthAgo = DateTime.UtcNow.AddDays(-30);
            await db.Users.Where(u => u.CreatedAt > monthAgo).OrderBy(u => u.Id).Take(1).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedAt, monthAgo));
        }
        var cash = (await (await admin.PostAsJsonAsync("/api/financial-accounts",
            new SaveAccountRequest(TestData.Unique("صندوق تعديل قديم"), FinancialAccountType.Cash, null, null, null))).ReadAsync<AccountDto>()).Id;
        await admin.FundAsync(cash, 1000);
        var supplier = await admin.CreateSupplierAsync();
        var product = await admin.CreateProductAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var day = today.AddDays(-3);
        async Task<decimal> Net(DateOnly d) =>
            (await (await admin.GetAsync($"/api/financial-accounts/day?from={d:yyyy-MM-dd}&to={d:yyyy-MM-dd}")).ReadAsync<AccountsDayDto>())
                .Accounts.Single(a => a.AccountId == cash) is var a ? a.In - a.Out : 0;
        SavePurchaseRequest Request(decimal cost) =>
            new(Guid.NewGuid(), supplier.Id, null, day, null, 0, 0, null, null, [new(product.Id, 1, cost)], true, [new(cash, 200)]);

        // Bought three days ago for 200, paid 200; the real price was 350 (200 paid then, 150 still owed).
        var invoice = await (await admin.PostAsJsonAsync("/api/purchases", Request(200))).ReadAsync<PurchaseDetailDto>();
        var todayBefore = await Net(today);
        (await Net(day)).Should().Be(-200);

        var edited = await (await admin.PostAsJsonAsync($"/api/purchases/{invoice.Id}/replace", Request(350))).ReadAsync<PurchaseDetailDto>();
        edited.Remaining.Should().Be(150);
        (await Net(today)).Should().Be(todayBefore, "the edit gives back and pays again on the invoice's own day");
        (await Net(day)).Should().Be(-200, "the day it was paid still shows the 200");
        (await (await admin.GetAsync($"/api/financial-accounts/{cash}")).ReadAsync<AccountDto>()).CurrentBalance.Should().Be(800);
        (await (await admin.GetAsync($"/api/suppliers/{supplier.Id}")).ReadAsync<SupplierDto>()).Balance.Should().Be(150);

        // A plain void is today's event: the money comes back today.
        (await admin.PostAsJsonAsync($"/api/purchases/{edited.Id}/void", new VoidRequest("اختبار"))).EnsureSuccessStatusCode();
        (await Net(today)).Should().Be(todayBefore + 200);
    }
}
