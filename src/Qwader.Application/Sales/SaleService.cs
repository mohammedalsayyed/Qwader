using Microsoft.EntityFrameworkCore;
using Qwader.Application.Catalog;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Application.Customers;
using Qwader.Application.Ledgers;
using Qwader.Application.Notifications;
using Qwader.Application.Purchasing;
using Qwader.Application.Settings;
using Qwader.Domain.Administration;
using Qwader.Domain.Catalog;
using Qwader.Domain.Finance;
using Qwader.Domain.Identity;
using Qwader.Domain.Inventory;
using Qwader.Domain.Notifications;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Application.Sales;

public sealed class SaleService(
    IAppDbContext db,
    IInventoryLedger inventory,
    IAccountLedger accounts,
    ICustomerLedger customers,
    ICustomerService customerService,
    Finance.ITransferService transfers,
    ISettingsService settings,
    IDocumentNumberGenerator numbers,
    IIdempotencyService idempotency,
    ICurrentUser currentUser,
    IClock clock,
    IAuditService audit,
    IPushNotifier push,
    Finance.IVoucherService vouchers) : ISaleService
{
    private const string CreateOperation = "Sale.Create";
    private const string ReturnOperation = "Sale.Return";

    private bool CanSeeAll => currentUser.HasPermission(Permissions.SalesViewAll) || currentUser.HasPermission(Permissions.ReportsSales);
    /// <summary>«عرض الأرباح»: the invoice's profit, the summary's profit.</summary>
    private bool CanSeeProfit => currentUser.HasPermission(Permissions.ProfitView);
    /// <summary>«عرض التكلفة»: what the goods cost (each line's cost, the invoice's cost).</summary>
    private bool CanSeeCost => currentUser.HasPermission(Permissions.ProductsViewCost);

    // ------------------------------------------------------------------ create

    public async Task<SaleDetailDto> CreateAsync(CreateSaleRequest request, CancellationToken ct = default)
    {
        try
        {
            return await CreateCoreAsync(request, null, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The same request sent twice at the same moment: the other one saved it (its key is now taken). Answer with that
            // invoice, as for any repeat, instead of an error the cashier would answer by selling again.
            if (await idempotency.FindAsync(request.IdempotencyKey, CreateOperation, CancellationToken.None) is not { } done) throw;
            return await RepeatAsync(int.Parse(done.ResultId!), request);
        }
    }

    /// <summary>
    /// A key already used: the same sale sent again (a retry, a double tap) gets its invoice back. Different goods under the
    /// same key — two tabs of the till sharing one cart's key — are refused, never answered with the other tab's invoice.
    /// </summary>
    private async Task<SaleDetailDto> RepeatAsync(int invoiceId, CreateSaleRequest request)
    {
        var sold = await db.SaleInvoiceLines.AsNoTracking().Where(l => l.SaleInvoiceId == invoiceId)
            .Select(l => new { l.ProductId, l.ProductUnitId, l.Quantity }).ToListAsync(CancellationToken.None);
        static string Key(int product, int? unit, decimal quantity) => $"{product}:{unit}:{quantity:0.###}";
        var same = sold.Select(l => Key(l.ProductId, l.ProductUnitId, l.Quantity)).Order()
            .SequenceEqual(request.Lines.Select(l => Key(l.ProductId, l.ProductUnitId, l.Quantity)).Order());
        if (!same)
            throw new ConflictException("أُرسلت فاتورة أخرى بنفس المفتاح (غالبًا من تبويب آخر لشاشة البيع). حدّث صفحة البيع ثم أعد المحاولة؛ لم تُسجَّل هذه الفاتورة");
        return await GetAsync(invoiceId, CancellationToken.None);
    }

    /// <param name="replacing">Editing: the voided invoice this one replaces; it keeps that invoice's date and salesperson.</param>
    private async Task<SaleDetailDto> CreateCoreAsync(CreateSaleRequest request, SaleInvoice? replacing, CancellationToken ct)
    {
        // A double tap or a retried request after a dropped connection returns the invoice already made.
        if (await idempotency.FindAsync(request.IdempotencyKey, CreateOperation, ct) is { } done)
            return await RepeatAsync(int.Parse(done.ResultId!), request);

        if (request.PriceTier == PriceTier.Wholesale && !currentUser.HasPermission(Permissions.SalesWholesale))
            throw new ForbiddenException("البيع بسعر الجملة متاح لمدير النظام ومدير المعرض فقط");

        // A sale made without internet already happened: the goods and the money changed hands on data that may since
        // have changed. Rules a connected till enforces are then recorded for a manager to review instead of refusing it.
        var offline = request.SoldOfflineAt is not null;
        var review = new List<string>();
        // Exceptions the seller allowed with their own permission (under the minimum or the cost, over the discount limit):
        // written on the invoice and in the audit log, and counted as reviewed at once — nobody has to review them again.
        var approved = new List<string>();
        void Breach(string problem)
        {
            if (!offline) throw new BusinessRuleException(problem);
            review.Add(problem);
        }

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
            Breach(problem);
        foreach (var archived in products.Values.Where(p => p.IsArchived))
            Breach($"المنتج «{archived.Name}» مؤرشف ولا يمكن بيعه");

        // ---- amounts (always recomputed here; client totals are never trusted)
        // A price lowered at the till is recorded as a discount: the line keeps the product's price and the difference
        // becomes part of its line discount, so invoices and reports show it as «خصم» — only below the product's average cost
        // (see the line rule). Only the minimum sale price limits it; the store's discount limit applies to the discounts the seller types (line + invoice).
        decimal typedLineDiscounts = 0;
        (decimal Percent, decimal Limit, decimal Amount)? discountOverLimit = null;
        // The unit each line is sold in: its own prices, and how many base units it takes from stock.
        var unitOf = request.Lines.Select(l =>
        {
            var p = products[l.ProductId];
            if (l.ProductUnitId is not { } unitId)
                return (Id: (int?)null, Name: (string?)null, Factor: 1m, p.RetailPrice, p.WholesalePrice, p.MinSalePrice);
            var u = p.Units.FirstOrDefault(x => x.Id == unitId)
                ?? throw new ValidationFailedException("lines", $"الوحدة المختارة لـ«{p.Name}» لم تعد موجودة؛ أعد اختيارها");
            return (Id: (int?)u.Id, Name: (string?)u.Name, u.Factor, u.RetailPrice, u.WholesalePrice, u.MinSalePrice);
        }).ToList();
        var lines = request.Lines.Select((l, index) =>
        {
            var p = products[l.ProductId];
            var unit = unitOf[index];
            if (l.LineDiscount > CostMath.RoundMoney(l.Quantity * l.UnitPrice))
                throw new ValidationFailedException("lines", $"خصم «{p.Name}» أكبر من قيمته");
            var listPrice = request.PriceTier == PriceTier.Wholesale ? unit.WholesalePrice : unit.RetailPrice;
            // The store's rule: down to the product's average cost a lowered price is the selling price, not a discount (cost 180,
            // sold at 190: price 190, no discount). Only what goes under the cost is a discount — 170 is the cost 180 less a
            // 10 discount. No cost entered (zero): a changed price is never a discount. (The minimum sale price still limits
            // who may sell under it; see the rules below.)
            var floor = Math.Min(CostMath.RoundMoney(p.AverageCost * unit.Factor), listPrice);
            var unitPrice = l.UnitPrice < floor ? floor : l.UnitPrice;
            // Each rounded as the till rounds it, so the line's total is exactly quantity × price charged (rounded once).
            var lowered = unitPrice > l.UnitPrice ? CostMath.RoundMoney(l.Quantity * unitPrice) - CostMath.RoundMoney(l.Quantity * l.UnitPrice) : 0;
            var gross = CostMath.RoundMoney(l.Quantity * unitPrice);
            typedLineDiscounts += l.LineDiscount;
            return new SaleInvoiceLine
            {
                ProductId = l.ProductId,
                ProductName = Product.BuildDisplayName(p.Name, p.Size, p.Color, p.Model),
                Quantity = l.Quantity,
                UnitPrice = unitPrice,
                LineDiscount = l.LineDiscount + lowered,
                LineTotal = gross - l.LineDiscount - lowered,
                ProductUnitId = unit.Id,
                UnitName = unit.Name,
                UnitFactor = unit.Factor,
            };
        }).ToList();

        var grossTotal = lines.Sum(l => CostMath.RoundMoney(l.Quantity * l.UnitPrice));
        var lineDiscounts = lines.Sum(l => l.LineDiscount);
        var subtotal = lines.Sum(l => l.LineTotal);
        if (request.InvoiceDiscount > subtotal) throw new ValidationFailedException("invoiceDiscount", "الخصم أكبر من إجمالي الفاتورة");
        // The invoice discount is what the till sends: the till starts it with the total's agorot, and the seller keeps them (off
        // the invoice) or clears them (the customer pays them). Nothing more comes off by itself. Taking off up to the agorot
        // needs no discount permission and does not count toward the discount limit.
        // The till paid a whole total (280) that is a few agorot above this count (279.99): its lines came out a cent apart
        // from these. The till's total is kept by giving back those agorot from the invoice discount — what the seller saw is
        // what the invoice says.
        var typedInvoiceDiscount = request.InvoiceDiscount;
        var paidAll = request.Payments.Sum(p => p.Amount);
        var above = paidAll - (subtotal - typedInvoiceDiscount);
        if (paidAll > 0 && paidAll == decimal.Floor(paidAll) && above > 0.004m && above <= 0.05m && typedInvoiceDiscount >= above)
            typedInvoiceDiscount -= above;
        // The other way: the till paid what it showed, a few agorot under this count (a till that added its lines up before
        // rounding, e.g. a phone still on an older copy of the app). Those agorot are rounding, not a debt: they come off the
        // invoice as part of the discount, which they never count against (no permission, outside the limit).
        var tillCents = 0m;
        if (paidAll > 0 && -above > 0.004m && -above <= 0.05m)
        {
            tillCents = -above;
            typedInvoiceDiscount += tillCents;
        }
        var invoiceDiscount = typedInvoiceDiscount;
        var decimals = subtotal - decimal.Floor(subtotal);
        var decimalsDiscount = Math.Min(invoiceDiscount, decimals);
        var total = subtotal - invoiceDiscount;

        var shares = CostMath.AllocateDiscount(lines.Select(l => l.LineTotal).ToList(), invoiceDiscount);
        for (var i = 0; i < lines.Count; i++) lines[i].NetTotal = lines[i].LineTotal - shares[i];

        // ---- price & discount rules
        // Any seller may change a line's price; the floor is the product's minimum sale price, for everyone.
        // Discounts (per line or on the invoice) are separate: they need the discount permission and stay within the store's limit.
        var canOverride = currentUser.HasPermission(Permissions.SalesPriceOverride);
        // Typed discounts only, measured against the lines at the prices the seller charged.
        var discountGiven = Math.Max(0, typedLineDiscounts + invoiceDiscount - decimalsDiscount - tillCents);
        var chargedGross = grossTotal - (lineDiscounts - typedLineDiscounts);
        if (discountGiven > 0.009m)
        {
            if (!currentUser.HasPermission(Permissions.SalesDiscount) && !canOverride)
            {
                if (!offline) throw new ForbiddenException("ليست لديك صلاحية إعطاء خصم");
                review.Add($"خصم {discountGiven:0.##} ₪ بدون صلاحية خصم");
            }
            var maxPercent = (await settings.GetAsync(ct)).MaxDiscountPercent;
            var over = chargedGross > 0 && discountGiven / chargedGross * 100 > maxPercent + 0.001m;
            var overText = over ? $"الخصم ({Math.Round(discountGiven / chargedGross * 100, 1)}%) يتجاوز الحد المسموح ({maxPercent}%)" : "";
            if (over && !canOverride) Breach(overText);
            // Allowed for whoever may sell under the limits, but marked on the invoice for the owner to see.
            else if (over)
            {
                approved.Add($"{overText} — اعتُمد بصلاحية {currentUser.UserName}");
                discountOverLimit = (Math.Round(discountGiven / chargedGross * 100, 1), maxPercent, discountGiven);
            }
        }

        var overridden = new List<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var unit = unitOf[i];
            var p = products[line.ProductId];
            var netUnit = line.NetTotal / line.Quantity;
            // A wholesale price set below the minimum is the floor for wholesale sales.
            var minimum = request.PriceTier == PriceTier.Wholesale ? Math.Min(unit.MinSalePrice, unit.WholesalePrice) : unit.MinSalePrice;
            // The price-override permission («البيع بأقل من الحد الأدنى أو التكلفة») may go under both the minimum and the cost;
            // such a line is flagged, listed in the audit log and marked for review. Without it, both are refused.
            var belowMinimum = netUnit + 0.0001m < minimum;
            var belowCost = netUnit + 0.0001m < p.AverageCost * unit.Factor;
            if (belowMinimum)
            {
                var text = $"سعر «{line.ProductName}» ({CostMath.RoundMoney(netUnit):0.##} ₪) أقل من أقل سعر بيع ({minimum:0.##} ₪)";
                if (!canOverride) Breach(text);
                else approved.Add($"{text} — اعتُمد بصلاحية {currentUser.UserName}");
            }
            if (belowCost)
            {
                if (!canOverride)
                    Breach($"سعر «{line.ProductName}» أقل من التكلفة؛ يحتاج صلاحية خاصة");
                else approved.Add($"«{line.ProductName}» بِيع بأقل من التكلفة — اعتُمد بصلاحية {currentUser.UserName}");
            }
            if ((belowMinimum || belowCost) && canOverride)
            {
                line.PriceOverridden = true;
                overridden.Add(line.ProductName);
            }
        }

        // ---- payments
        var accountIds = request.Payments.Select(p => p.AccountId).Distinct().ToList();
        var accountTypes = await db.FinancialAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id) && a.IsActive)
            .ToDictionaryAsync(a => a.Id, a => a.Type, ct);
        if (accountTypes.Count != accountIds.Count)
            throw new ValidationFailedException("payments", "أحد الحسابات المختارة غير موجود أو معطّل");

        // Every non-cash payment is a transfer. The store setting decides whether it waits for verification
        // (stays as debt until confirmed) or counts at once; the till does not choose.
        var transfersPending = (await settings.GetAsync(ct)).SaleTransfersPending;
        var payments = request.Payments
            .Select(p => (Input: p, IsTransfer: accountTypes[p.AccountId] != FinancialAccountType.Cash))
            .Select(p => (p.Input, p.IsTransfer, Pending: p.IsTransfer && transfersPending))
            .ToList();
        // Paid with the agorot the invoice no longer has (a sale saved offline, or an app not yet updated): that excess is
        // the customer's change, taken off the last payment, so the sale is never refused for it.
        var excess = payments.Sum(p => p.Input.Amount) - total;
        if (excess > 0.004m && excess <= decimals + 0.004m)
            for (var i = payments.Count - 1; i >= 0 && excess > 0.004m; i--)
            {
                var cut = Math.Min(excess, payments[i].Input.Amount);
                payments[i] = (payments[i].Input with { Amount = payments[i].Input.Amount - cut }, payments[i].IsTransfer, payments[i].Pending);
                excess -= cut;
            }
        payments.RemoveAll(p => p.Input.Amount <= 0);
        var paid = payments.Where(p => !p.Pending).Sum(p => p.Input.Amount);
        var pendingTotal = payments.Where(p => p.Pending).Sum(p => p.Input.Amount);
        if (paid + pendingTotal > total) throw new ValidationFailedException("payments", "مجموع الدفعات أكبر من إجمالي الفاتورة؛ سجّل المبلغ المستحق فقط واحسب الباقي للزبون");

        await using var tx = await TxScope.BeginAsync(db, ct);

        // ---- customer
        Customer customer;
        if (request.CustomerId is { } customerId)
        {
            customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct) ?? throw new ValidationFailedException("customerId", "العميل غير موجود");
            if (!customer.IsActive)
            {
                if (!offline) throw new ValidationFailedException("customerId", "العميل غير فعّال");
                review.Add($"العميل «{customer.Name}» غير فعّال");
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.CustomerPhone))
            customer = await customerService.FindOrCreateByPhoneAsync(request.CustomerName!, request.CustomerPhone, ct);
        else
            customer = await db.Customers.FirstAsync(c => c.IsWalkIn, ct);

        var remaining = total - paid;
        if (remaining > 0 && customer.IsWalkIn)
            throw new BusinessRuleException(pendingTotal > 0
                ? "الحوالة غير المؤكدة تبقى دينًا حتى التحقق منها: اكتب اسم العميل ورقم جواله"
                : "المبلغ المدفوع أقل من الإجمالي. للبيع الآجل أو الجزئي اكتب اسم العميل ورقم جواله");

        // An offline sale keeps the moment it was sold (never in the future, never more than a week back).
        var now = clock.UtcNow;
        if (request.SoldOfflineAt is { } soldAt)
            now = new[] { new[] { soldAt.ToUniversalTime(), now.AddDays(-7) }.Max(), now }.Min();
        var recordedAt = now;
        // The seller's own day («تاريخ الفاتورة»), when it is not today (an edit: not the day the invoice already has): the
        // invoice, its stock, its money and the debt are all dated on it.
        var usualDay = DateOnly.FromDateTime(clock.ToLocal(replacing?.Date ?? now));
        var dated = request.Date is { } day && day != usualDay;
        if (dated)
        {
            try
            {
                now = await DocumentDates.ToUtcAsync(request.Date, clock, db, ct);
            }
            catch (ValidationFailedException) when (offline)
            {
                dated = false;
                review.Add($"التاريخ المختار ({request.Date:yyyy-MM-dd}) غير مقبول؛ سُجّلت بتاريخ البيع");
            }
        }
        // An edited invoice stays on its day (reports by day keep it where it was sold); its movements are dated now.
        var invoiceDate = dated ? now : replacing?.Date ?? now;
        var invoice = new SaleInvoice
        {
            Number = await numbers.NextAsync(DocumentType.SaleInvoice, ct),
            Date = invoiceDate,
            CustomerId = customer.Id,
            CustomerName = customer.IsWalkIn && !string.IsNullOrWhiteSpace(request.CustomerName) ? request.CustomerName.Trim() : customer.Name,
            CustomerPhone = customer.Phone,
            WarehouseId = await db.Warehouses.Where(w => w.IsDefault).Select(w => w.Id).FirstAsync(ct),
            PriceTier = request.PriceTier,
            GrossTotal = grossTotal,
            LineDiscountTotal = lineDiscounts,
            InvoiceDiscount = invoiceDiscount,
            Total = total,
            PaidAmount = paid,
            SalespersonId = replacing?.SalespersonId ?? currentUser.RequiredUserId,
            Notes = replacing is null ? (string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim())
                : $"بدل الفاتورة {replacing.Number} (تعديل)" + (string.IsNullOrWhiteSpace(request.Notes) ? "" : $" — {request.Notes.Trim()}"),
            SoldOffline = offline,
        };
        foreach (var line in lines) invoice.Lines.Add(line);
        foreach (var (p, _, _) in payments.Where(p => !p.Pending))
            invoice.Payments.Add(new SalePayment { FinancialAccountId = p.AccountId, Amount = p.Amount, Reference = string.IsNullOrWhiteSpace(p.Reference) ? null : p.Reference.Trim() });
        db.SaleInvoices.Add(invoice);
        await db.SaveChangesAsync(ct);

        // A product on several lines (a piece and a dozen, or typed twice): one clear message for the whole quantity, instead of
        // the second line reading «available 0» after the first took the stock.
        if (!offline)
            foreach (var g in invoice.Lines.GroupBy(l => l.ProductId).Where(g => g.Count() > 1))
            {
                var wanted = g.Sum(l => l.Quantity * l.UnitFactor);
                var onHand = await db.StockBalances.Where(b => b.ProductId == g.Key && b.WarehouseId == invoice.WarehouseId)
                    .Select(b => (decimal?)b.Quantity).FirstOrDefaultAsync(ct) ?? 0;
                if (wanted > onHand)
                    throw new BusinessRuleException($"«{g.First().ProductName}» في {g.Count()} بنود: المطلوب {wanted:0.###} والمتوفر {onHand:0.###}");
            }

        // ---- stock: ascending product order keeps lock order consistent between concurrent sales
        foreach (var line in invoice.Lines.OrderBy(l => l.ProductId).ThenBy(l => l.Id))
        {
            // Stock and cost stay in the base unit: a dozen takes 12 pieces and costs 12 × the piece's cost.
            var posting = await inventory.IssueAsync(new StockEntry(line.ProductId, invoice.WarehouseId, line.Quantity * line.UnitFactor, StockMovementType.Sale,
                "SaleInvoice", invoice.Id, invoice.Number, null, dated ? now : null), ct: ct, allowNegative: offline);
            line.UnitCost = posting.UnitCost * line.UnitFactor;
            if (posting.BalanceAfter < 0)
                review.Add($"«{line.ProductName}»: بيعت {line.Quantity:0.###}{(line.UnitName is null ? "" : " " + line.UnitName)} والمخزون لم يكفِ (الرصيد الآن {posting.BalanceAfter:0.###})");
        }

        // ---- quotes: the one this sale is made from is converted. Goods other open quotes count on are only warned about at
        // the till (the seller may go on); a sale that took them is written in the audit log here.
        if (request.QuotationId is { } quotationId && replacing is null)
        {
            await db.LockRowAsync("Quotations", quotationId, ct);
            var quote = await db.Quotations.FirstOrDefaultAsync(q => q.Id == quotationId, ct)
                ?? throw new ValidationFailedException("quotationId", "عرض السعر غير موجود");
            if (quote.Status == QuotationStatus.Voided) throw new BusinessRuleException($"عرض السعر {quote.Number} ملغى");
            if (quote.Status == QuotationStatus.Converted) throw new BusinessRuleException($"عرض السعر {quote.Number} تحوّل لفاتورة من قبل");
            quote.Status = QuotationStatus.Converted;
            quote.SaleInvoiceId = invoice.Id;
            quote.ConvertedAt = recordedAt;
            audit.Log("Quotation.Convert", "Quotation", quote.Id.ToString(), null, new { quote.Number, Invoice = invoice.Number, invoice.Total });
        }
        if (!offline)
        {
            var soldIds = invoice.Lines.Select(l => l.ProductId).Distinct().ToList();
            var held = await QuotationReservations.OpenLinesAsync(db, clock.LocalToday, soldIds, request.QuotationId, ct);
            if (held.Count > 0)
            {
                var balances = await db.StockBalances.Where(b => b.WarehouseId == invoice.WarehouseId && soldIds.Contains(b.ProductId))
                    .ToDictionaryAsync(b => b.ProductId, b => b.Quantity, ct);
                var overReserved = held.GroupBy(h => h.ProductId)
                    .Where(g => balances.GetValueOrDefault(g.Key) + 0.0001m < g.Sum(x => x.BaseQuantity))
                    .Select(g => new
                    {
                        Product = invoice.Lines.First(l => l.ProductId == g.Key).ProductName,
                        StockAfter = balances.GetValueOrDefault(g.Key),
                        Reserved = g.Sum(x => x.BaseQuantity),
                        Quotes = g.Select(x => x.Number).Distinct().ToList(),
                    }).ToList();
                if (overReserved.Count > 0)
                    audit.Log("Sale.OverReserved", "SaleInvoice", invoice.Id.ToString(), null, new { invoice.Number, Products = overReserved });
            }
        }

        if (review.Count > 0 || approved.Count > 0)
        {
            var note = string.Join('\n', review.Concat(approved).Distinct());
            invoice.ReviewNote = note.Length > 1000 ? note[..1000] : note;
            // Only what the seller approved themselves: reviewed now, by them. Anything else waits for a manager.
            if (review.Count == 0)
            {
                invoice.ReviewedAt = recordedAt;
                invoice.ReviewedById = currentUser.UserId;
            }
        }
        invoice.TotalCost = invoice.Lines.Sum(l => l.Quantity * l.UnitCost);

        // ---- money & receivables
        var source = new LedgerSource("SaleInvoice", invoice.Id, invoice.Number, $"فاتورة بيع — {invoice.CustomerName}");
        foreach (var payment in invoice.Payments)
            await accounts.PostAsync(payment.FinancialAccountId, MoneyDirection.In, payment.Amount, AccountTransactionCategory.SaleReceipt, source, now, ct);

        // A free invoice (total 0) puts nothing on the customer's statement.
        if (!customer.IsWalkIn && total > 0)
        {
            var balance = await customers.PostAsync(customer.Id, CustomerEntryType.Sale, total, 0, source, now, ct);
            if (paid > 0) balance = await customers.PostAsync(customer.Id, CustomerEntryType.Payment, 0, paid, source with { Description = "مدفوع عند البيع" }, now, ct);
            // Left open (not paid, not waiting on a transfer) while the customer holds credit: the credit pays it.
            var open = total - paid - pendingTotal;
            // Their credit not yet on any invoice: what their invoices show owed (this one included) less what they owe.
            var creditBefore = await UnpaidOnInvoicesAsync(customer.Id, ct) - balance;
            if (open > 0.004m && creditBefore > 0.004m)
                await vouchers.ApplyCreditAsync(customer.Id, invoice.Id, open, creditBefore, ct);
        }

        // Editing: the transfers of the invoice being replaced carry over to this one — the same transfer (its number, reference
        // and date), not a second one for the same money. A confirmed one stays confirmed; one waiting for verification (turned
        // down by the void a moment ago) waits again. Only for the same account and amount, the same waiting or not.
        var carry = replacing is null ? [] : await db.IncomingTransfers
            .Where(t => t.SaleInvoiceId == replacing.Id && t.ReceiptVoucherId == null
                && (t.Status == Domain.Finance.TransferStatus.Confirmed
                    || (t.Status == Domain.Finance.TransferStatus.Rejected && t.RejectReason == VoidedTransferReason(replacing.Number))))
            .OrderBy(t => t.Id).ToListAsync(ct);

        // Unverified transfers are recorded for review; until confirmed they remain part of the customer's debt.
        foreach (var (p, _, pending) in payments.Where(p => p.IsTransfer))
        {
            var same = carry.FirstOrDefault(t => t.FinancialAccountId == p.AccountId && t.Amount == p.Amount
                && (pending ? t.Status == Domain.Finance.TransferStatus.Rejected : t.Status == Domain.Finance.TransferStatus.Confirmed));
            if (same is not null)
            {
                carry.Remove(same);
                same.SaleInvoiceId = invoice.Id;
                same.CustomerId = customer.IsWalkIn ? null : customer.Id;
                if (dated) same.TransferDate = now;
                if (pending)
                {
                    same.Status = Domain.Finance.TransferStatus.Pending;
                    same.RejectReason = null;
                    same.ReviewedAt = null;
                    same.ReviewedById = null;
                }
                continue;
            }
            await transfers.AddForSaleAsync(invoice.Id, customer.IsWalkIn ? null : customer.Id, invoice.CustomerName, invoice.CustomerPhone,
                p.AccountId, p.Amount, p.Reference, confirmed: !pending, ct, dated ? now : null);
        }

        idempotency.Record(request.IdempotencyKey, CreateOperation, "SaleInvoice", invoice.Id.ToString());
        audit.Log("Sale.Create", "SaleInvoice", invoice.Id.ToString(), null, new
        {
            invoice.Number, invoice.CustomerName, invoice.Total, Paid = invoice.PaidAmount, Discounts = invoice.LineDiscountTotal + invoice.InvoiceDiscount,
            Payments = payments.Select(p => new { p.Input.AccountId, p.Input.Amount, p.Pending }), invoice.SoldOffline,
            // Only when the seller chose another day than today.
            Date = dated ? request.Date : null,
        });
        // Its own line in the audit log, so an over-limit discount is found without opening every invoice.
        if (discountOverLimit is { } d)
            audit.Log("Sale.DiscountOverLimit", "SaleInvoice", invoice.Id.ToString(), null,
                new { invoice.Number, DiscountPercent = d.Percent, LimitPercent = d.Limit, Discount = d.Amount, invoice.Total });
        if (overridden.Count > 0)
            audit.Log("Sale.PriceOverride", "SaleInvoice", invoice.Id.ToString(), null, new { invoice.Number, Products = overridden });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // The sale is saved from here on: nothing after it may answer «error» (the cashier would sell it again).
        // A notification that fails is only a missed notification, and the answer is read even if the client stopped waiting.
        try
        {
            await NotifySaleAsync(invoice, payments.Select(p => (p.Input.AccountId, p.Input.Amount, p.Input.Reference, p.IsTransfer, p.Pending)).ToList(),
                replacing?.Number, CancellationToken.None);
            if (invoice.ReviewNote is not null && invoice.ReviewedAt is null)
                push.Notify(PushTopics.Sales, new PushMessage($"فاتورة تحتاج مراجعة — {invoice.Number}", invoice.ReviewNote, $"/sales/{invoice.Id}",
                    $"review-{invoice.Id}"),
                    Permissions.SalesViewAll);
        }
        catch (Exception)
        {
            // Notifications are best effort.
        }
        return await GetAsync(invoice.Id, CancellationToken.None);
    }

    /// <summary>
    /// Phone notifications once the sale is saved: the sale (who, how it was paid, which invoice, who sold it), every transfer
    /// taken at the till (to which account), and stock that ran low or out. One fact per line so a glance is enough.
    /// </summary>
    private async Task NotifySaleAsync(SaleInvoice invoice,
        IReadOnlyList<(int AccountId, decimal Amount, string? Reference, bool IsTransfer, bool Pending)> payments, string? replacedNumber, CancellationToken ct)
    {
        // An edited invoice is one notification «تعديل الفاتورة» (no separate «إلغاء» for the one it replaces); the rest reads the same,
        // with the new invoice's number only.
        var head = replacedNumber is null ? "بيع جديد" : "تعديل الفاتورة";
        // A sale dated on another day says so.
        var day = DateOnly.FromDateTime(clock.ToLocal(invoice.Date));
        var number = invoice.Number + (day == clock.LocalToday ? "" : $" (بتاريخ {day:yyyy-MM-dd})");
        var seller = await db.Users.Where(u => u.Id == invoice.SalespersonId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var accountIds = payments.Select(p => p.AccountId).Distinct().ToList();
        var accountNames = await db.FinancialAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        var paid = payments.Select(p => $"{accountNames[p.AccountId]} {PushMessage.Money(p.Amount)}{(p.Pending ? " (بانتظار التحقق)" : "")}").ToList();
        var onCredit = invoice.Total - payments.Sum(p => p.Amount);
        if (onCredit > 0.004m) paid.Add($"آجل {PushMessage.Money(onCredit)}");
        // A sale made without internet notifies the same way, at the moment it reaches the server.
        // Paid by transfer: one notification — the transfer's, headed «بيع جديد» — for those following sales and those
        // following transfers alike (each person once), instead of a sale notification and a transfer notification.
        var transfersPaid = payments.Where(p => p.IsTransfer).ToList();
        if (transfersPaid.Count == 0)
            push.Notify(PushTopics.Sales, new PushMessage($"{head} — {PushMessage.Money(invoice.Total)}",
                string.Join('\n', new[]
                {
                    $"العميل: {invoice.CustomerName}",
                    $"الدفع: {string.Join(" · ", paid)}",
                    $"فاتورة {number}{(seller is null ? "" : $" · الموظف: {seller}")}",
                }), $"/sales/{invoice.Id}"), Permissions.SalesViewAll);
        else
            push.NotifyOnce(new PushMessage(
                $"{head} — {string.Join(" + ", transfersPaid.Select(t => $"حوالة {PushMessage.Money(t.Amount)} إلى {accountNames[t.AccountId]}"))}",
                string.Join('\n', new[]
                {
                    $"من: {invoice.CustomerName}{string.Concat(transfersPaid.Where(t => t.Reference is not null).Select(t => $" · مرجع {t.Reference}"))}",
                    $"فاتورة {number} — {(transfersPaid.Any(t => t.Pending) ? "بانتظار التحقق" : "سُجّلت مؤكدة")}"
                        + (transfersPaid.Count < payments.Count || invoice.Total - payments.Sum(p => p.Amount) > 0.004m ? $" · الدفع: {string.Join(" · ", paid)}" : ""),
                    $"سجّلها: {seller ?? "—"}",
                }), transfersPaid.Any(t => t.Pending) ? "/transfers" : $"/sales/{invoice.Id}"),
                (PushTopics.Sales, [Permissions.SalesViewAll]), (PushTopics.Transfers, [Permissions.TransfersReview]));

        // Only the sale that crosses the line raises an alert, not every later sale of a product that is already low.
        var sold = invoice.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity * l.UnitFactor));
        await Inventory.StockAlerts.NotifyCrossedAsync(db, push, sold, ct);
    }

    // ------------------------------------------------------------------ read

    public async Task<PagedResult<SaleListItemDto>> ListAsync(SaleListRequest request, CancellationToken ct = default)
    {
        var query = db.SaleInvoices.AsNoTracking();
        if (!CanSeeAll) query = query.Where(s => s.SalespersonId == currentUser.UserId);
        // «عليها مرتجع»: part or all of it returned.
        if (request.Status is SaleStatus.PartiallyReturned) query = query.Where(s => s.Status == SaleStatus.PartiallyReturned || s.Status == SaleStatus.Returned);
        else if (request.Status is { } status) query = query.Where(s => s.Status == status);
        if (request.CustomerId is { } customerId) query = query.Where(s => s.CustomerId == customerId);
        if (request.NeedsReview == true) query = query.Where(s => s.ReviewNote != null && s.ReviewedAt == null);
        if (request.Unpaid == true)
            query = query.Where(s => s.Status != SaleStatus.Voided && s.PaidAmount + s.CollectedAmount + (db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0) < s.Total - 0.004m);
        if (request.From is not null || request.To is not null)
        {
            var (start, end) = clock.LocalDaysToUtcRange(request.From ?? new DateOnly(2000, 1, 1), request.To ?? clock.LocalToday);
            query = query.Where(s => s.Date >= start && s.Date < end);
        }
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var raw = request.Search.Trim();
            var term = ArabicText.Normalize(raw);
            var phone = PhoneNumbers.Normalize(raw);
            query = query.Where(s => s.Number.EndsWith(raw) || s.Customer.NormalizedName.Contains(term)
                || (phone != null && s.CustomerPhone!.Contains(phone)));
        }

        var users = db.Users;
        return await query.OrderByDescending(s => s.Id)
            .Select(s => new SaleListItemDto(s.Id, s.Number, s.Date, s.CustomerName, s.CustomerPhone, s.Customer.IsWalkIn,
                s.Total, s.PaidAmount + s.CollectedAmount,
                db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id).Sum(r => (decimal?)r.Total) ?? 0,
                s.Status,
                users.Where(u => u.Id == s.SalespersonId).Select(u => u.FullName).FirstOrDefault() ?? "",
                s.Lines.Count,
                s.Status == SaleStatus.Voided ? 0 : s.Total - s.PaidAmount - s.CollectedAmount - (db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0),
                s.SoldOffline, s.ReviewNote != null && s.ReviewedAt == null))
            .ToPagedAsync(request, ct);
    }

    public async Task<SaleDetailDto> GetAsync(int id, CancellationToken ct = default)
    {
        var s = await db.SaleInvoices.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new
            {
                Invoice = x,
                x.Customer.IsWalkIn,
                Salesperson = db.Users.Where(u => u.Id == x.SalespersonId).Select(u => u.FullName).FirstOrDefault(),
                Reviewer = db.Users.Where(u => u.Id == x.ReviewedById).Select(u => u.FullName).FirstOrDefault(),
                Lines = x.Lines.OrderBy(l => l.Id).Select(l => new
                {
                    l.Id, l.ProductId, l.Product.Sku, l.ProductName, Unit = l.UnitName ?? l.Product.Unit.Name, l.Quantity, l.UnitPrice, l.LineDiscount,
                    l.LineTotal, l.NetTotal, l.ReturnedQuantity, l.UnitCost, l.PriceOverridden, l.UnitFactor, l.ProductUnitId,
                }).ToList(),
                Payments = x.Payments.OrderBy(p => p.Id)
                    .Select(p => new SalePaymentDto(p.Id, p.FinancialAccountId, p.FinancialAccount.Name, p.Amount, p.Reference)).ToList(),
            })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("الفاتورة غير موجودة");

        var invoice = s.Invoice;
        if (!CanSeeAll && invoice.SalespersonId != currentUser.UserId) throw new NotFoundException("الفاتورة غير موجودة");

        // Cancelled returns are listed (marked) for the history; they count for nothing.
        var allReturns = await db.SaleReturns.IgnoreQueryFilters().AsNoTracking().Where(r => r.SaleInvoiceId == id).OrderBy(r => r.Id)
            .Select(r => new SaleReturnSummaryDto(r.Id, r.Number, r.Date, r.Total, r.Settlement, r.Reason, r.VoidedAt, r.VoidReason,
                db.FinancialAccounts.Where(a => a.Id == r.RefundAccountId).Select(a => a.Name).FirstOrDefault(),
                r.Lines.OrderBy(l => l.Id).Select(l => new SaleReturnLineDto(l.SaleInvoiceLine.ProductName,
                    l.SaleInvoiceLine.UnitName ?? l.SaleInvoiceLine.Product.Unit.Name, l.Quantity, l.LineTotal, l.Condition)).ToList(),
                db.Users.Where(u => u.Id == r.CreatedById).Select(u => u.FullName).FirstOrDefault(),
                db.Users.Where(u => u.Id == r.VoidedById).Select(u => u.FullName).FirstOrDefault())).ToListAsync(ct);
        var returns = allReturns.Where(r => r.VoidedAt is null).ToList();
        var returnedCost = await db.SaleReturns.Where(r => r.SaleInvoiceId == id).SumAsync(r => (decimal?)r.Lines
            .Where(l => l.Condition == ReturnCondition.Sellable).Sum(l => l.Quantity * l.UnitCost), ct) ?? 0;

        var pendingTransfers = await db.IncomingTransfers.AsNoTracking().Where(t => t.SaleInvoiceId == id).OrderBy(t => t.Id)
            .Select(t => new SalePendingTransferDto(t.Id, t.Number, t.Amount, t.FinancialAccount.Name, t.ReferenceNo, t.Status, t.FinancialAccountId)).ToListAsync(ct);

        var showCost = CanSeeCost;
        var returnedTotal = returns.Sum(r => r.Total);
        // Owed on this invoice: total − paid at the till − collected later − goods returned against the customer's balance.
        var remaining = invoice.Status == SaleStatus.Voided ? 0
            : Math.Max(0, invoice.Total - invoice.PaidAmount - invoice.CollectedAmount - returns.Where(r => r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => r.Total));
        // The customer holds credit while this invoice is owed (e.g. it was sold before their old balance could pay it).
        var creditAvailable = 0m;
        if (remaining > 0.004m && !s.IsWalkIn)
        {
            var balance = await db.Customers.Where(c => c.Id == invoice.CustomerId).Select(c => c.Balance).FirstAsync(ct);
            // Their credit not yet on any invoice: what all their invoices show owed less what they owe (one customer may have
            // several open invoices), and never more than their unused old credit and receipts.
            var unreflected = await UnpaidOnInvoicesAsync(invoice.CustomerId, ct) - balance;
            if (unreflected > 0.004m)
                creditAvailable = Math.Min(Math.Min(remaining, unreflected), await vouchers.FreeCreditAsync(invoice.CustomerId, ct));
        }
        var netCost = CostMath.RoundMoney(invoice.TotalCost - returnedCost);
        decimal? cost = showCost ? netCost : null;
        decimal? profit = CanSeeProfit && invoice.Status != SaleStatus.Voided ? CostMath.RoundMoney(invoice.Total - returnedTotal - netCost) : null;

        return new SaleDetailDto(invoice.Id, invoice.Number, invoice.Date, invoice.Status, invoice.PriceTier,
            invoice.CustomerId, invoice.CustomerName, invoice.CustomerPhone, s.IsWalkIn,
            invoice.GrossTotal, invoice.LineDiscountTotal, invoice.InvoiceDiscount, invoice.Total, invoice.PaidAmount + invoice.CollectedAmount, remaining,
            returnedTotal, cost, profit, s.Salesperson ?? "", invoice.Notes, invoice.VoidedAt, invoice.VoidReason,
            s.Lines.Select(l => new SaleLineDto(l.Id, l.ProductId, l.Sku, l.ProductName, l.Unit, l.Quantity, l.UnitPrice, l.LineDiscount,
                l.LineTotal, l.NetTotal, l.ReturnedQuantity, showCost ? l.UnitCost : null, l.PriceOverridden, l.UnitFactor, l.ProductUnitId)).ToList(),
            s.Payments, allReturns, pendingTransfers, invoice.SoldOffline, invoice.ReviewNote, invoice.ReviewedAt, s.Reviewer, invoice.RestoredAt,
            CostMath.RoundMoney(creditAvailable));
    }

    /// <summary>
    /// What a customer's invoices (not voided) show owed: total − paid − collected − goods returned against their balance, of those
    /// still owed. An invoice returned for more than was owed on it shows nothing owed; what its return left over is credit.
    /// </summary>
    private async Task<decimal> UnpaidOnInvoicesAsync(int customerId, CancellationToken ct) =>
        await db.SaleInvoices.Where(s => s.CustomerId == customerId && s.Status != SaleStatus.Voided)
            .Select(s => s.Total - s.PaidAmount - s.CollectedAmount
                - (db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0))
            .Where(open => open > 0)
            .SumAsync(open => (decimal?)open, ct) ?? 0;

    public async Task<SaleDetailDto> ApplyCustomerCreditAsync(int id, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.AsNoTracking().Where(s => s.Id == id)
            .Select(s => new { s.Id, s.Number, s.CustomerId, s.Status, s.SalespersonId, s.Customer.IsWalkIn }).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (!CanSeeAll && invoice.SalespersonId != currentUser.UserId) throw new NotFoundException("الفاتورة غير موجودة");
        if (invoice.Status == SaleStatus.Voided || invoice.IsWalkIn) throw new BusinessRuleException("لا يوجد رصيد للعميل لسداد هذه الفاتورة");
        // The customer's row lock serializes this with their other credit uses (a sale, a collection).
        await db.LockRowAsync("Customers", invoice.CustomerId, ct);
        var available = (await GetAsync(id, ct)).CreditAvailable;
        if (available <= 0.004m) throw new BusinessRuleException("لا يوجد رصيد للعميل لسداد هذه الفاتورة");
        await vouchers.ApplyCreditAsync(invoice.CustomerId, id, available, available, ct);
        audit.Log("Sale.ApplyCredit", "SaleInvoice", id.ToString(), null, new { invoice.Number, Amount = available });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, CancellationToken.None);
    }

    public async Task<SaleDetailDto> MarkReviewedAsync(int id, CancellationToken ct = default)
    {
        var invoice = await db.SaleInvoices.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (invoice.ReviewNote is null) throw new BusinessRuleException("الفاتورة لا تحتاج مراجعة");
        if (invoice.ReviewedAt is null)
        {
            invoice.ReviewedAt = clock.UtcNow;
            invoice.ReviewedById = currentUser.UserId;
            audit.Log("Sale.Reviewed", "SaleInvoice", id.ToString(), null, new { invoice.Number });
            await db.SaveChangesAsync(ct);
        }
        return await GetAsync(id, ct);
    }

    public async Task<OfflineDataDto> OfflineDataAsync(CancellationToken ct = default)
    {
        var cursor = await CursorAsync(ct); // read first: anything after it comes with the next changes
        var products = await OfflineProductsAsync(db.Products.Where(p => !p.IsArchived), ct);
        var customers = await db.Customers.AsNoTracking().Where(c => c.IsActive && !c.IsWalkIn).OrderBy(c => c.Name)
            .Select(c => new OfflineCustomerDto(c.Id, c.Code, c.Name, c.Phone, c.NormalizedName, c.Balance)).ToListAsync(ct);
        return new OfflineDataDto(cursor.At, (await settings.GetAsync(ct)).OfflineSaleMaxHours, products, customers, cursor);
    }

    public async Task<OfflineChangesDto> OfflineChangesAsync(long movementId, long ledgerEntryId, DateTime at, CancellationToken ct = default)
    {
        var cursor = await CursorAsync(ct);
        // A little overlap: a transaction that started earlier may commit after the last read. It is limited to rows of the last
        // minute, so an idle store gets an empty answer instead of the same last 100 rows every few seconds (measured: 32 KB each time).
        var fromMovement = movementId - 100;
        var fromEntry = ledgerEntryId - 100;
        var since = at.ToUniversalTime().AddMinutes(-1);

        var productIds = await db.StockMovements.Where(m => m.Id > movementId || (m.Id > fromMovement && m.OccurredAt >= since)).Select(m => m.ProductId)
            .Union(db.Products.Where(p => p.CreatedAt >= since || p.UpdatedAt >= since).Select(p => p.Id))
            .Distinct().ToListAsync(ct);
        var changed = await db.Products.Where(p => productIds.Contains(p.Id)).Select(p => new { p.Id, p.IsArchived }).ToListAsync(ct);
        var live = changed.Where(p => !p.IsArchived).Select(p => p.Id).ToList();
        var products = await OfflineProductsAsync(db.Products.Where(p => live.Contains(p.Id)), ct);

        var customerIds = await db.CustomerLedgerEntries.Where(e => e.Id > ledgerEntryId || (e.Id > fromEntry && e.Date >= since)).Select(e => e.CustomerId)
            .Union(db.Customers.Where(c => c.CreatedAt >= since || c.UpdatedAt >= since).Select(c => c.Id))
            .Distinct().ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id) && !c.IsWalkIn)
            .Select(c => new { Dto = new OfflineCustomerDto(c.Id, c.Code, c.Name, c.Phone, c.NormalizedName, c.Balance), c.IsActive }).ToListAsync(ct);

        return new OfflineChangesDto(cursor.At, (await settings.GetAsync(ct)).OfflineSaleMaxHours, cursor,
            products, changed.Where(p => p.IsArchived).Select(p => p.Id).ToList(),
            customers.Where(c => c.IsActive).Select(c => c.Dto).ToList(), customers.Where(c => !c.IsActive).Select(c => c.Dto.Id).ToList());
    }

    private async Task<OfflineCursor> CursorAsync(CancellationToken ct) => new(
        await db.StockMovements.MaxAsync(m => (long?)m.Id, ct) ?? 0,
        await db.CustomerLedgerEntries.MaxAsync(e => (long?)e.Id, ct) ?? 0,
        clock.UtcNow);

    private async Task<List<OfflineProductDto>> OfflineProductsAsync(IQueryable<Product> query, CancellationToken ct)
    {
        var showCost = currentUser.HasPermission(Permissions.ProductsViewCost);
        var products = await query.AsNoTracking()
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new
            {
                p.Id, p.Sku, p.Barcode, p.Name, p.Size, p.Color, p.Model, p.NormalizedName, Unit = p.Unit.Name, p.ImageFileId,
                Quantity = p.StockBalances.Sum(b => (decimal?)b.Quantity) ?? 0,
                p.RetailPrice, p.WholesalePrice, p.MinSalePrice, p.AverageCost,
                Units = p.Units.OrderBy(u => u.Factor)
                    .Select(u => new Catalog.ProductUnitDto(u.Id, u.UnitId, u.Unit.Name, u.Factor, u.RetailPrice, u.WholesalePrice, u.MinSalePrice)).ToList(),
            }).ToListAsync(ct);
        return products.Select(p => new OfflineProductDto(p.Id, p.Sku, p.Barcode, Product.BuildDisplayName(p.Name, p.Size, p.Color, p.Model),
            p.NormalizedName, p.Unit, p.ImageFileId, p.Quantity, p.RetailPrice, p.WholesalePrice, p.MinSalePrice,
            showCost ? p.AverageCost : null, p.Units, p.AverageCost <= 0)).ToList();
    }

    // ------------------------------------------------------------------ returns

    public async Task<SaleDetailDto> ReturnAsync(int id, SaleReturnRequest request, CancellationToken ct = default)
    {
        if (await idempotency.FindAsync(request.IdempotencyKey, ReturnOperation, ct) is not null) return await GetAsync(id, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.Include(s => s.Lines).Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (invoice.Status is SaleStatus.Voided or SaleStatus.Returned) throw new BusinessRuleException("لا توجد كميات قابلة للإرجاع في هذه الفاتورة");
        if (invoice.Customer.IsWalkIn && request.Settlement != ReturnSettlement.Refund)
            throw new BusinessRuleException("فاتورة «زبون نقدي» تُسترد نقدًا فقط");
        if (request.Settlement == ReturnSettlement.Refund
            && !await db.FinancialAccounts.AnyAsync(a => a.Id == request.RefundAccountId && a.IsActive, ct))
            throw new ValidationFailedException("refundAccountId", "الحساب المختار غير موجود أو معطّل");

        var now = DayOf(request.Date, invoice.Date, "المرتجع");
        var ret = new SaleReturn
        {
            Number = await numbers.NextAsync(DocumentType.SaleReturn, ct),
            SaleInvoiceId = invoice.Id,
            CustomerId = invoice.CustomerId,
            Date = now,
            Settlement = request.Settlement,
            RefundAccountId = request.Settlement == ReturnSettlement.Refund ? request.RefundAccountId : null,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
        };

        await QuantityRules.EnsureAsync(db, request.Lines.Select(r => invoice.Lines.FirstOrDefault(l => l.Id == r.SaleInvoiceLineId) is { } l
            ? (l.ProductId, l.ProductUnitId, r.Quantity) : (0, (int?)null, 0m)), ct);
        foreach (var group in request.Lines.GroupBy(l => (l.SaleInvoiceLineId, l.Condition)))
        {
            var line = invoice.Lines.FirstOrDefault(l => l.Id == group.Key.SaleInvoiceLineId)
                ?? throw new ValidationFailedException("lines", "أحد البنود لا ينتمي لهذه الفاتورة");
            var quantity = group.Sum(g => g.Quantity);
            var returnable = line.Quantity - line.ReturnedQuantity;
            if (quantity > returnable)
                throw new BusinessRuleException($"الكمية المرتجعة من «{line.ProductName}» أكبر من المتبقي ({returnable:0.###})");

            line.ReturnedQuantity += quantity;
            // The last units returned take whatever net value remains, so a fully returned line reverses exactly.
            var value = line.ReturnedQuantity == line.Quantity
                ? line.NetTotal - CostMath.RoundMoney((line.Quantity - quantity) * line.NetTotal / line.Quantity)
                : CostMath.RoundMoney(quantity * line.NetTotal / line.Quantity);
            ret.Lines.Add(new SaleReturnLine
            {
                SaleInvoiceLineId = line.Id, ProductId = line.ProductId, Quantity = quantity, Condition = group.Key.Condition,
                LineTotal = value, UnitCost = line.UnitCost,
            });
        }
        if (ret.Lines.Count == 0) throw new ValidationFailedException("lines", "حدد المنتجات والكميات المرتجعة");

        ret.Total = ret.Lines.Sum(l => l.LineTotal);
        ret.TotalCost = ret.Lines.Sum(l => l.Quantity * l.UnitCost);
        // Cash back: never more than was paid on this invoice (at the till and collected since), less what was already refunded.
        // The part never paid comes off the customer's debt instead («خصم من الدين»).
        if (request.Settlement == ReturnSettlement.Refund)
        {
            var refunded = await db.SaleReturns.Where(r => r.SaleInvoiceId == invoice.Id && r.Settlement == ReturnSettlement.Refund)
                .SumAsync(r => (decimal?)r.Total, ct) ?? 0;
            var refundable = invoice.PaidAmount + invoice.CollectedAmount - refunded;
            if (ret.Total > refundable + 0.004m)
                throw new BusinessRuleException(refundable <= 0.004m
                    ? $"لم يُدفع شيء على هذه الفاتورة يمكن إعادته ({ret.Total:0.00} ₪ مرتجع): اختر «خصم من دين العميل»"
                    : $"المدفوع على الفاتورة {refundable:0.00} ₪ فقط والمرتجع {ret.Total:0.00} ₪: اختر «خصم من دين العميل»، "
                      + "ثم أعد للعميل ما يبقى له من صفحته («إعادة رصيد»)");
        }
        invoice.Status = invoice.Lines.All(l => l.ReturnedQuantity == l.Quantity) ? SaleStatus.Returned : SaleStatus.PartiallyReturned;
        db.SaleReturns.Add(ret);
        await db.SaveChangesAsync(ct);

        // Sellable goods go back on the shelf at the cost they left with; damaged ones stay out (their cost is a loss).
        foreach (var line in ret.Lines.Where(l => l.Condition == ReturnCondition.Sellable).OrderBy(l => l.ProductId))
        {
            var factor = invoice.Lines.First(l => l.Id == line.SaleInvoiceLineId).UnitFactor;
            await inventory.ReceiveAsync(new StockEntry(line.ProductId, invoice.WarehouseId, line.Quantity * factor, StockMovementType.SaleReturn,
                "SaleReturn", ret.Id, ret.Number, $"مرتجع من {invoice.Number}", now), line.UnitCost / factor, ct);
        }

        var source = new LedgerSource("SaleReturn", ret.Id, ret.Number, $"مرتجع من الفاتورة {invoice.Number}");
        if (ret.Total > 0)
        {
            if (!invoice.Customer.IsWalkIn)
                await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Return, 0, ret.Total, source, now, ct);
            if (request.Settlement == ReturnSettlement.Refund)
            {
                await accounts.PostAsync(request.RefundAccountId!.Value, MoneyDirection.Out, ret.Total, AccountTransactionCategory.SaleRefund, source, now, ct);
                if (!invoice.Customer.IsWalkIn)
                    await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Refund, ret.Total, 0, source with { Description = "إعادة المبلغ للعميل" }, now, ct);
            }
            // Returned more than was owed on this invoice: the rest is the customer's credit, and pays their other open invoices.
            else if (!invoice.Customer.IsWalkIn)
                await vouchers.SpendReturnCreditAsync(invoice.CustomerId, invoice.Id, ct);
        }

        idempotency.Record(request.IdempotencyKey, ReturnOperation, "SaleReturn", ret.Id.ToString());
        audit.Log("Sale.Return", "SaleInvoice", id.ToString(), null, new { ret.Number, ret.Total, request.Settlement });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ void

    public Task<SaleDetailDto> VoidAsync(int id, VoidRequest request, CancellationToken ct = default) => VoidCoreAsync(id, request, notify: true, ct);

    /// <summary>Voids the invoice; <paramref name="notify"/> is false when an edit replaces it (the edit sends one notification).</summary>
    private async Task<SaleDetailDto> VoidCoreAsync(int id, VoidRequest request, bool notify, CancellationToken ct)
    {
        await using var tx = await TxScope.BeginAsync(db, ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.Include(s => s.Lines).Include(s => s.Payments).Include(s => s.Customer)
            .FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (invoice.Status == SaleStatus.Voided) throw new BusinessRuleException("الفاتورة ملغاة من قبل");
        if (invoice.Lines.Any(l => l.ReturnedQuantity > 0))
            throw new BusinessRuleException("لا يمكن إلغاء فاتورة عليها مرتجعات؛ أرجِع باقي الكميات بدلًا من الإلغاء");

        var now = DayOf(request.Date, invoice.RestoredAt ?? invoice.Date, "الإلغاء");
        var reason = request.Reason.Trim();
        var source = new LedgerSource("SaleInvoice", invoice.Id, invoice.Number, $"إلغاء الفاتورة: {reason}");
        // A restored invoice's money came in again under «SaleRestore»: its reversal pairs with that, not with the first payment
        // (already reversed), so reports that leave out a document and its reversal stay right.
        var moneySource = invoice.RestoredAt is null ? source : source with { SourceType = RestoreSource };

        foreach (var line in invoice.Lines.OrderBy(l => l.ProductId))
            await inventory.ReceiveAsync(new StockEntry(line.ProductId, invoice.WarehouseId, line.Quantity * line.UnitFactor, StockMovementType.SaleVoid,
                "SaleInvoice", invoice.Id, invoice.Number, "إلغاء فاتورة بيع", now), line.UnitCost / line.UnitFactor, ct);

        // The money must still be in the account it was paid into: an account never goes below zero.
        foreach (var payment in invoice.Payments)
            await accounts.PostAsync(payment.FinancialAccountId, MoneyDirection.Out, payment.Amount, AccountTransactionCategory.Reversal, moneySource, now, ct, requireFunds: true);

        if (!invoice.Customer.IsWalkIn && invoice.Total > 0)
        {
            await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Reversal, 0, invoice.Total, source, now, ct);
            if (invoice.PaidAmount > 0) await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Reversal, invoice.PaidAmount, 0, source, now, ct);
        }

        // Transfers still waiting for verification die with the invoice.
        foreach (var transfer in await db.IncomingTransfers.Where(t => t.SaleInvoiceId == invoice.Id && t.Status == Domain.Finance.TransferStatus.Pending).ToListAsync(ct))
        {
            transfer.Status = Domain.Finance.TransferStatus.Rejected;
            transfer.RejectReason = VoidedTransferReason(invoice.Number);
            transfer.ReviewedAt = now;
            transfer.ReviewedById = currentUser.UserId;
        }

        invoice.Status = SaleStatus.Voided;
        // Money collected later against this invoice stays with the customer as credit: it no longer pays anything.
        await db.ReceiptAllocations.Where(a => a.SaleInvoiceId == id).ExecuteDeleteAsync(ct);
        await db.OpeningCreditAllocations.Where(a => a.SaleInvoiceId == id).ExecuteDeleteAsync(ct);
        await db.ReturnCreditAllocations.Where(a => a.SaleInvoiceId == id).ExecuteDeleteAsync(ct);
        await db.OffsetAllocations.Where(a => a.SaleInvoiceId == id).ExecuteDeleteAsync(ct);
        invoice.CollectedAmount = 0;
        invoice.VoidedAt = now;
        invoice.VoidedById = currentUser.UserId;
        invoice.VoidReason = reason;
        audit.Log("Sale.Void", "SaleInvoice", id.ToString(), null, new { invoice.Number, invoice.Total }, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (notify)
            push.Notify(PushTopics.Sales, new PushMessage($"إلغاء الفاتورة {invoice.Number}", $"{PushMessage.Money(invoice.Total)} — {reason}", $"/sales/{id}"),
                Permissions.SalesViewAll);
        return await GetAsync(id, ct);
    }

    private const string RestoreSource = "SaleRestore";
    private static string VoidedTransferReason(string number) => "إلغاء الفاتورة " + number;

    /// <summary>
    /// The moment to record for a void or a return dated <paramref name="day"/>: now when it is today (or not given);
    /// an earlier day is recorded at its end, and never before <paramref name="notBefore"/> (the invoice).
    /// </summary>
    private DateTime DayOf(DateOnly? day, DateTime notBefore, string what)
    {
        var today = clock.LocalToday;
        if (day is null || day == today) return clock.UtcNow;
        if (day > today) throw new ValidationFailedException("date", $"لا يمكن أن يكون تاريخ {what} بعد اليوم");
        var first = DateOnly.FromDateTime(clock.ToLocal(notBefore));
        if (day < first) throw new ValidationFailedException("date", $"لا يمكن أن يكون تاريخ {what} قبل تاريخ الفاتورة ({first:yyyy-MM-dd})");
        var endOfDay = clock.LocalDaysToUtcRange(day.Value, day.Value).EndUtc.AddSeconds(-1);
        return endOfDay > notBefore ? endOfDay : notBefore.AddSeconds(1);
    }

    // ------------------------------------------------------------------ restore a voided invoice

    public async Task<SaleDetailDto> RestoreAsync(int id, VoidRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.Include(s => s.Lines).Include(s => s.Payments).Include(s => s.Customer)
            .FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (invoice.Status != SaleStatus.Voided) throw new BusinessRuleException("الفاتورة غير ملغاة");
        // Once: a second restore could not be told apart from the first in the account's entries.
        if (invoice.RestoredAt is not null) throw new BusinessRuleException("هذه الفاتورة استُعيدت مرة من قبل؛ لا يمكن استعادتها مرة ثانية. أنشئ فاتورة جديدة");
        if (!invoice.Customer.IsActive) throw new BusinessRuleException($"العميل «{invoice.Customer.Name}» غير فعّال؛ فعّله أولًا");

        var now = clock.UtcNow;
        var reason = request.Reason.Trim();
        var source = new LedgerSource(RestoreSource, invoice.Id, invoice.Number, $"استعادة الفاتورة: {reason}");

        // The goods leave again, at today's average cost (the invoice's cost and profit follow it).
        foreach (var line in invoice.Lines.OrderBy(l => l.ProductId))
        {
            var posting = await inventory.IssueAsync(new StockEntry(line.ProductId, invoice.WarehouseId, line.Quantity * line.UnitFactor, StockMovementType.SaleRestore,
                RestoreSource, invoice.Id, invoice.Number, "استعادة فاتورة بيع ملغاة"), ct: ct);
            line.UnitCost = posting.UnitCost * line.UnitFactor;
        }
        invoice.TotalCost = invoice.Lines.Sum(l => l.Quantity * l.UnitCost);

        // The money comes back to the accounts it was paid into, as at the sale.
        foreach (var payment in invoice.Payments)
            await accounts.PostAsync(payment.FinancialAccountId, MoneyDirection.In, payment.Amount, AccountTransactionCategory.SaleReceipt, source, now, ct);
        if (!invoice.Customer.IsWalkIn && invoice.Total > 0)
        {
            await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Sale, invoice.Total, 0, source, now, ct);
            if (invoice.PaidAmount > 0)
                await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Payment, 0, invoice.PaidAmount, source with { Description = "مدفوع عند البيع" }, now, ct);
        }

        // Transfers the void turned down wait for verification again.
        var turnedDown = VoidedTransferReason(invoice.Number);
        foreach (var transfer in await db.IncomingTransfers.Where(t => t.SaleInvoiceId == invoice.Id && t.Status == Domain.Finance.TransferStatus.Rejected
                     && t.RejectReason == turnedDown).ToListAsync(ct))
        {
            transfer.Status = Domain.Finance.TransferStatus.Pending;
            transfer.RejectReason = null;
            transfer.ReviewedAt = null;
            transfer.ReviewedById = null;
        }

        var voidedReason = invoice.VoidReason;
        invoice.Status = SaleStatus.Posted;
        invoice.VoidedAt = null;
        invoice.VoidedById = null;
        invoice.VoidReason = null;
        invoice.RestoredAt = now;
        invoice.RestoredById = currentUser.UserId;
        audit.Log("Sale.Restore", "SaleInvoice", id.ToString(), new { VoidReason = voidedReason }, new { invoice.Number, invoice.Total }, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        push.Notify(PushTopics.Sales, new PushMessage($"استعادة الفاتورة {invoice.Number}", $"{PushMessage.Money(invoice.Total)} — {reason}", $"/sales/{id}"),
            Permissions.SalesViewAll);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ cancel a return

    public async Task<SaleDetailDto> VoidReturnAsync(int id, int returnId, VoidRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.Include(s => s.Lines).Include(s => s.Customer)
            .FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("الفاتورة غير موجودة");
        var ret = await db.SaleReturns.IgnoreQueryFilters().Include(r => r.Lines)
            .FirstOrDefaultAsync(r => r.Id == returnId && r.SaleInvoiceId == id, ct) ?? throw new NotFoundException("المرتجع غير موجود");
        if (ret.VoidedAt is not null) throw new BusinessRuleException("هذا المرتجع ملغى من قبل");

        var now = clock.UtcNow;
        var reason = request.Reason.Trim();
        var source = new LedgerSource("SaleReturn", ret.Id, ret.Number, $"إلغاء المرتجع {ret.Number}: {reason}");

        // The goods it put back on the shelf leave again, at the cost they came back with. Damaged ones never came back.
        foreach (var line in ret.Lines.Where(l => l.Condition == ReturnCondition.Sellable).OrderBy(l => l.ProductId))
        {
            var factor = invoice.Lines.First(l => l.Id == line.SaleInvoiceLineId).UnitFactor;
            await inventory.IssueAsync(new StockEntry(line.ProductId, invoice.WarehouseId, line.Quantity * factor, StockMovementType.SaleReturnVoid,
                "SaleReturn", ret.Id, ret.Number, $"إلغاء مرتجع من {invoice.Number}"), line.UnitCost / factor, ct);
        }

        if (ret.Total > 0)
        {
            if (!invoice.Customer.IsWalkIn)
                await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Reversal, ret.Total, 0, source, now, ct);
            if (ret.Settlement == ReturnSettlement.Refund)
            {
                // The refund comes back to the account it was paid from (paired with it, so reports leave both out).
                await accounts.PostAsync(ret.RefundAccountId!.Value, MoneyDirection.In, ret.Total, AccountTransactionCategory.Reversal, source, now, ct);
                if (!invoice.Customer.IsWalkIn)
                    await customers.PostAsync(invoice.CustomerId, CustomerEntryType.Reversal, 0, ret.Total, source with { Description = "إلغاء إعادة المبلغ للعميل" }, now, ct);
            }
            // What the other returns of this invoice still leave over keeps paying; the rest stops (the latest invoices paid first).
            else
            {
                var stillReturned = await db.SaleReturns.Where(r => r.SaleInvoiceId == id && r.Id != ret.Id && r.Settlement == ReturnSettlement.ReduceBalance)
                    .SumAsync(r => (decimal?)r.Total, ct) ?? 0;
                await vouchers.ReleaseReturnCreditAsync(id, stillReturned - (invoice.Total - invoice.PaidAmount - invoice.CollectedAmount), ct);
            }
        }

        foreach (var line in ret.Lines)
            invoice.Lines.First(l => l.Id == line.SaleInvoiceLineId).ReturnedQuantity -= line.Quantity;
        invoice.Status = invoice.Lines.All(l => l.ReturnedQuantity == l.Quantity) ? SaleStatus.Returned
            : invoice.Lines.Any(l => l.ReturnedQuantity > 0) ? SaleStatus.PartiallyReturned : SaleStatus.Posted;

        ret.VoidedAt = now;
        ret.VoidedById = currentUser.UserId;
        ret.VoidReason = reason;
        audit.Log("Sale.ReturnVoid", "SaleInvoice", id.ToString(), null, new { ret.Number, ret.Total, ret.Settlement }, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ edit

    /// <summary>
    /// Edits a sale: in one transaction the invoice is voided (goods back, money back out of the accounts it went into, the
    /// customer's debt off) and a new invoice is made from <paramref name="request"/> under every rule of a new sale (stock,
    /// prices, discounts, payments). Either both happen or neither. The new one keeps the old one's salesperson, and its day
    /// unless the request gives another: then the old one is undone on the day it was recorded, so each day's totals are right.
    /// </summary>
    public async Task<SaleDetailDto> ReplaceAsync(int id, CreateSaleRequest request, CancellationToken ct = default)
    {
        if (await idempotency.FindAsync(request.IdempotencyKey, CreateOperation, ct) is { } done)
            return await GetAsync(int.Parse(done.ResultId!), ct);
        if (request.SoldOfflineAt is not null) throw new BusinessRuleException("تعديل الفاتورة يحتاج اتصالًا بالإنترنت");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var original = await db.SaleInvoices.AsNoTracking().Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (!CanSeeAll && original.SalespersonId != currentUser.UserId) throw new NotFoundException("الفاتورة غير موجودة");
        if (original.Status == SaleStatus.Voided) throw new BusinessRuleException("الفاتورة ملغاة؛ لا تُعدَّل");
        if (original.Lines.Any(l => l.ReturnedQuantity > 0))
            throw new BusinessRuleException("على الفاتورة مرتجع؛ ألغِ المرتجع أولًا ثم عدّلها");
        if (original.CollectedAmount > 0)
            throw new BusinessRuleException("دُفع على هذه الفاتورة بعد البيع (سند قبض أو حوالة)؛ لا تُعدَّل. ألغِها وأنشئ فاتورة جديدة إن لزم");

        DateOnly? undoneOn = null;
        if (request.Date is { } newDay && newDay != DateOnly.FromDateTime(clock.ToLocal(original.Date)))
        {
            // The day its goods and money were recorded: the invoice's own, or later if it came from an edit or was restored.
            var recorded = await db.StockMovements.Where(m => m.SourceType == "SaleInvoice" && m.SourceId == id && m.Quantity < 0)
                .MaxAsync(m => (DateTime?)m.OccurredAt, ct) ?? original.Date;
            undoneOn = DateOnly.FromDateTime(clock.ToLocal(new[] { recorded, original.RestoredAt ?? original.Date }.Max()));
        }
        await VoidCoreAsync(id, new VoidRequest("تعديل الفاتورة", undoneOn), notify: false, ct);
        var created = await CreateCoreAsync(request, original, ct);

        var old = await db.SaleInvoices.FirstAsync(s => s.Id == id, ct);
        old.VoidReason = $"تعديل الفاتورة — بدلها {created.Number}";
        // Its costs (delivery, packaging…) belong to the sale, which is now the new invoice.
        await db.Expenses.Where(e => e.SaleInvoiceId == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.SaleInvoiceId, created.Id), ct);
        audit.Log("Sale.Edit", "SaleInvoice", created.Id.ToString(), new { original.Number, original.Total, original.Date }, new { created.Number, created.Total, created.Date });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(created.Id, CancellationToken.None);
    }

    /// <summary>What does not touch money or stock: notes; a walk-in's name and phone; or the walk-in invoice given to a registered customer.</summary>
    public async Task<SaleDetailDto> UpdateDetailsAsync(int id, UpdateSaleDetailsRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("SaleInvoices", id, ct);
        var invoice = await db.SaleInvoices.Include(s => s.Lines).Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new NotFoundException("الفاتورة غير موجودة");
        if (!CanSeeAll && invoice.SalespersonId != currentUser.UserId) throw new NotFoundException("الفاتورة غير موجودة");
        var before = new { invoice.Notes, invoice.CustomerId, invoice.CustomerName, invoice.CustomerPhone };

        invoice.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (invoice.Customer.IsWalkIn)
        {
            if (request.CustomerId is { } customerId)
            {
                // Paid in full at the till (a walk-in owes nothing): the sale and its payment go on the customer's statement,
                // their balance does not move.
                if (invoice.Status == SaleStatus.Voided) throw new BusinessRuleException("الفاتورة ملغاة");
                if (invoice.Lines.Any(l => l.ReturnedQuantity > 0)) throw new BusinessRuleException("على الفاتورة مرتجع؛ لا تُربط بعميل");
                var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && !c.IsWalkIn && c.IsActive, ct)
                    ?? throw new ValidationFailedException("customerId", "العميل غير موجود أو غير فعّال");
                var source = new LedgerSource("SaleInvoice", invoice.Id, invoice.Number, $"فاتورة بيع — ربط بالعميل (كانت زبون نقدي)");
                var now = clock.UtcNow;
                if (invoice.Total > 0) await customers.PostAsync(customer.Id, CustomerEntryType.Sale, invoice.Total, 0, source, now, ct);
                if (invoice.PaidAmount > 0) await customers.PostAsync(customer.Id, CustomerEntryType.Payment, 0, invoice.PaidAmount, source with { Description = "مدفوع عند البيع" }, now, ct);
                invoice.CustomerId = customer.Id;
                invoice.CustomerName = customer.Name;
                invoice.CustomerPhone = customer.Phone;
            }
            else
            {
                invoice.CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? invoice.Customer.Name : request.CustomerName.Trim();
                invoice.CustomerPhone = string.IsNullOrWhiteSpace(request.CustomerPhone) ? null : request.CustomerPhone.Trim();
            }
        }
        audit.Log("Sale.UpdateDetails", "SaleInvoice", id.ToString(), before,
            new { invoice.Notes, invoice.CustomerId, invoice.CustomerName, invoice.CustomerPhone });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ summary

    public async Task<SalesSummaryDto> SummaryAsync(DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var start = from ?? clock.LocalToday;
        var end = to ?? start;
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(start, end);
        var ownOnly = !CanSeeAll;
        var me = currentUser.UserId;

        var sales = db.SaleInvoices.AsNoTracking().Where(s => s.Date >= startUtc && s.Date < endUtc && s.Status != SaleStatus.Voided);
        if (ownOnly) sales = sales.Where(s => s.SalespersonId == me);
        var totals = await sales.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(),
            Gross = g.Sum(s => s.GrossTotal),
            Discounts = g.Sum(s => s.LineDiscountTotal + s.InvoiceDiscount),
            Net = g.Sum(s => s.Total),
            Cost = g.Sum(s => s.TotalCost),
            // Collected later (a confirmed transfer, a receipt) settles the debt too.
            Paid = g.Sum(s => s.PaidAmount + s.CollectedAmount),
        }).FirstOrDefaultAsync(ct);

        // Returns are counted on the day they happen, whatever the date of the original invoice.
        var returns = db.SaleReturns.AsNoTracking().Where(r => r.Date >= startUtc && r.Date < endUtc);
        if (ownOnly) returns = returns.Where(r => r.SaleInvoice.SalespersonId == me);
        var returnTotals = await returns.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Sum(r => r.Total),
            Cost = g.Sum(r => r.Lines.Where(l => l.Condition == ReturnCondition.Sellable).Sum(l => l.Quantity * l.UnitCost)),
        }).FirstOrDefaultAsync(ct);

        // Shared with the card's details, so they always add up to it.
        var received = SalesMoneyDetails.Received(db, startUtc, endUtc, ownOnly, me);
        var sums = await received.GroupBy(t => t.FinancialAccountId)
            .Select(g => new { AccountId = g.Key, Amount = g.Sum(t => t.Direction == MoneyDirection.In ? t.Amount : -t.Amount) }).ToListAsync(ct);
        sums = sums.Where(s => s.Amount != 0).ToList();
        var sumIds = sums.Select(s => s.AccountId).ToList();
        var names = await db.FinancialAccounts.AsNoTracking().Where(a => sumIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var byAccount = sums.Select(s => new AccountAmountDto(s.AccountId, names[s.AccountId], s.Amount)).OrderByDescending(a => a.Amount).ToList();

        var gross = totals?.Gross ?? 0;
        var discounts = totals?.Discounts ?? 0;
        var returnsTotal = returnTotals?.Total ?? 0;
        var netSales = gross - discounts - returnsTotal;
        var cost = CostMath.RoundMoney((totals?.Cost ?? 0) - (returnTotals?.Cost ?? 0));

        return new SalesSummaryDto(start, end, ownOnly, totals?.Count ?? 0, gross, discounts, returnsTotal, netSales,
            CanSeeCost ? cost : null, CanSeeProfit ? CostMath.RoundMoney(netSales - cost) : null,
            byAccount.Sum(a => a.Amount), (totals?.Net ?? 0) - (totals?.Paid ?? 0), byAccount);
    }
}
