using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Auth;
using Qwader.Application.Common;
using Qwader.Application.Customers;
using Qwader.Application.Finance;
using Qwader.Application.Reports;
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
    public async Task The_returns_add_up_to_the_sales_card_and_say_how_each_was_settled()
    {
        var admin = await factory.LoginAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        async Task<ReturnsDetailsDto> Returns() => await (await admin.GetAsync("/api/sales/returns-details?pageSize=100")).ReadAsync<ReturnsDetailsDto>();
        var before = await Returns();

        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        var customer = await (await admin.PostAsJsonAsync("/api/customers", new SaveCustomerRequest(TestData.Unique("عميل مرتجع"), null, null, null))).ReadAsync<CustomerDto>();
        var product = await admin.CreateProductAsync(retail: 50, openingQuantity: 20, openingCost: 30);
        async Task<SaleDetailDto> Sell(int quantity, int? customerId, SalePaymentInput[] payments) => await (await admin.PostAsJsonAsync("/api/sales",
            new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, customerId, null, null, 0, [new(product.Id, quantity, 50)], payments, null))).ReadAsync<SaleDetailDto>();

        var paid = await Sell(2, null, [new(cash, 100)]);
        var credit = await Sell(3, customer.Id, [new(cash, 50)]);
        (await admin.PostAsJsonAsync($"/api/sales/{paid.Id}/returns", new SaleReturnRequest(Guid.NewGuid(), ReturnSettlement.Refund, cash, "مكسور",
            [new(paid.Lines[0].Id, 1, ReturnCondition.Sellable)]))).EnsureSuccessStatusCode();                    // 50 given back from the cash box
        (await admin.PostAsJsonAsync($"/api/sales/{credit.Id}/returns", new SaleReturnRequest(Guid.NewGuid(), ReturnSettlement.ReduceBalance, null, null,
            [new(credit.Lines[0].Id, 3, ReturnCondition.Sellable)]))).EnsureSuccessStatusCode();                  // all of it, off the customer's account

        var returns = await Returns();
        var summary = await (await admin.GetAsync("/api/sales/summary")).ReadAsync<SalesSummaryDto>();
        var period = await (await admin.GetAsync($"/api/reports/period?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}")).ReadAsync<PeriodReportDto>();
        returns.Total.Should().Be(summary.Returns, "the same returns as the card");
        returns.Total.Should().Be(period.Returns);
        returns.Rows.Items.Sum(r => r.Total).Should().Be(returns.Total);
        (returns.Refunded - before.Refunded).Should().Be(50);
        (returns.OnAccount - before.OnAccount).Should().Be(150);
        (returns.Count - before.Count).Should().Be(2);

        var mine = returns.Rows.Items.Where(r => r.SaleInvoiceId == paid.Id || r.SaleInvoiceId == credit.Id).ToList();
        mine.Single(r => r.SaleInvoiceId == paid.Id).Should().Match<ReturnRowDto>(r => r.Settlement == ReturnSettlement.Refund && r.RefundAccount != null
            && r.CustomerId == null && r.InvoiceNumber == paid.Number && r.Reason == "مكسور" && r.CreatedBy != null);
        mine.Single(r => r.SaleInvoiceId == credit.Id).Should().Match<ReturnRowDto>(r => r.Settlement == ReturnSettlement.ReduceBalance && r.RefundAccount == null
            && r.CustomerId == customer.Id && r.Total == 150);

        // «عليها مرتجع» brings the invoice returned in full too, not only the one returned in part.
        var listed = await (await admin.GetAsync($"/api/sales?status=PartiallyReturned&pageSize=100&from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}"))
            .ReadAsync<PagedResult<SaleListItemDto>>();
        listed.Items.Select(i => i.Id).Should().Contain([paid.Id, credit.Id]);
        listed.Items.Should().OnlyContain(i => i.Status == SaleStatus.PartiallyReturned || i.Status == SaleStatus.Returned);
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
