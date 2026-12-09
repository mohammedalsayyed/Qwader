using Microsoft.AspNetCore.Mvc;
using Qwader.Api.Authorization;
using Qwader.Application.Common;
using Qwader.Application.Customers;
using Qwader.Application.Purchasing;
using Qwader.Application.Sales;
using Qwader.Domain.Identity;

namespace Qwader.Api.Controllers;

[ApiController]
[Route("api/sales")]
[HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll)]
public sealed class SalesController(ISaleService sales) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<SaleListItemDto>> List([FromQuery] SaleListRequest request, CancellationToken ct) => sales.ListAsync(request, ct);

    /// <summary>Today's (or a period's) totals for the dashboard. Staff without report access see their own sales.</summary>
    [HttpGet("summary")]
    [HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll, Permissions.ReportsSales)]
    public Task<SalesSummaryDto> Summary([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) => sales.SummaryAsync(from, to, ct);

    /// <summary>What the home screen's «المبالغ المستلمة» is made of: sales, debts collected, advances, money given back.</summary>
    [HttpGet("received-details")]
    [HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll, Permissions.ReportsSales)]
    public Task<ReceivedDetailsDto> ReceivedDetails([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] ReceivedKind? kind,
        [FromQuery] PagedRequest paging, [FromServices] ISalesMoneyDetails details, CancellationToken ct) => details.ReceivedAsync(from, to, kind, paging, ct);

    /// <summary>The returns behind the home screen's «بعد مرتجعات»: made in the period, whatever the invoice's date.</summary>
    [HttpGet("returns-details")]
    [HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll, Permissions.ReportsSales)]
    public Task<ReturnsDetailsDto> ReturnsDetails([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] PagedRequest paging,
        [FromServices] ISalesMoneyDetails details, CancellationToken ct) => details.ReturnsAsync(from, to, paging, ct);

    /// <summary>
    /// «من المبيعات إلى المستلم»: why the home screen's sales and money received differ, from the same summary. Behind the same
    /// permission as «حركة الفلوس» (the administrator's only, unless ticked for a role).
    /// </summary>
    [HttpGet("reconcile")]
    [HasPermission(Permissions.DashboardCashFlow)]
    public async Task<SalesReconcileDto> Reconcile([FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] ISalesMoneyDetails details, CancellationToken ct) => await details.ReconcileAsync(await sales.SummaryAsync(from, to, ct), ct);

    /// <summary>The invoices the home screen's «ديون جديدة» comes from, and whose they are.</summary>
    [HttpGet("debt-details")]
    [HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll, Permissions.ReportsSales)]
    public Task<DebtDetailsDto> DebtDetails([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? customerId,
        [FromQuery] PagedRequest paging, [FromServices] ISalesMoneyDetails details, CancellationToken ct) => details.DebtAsync(from, to, customerId, paging, ct);

    [HttpGet("{id:int}")]
    public Task<SaleDetailDto> Get(int id, CancellationToken ct) => sales.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.SalesCreate)]
    public Task<SaleDetailDto> Create(CreateSaleRequest request, CancellationToken ct) => sales.CreateAsync(request, ct);

    [HttpPost("{id:int}/returns")]
    [HasPermission(Permissions.SalesReturn)]
    public Task<SaleDetailDto> Return(int id, SaleReturnRequest request, CancellationToken ct) => sales.ReturnAsync(id, request, ct);

    [HttpPost("{id:int}/void")]
    [HasPermission(Permissions.SalesVoid)]
    public Task<SaleDetailDto> Void(int id, VoidRequest request, CancellationToken ct) => sales.VoidAsync(id, request, ct);

    [HttpPost("{id:int}/replace")]
    [HasPermission(Permissions.SalesVoid)]
    public Task<SaleDetailDto> Replace(int id, CreateSaleRequest request, CancellationToken ct) => sales.ReplaceAsync(id, request, ct);

    [HttpPatch("{id:int}/details")]
    [HasPermission(Permissions.SalesCreate)]
    public Task<SaleDetailDto> UpdateDetails(int id, UpdateSaleDetailsRequest request, CancellationToken ct) => sales.UpdateDetailsAsync(id, request, ct);

    [HttpPost("{id:int}/restore")]
    [HasPermission(Permissions.SalesVoid)]
    public Task<SaleDetailDto> Restore(int id, VoidRequest request, CancellationToken ct) => sales.RestoreAsync(id, request, ct);

    [HttpPost("{id:int}/returns/{returnId:int}/void")]
    [HasPermission(Permissions.SalesVoid)]
    public Task<SaleDetailDto> VoidReturn(int id, int returnId, VoidRequest request, CancellationToken ct) => sales.VoidReturnAsync(id, returnId, request, ct);

    /// <summary>Products, prices, stock and customers a till keeps on the device to sell without internet.</summary>
    [HttpGet("offline-data")]
    [HasPermission(Permissions.SalesCreate)]
    public Task<OfflineDataDto> OfflineData(CancellationToken ct) => sales.OfflineDataAsync(ct);

    /// <summary>What changed since the device's copy (stock, prices, balances), polled every few seconds.</summary>
    [HttpGet("offline-changes")]
    [HasPermission(Permissions.SalesCreate)]
    public Task<OfflineChangesDto> OfflineChanges([FromQuery] long movementId, [FromQuery] long ledgerEntryId, [FromQuery] DateTime at, CancellationToken ct) =>
        sales.OfflineChangesAsync(movementId, ledgerEntryId, at, ct);

    /// <summary>Pays what is owed on the invoice from the customer's credit (old balance, an advance): no money moves.</summary>
    [HttpPost("{id:int}/apply-credit")]
    [HasPermission(Permissions.SalesCreate)]
    public Task<SaleDetailDto> ApplyCredit(int id, CancellationToken ct) => sales.ApplyCustomerCreditAsync(id, ct);

    [HttpPost("{id:int}/reviewed")]
    [HasPermission(Permissions.SalesViewAll)]
    public Task<SaleDetailDto> Reviewed(int id, CancellationToken ct) => sales.MarkReviewedAsync(id, ct);
}

