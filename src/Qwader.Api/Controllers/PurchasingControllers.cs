using Microsoft.AspNetCore.Mvc;
using Qwader.Api.Authorization;
using Qwader.Application.Catalog;
using Qwader.Application.Common;
using Qwader.Application.Purchasing;
using Qwader.Domain.Identity;

namespace Qwader.Api.Controllers;

[ApiController]
[Route("api/suppliers")]
[HasPermission(Permissions.SuppliersManage, Permissions.PurchasesView)]
public sealed class SuppliersController(ISupplierService suppliers) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<SupplierListItemDto>> List([FromQuery] SupplierListRequest request, CancellationToken ct) => suppliers.ListAsync(request, ct);

    /// <summary>«تقرير الموردين»: the suppliers chosen (<paramref name="ids"/>: 1,2,3; none = all that have anything), one line each.</summary>
    [HttpGet("report")]
    public Task<SuppliersReportDto> SuppliersReport([FromQuery] string? ids, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] ISupplierReportService reports, CancellationToken ct) => reports.TotalsAsync(Ids(ids), from, to, ct);

    /// <summary>The same as Excel: the totals, then each supplier's details on one sheet (<paramref name="single"/>) or a sheet each.</summary>
    [HttpGet("report/export")]
    public async Task<IActionResult> ExportSuppliersReport([FromQuery] string? ids, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] ISupplierStatementExcel workbook, CancellationToken ct, [FromQuery] bool single = false)
    {
        var (file, name) = await workbook.BuildManyAsync(Ids(ids), from, to, single, ct);
        return File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
    }

    private static List<int> Ids(string? ids)
    {
        var list = new List<int>();
        foreach (var part in (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(int.TryParse(part, out var id) ? id : throw new ValidationFailedException("ids", "اختيار الموردين غير صحيح"));
        return list.Distinct().ToList();
    }

    [HttpGet("{id:int}")]
    public Task<SupplierDto> Get(int id, CancellationToken ct) => suppliers.GetAsync(id, ct);

    [HttpGet("{id:int}/statement")]
    public Task<StatementDto> Statement(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        suppliers.StatementAsync(id, from, to, ct);

    /// <summary>Everything about the supplier over a period: totals, each invoice with its lines, returns and vouchers, the payments.</summary>
    [HttpGet("{id:int}/report")]
    public Task<SupplierReportDto> Report(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] ISupplierReportService reports, CancellationToken ct) => reports.ReportAsync(id, from, to, ct);

    /// <summary>The statement as Excel: summary, every entry, each invoice in its own section, the payments.</summary>
    [HttpGet("{id:int}/statement/export")]
    public async Task<IActionResult> ExportStatement(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] ISupplierStatementExcel workbook, CancellationToken ct, [FromQuery] bool single = false)
    {
        var (file, name) = await workbook.BuildAsync(id, from, to, ct, single);
        return File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
    }

    [HttpPost]
    [HasPermission(Permissions.SuppliersManage)]
    public Task<SupplierDto> Create(SaveSupplierRequest request, CancellationToken ct) => suppliers.CreateAsync(request, ct);

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.SuppliersManage)]
    public Task<SupplierDto> Update(int id, SaveSupplierRequest request, CancellationToken ct) => suppliers.UpdateAsync(id, request, ct);

    [HttpPost("{id:int}/old-balance")]
    [HasPermission(Permissions.SuppliersManage)]
    public Task<SupplierDto> OldBalance(int id, SupplierOldBalanceRequest request, CancellationToken ct) => suppliers.AddOldBalanceAsync(id, request, ct);
}

[ApiController]
[Route("api/purchases")]
[HasPermission(Permissions.PurchasesView)]
public sealed class PurchasesController(IPurchaseService purchases) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<PurchaseListItemDto>> List([FromQuery] PurchaseListRequest request, CancellationToken ct) => purchases.ListAsync(request, ct);

    [HttpGet("{id:int}")]
    public Task<PurchaseDetailDto> Get(int id, CancellationToken ct) => purchases.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> Create(SavePurchaseRequest request, CancellationToken ct) => purchases.CreateAsync(request, ct);

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> UpdateDraft(int id, SavePurchaseRequest request, CancellationToken ct) => purchases.UpdateDraftAsync(id, request, ct);

    [HttpPost("{id:int}/post")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> Post(int id, PostPurchaseRequest request, CancellationToken ct) => purchases.PostAsync(id, request, ct);

    /// <summary>The invoice's products whose cost is now above a selling price, with suggested prices (shown after posting).</summary>
    [HttpGet("{id:int}/price-alerts")]
    public async Task<IReadOnlyList<PriceAlertRow>> PriceAlerts(int id, [FromServices] IProductService products, CancellationToken ct)
    {
        var invoice = await purchases.GetAsync(id, ct);
        return await products.PriceAlertsAsync(invoice.Lines.Select(l => l.ProductId).Distinct().ToList(), ct);
    }

    [HttpPost("{id:int}/void")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> Void(int id, VoidRequest request, CancellationToken ct) => purchases.VoidAsync(id, request, ct);

    [HttpPost("{id:int}/replace")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> Replace(int id, SavePurchaseRequest request, CancellationToken ct) => purchases.ReplaceAsync(id, request, ct);

    [HttpPatch("{id:int}/details")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> UpdateDetails(int id, UpdatePurchaseDetailsRequest request, CancellationToken ct) => purchases.UpdateDetailsAsync(id, request, ct);

    [HttpPost("{id:int}/returns")]
    [HasPermission(Permissions.PurchasesManage)]
    public Task<PurchaseDetailDto> Return(int id, PurchaseReturnRequest request, CancellationToken ct) => purchases.ReturnAsync(id, request, ct);
}
