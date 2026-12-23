using System.Net.Http.Json;
using FluentAssertions;
using Qwader.Application.Common;
using Qwader.Application.Finance;
using Qwader.Domain.Finance;

namespace Qwader.IntegrationTests;

/// <summary>
/// «المصروفات» by several kinds at once (categoryIds), or every kind but some (excludeCategoryIds): the general page leaves out
/// the rent and the maintenance, which have their own pages in the menu.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ExpenseFilterTests(ApiFactory factory)
{
    [Fact]
    public async Task Several_kinds_at_once_or_all_but_some()
    {
        var admin = await factory.LoginAsync();
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        await admin.FundAsync(cash, 1100);
        async Task<int> Kind(string name) =>
            (await (await admin.PostAsJsonAsync("/api/expenses/categories", new SaveExpenseCategoryRequest(TestData.Unique(name)))).ReadAsync<ExpenseCategoryDto>()).Id;
        var rent = await Kind("إيجار");
        var repairs = await Kind("صيانة");
        var power = await Kind("كهرباء");
        var tag = TestData.Unique("فلتر");
        foreach (var (kind, amount) in new[] { (rent, 1000m), (repairs, 70m), (power, 30m) })
            (await admin.PostAsJsonAsync("/api/expenses", new CreateExpenseRequest(Guid.NewGuid(), kind, tag, amount, cash, null, null))).EnsureSuccessStatusCode();

        async Task<decimal[]> Amounts(string query) =>
            (await (await admin.GetAsync($"/api/expenses?pageSize=200&{query}")).ReadAsync<PagedResult<ExpenseDto>>())
                .Items.Where(e => e.Description == tag).Select(e => e.Amount).Order().ToArray();

        (await Amounts($"categoryIds={rent},{repairs}")).Should().Equal(70, 1000);
        (await Amounts($"categoryIds={rent}")).Should().Equal(1000);
        (await Amounts($"excludeCategoryIds={rent},{repairs}")).Should().Equal(30);
        (await Amounts($"categoryIds={power},{repairs}&excludeCategoryIds={repairs}")).Should().Equal(30);
        (await Amounts("")).Should().Equal(30, 70, 1000);           // no filter: all, as before

        // A kind switched off later still shows on the general page.
        (await admin.PutAsJsonAsync($"/api/expenses/categories/{power}", new SaveExpenseCategoryRequest("كهرباء قديمة " + tag, false))).EnsureSuccessStatusCode();
        (await Amounts($"excludeCategoryIds={rent},{repairs}")).Should().Equal(30);
    }
}
