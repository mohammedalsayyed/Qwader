using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Customers;
using Qwader.Application.Finance;
using Qwader.Application.Purchasing;
using Qwader.Application.Sales;
using Qwader.Application.Users;
using Qwader.Domain.Finance;
using Qwader.Domain.Identity;
using Qwader.Domain.Sales;

namespace Qwader.IntegrationTests;

/// <summary>
/// A customer who is also a supplier: the two records are linked, and a «مقاصة» cancels what they owe the store against what the
/// store owes them, without money. Their debt pays their oldest invoices first; voiding the offset owes everything again.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PartyOffsetTests(ApiFactory factory)
{
    private sealed record Setup(HttpClient Admin, CustomerDto Customer, int ProductId, int Cash);

    private async Task<Setup> SetupAsync()
    {
        var admin = await factory.LoginAsync();
        var customer = await (await admin.PostAsJsonAsync("/api/customers",
            new SaveCustomerRequest(TestData.Unique("عميل ومورد"), $"059{Random.Shared.Next(1000000, 9999999)}", "الخليل", null))).ReadAsync<CustomerDto>();
        var product = await admin.CreateProductAsync(retail: 50, openingQuantity: 100, openingCost: 10);
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        return new Setup(admin, customer, product.Id, cash);
    }

    private static async Task<SaleDetailDto> SaleAsync(Setup s, decimal total, decimal paid) =>
        await (await s.Admin.PostAsJsonAsync("/api/sales", new CreateSaleRequest(Guid.NewGuid(), PriceTier.Retail, s.Customer.Id, null, null, 0,
            [new(s.ProductId, 1, total)], paid > 0 ? [new(s.Cash, paid)] : [], null))).ReadAsync<SaleDetailDto>();

    private static async Task<SaleDetailDto> GetAsync(Setup s, int id) => await (await s.Admin.GetAsync($"/api/sales/{id}")).ReadAsync<SaleDetailDto>();
    private static async Task<decimal> CashAsync(Setup s) => (await (await s.Admin.GetAsync($"/api/financial-accounts/{s.Cash}")).ReadAsync<AccountDto>()).CurrentBalance;

    [Fact]
    public async Task An_offset_pays_the_oldest_invoices_moves_no_money_and_voiding_it_owes_them_again()
    {
        var s = await SetupAsync();
        var first = await SaleAsync(s, 100, 0);
        var second = await SaleAsync(s, 200, 50);
        var supplier = await (await s.Admin.PostAsJsonAsync("/api/suppliers",
            new SaveSupplierRequest(TestData.Unique("مورد وعميل"), null, null, null, true, 300))).ReadAsync<SupplierDto>();

        // Suggested by name or phone? Not this one (another name, no phone): linked by hand.
        var link = await (await s.Admin.PostAsJsonAsync("/api/parties/link", new LinkPartiesRequest(s.Customer.Id, supplier.Id))).ReadAsync<PartyLinkDto>();
        (link.CustomerBalance, link.SupplierBalance, link.Net, link.OffsetMax).Should().Be((250m, 300m, 50m, 250m));
        (await s.Admin.GetAsync($"/api/parties/customer/{s.Customer.Id}")).ReadAsync<PartyLinkDto>().Result.SupplierId.Should().Be(supplier.Id);

        var cash = await CashAsync(s);
        (await s.Admin.PostAsJsonAsync("/api/parties/offsets", new CreateOffsetRequest(Guid.NewGuid(), supplier.Id, 260)))
            .IsSuccessStatusCode.Should().BeFalse("not more than the customer owes");

        var key = Guid.NewGuid();
        var after = await (await s.Admin.PostAsJsonAsync("/api/parties/offsets", new CreateOffsetRequest(key, supplier.Id, 180, Notes: "بضاعة مقابل دين"))).ReadAsync<PartyLinkDto>();
        // The same request again (a double tap) does nothing more.
        after = await (await s.Admin.PostAsJsonAsync("/api/parties/offsets", new CreateOffsetRequest(key, supplier.Id, 180))).ReadAsync<PartyLinkDto>();
        (after.CustomerBalance, after.SupplierBalance, after.OffsetMax).Should().Be((70m, 120m, 70m));
        var offset = after.Offsets.Should().ContainSingle().Subject;
        offset.Number.Should().StartWith("OFS-");
        (await GetAsync(s, first.Id)).Remaining.Should().Be(0, "the oldest invoice is paid first");
        (await GetAsync(s, second.Id)).Remaining.Should().Be(70);
        (await CashAsync(s)).Should().Be(cash, "no money moves");

        var statement = await (await s.Admin.GetAsync($"/api/customers/{s.Customer.Id}/statement")).ReadAsync<StatementDto>();
        statement.Lines.Should().Contain(l => l.Reference == offset.Number && l.Credit == 180);
        var supplierStatement = await (await s.Admin.GetAsync($"/api/suppliers/{supplier.Id}/statement")).ReadAsync<StatementDto>();
        supplierStatement.Lines.Should().Contain(l => l.Reference == offset.Number && l.Debit == 180);
        await NoIntegrityIssuesAsync(s, first.Id, second.Id);

        // Not unlinked while an offset stands.
        (await s.Admin.PostAsync($"/api/parties/supplier/{supplier.Id}/unlink", null)).IsSuccessStatusCode.Should().BeFalse();

        var voided = await (await s.Admin.PostAsJsonAsync($"/api/parties/offsets/{offset.Id}/void", new VoidDocumentRequest("خطأ"))).ReadAsync<PartyLinkDto>();
        (voided.CustomerBalance, voided.SupplierBalance).Should().Be((250m, 300m));
        voided.Offsets.Single().Status.Should().Be(VoucherStatus.Voided);
        (await GetAsync(s, first.Id)).Remaining.Should().Be(100);
        (await GetAsync(s, second.Id)).Remaining.Should().Be(150);
        await NoIntegrityIssuesAsync(s, first.Id, second.Id);

        var unlinked = await (await s.Admin.PostAsync($"/api/parties/supplier/{supplier.Id}/unlink", null)).ReadAsync<PartyLinkDto>();
        unlinked.CustomerId.Should().BeNull();
    }

    [Fact]
    public async Task The_other_record_is_created_from_the_first_and_suggested_when_it_matches()
    {
        var s = await SetupAsync();
        var link = await (await s.Admin.PostAsJsonAsync("/api/parties/link", new LinkPartiesRequest(s.Customer.Id, null))).ReadAsync<PartyLinkDto>();
        link.SupplierId.Should().NotBeNull();
        (link.SupplierName, link.CustomerId).Should().Be((s.Customer.Name, s.Customer.Id));
        var supplier = await (await s.Admin.GetAsync($"/api/suppliers/{link.SupplierId}")).ReadAsync<SupplierDto>();
        (supplier.Phone, supplier.Address).Should().Be((s.Customer.Phone, "الخليل"));

        // A supplier with a customer's phone is suggested for that customer.
        var other = await SetupAsync();
        var same = await (await s.Admin.PostAsJsonAsync("/api/suppliers",
            new SaveSupplierRequest(TestData.Unique("نفس الرقم"), other.Customer.Phone, null, null))).ReadAsync<SupplierDto>();
        var suggested = await (await s.Admin.GetAsync($"/api/parties/customer/{other.Customer.Id}")).ReadAsync<PartyLinkDto>();
        suggested.Candidates.Should().ContainSingle(c => c.Id == same.Id);
        // …and creating a customer from it would repeat the phone: refused, link it instead.
        (await s.Admin.PostAsJsonAsync("/api/parties/link", new LinkPartiesRequest(null, same.Id))).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Adding_a_supplier_finds_the_customer_by_phone_and_links_them_and_the_reverse()
    {
        var s = await SetupAsync();
        var matches = await (await s.Admin.GetAsync($"/api/parties/matches?of=customers&phone={s.Customer.Phone}&name=x")).ReadAsync<List<PartyCandidateDto>>();
        matches.Should().ContainSingle(m => m.Id == s.Customer.Id && !m.Linked);

        var supplier = await (await s.Admin.PostAsJsonAsync("/api/suppliers",
            new SaveSupplierRequest(s.Customer.Name, s.Customer.Phone, null, null, true, 120, LinkCustomerId: s.Customer.Id))).ReadAsync<SupplierDto>();
        var link = await (await s.Admin.GetAsync($"/api/parties/customer/{s.Customer.Id}")).ReadAsync<PartyLinkDto>();
        (link.SupplierId, link.SupplierBalance).Should().Be((supplier.Id, 120m));
        (await s.Admin.GetAsync($"/api/parties/matches?of=customers&phone={s.Customer.Phone}")).ReadAsync<List<PartyCandidateDto>>().Result
            .Single(m => m.Id == s.Customer.Id).Linked.Should().BeTrue();
        // The lists show who is both.
        (await (await s.Admin.GetAsync($"/api/suppliers?search={s.Customer.Phone}")).ReadAsync<Application.Common.PagedResult<SupplierListItemDto>>())
            .Items.Single(x => x.Id == supplier.Id).IsCustomer.Should().BeTrue();
        (await (await s.Admin.GetAsync($"/api/customers?search={s.Customer.Phone}")).ReadAsync<Application.Common.PagedResult<CustomerListItemDto>>())
            .Items.Single(x => x.Id == s.Customer.Id).IsSupplier.Should().BeTrue();
        // A second supplier cannot take the same customer.
        (await s.Admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest(TestData.Unique("مورد ثاني"), null, null, null, LinkCustomerId: s.Customer.Id)))
            .IsSuccessStatusCode.Should().BeFalse();

        // The reverse: a customer added as the supplier it is.
        var other = await (await s.Admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest(TestData.Unique("مورد يشتري"), null, null, null))).ReadAsync<SupplierDto>();
        (await (await s.Admin.GetAsync($"/api/parties/matches?of=suppliers&name={Uri.EscapeDataString(other.Name)}")).ReadAsync<List<PartyCandidateDto>>())
            .Should().Contain(m => m.Id == other.Id);
        var customer = await (await s.Admin.PostAsJsonAsync("/api/customers",
            new SaveCustomerRequest(other.Name, $"059{Random.Shared.Next(1000000, 9999999)}", null, null, LinkSupplierId: other.Id))).ReadAsync<CustomerDto>();
        (await (await s.Admin.GetAsync($"/api/parties/supplier/{other.Id}")).ReadAsync<PartyLinkDto>()).CustomerId.Should().Be(customer.Id);
    }

    [Fact]
    public async Task The_shop_manager_can_offset_and_a_seller_cannot()
    {
        var admin = await factory.LoginAsync();
        var manager = await UserAsync(admin, SystemRoles.Manager);
        var seller = await UserAsync(admin, SystemRoles.Sales);
        var supplier = await (await admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest(TestData.Unique("مورد صلاحية"), null, null, null))).ReadAsync<SupplierDto>();

        (await seller.PostAsJsonAsync("/api/parties/link", new LinkPartiesRequest(null, supplier.Id))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.PostAsJsonAsync("/api/parties/link", new LinkPartiesRequest(null, supplier.Id))).EnsureSuccessStatusCode();
    }

    private async Task<HttpClient> UserAsync(HttpClient admin, string role)
    {
        var userName = $"ofs_{Guid.NewGuid():N}"[..20];
        (await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(userName, "مستخدم مقاصة", null, "Temp12345", [role]))).EnsureSuccessStatusCode();
        var client = await factory.LoginAsync(userName, "Temp12345");
        (await client.PostAsJsonAsync("/api/auth/change-password", new Application.Auth.ChangePasswordRequest("Temp12345", "Changed123"))).EnsureSuccessStatusCode();
        return await factory.LoginAsync(userName, "Changed123");
    }

    private static async Task NoIntegrityIssuesAsync(Setup s, params int[] ids)
    {
        var integrity = await (await s.Admin.GetAsync("/api/settings/integrity")).ReadAsync<Application.Settings.IntegrityReport>();
        integrity.Checks.SelectMany(c => c.Issues).Where(i => ids.Any(id => i.Link == $"/sales/{id}")).Should().BeEmpty();
    }
}