[ApiController]
[Route("api/customers")]
[HasPermission(Permissions.CustomersManage, Permissions.SalesCreate)]
public sealed class CustomersController(ICustomerService customers) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<CustomerListItemDto>> List([FromQuery] CustomerListRequest request, CancellationToken ct) => customers.ListAsync(request, ct);

    [HttpGet("{id:int}")]
    public Task<CustomerDto> Get(int id, CancellationToken ct) => customers.GetAsync(id, ct);

    [HttpGet("{id:int}/statement")]
    public Task<StatementDto> Statement(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        customers.StatementAsync(id, from, to, ct);

    [HttpPost]
    public Task<CustomerDto> Create(SaveCustomerRequest request, CancellationToken ct) => customers.CreateAsync(request, ct);

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.CustomersManage)]
    public Task<CustomerDto> Update(int id, SaveCustomerRequest request, CancellationToken ct) => customers.UpdateAsync(id, request, ct);

    [HttpPost("{id:int}/old-balance")]
    [HasPermission(Permissions.CustomersManage)]
    public Task<CustomerDto> OldBalance(int id, CustomerOldBalanceRequest request, CancellationToken ct) => customers.AddOldBalanceAsync(id, request, ct);
}

/// <summary>«عروض الأسعار»: offers that move no stock or money; open ones hold their goods until «صالح حتى».</summary>
[ApiController]
[Route("api/quotations")]
[HasPermission(Permissions.SalesCreate, Permissions.SalesViewAll)]
public sealed class QuotationsController(IQuotationService quotations) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<QuotationListItemDto>> List([FromQuery] QuotationListRequest request, CancellationToken ct) => quotations.ListAsync(request, ct);

    /// <summary>What open quotes hold of these products (the till warns before selling it). <c>exclude</c>: the quote being converted.</summary>
    [HttpGet("reservations")]
    public Task<IReadOnlyList<ProductReservationDto>> Reservations([FromQuery] int[] productIds, [FromQuery] int? exclude, CancellationToken ct) =>
        quotations.ReservationsAsync(productIds, exclude, ct);

    [HttpGet("{id:int}")]
    public Task<QuotationDetailDto> Get(int id, CancellationToken ct) => quotations.GetAsync(id, ct);

    [HttpPost]
    [HasPermission(Permissions.SalesCreate)]
    public Task<QuotationDetailDto> Create(CreateQuotationRequest request, CancellationToken ct) => quotations.CreateAsync(request, ct);

    [HttpPost("{id:int}/void")]
    public Task<QuotationDetailDto> Void(int id, VoidRequest request, CancellationToken ct) => quotations.VoidAsync(id, request, ct);
}
