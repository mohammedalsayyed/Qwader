using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Catalog;
using Qwader.Application.Common;
using Qwader.Application.Customers;
using Qwader.Application.Purchasing;
using Qwader.Application.Settings;
using Qwader.Domain.Administration;
using Qwader.Domain.Catalog;
using Qwader.Domain.Identity;
using Qwader.Domain.Inventory;
using Qwader.Domain.Sales;

namespace Qwader.Application.Sales;

// ---------------------------------------------------------------- contracts

/// <summary>A price offer for a customer: no stock, money or debt moves. Name and phone are required.</summary>
public sealed record CreateQuotationRequest(
    Guid IdempotencyKey,
    PriceTier PriceTier,
    string CustomerName,
    string CustomerPhone,
    decimal InvoiceDiscount,
    IReadOnlyList<SaleLineInput> Lines,
    string? Notes,
    /// <summary>How many days it holds, today included in the count from tomorrow: 7 = valid until today + 7.</summary>
    int ValidDays = 7);

public sealed class CreateQuotationRequestValidator : AbstractValidator<CreateQuotationRequest>
{
    public CreateQuotationRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.PriceTier).IsInEnum();
        RuleFor(x => x.CustomerName).NotEmpty().WithMessage("اكتب اسم الزبون على عرض السعر").MaximumLength(150);
        RuleFor(x => x.CustomerPhone).NotEmpty().WithMessage("اكتب رقم جوال الزبون على عرض السعر")
            .Must(PhoneNumbers.IsValid).WithMessage(PhoneNumbers.Invalid);
        RuleFor(x => x.ValidDays).InclusiveBetween(0, 365).WithMessage("مدة صلاحية العرض من 0 إلى 365 يومًا");
        RuleFor(x => x.Notes).MaximumLength(500);
        RuleFor(x => x.Lines).NotEmpty().WithMessage("أضف منتجًا واحدًا على الأقل لعرض السعر");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(300).WithMessage("عدد البنود كبير جدًا لعرض واحد");
        RuleForEach(x => x.Lines).ChildRules(l =>
        {
            l.RuleFor(x => x.ProductId).GreaterThan(0);
            l.RuleFor(x => x.Quantity).GreaterThan(0).WithMessage("الكمية يجب أن تكون أكبر من صفر")
                .Must(Decimals.Quantity).WithMessage(Decimals.QuantityMessage);
            l.RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0).WithMessage("السعر لا يمكن أن يكون سالبًا")
                .Must(Decimals.Money).WithMessage(Decimals.MoneyMessage);
            l.RuleFor(x => x.LineDiscount).GreaterThanOrEqualTo(0).WithMessage("الخصم لا يمكن أن يكون سالبًا")
                .Must(Decimals.Money).WithMessage(Decimals.MoneyMessage);
        });
        RuleFor(x => x.InvoiceDiscount).GreaterThanOrEqualTo(0).WithMessage("الخصم لا يمكن أن يكون سالبًا")
            .Must(Decimals.Money).WithMessage(Decimals.MoneyMessage);
    }
}

/// <summary>open: holds its prices and reserves its goods; expired: past «صالح حتى» (nothing reserved); converted; voided.</summary>
public static class QuotationStates
{
    public const string Open = "open", Expired = "expired", Converted = "converted", Voided = "voided";
}

public sealed record QuotationListItemDto(
    int Id, string Number, DateTime Date, DateOnly ValidUntil, string CustomerName, string CustomerPhone,
    decimal Total, string State, string SalespersonName, int ItemCount,
    /// <summary>Open only: the stock no longer covers it (sold to others since). How many lines are short.</summary>
    int ShortLines, int? SaleInvoiceId, string? SaleNumber);

public sealed record QuotationLineDto(
    int Id, int ProductId, string Sku, string ProductName, string UnitName, int? ProductUnitId, decimal UnitFactor,
    decimal Quantity, decimal UnitPrice, decimal LineDiscount, decimal LineTotal,
    /// <summary>Today's price of this unit at the quote's tier.</summary>
    decimal CurrentPrice,
    /// <summary>In the base unit: what the shop has now, and what this quote lacks of it (open quotes only).</summary>
    decimal Stock, decimal Shortage, string BaseUnitName);

