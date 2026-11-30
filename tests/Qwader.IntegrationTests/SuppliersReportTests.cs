using System.Net;
using System.Net.Http.Json;
using ClosedXML.Excel;
using FluentAssertions;
using Qwader.Application.Finance;
using Qwader.Application.Purchasing;
using Qwader.Domain.Finance;
using Qwader.Domain.Purchasing;

namespace Qwader.IntegrationTests;

/// <summary>«تقرير الموردين»: one line per supplier, the same figures as each one's own report, and the Excel of those chosen.</summary>
[Collection(ApiCollection.Name)]
public sealed class SuppliersReportTests(ApiFactory factory)
{
    [Fact]
    public async Task Chosen_suppliers_each_as_in_their_own_report()
    {
        var admin = await factory.LoginAsync();
        var cash = (await admin.LookupsAsync()).Accounts.First(a => a.Type == FinancialAccountType.Cash).Id;
        await admin.FundAsync(cash, 1000);
        var first = await admin.CreateSupplierAsync(openingBalance: 100);
        var second = await admin.CreateSupplierAsync();
        var idle = await admin.CreateSupplierAsync();
        var product = await admin.CreateProductAsync(retail: 50);

        var bought = await admin.PurchaseAsync(first.Id, [new(product.Id, 10, 20)], paid: 50, accountId: cash);               // 200, 50 paid
        await (await admin.PostAsJsonAsync($"/api/purchases/{bought.Id}/returns", new PurchaseReturnRequest(Guid.NewGuid(), null,
            ReturnSettlement.ReduceBalance, null, "تالف", [new ReturnLineInput(bought.Lines[0].Id, 1)]))).ReadAsync<PurchaseDetailDto>();   // −20
        (await admin.PostAsJsonAsync("/api/payment-vouchers", new CreatePaymentRequest(Guid.NewGuid(), PaymentPurpose.SupplierPayment, first.Id, null,
            30, cash, null, null, null))).EnsureSuccessStatusCode();
        await admin.PurchaseAsync(second.Id, [new(product.Id, 5, 20)]);                                                          // 100
        var voided = await admin.PurchaseAsync(second.Id, [new(product.Id, 1, 20)]);
        (await admin.PostAsJsonAsync($"/api/purchases/{voided.Id}/void", new { reason = "خطأ" })).EnsureSuccessStatusCode();

        async Task<SuppliersReportDto> Get(string q) => await (await admin.GetAsync($"/api/suppliers/report{q}")).ReadAsync<SuppliersReportDto>();
        var chosen = await Get($"?ids={first.Id},{second.Id},{idle.Id}");
        chosen.Suppliers.Select(s => s.SupplierId).Should().BeEquivalentTo([first.Id, second.Id, idle.Id], "every supplier chosen, even with nothing");
        var a = chosen.Suppliers.Single(s => s.SupplierId == first.Id);
        (a.Invoices, a.OldBalance, a.Bought, a.Returned, a.Paid, a.Closing).Should().Be((1, 100m, 200m, 20m, 80m, 200m));
        var b = chosen.Suppliers.Single(s => s.SupplierId == second.Id);
        (b.Invoices, b.Bought, b.Closing).Should().Be((1, 100m, 100m), "the voided invoice does not count");
        chosen.Owed.Should().Be(300);

        // All of them: without those that have nothing; each line adds up, and is the supplier's own balance.
        var all = await Get("");
        all.Suppliers.Should().Contain(s => s.SupplierId == first.Id).And.NotContain(s => s.SupplierId == idle.Id);
        all.Suppliers.Should().OnlyContain(s => s.OpeningBalance + s.OldBalance + s.Bought - s.Returned - s.Paid + s.Refunded == s.Closing);
        var own = await (await admin.GetAsync($"/api/suppliers/{first.Id}/report")).ReadAsync<SupplierReportDto>();
        (own.OldBalance, own.Bought, own.Returned, own.Paid, own.Closing).Should().Be((a.OldBalance, a.Bought, a.Returned, a.Paid, a.Closing));

        // A period after everything: nothing bought in it, all of it is the balance from before.
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)).ToString("yyyy-MM-dd");
        var later = (await Get($"?ids={first.Id}&from={day}&to={day}")).Suppliers.Single();
        (later.OpeningBalance, later.Bought, later.Paid, later.Closing).Should().Be((200m, 0m, 0m, 200m));
        (await admin.GetAsync("/api/suppliers/report?ids=abc")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        async Task<XLWorkbook> Excel(string q)
        {
            var response = await admin.GetAsync($"/api/suppliers/report/export?ids={first.Id},{second.Id}{q}");
            response.EnsureSuccessStatusCode();
            return new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        }
        void Summary(IXLWorksheet sheet)
        {
            sheet.RowsUsed().Single(r => r.Cell(1).GetString() == first.Name).Cell(6).GetValue<decimal>().Should().Be(200);
            sheet.RowsUsed().First(r => r.Cell(1).GetString() == "المجموع").Cell(6).GetValue<decimal>().Should().Be(300);
            sheet.RowsUsed().Single(r => r.Cell(1).GetString() == "الباقي للموردين علينا").Cell(2).GetValue<decimal>().Should().Be(300);
        }
        using var one = await Excel("&single=true");
        var only = one.Worksheets.Should().ContainSingle().Subject;
        Summary(only);
        only.RowsUsed().Should().Contain(r => r.Cell(1).GetString().Contains(bought.Number));

        using var many = await Excel("");
        many.Worksheets.Should().HaveCount(3, "the totals and a sheet for each supplier");
        Summary(many.Worksheet(1));
        many.Worksheets.Should().OnlyContain(w => w.Name.Length <= 31);
        many.Worksheets.Single(w => w.Name.EndsWith(first.Code)).RowsUsed().Should().Contain(r => r.Cell(1).GetString().Contains(bought.Number));
    }

    /// <summary>Names Excel does not take as a sheet's name, and two alike, still give a file.</summary>
    [Fact]
    public async Task Any_supplier_name_gives_a_sheet()
    {
        var admin = await factory.LoginAsync();
        var ids = new List<int>();
        foreach (var name in new[] { "شركة [النور] / الهدى: \\فرع*؟?'", "مورد اسمه طويل جدًا أكثر من الحد المسموح لاسم الورقة في اكسل", "مورد اسمه طويل جدًا أكثر من الحد المسموح لاسم الورقة في اكسل 2" })
            ids.Add((await (await admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest(name, null, null, null, true, 10))).ReadAsync<SupplierDto>()).Id);
        var response = await admin.GetAsync($"/api/suppliers/report/export?ids={string.Join(',', ids)}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var wb = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        wb.Worksheets.Should().HaveCount(4);
    }
}
