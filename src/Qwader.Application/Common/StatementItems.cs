using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Purchasing;
using Qwader.Domain.Catalog;

namespace Qwader.Application.Common;

/// <summary>
/// What an invoice on a statement was made of: shown under its line («بعد كل فاتورة التفاصيل»). Read only. An invoice discount
/// on the whole invoice is the last item, negative, so the items add up to the amount on the statement.
/// </summary>
public static class StatementItems
{
    public const string DiscountName = "خصم على الفاتورة";

    /// <summary>The items of these purchase invoices (their prices as bought).</summary>
    public static async Task<Dictionary<int, IReadOnlyList<StatementItemDto>>> PurchasesAsync(IAppDbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var lines = await db.PurchaseInvoiceLines.AsNoTracking().Where(l => ids.Contains(l.PurchaseInvoiceId)).OrderBy(l => l.Id)
            .Select(l => new { l.PurchaseInvoiceId, l.Product.Name, l.Product.Size, l.Product.Color, l.Product.Model, l.Quantity, l.UnitName, l.UnitCost, l.LineTotal })
            .ToListAsync(ct);
        var discounts = await db.PurchaseInvoices.AsNoTracking().Where(p => ids.Contains(p.Id) && p.Discount > 0)
            .ToDictionaryAsync(p => p.Id, p => p.Discount, ct);
        return Group(ids, lines.Select(l => (l.PurchaseInvoiceId,
            new StatementItemDto(Product.BuildDisplayName(l.Name, l.Size, l.Color, l.Model), l.Quantity, l.UnitName, l.UnitCost, l.LineTotal))), discounts);
    }

    /// <summary>The items of these sale invoices (their prices as sold).</summary>
    public static async Task<Dictionary<int, IReadOnlyList<StatementItemDto>>> SalesAsync(IAppDbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var lines = await db.SaleInvoiceLines.AsNoTracking().Where(l => ids.Contains(l.SaleInvoiceId)).OrderBy(l => l.Id)
            .Select(l => new { l.SaleInvoiceId, l.ProductName, l.Quantity, l.UnitName, l.UnitPrice, l.LineTotal })
            .ToListAsync(ct);
        var discounts = await db.SaleInvoices.AsNoTracking().Where(s => ids.Contains(s.Id) && s.InvoiceDiscount > 0)
            .ToDictionaryAsync(s => s.Id, s => s.InvoiceDiscount, ct);
        return Group(ids, lines.Select(l => (l.SaleInvoiceId, new StatementItemDto(l.ProductName, l.Quantity, l.UnitName, l.UnitPrice, l.LineTotal))), discounts);
    }

    private static Dictionary<int, IReadOnlyList<StatementItemDto>> Group(IEnumerable<int> ids, IEnumerable<(int InvoiceId, StatementItemDto Item)> lines,
        Dictionary<int, decimal> discounts)
    {
        var byInvoice = lines.GroupBy(l => l.InvoiceId).ToDictionary(g => g.Key, g => g.Select(x => x.Item).ToList());
        return ids.Distinct().ToDictionary(id => id, id =>
        {
            var items = byInvoice.GetValueOrDefault(id) ?? [];
            if (discounts.TryGetValue(id, out var discount)) items.Add(new StatementItemDto(DiscountName, 0, null, 0, -discount));
            return (IReadOnlyList<StatementItemDto>)items;
        });
    }
}