public sealed record QuotationDetailDto(
    int Id, string Number, DateTime Date, DateOnly ValidUntil, string State, PriceTier PriceTier,
    int? CustomerId, string CustomerName, string CustomerPhone,
    decimal GrossTotal, decimal LineDiscountTotal, decimal InvoiceDiscount, decimal Total, string? Notes,
    string SalespersonName, int? SaleInvoiceId, string? SaleNumber, DateTime? ConvertedAt,
    DateTime? VoidedAt, string? VoidReason, string? VoidedByName, bool CanVoid,
    IReadOnlyList<QuotationLineDto> Lines);

public sealed class QuotationListRequest : PagedRequest
{
    /// <summary>open | expired | converted | voided; empty: all.</summary>
    public string? State { get; set; }
}

public sealed record ReservationQuoteDto(int Id, string Number, string CustomerName, decimal Quantity, DateOnly ValidUntil);

/// <summary>A product's stock (base unit) and what open quotes hold of it.</summary>
public sealed record ProductReservationDto(int ProductId, string ProductName, string BaseUnitName, decimal Stock, decimal Reserved,
    IReadOnlyList<ReservationQuoteDto> Quotes);

public interface IQuotationService
{
    Task<QuotationDetailDto> CreateAsync(CreateQuotationRequest request, CancellationToken ct = default);
    Task<PagedResult<QuotationListItemDto>> ListAsync(QuotationListRequest request, CancellationToken ct = default);
    Task<QuotationDetailDto> GetAsync(int id, CancellationToken ct = default);
    Task<QuotationDetailDto> VoidAsync(int id, VoidRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<ProductReservationDto>> ReservationsAsync(IReadOnlyList<int> productIds, int? excludeQuotationId, CancellationToken ct = default);
}

// ---------------------------------------------------------------- service

public sealed class QuotationService(
    IAppDbContext db,
    ISettingsService settings,
    IDocumentNumberGenerator numbers,
    IIdempotencyService idempotency,
    ICurrentUser currentUser,
    IClock clock,
    IAuditService audit) : IQuotationService
{
    private const string CreateOperation = "Quotation.Create";

    public async Task<QuotationDetailDto> CreateAsync(CreateQuotationRequest request, CancellationToken ct = default)
    {
        if (await idempotency.FindAsync(request.IdempotencyKey, CreateOperation, ct) is { } done)
            return await GetAsync(int.Parse(done.ResultId!), ct);
        if (request.PriceTier == PriceTier.Wholesale && !currentUser.HasPermission(Permissions.SalesWholesale))
            throw new ForbiddenException("سعر الجملة متاح لمدير النظام ومدير المعرض فقط");

        var productIds = request.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id, p.Name, p.Size, p.Color, p.Model, p.IsArchived, p.RetailPrice, p.WholesalePrice, p.MinSalePrice, p.AverageCost,
                Units = p.Units.Select(u => new { u.Id, u.Unit.Name, u.Factor, u.RetailPrice, u.WholesalePrice, u.MinSalePrice }).ToList(),
            })
            .ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != productIds.Count) throw new ValidationFailedException("lines", "أحد المنتجات غير موجود");
        foreach (var problem in await QuantityRules.CheckAsync(db, request.Lines.Select(l => (l.ProductId, l.ProductUnitId, l.Quantity)), ct))
            throw new BusinessRuleException(problem);
        if (products.Values.FirstOrDefault(p => p.IsArchived) is { } archived)
            throw new BusinessRuleException($"المنتج «{archived.Name}» مؤرشف ولا يمكن عرضه");

        // The same pricing as a sale, so converting it gives the same invoice: a price lowered down to the cost is the price;
        // under the cost the difference is a discount. The same permissions decide who may go under the minimum or the cost.
        var canOverride = currentUser.HasPermission(Permissions.SalesPriceOverride);
        decimal typedLineDiscounts = 0;
        var units = request.Lines.Select(l =>
        {
            var p = products[l.ProductId];
            if (l.ProductUnitId is not { } unitId)
                return (Id: (int?)null, Name: (string?)null, Factor: 1m, p.RetailPrice, p.WholesalePrice, p.MinSalePrice);
            var u = p.Units.FirstOrDefault(x => x.Id == unitId)
                ?? throw new ValidationFailedException("lines", $"الوحدة المختارة لـ«{p.Name}» لم تعد موجودة؛ أعد اختيارها");
            return (Id: (int?)u.Id, Name: (string?)u.Name, u.Factor, u.RetailPrice, u.WholesalePrice, u.MinSalePrice);
        }).ToList();
        var lines = request.Lines.Select((l, i) =>
        {
            var p = products[l.ProductId];
            var unit = units[i];
            if (l.LineDiscount > CostMath.RoundMoney(l.Quantity * l.UnitPrice))
                throw new ValidationFailedException("lines", $"خصم «{p.Name}» أكبر من قيمته");
            var listPrice = request.PriceTier == PriceTier.Wholesale ? unit.WholesalePrice : unit.RetailPrice;
            var floor = Math.Min(CostMath.RoundMoney(p.AverageCost * unit.Factor), listPrice);
            var unitPrice = l.UnitPrice < floor ? floor : l.UnitPrice;
            var lowered = unitPrice > l.UnitPrice ? CostMath.RoundMoney(l.Quantity * unitPrice) - CostMath.RoundMoney(l.Quantity * l.UnitPrice) : 0;
            typedLineDiscounts += l.LineDiscount;
            return new QuotationLine
            {
                ProductId = l.ProductId,
                ProductName = Product.BuildDisplayName(p.Name, p.Size, p.Color, p.Model),
                ProductUnitId = unit.Id,
                UnitName = unit.Name,
                UnitFactor = unit.Factor,
                Quantity = l.Quantity,
                UnitPrice = unitPrice,
                LineDiscount = l.LineDiscount + lowered,
                LineTotal = CostMath.RoundMoney(l.Quantity * unitPrice) - l.LineDiscount - lowered,
            };
        }).ToList();

        var grossTotal = lines.Sum(l => CostMath.RoundMoney(l.Quantity * l.UnitPrice));
        var lineDiscounts = lines.Sum(l => l.LineDiscount);
        var subtotal = lines.Sum(l => l.LineTotal);
        if (request.InvoiceDiscount > subtotal) throw new ValidationFailedException("invoiceDiscount", "الخصم أكبر من إجمالي العرض");
        var total = subtotal - request.InvoiceDiscount;

        // Discounts: the agorot of the total need no permission (as at the till); more needs the discount permission and the limit.
        var decimals = subtotal - decimal.Floor(subtotal);
        var discountGiven = Math.Max(0, typedLineDiscounts + request.InvoiceDiscount - Math.Min(request.InvoiceDiscount, decimals));
        var chargedGross = grossTotal - (lineDiscounts - typedLineDiscounts);
        if (discountGiven > 0.009m)
        {
            if (!currentUser.HasPermission(Permissions.SalesDiscount) && !canOverride)
                throw new ForbiddenException("ليست لديك صلاحية إعطاء خصم");
            var maxPercent = (await settings.GetAsync(ct)).MaxDiscountPercent;
            if (chargedGross > 0 && discountGiven / chargedGross * 100 > maxPercent + 0.001m && !canOverride)
                throw new BusinessRuleException($"الخصم ({Math.Round(discountGiven / chargedGross * 100, 1)}%) يتجاوز الحد المسموح ({maxPercent}%)");
        }
        var shares = CostMath.AllocateDiscount(lines.Select(l => l.LineTotal).ToList(), request.InvoiceDiscount);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var unit = units[i];
            var p = products[line.ProductId];
            var netUnit = (line.LineTotal - shares[i]) / line.Quantity;
            var minimum = request.PriceTier == PriceTier.Wholesale ? Math.Min(unit.MinSalePrice, unit.WholesalePrice) : unit.MinSalePrice;
            if (netUnit + 0.0001m < minimum && !canOverride)
                throw new BusinessRuleException($"سعر «{line.ProductName}» ({CostMath.RoundMoney(netUnit):0.##} ₪) أقل من أقل سعر بيع ({minimum:0.##} ₪)");
            if (netUnit + 0.0001m < p.AverageCost * unit.Factor && !canOverride)
                throw new BusinessRuleException($"سعر «{line.ProductName}» أقل من التكلفة؛ يحتاج صلاحية خاصة");
        }

        var phone = PhoneNumbers.Normalize(request.CustomerPhone)!;
        var today = clock.LocalToday;
        await using var tx = await TxScope.BeginAsync(db, ct);
        var quotation = new Quotation
        {
            Number = await numbers.NextAsync(DocumentType.Quotation, ct),
            Date = clock.UtcNow,
            ValidUntil = today.AddDays(request.ValidDays),
            CustomerId = await db.Customers.Where(c => c.Phone == phone && !c.IsWalkIn).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct),
            CustomerName = request.CustomerName.Trim(),
            CustomerPhone = phone,
            PriceTier = request.PriceTier,
            GrossTotal = grossTotal,
            LineDiscountTotal = lineDiscounts,
            InvoiceDiscount = request.InvoiceDiscount,
            Total = total,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            SalespersonId = currentUser.RequiredUserId,
        };
        foreach (var line in lines) quotation.Lines.Add(line);
        db.Quotations.Add(quotation);
        await db.SaveChangesAsync(ct);
        idempotency.Record(request.IdempotencyKey, CreateOperation, "Quotation", quotation.Id.ToString());
        audit.Log("Quotation.Create", "Quotation", quotation.Id.ToString(), null,
            new { quotation.Number, quotation.CustomerName, quotation.CustomerPhone, quotation.Total, quotation.ValidUntil });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(quotation.Id, ct);
    }

    public async Task<PagedResult<QuotationListItemDto>> ListAsync(QuotationListRequest request, CancellationToken ct = default)
    {
        var today = clock.LocalToday;
        var query = db.Quotations.AsNoTracking();
        query = request.State switch
        {
            QuotationStates.Open => query.Where(q => q.Status == QuotationStatus.Open && q.ValidUntil >= today),
            QuotationStates.Expired => query.Where(q => q.Status == QuotationStatus.Open && q.ValidUntil < today),
            QuotationStates.Converted => query.Where(q => q.Status == QuotationStatus.Converted),
            QuotationStates.Voided => query.Where(q => q.Status == QuotationStatus.Voided),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var raw = request.Search.Trim();
            var phone = PhoneNumbers.Normalize(raw);
            query = query.Where(q => q.Number.EndsWith(raw) || q.CustomerName.Contains(raw) || (phone != null && q.CustomerPhone.Contains(phone)));
        }
        var users = db.Users;
        var page = await query.OrderByDescending(q => q.Id)
            .Select(q => new QuotationListItemDto(q.Id, q.Number, q.Date, q.ValidUntil, q.CustomerName, q.CustomerPhone, q.Total,
                q.Status == QuotationStatus.Converted ? QuotationStates.Converted
                    : q.Status == QuotationStatus.Voided ? QuotationStates.Voided
                    : q.ValidUntil < today ? QuotationStates.Expired : QuotationStates.Open,
                users.Where(u => u.Id == q.SalespersonId).Select(u => u.FullName).FirstOrDefault() ?? "",
                q.Lines.Count, 0, q.SaleInvoiceId,
                db.SaleInvoices.Where(s => s.Id == q.SaleInvoiceId).Select(s => s.Number).FirstOrDefault()))
            .ToPagedAsync(request, ct);
        if (page.Items.All(i => i.State != QuotationStates.Open)) return page;
        var shortages = await ShortagesAsync(ct);
        return page with
        {
            Items = page.Items.Select(i => i with { ShortLines = shortages.TryGetValue(i.Id, out var s) ? s.Count(x => x.Value > 0) : 0 }).ToList(),
        };
    }

    public async Task<QuotationDetailDto> GetAsync(int id, CancellationToken ct = default)
    {
        var today = clock.LocalToday;
        var q = await db.Quotations.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("عرض السعر غير موجود");
        var state = q.Status switch
        {
            QuotationStatus.Converted => QuotationStates.Converted,
            QuotationStatus.Voided => QuotationStates.Voided,
            _ => q.ValidUntil < today ? QuotationStates.Expired : QuotationStates.Open,
        };
        var productIds = q.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id, p.Sku, BaseUnit = p.Unit.Name, p.RetailPrice, p.WholesalePrice,
                Units = p.Units.Select(u => new { u.Id, u.RetailPrice, u.WholesalePrice }).ToList(),
            }).ToDictionaryAsync(p => p.Id, ct);
        var stock = await StockAsync(productIds, ct);
        var shortage = state == QuotationStates.Open && (await ShortagesAsync(ct)).TryGetValue(q.Id, out var s) ? s : [];
        var names = await db.Users.Where(u => u.Id == q.SalespersonId || u.Id == q.VoidedById).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var saleNumber = q.SaleInvoiceId is { } saleId ? await db.SaleInvoices.Where(x => x.Id == saleId).Select(x => x.Number).FirstOrDefaultAsync(ct) : null;

        var lines = q.Lines.OrderBy(l => l.Id).Select(l =>
        {
            var p = products[l.ProductId];
            var unit = l.ProductUnitId is { } unitId ? p.Units.FirstOrDefault(u => u.Id == unitId) : null;
            var current = l.ProductUnitId is null
                ? (q.PriceTier == PriceTier.Wholesale ? p.WholesalePrice : p.RetailPrice)
                : unit is null ? l.UnitPrice : (q.PriceTier == PriceTier.Wholesale ? unit.WholesalePrice : unit.RetailPrice);
            return new QuotationLineDto(l.Id, l.ProductId, p.Sku, l.ProductName, l.UnitName ?? p.BaseUnit, l.ProductUnitId, l.UnitFactor,
                l.Quantity, l.UnitPrice, l.LineDiscount, l.LineTotal, current,
                stock.GetValueOrDefault(l.ProductId), shortage.GetValueOrDefault(l.ProductId), p.BaseUnit);
        }).ToList();
        // A product on two lines: its shortage once, on its first line.
        var seen = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
            if (!seen.Add(lines[i].ProductId)) lines[i] = lines[i] with { Shortage = 0 };

        return new QuotationDetailDto(q.Id, q.Number, q.Date, q.ValidUntil, state, q.PriceTier, q.CustomerId, q.CustomerName, q.CustomerPhone,
            q.GrossTotal, q.LineDiscountTotal, q.InvoiceDiscount, q.Total, q.Notes,
            names.GetValueOrDefault(q.SalespersonId) ?? "", q.SaleInvoiceId, saleNumber, q.ConvertedAt,
            q.VoidedAt, q.VoidReason, q.VoidedById is { } v ? names.GetValueOrDefault(v) : null,
            q.Status == QuotationStatus.Open && CanVoid(q), lines);
    }

    private bool CanVoid(Quotation q) => q.SalespersonId == currentUser.UserId || currentUser.HasPermission(Permissions.SalesVoid);

    public async Task<QuotationDetailDto> VoidAsync(int id, VoidRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new ValidationFailedException("reason", "اكتب سبب إلغاء عرض السعر");
        await using var tx = await TxScope.BeginAsync(db, ct);
        await db.LockRowAsync("Quotations", id, ct);
        var q = await db.Quotations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("عرض السعر غير موجود");
        if (!CanVoid(q)) throw new ForbiddenException("يلغي عرض السعر من سجّله، أو من عنده صلاحية إلغاء الفواتير");
        if (q.Status == QuotationStatus.Converted) throw new BusinessRuleException("عرض السعر تحوّل لفاتورة؛ لا يُلغى");
        if (q.Status == QuotationStatus.Voided) throw new BusinessRuleException("عرض السعر ملغى من قبل");
        q.Status = QuotationStatus.Voided;
        q.VoidedAt = clock.UtcNow;
        q.VoidedById = currentUser.UserId;
        q.VoidReason = request.Reason.Trim();
        audit.Log("Quotation.Void", "Quotation", q.Id.ToString(), null, new { q.Number, q.CustomerName, Reason = q.VoidReason });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<ProductReservationDto>> ReservationsAsync(IReadOnlyList<int> productIds, int? excludeQuotationId, CancellationToken ct = default)
    {
        var ids = productIds.Distinct().Take(300).ToList();
        if (ids.Count == 0) return [];
        var held = await QuotationReservations.OpenLinesAsync(db, clock.LocalToday, ids, excludeQuotationId, ct);
        var withQuotes = held.Select(h => h.ProductId).Distinct().ToList();
        if (withQuotes.Count == 0) return [];
        var stock = await StockAsync(withQuotes, ct);
        var products = await db.Products.AsNoTracking().Where(p => withQuotes.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.Size, p.Color, p.Model, BaseUnit = p.Unit.Name }).ToDictionaryAsync(p => p.Id, ct);
        return withQuotes.Select(pid =>
        {
            var p = products[pid];
            var quotes = held.Where(h => h.ProductId == pid).GroupBy(h => h.QuotationId)
                .Select(g => new ReservationQuoteDto(g.Key, g.First().Number, g.First().CustomerName, g.Sum(x => x.BaseQuantity), g.First().ValidUntil))
                .ToList();
            return new ProductReservationDto(pid, Product.BuildDisplayName(p.Name, p.Size, p.Color, p.Model), p.BaseUnit,
                stock.GetValueOrDefault(pid), quotes.Sum(x => x.Quantity), quotes);
        }).ToList();
    }

    private async Task<Dictionary<int, decimal>> StockAsync(IReadOnlyList<int> productIds, CancellationToken ct)
    {
        var warehouseId = await db.Warehouses.Where(w => w.IsDefault).Select(w => w.Id).FirstAsync(ct);
        return await db.StockBalances.AsNoTracking().Where(b => b.WarehouseId == warehouseId && productIds.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.Quantity, ct);
    }

    /// <summary>
    /// For each open, still valid quote: per product, how much of it the stock no longer covers. The stock goes to the quotes
    /// in the order they were made (the oldest first), so a later quote is the one that is short.
    /// </summary>
    private async Task<Dictionary<int, Dictionary<int, decimal>>> ShortagesAsync(CancellationToken ct)
    {
        var held = await QuotationReservations.OpenLinesAsync(db, clock.LocalToday, null, null, ct);
        var stock = await StockAsync(held.Select(h => h.ProductId).Distinct().ToList(), ct);
        var left = new Dictionary<int, decimal>(stock);
        var result = new Dictionary<int, Dictionary<int, decimal>>();
        foreach (var quote in held.GroupBy(h => h.QuotationId).OrderBy(g => g.Key))
        {
            var mine = new Dictionary<int, decimal>();
            foreach (var product in quote.GroupBy(h => h.ProductId))
            {
                var wanted = product.Sum(x => x.BaseQuantity);
                var have = Math.Max(0, left.GetValueOrDefault(product.Key));
                mine[product.Key] = Math.Max(0, wanted - have);
                left[product.Key] = have - Math.Min(have, wanted);
            }
            result[quote.Key] = mine;
        }
        return result;
    }
}

/// <summary>What open quotes hold: used by the quote screens and by a sale that takes goods a quote counts on.</summary>
public static class QuotationReservations
{
    public sealed record Held(int QuotationId, string Number, string CustomerName, DateOnly ValidUntil, int ProductId, decimal BaseQuantity);

    /// <param name="productIds">Only these products; null: all.</param>
    public static async Task<List<Held>> OpenLinesAsync(IAppDbContext db, DateOnly today, IReadOnlyList<int>? productIds, int? excludeQuotationId,
        CancellationToken ct)
    {
        var lines = db.QuotationLines.AsNoTracking()
            .Where(l => l.Quotation.Status == QuotationStatus.Open && l.Quotation.ValidUntil >= today);
        if (productIds is not null) lines = lines.Where(l => productIds.Contains(l.ProductId));
        if (excludeQuotationId is { } exclude) lines = lines.Where(l => l.QuotationId != exclude);
        return await lines.OrderBy(l => l.QuotationId).ThenBy(l => l.Id)
            .Select(l => new Held(l.QuotationId, l.Quotation.Number, l.Quotation.CustomerName, l.Quotation.ValidUntil, l.ProductId, l.Quantity * l.UnitFactor))
            .ToListAsync(ct);
    }
}
