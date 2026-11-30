using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Auth;
using Qwader.Application.Customers;
using Qwader.Application.Finance;
using Qwader.Application.Sales;
using Qwader.Application.Settings;
using Qwader.Application.Users;
using Qwader.Domain.Finance;
using Qwader.Domain.Identity;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.IntegrationTests;

/// <summary>The home screen's «المبالغ المستلمة» and «ديون جديدة», opened: their details add up to the cards.</summary>
[Collection(ApiCollection.Name)]
public sealed class MoneyDetailsTests(ApiFactory factory)
{
    [Fact]
    public async Task The_details_add_up_to_the_cards()
    {
        var admin = await factory.LoginAsync();
        var settings = await (await admin.GetAsync("/api/settings")).ReadAsync<SettingsDto>();
        (await admin.PutAsJsonAsync("/api/settings", settings with { SaleTransfersPending = false })).EnsureSuccessStatusCode();
        try
        {
            async Task<SalesSummaryDto> Summary() => await (await admin.GetAsync("/api/sales/summary")).ReadAsync<SalesSummaryDto>();
            async Task<ReceivedDetailsDto> Received(string q = "") => await (await admin.GetAsync($"/api/sales/received-details?pageSize=100{q}")).ReadAsync<ReceivedDetailsDto>();
            async Task<DebtDetailsDto> Debt(string q = "") => await (await admin.GetAsync($"/api/sales/debt-details?pageSize=100{q}")).ReadAsync<DebtDetailsDto>();
            decimal Group(ReceivedDetailsDto d, ReceivedKind k) => d.Groups.Where(g => g.Kind == k).Sum(g => g.Amount);
            var before = await Received();

            var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
            var customer = await (await admin.PostAsJsonAsync("/api/customers", new SaveCustomerRequest(TestData.Unique("عميل تفاصيل"), null, null, null))).ReadAsync<CustomerDto>();
            var product = await admin.CreateProductAsync(retail: 50, openingQuantity: 20, openingCost: 30);
            async Task<SaleDetailDto> Sell(int quantity, int? customerId, SalePaymentInput[] payments) => await (await admin.PostAsJsonAsync("/api/sales",
                new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, customerId, null, null, 0, [new(product.Id, quantity, 50)], payments, null))).ReadAsync<SaleDetailDto>();
            Task<HttpResponseMessage> Receipt(ReceiptPurpose purpose, decimal amount) => admin.PostAsJsonAsync("/api/receipt-vouchers",
                new CreateReceiptRequest(Guid.NewGuid(), purpose, customer.Id, null, null, amount, cash, null, null, null, ConfirmDuplicate: true));

            var paid = await Sell(2, null, [new(cash, 100)]);                       // +100 at the sale
            var credit = await Sell(3, customer.Id, [new(cash, 50)]);               // 150: 50 at the sale, 100 owed
            var receipt = await (await Receipt(ReceiptPurpose.DebtCollection, 30)).ReadAsync<VoucherDto>();   // 30 collected → 70 owed
            var wrong = await (await Receipt(ReceiptPurpose.DebtCollection, 10)).ReadAsync<VoucherDto>();
            (await admin.PostAsJsonAsync($"/api/receipt-vouchers/{wrong.Id}/void", new VoidDocumentRequest("خطأ"))).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync($"/api/sales/{paid.Id}/returns", new SaleReturnRequest(Guid.NewGuid(), ReturnSettlement.Refund, cash, null,
                [new(paid.Lines[0].Id, 1, ReturnCondition.Sellable)]))).EnsureSuccessStatusCode();               // −50 given back

            var summary = await Summary();
            var received = await Received();
            received.Total.Should().Be(summary.Received);
            received.Groups.Sum(g => g.Amount).Should().Be(summary.Received);
            received.ByAccount.Should().BeEquivalentTo(summary.ReceivedByAccount);
            (Group(received, ReceivedKind.Sale) - Group(before, ReceivedKind.Sale)).Should().Be(150);
            (Group(received, ReceivedKind.Debt) - Group(before, ReceivedKind.Debt)).Should().Be(30, "the voided receipt is not money received");
            (Group(received, ReceivedKind.Refund) - Group(before, ReceivedKind.Refund)).Should().Be(-50);

            var debts = (await Received("&kind=Debt")).Rows.Items;
            debts.Should().OnlyContain(r => r.Kind == ReceivedKind.Debt).And.NotContain(r => r.Number == wrong.Number);
            var row = debts.Single(r => r.Number == receipt.Number);
            (row.LinkType, row.LinkId, row.CustomerId, row.CustomerName, row.Amount).Should().Be(("receipt", (int?)receipt.Id, (int?)customer.Id, customer.Name, 30m));
            row.Note.Should().Contain(credit.Number, "it says which invoice it paid");
            (await Received("&kind=Refund")).Rows.Items.Should().Contain(r => r.LinkType == "sale" && r.LinkId == paid.Id && r.Amount == -50);

            var debt = await Debt();
            debt.Total.Should().Be(summary.NewDebt);
            debt.Customers.Single(c => c.CustomerId == customer.Id).Should().Match<DebtCustomerDto>(c => c.Invoices == 1 && c.Remaining == 70 && c.CurrentBalance == 70);
            var mine = (await Debt($"&customerId={customer.Id}")).Rows.Items.Should().ContainSingle().Subject;
            (mine.Id, mine.Total, mine.PaidAtSale, mine.Collected, mine.Remaining).Should().Be((credit.Id, 150m, 50m, 30m, 70m));
        }
        finally
        {
            (await admin.PutAsJsonAsync("/api/settings", settings)).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task A_salesperson_sees_only_their_own()
    {
        var admin = await factory.LoginAsync();
        var role = await (await admin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(TestData.Unique("دور"), null, [Permissions.SalesCreate]))).ReadAsync<RoleDto>();
        var userName = TestData.Unique("u");
        (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(userName, "بائع", null, "Temp12345", [role.Name]))).EnsureSuccessStatusCode();
        var temp = await factory.LoginAsync(userName, "Temp12345");
        (await temp.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest("Temp12345", "User123456"))).EnsureSuccessStatusCode();
        var seller = await factory.LoginAsync(userName, "User123456");
        var received = await (await seller.GetAsync("/api/sales/received-details")).ReadAsync<ReceivedDetailsDto>();
        (received.OwnSalesOnly, received.Total, received.Rows.TotalCount).Should().Be((true, 0m, 0));
        var debt = await (await seller.GetAsync("/api/sales/debt-details")).ReadAsync<DebtDetailsDto>();
        (debt.OwnSalesOnly, debt.Total, debt.Rows.TotalCount).Should().Be((true, 0m, 0));
        (await factory.CreateCookieClient().GetAsync("/api/sales/debt-details")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
