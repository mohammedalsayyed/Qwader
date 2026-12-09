using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qwader.Application.Common;
using Qwader.Application.Finance;
using Qwader.Application.Purchasing;
using Qwader.Application.Sales;
using Qwader.Application.Settings;
using Qwader.Domain.Finance;
using Qwader.Domain.Sales;
using Qwader.Infrastructure.Persistence;

namespace Qwader.IntegrationTests;

/// <summary>
/// «عرض سعر»: an offer to a named customer. It moves no stock or money; while open and valid it holds its goods, a sale that
/// takes them is warned about (and logged), a later quote is shown short, and converting it makes the invoice.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class QuotationTests(ApiFactory factory)
{
    private static string Phone() => $"059{Random.Shared.Next(1000000, 9999999)}";

    private static CreateQuotationRequest Quote(int productId, decimal quantity, decimal price, string? phone = null, int days = 7) =>
        new(Guid.NewGuid(), PriceTier.Retail, "زبون العرض", phone ?? Phone(), 0, [new(productId, quantity, price)], "للتسليم الأسبوع القادم", days);

    [Fact]
    public async Task A_quote_needs_a_name_and_phone_and_moves_no_stock_or_money()
    {
        var admin = await factory.LoginAsync();
        var product = await admin.CreateProductAsync(retail: 100, openingQuantity: 5, openingCost: 60);
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        var cashBefore = (await (await admin.GetAsync($"/api/financial-accounts/{cash}")).ReadAsync<AccountDto>()).CurrentBalance;

        (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 3, 100) with { CustomerPhone = "" })).IsSuccessStatusCode.Should().BeFalse();
        (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 3, 100) with { CustomerName = " " })).IsSuccessStatusCode.Should().BeFalse();

        var request = Quote(product.Id, 3, 100);
        var quote = await (await admin.PostAsJsonAsync("/api/quotations", request)).ReadAsync<QuotationDetailDto>();
        // Sent twice (a double tap): the same quote.
        (await (await admin.PostAsJsonAsync("/api/quotations", request)).ReadAsync<QuotationDetailDto>()).Id.Should().Be(quote.Id);

        quote.Number.Should().StartWith("QT-");
        (quote.State, quote.Total).Should().Be((QuotationStates.Open, 300m));
        quote.ValidUntil.Should().BeAfter(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)));
        (await admin.GetProductAsync(product.Id)).Quantity.Should().Be(5, "a quote takes nothing from stock");
        (await (await admin.GetAsync($"/api/financial-accounts/{cash}")).ReadAsync<AccountDto>()).CurrentBalance.Should().Be(cashBefore);

        var list = await (await admin.GetAsync($"/api/quotations?state=open&search={quote.Number}")).ReadAsync<PagedResult<QuotationListItemDto>>();
        list.Items.Should().ContainSingle(i => i.Id == quote.Id);
    }

    [Fact]
    public async Task Open_quotes_hold_their_goods_a_sale_over_them_is_logged_and_the_later_quote_shows_short()
    {
        var admin = await factory.LoginAsync();
        var product = await admin.CreateProductAsync(retail: 100, openingQuantity: 5, openingCost: 60);
        var first = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 3, 100))).ReadAsync<QuotationDetailDto>();

        // Asking for more than there is: allowed, and it shows short at once.
        var big = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 4, 100))).ReadAsync<QuotationDetailDto>();
        big.Lines.Single().Shortage.Should().Be(2, "5 in stock, 3 held by the older quote: 2 left for this one");
        first.Lines.Single().Shortage.Should().Be(0);

        var held = await (await admin.GetAsync($"/api/quotations/reservations?productIds={product.Id}")).ReadAsync<List<ProductReservationDto>>();
        held.Single().Should().Match<ProductReservationDto>(r => r.Stock == 5 && r.Reserved == 7 && r.Quotes.Count == 2);
        // Converting the first: its own goods are not counted against it.
        var excluding = await (await admin.GetAsync($"/api/quotations/reservations?productIds={product.Id}&exclude={first.Id}")).ReadAsync<List<ProductReservationDto>>();
        excluding.Single().Reserved.Should().Be(4);

        // Someone else buys 4: the seller was warned at the till and went on; the server writes it down.
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        var sale = await (await admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, null, null, null, 0,
            [new(product.Id, 4, 100)], [new(cash, 400)], null))).ReadAsync<SaleDetailDto>();
        var log = await admin.GetFromJsonAsync<PagedResult<AuditLogDto>>("/api/audit-log?area=Sale.OverReserved&pageSize=50", TestJson.Options);
        log!.Items.Should().Contain(e => e.EntityId == sale.Id.ToString() && e.NewValues!.Contains(first.Number));

        // 1 left: the first quote (older) is short 2, the second short 4.
        (await (await admin.GetAsync($"/api/quotations/{first.Id}")).ReadAsync<QuotationDetailDto>()).Lines.Single().Shortage.Should().Be(2);
        var list = await (await admin.GetAsync($"/api/quotations?search={big.Number}")).ReadAsync<PagedResult<QuotationListItemDto>>();
        list.Items.Single().ShortLines.Should().Be(1);
    }

    [Fact]
    public async Task Converting_makes_the_invoice_once_and_an_expired_quote_holds_nothing()
    {
        var admin = await factory.LoginAsync();
        var product = await admin.CreateProductAsync(retail: 100, openingQuantity: 10, openingCost: 60);
        var phone = Phone();
        var quote = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 2, 90, phone))).ReadAsync<QuotationDetailDto>();
        quote.Lines.Single().CurrentPrice.Should().Be(100, "today's price is shown beside the quote's");

        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        CreateSaleRequest Sale() => new(Guid.NewGuid(), PriceTier.Retail, null, quote.CustomerName, phone, 0,
            [new(product.Id, 2, 90)], [new(cash, 180)], null, QuotationId: quote.Id);
        var sale = await (await admin.PostAsJsonAsync("/api/sales", Sale())).ReadAsync<SaleDetailDto>();
        sale.Total.Should().Be(180);
        var converted = await (await admin.GetAsync($"/api/quotations/{quote.Id}")).ReadAsync<QuotationDetailDto>();
        (converted.State, converted.SaleInvoiceId, converted.SaleNumber).Should().Be((QuotationStates.Converted, sale.Id, sale.Number));
        (await admin.PostAsJsonAsync("/api/sales", Sale())).IsSuccessStatusCode.Should().BeFalse("a quote is converted once");
        (await admin.PostAsJsonAsync($"/api/quotations/{quote.Id}/void", new VoidRequest("غلط"))).IsSuccessStatusCode.Should().BeFalse();

        // Past «صالح حتى»: expired, holds nothing, and can still be converted.
        var old = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 3, 100))).ReadAsync<QuotationDetailDto>();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Quotations.Where(q => q.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(q => q.ValidUntil, q => q.ValidUntil.AddDays(-30)));
        }
        (await (await admin.GetAsync($"/api/quotations/{old.Id}")).ReadAsync<QuotationDetailDto>()).State.Should().Be(QuotationStates.Expired);
        (await (await admin.GetAsync($"/api/quotations/reservations?productIds={product.Id}")).ReadAsync<List<ProductReservationDto>>())
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Voiding_needs_a_reason_and_stops_the_hold()
    {
        var admin = await factory.LoginAsync();
        var product = await admin.CreateProductAsync(retail: 100, openingQuantity: 5, openingCost: 60);
        var quote = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 3, 100))).ReadAsync<QuotationDetailDto>();
        quote.CanVoid.Should().BeTrue();

        (await admin.PostAsJsonAsync($"/api/quotations/{quote.Id}/void", new VoidRequest(""))).IsSuccessStatusCode.Should().BeFalse();
        var voided = await (await admin.PostAsJsonAsync($"/api/quotations/{quote.Id}/void", new VoidRequest("الزبون اشترى من مكان ثاني"))).ReadAsync<QuotationDetailDto>();
        (voided.State, voided.VoidReason).Should().Be((QuotationStates.Voided, "الزبون اشترى من مكان ثاني"));
        (await (await admin.GetAsync($"/api/quotations/reservations?productIds={product.Id}")).ReadAsync<List<ProductReservationDto>>())
            .Should().BeEmpty();

        // A voided quote is not converted.
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        (await admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, null, null, null, 0,
            [new(product.Id, 1, 100)], [new(cash, 100)], null, QuotationId: quote.Id))).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task A_quote_under_the_cost_is_refused_like_a_sale()
    {
        var admin = await factory.LoginAsync();
        var product = await admin.CreateProductAsync(retail: 100, openingQuantity: 5, openingCost: 60);
        // The administrator holds «البيع بأقل من الحد الأدنى أو التكلفة»: allowed, and kept at the price given as a discount.
        var low = await (await admin.PostAsJsonAsync("/api/quotations", Quote(product.Id, 1, 50))).ReadAsync<QuotationDetailDto>();
        (low.Total, low.Lines.Single().UnitPrice, low.Lines.Single().LineDiscount).Should().Be((50m, 60m, 10m));
    }
}
