using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Customers;
using Qwader.Application.Purchasing;
using Qwader.Application.Sales;
using Qwader.Domain.Finance;
using Qwader.Domain.Sales;

namespace Qwader.IntegrationTests;

/// <summary>
/// A statement is the notebook page: after every invoice or payment, what is owed now. Under each invoice, its items; a discount on
/// the whole invoice is its last item, so the items add up to the invoice's amount.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class StatementItemsTests(ApiFactory factory)
{
    [Fact]
    public async Task A_suppliers_statement_has_the_balance_after_each_line_and_each_invoices_items()
    {
        var admin = await factory.LoginAsync();
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        await admin.FundAsync(cash, 600);
        var supplier = await admin.CreateSupplierAsync();
        var kettle = await admin.CreateProductAsync(name: TestData.Unique("غلاية"));
        var pot = await admin.CreateProductAsync(name: TestData.Unique("طنجرة"));

        // 1000, then 2100 with 100 off (2000) and 500 paid at the till, then a payment of 100.
        var first = await admin.PurchaseAsync(supplier.Id, [new PurchaseLineInput(kettle.Id, 10, 100)]);
        var second = await admin.PurchaseAsync(supplier.Id, [new PurchaseLineInput(kettle.Id, 5, 100), new PurchaseLineInput(pot.Id, 20, 80)],
            discount: 100, paid: 500, accountId: cash);
        (await admin.PostAsJsonAsync("/api/payment-vouchers", new Application.Finance.CreatePaymentRequest(Guid.NewGuid(), PaymentPurpose.SupplierPayment,
            supplier.Id, null, 100, cash, null, null, null))).EnsureSuccessStatusCode();

        var statement = await (await admin.GetAsync($"/api/suppliers/{supplier.Id}/statement")).ReadAsync<StatementDto>();
        statement.Lines.Select(l => (l.Credit, l.Debit, l.Balance)).Should().Equal((1000m, 0m, 1000m), (2000m, 0m, 3000m), (0m, 500m, 2500m), (0m, 100m, 2400m));
        statement.ClosingBalance.Should().Be(2400);

        var items = statement.Lines.Where(l => l.Items is not null).ToList();
        items.Select(l => l.SourceId).Should().Equal(first.Id, second.Id);   // invoices only, not the payments
        items[0].Items!.Should().ContainSingle().Which.Should().BeEquivalentTo(new StatementItemDto(kettle.Name, 10, items[0].Items![0].Unit, 100, 1000));
        items[1].Items!.Select(i => (i.Quantity, i.Price, i.Total)).Should().Equal((5m, 100m, 500m), (20m, 80m, 1600m), (0m, 0m, -100m));
        items[1].Items![^1].Name.Should().Be("خصم على الفاتورة");
        items.Should().OnlyContain(l => l.Items!.Sum(i => i.Total) == l.Credit);
    }

    [Fact]
    public async Task A_customers_statement_shows_each_sale_invoices_items()
    {
        var admin = await factory.LoginAsync();
        var customer = await (await admin.PostAsJsonAsync("/api/customers", new SaveCustomerRequest(TestData.Unique("عميل كشف"), null, null, null))).ReadAsync<CustomerDto>();
        var product = await admin.CreateProductAsync(retail: 50, openingQuantity: 10, openingCost: 30);
        var sale = await (await admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, customer.Id, null, null, 5,
            [new(product.Id, 3, 50)], [], null))).ReadAsync<SaleDetailDto>();

        var statement = await (await admin.GetAsync($"/api/customers/{customer.Id}/statement")).ReadAsync<StatementDto>();
        var line = statement.Lines.Should().ContainSingle(l => l.Items != null).Subject;
        line.SourceId.Should().Be(sale.Id);
        line.Items!.Select(i => (i.Quantity, i.Price, i.Total)).Should().Equal((3m, 50m, 150m), (0m, 0m, -5m));
        line.Items!.Sum(i => i.Total).Should().Be(line.Debit);
        line.Balance.Should().Be(145);
    }
}
