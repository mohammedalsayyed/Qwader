using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Application.Customers;
using Qwader.Application.Ledgers;
using Qwader.Domain.Administration;
using Qwader.Domain.Finance;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Application.Finance;

public sealed record PartyOffsetDto(int Id, string Number, DateTime Date, decimal Amount, string? Notes, VoucherStatus Status,
    string? CreatedByName, DateTime? VoidedAt, string? VoidReason, string? VoidedByName);

/// <summary>A record of the other kind that may be the same person (same phone or same name). Linked: already linked to someone.</summary>
public sealed record PartyCandidateDto(int Id, string Code, string Name, string? Phone, decimal Balance, bool Linked = false);

/// <summary>
/// A customer and a supplier who are the same person. Balances in their own direction: the customer's debt to the store
/// (negative = the store owes them), and what the store owes the supplier (negative = they owe the store). Net = supplier − customer:
/// positive, the store owes them overall. OffsetMax: what a «مقاصة» can cancel now (both owe in the usual direction).
/// </summary>
public sealed record PartyLinkDto(
    int? CustomerId, string? CustomerCode, string? CustomerName, decimal CustomerBalance,
    int? SupplierId, string? SupplierCode, string? SupplierName, decimal SupplierBalance,
    decimal Net, decimal OffsetMax, IReadOnlyList<PartyCandidateDto> Candidates, IReadOnlyList<PartyOffsetDto> Offsets);

/// <summary>Both: link the two. Only one: create the other from it (same name, phone and address) and link.</summary>
public sealed record LinkPartiesRequest(int? CustomerId, int? SupplierId);

public sealed record CreateOffsetRequest(Guid IdempotencyKey, int SupplierId, decimal Amount, DateOnly? Date = null, string? Notes = null);

public sealed class CreateOffsetRequestValidator : AbstractValidator<CreateOffsetRequest>
{
    public CreateOffsetRequestValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Decimals.Money).WithMessage(Decimals.MoneyMessage);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public interface IPartyOffsetService
{
    Task<PartyLinkDto> ForCustomerAsync(int customerId, CancellationToken ct = default);
    /// <summary>
    /// While adding a supplier (of = customers) or a customer (of = suppliers): records of the other kind that may be the same person —
    /// the same phone, or a name that is or contains what was typed. At most 3, same phone first.
    /// </summary>
    Task<IReadOnlyList<PartyCandidateDto>> MatchesAsync(bool ofCustomers, string? name, string? phone, CancellationToken ct = default);
    Task<PartyLinkDto> ForSupplierAsync(int supplierId, CancellationToken ct = default);
    Task<PartyLinkDto> LinkAsync(LinkPartiesRequest request, CancellationToken ct = default);
    Task<PartyLinkDto> UnlinkAsync(int supplierId, CancellationToken ct = default);
    Task<PartyLinkDto> CreateOffsetAsync(CreateOffsetRequest request, CancellationToken ct = default);
    Task<PartyLinkDto> VoidOffsetAsync(int id, VoidDocumentRequest request, CancellationToken ct = default);
}

/// <summary>
/// «مقاصة»: a customer who is also a supplier. What they owe the store as a customer and what the store owes them as a supplier
/// cancel out by the smaller amount: their debt goes down (paying their opening debt, then their oldest open invoices, as a
/// collection does) and what the store owes them goes down the same. No money moves: no account, not money received or paid.
/// </summary>
public sealed class PartyOffsetService(
    IAppDbContext db,
    ICustomerLedger customers,
    ISupplierLedger suppliers,
    IDocumentNumberGenerator numbers,
    IIdempotencyService idempotency,
    ICurrentUser currentUser,
    IClock clock,
    IAuditService audit) : IPartyOffsetService
{
    public async Task<PartyLinkDto> ForCustomerAsync(int customerId, CancellationToken ct = default)
    {
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct) ?? throw new NotFoundException("العميل غير موجود");
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.CustomerId == customerId, ct);
        if (supplier is not null) return await BuildAsync(customer, supplier, ct);

        // Not linked yet: suppliers who may be the same person.
        var candidates = customer.IsWalkIn ? [] : await db.Suppliers.AsNoTracking()
            .Where(s => s.CustomerId == null && ((customer.Phone != null && s.Phone == customer.Phone) || s.NormalizedName == customer.NormalizedName))
            .OrderBy(s => s.Name).Take(5).Select(s => new PartyCandidateDto(s.Id, s.Code, s.Name, s.Phone, s.Balance, false)).ToListAsync(ct);
        return new PartyLinkDto(customer.Id, customer.Code, customer.Name, customer.Balance, null, null, null, 0, -customer.Balance, 0, candidates, []);
    }

    public async Task<PartyLinkDto> ForSupplierAsync(int supplierId, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("المورد غير موجود");
        if (supplier.CustomerId is { } customerId)
            return await BuildAsync(await db.Customers.AsNoTracking().FirstAsync(c => c.Id == customerId, ct), supplier, ct);

        var linked = db.Suppliers.Where(s => s.CustomerId != null).Select(s => s.CustomerId);
        var candidates = await db.Customers.AsNoTracking()
            .Where(c => !c.IsWalkIn && !linked.Contains(c.Id) && ((supplier.Phone != null && c.Phone == supplier.Phone) || c.NormalizedName == supplier.NormalizedName))
            .OrderBy(c => c.Name).Take(5).Select(c => new PartyCandidateDto(c.Id, c.Code, c.Name, c.Phone, c.Balance, false)).ToListAsync(ct);
        return new PartyLinkDto(null, null, null, 0, supplier.Id, supplier.Code, supplier.Name, supplier.Balance, supplier.Balance, 0, candidates, []);
    }

    public async Task<IReadOnlyList<PartyCandidateDto>> MatchesAsync(bool ofCustomers, string? name, string? phone, CancellationToken ct = default)
    {
        var normalizedPhone = PhoneNumbers.Normalize(phone);
        var normalizedName = string.IsNullOrWhiteSpace(name) ? null : ArabicText.Normalize(name);
        if (normalizedPhone is { Length: < 7 }) normalizedPhone = null; // a few digits typed so far match too much
        if (normalizedName is { Length: < 3 }) normalizedName = null;
        if (normalizedPhone is null && normalizedName is null) return [];

        if (ofCustomers)
        {
            var linked = db.Suppliers.Where(s => s.CustomerId != null).Select(s => s.CustomerId);
            return (await db.Customers.AsNoTracking()
                .Where(c => !c.IsWalkIn && ((normalizedPhone != null && c.Phone == normalizedPhone) || (normalizedName != null && c.NormalizedName.Contains(normalizedName))))
                .OrderByDescending(c => normalizedPhone != null && c.Phone == normalizedPhone).ThenByDescending(c => c.NormalizedName == normalizedName).ThenBy(c => c.Name).Take(3)
                .Select(c => new PartyCandidateDto(c.Id, c.Code, c.Name, c.Phone, c.Balance, linked.Contains(c.Id))).ToListAsync(ct));
        }
        return await db.Suppliers.AsNoTracking()
            .Where(s => (normalizedPhone != null && s.Phone == normalizedPhone) || (normalizedName != null && s.NormalizedName.Contains(normalizedName)))
            .OrderByDescending(s => normalizedPhone != null && s.Phone == normalizedPhone).ThenByDescending(s => s.NormalizedName == normalizedName).ThenBy(s => s.Name).Take(3)
            .Select(s => new PartyCandidateDto(s.Id, s.Code, s.Name, s.Phone, s.Balance, s.CustomerId != null)).ToListAsync(ct);
    }

    private async Task<PartyLinkDto> BuildAsync(Customer customer, Supplier supplier, CancellationToken ct)
    {
        var users = db.Users;
        var offsets = await db.PartyOffsets.AsNoTracking().Where(o => o.CustomerId == customer.Id && o.SupplierId == supplier.Id)
            .OrderByDescending(o => o.Date).ThenByDescending(o => o.Id)
            .Select(o => new PartyOffsetDto(o.Id, o.Number, o.Date, o.Amount, o.Notes, o.Status,
                users.Where(u => u.Id == o.CreatedById).Select(u => u.FullName).FirstOrDefault(), o.VoidedAt, o.VoidReason,
                users.Where(u => u.Id == o.VoidedById).Select(u => u.FullName).FirstOrDefault()))
            .ToListAsync(ct);
        var max = Math.Max(0, Math.Min(customer.Balance, supplier.Balance));
        return new PartyLinkDto(customer.Id, customer.Code, customer.Name, customer.Balance, supplier.Id, supplier.Code, supplier.Name, supplier.Balance,
            supplier.Balance - customer.Balance, max, [], offsets);
    }

    public async Task<PartyLinkDto> LinkAsync(LinkPartiesRequest request, CancellationToken ct = default)
    {
        if (request.CustomerId is null && request.SupplierId is null) throw new ValidationFailedException("customerId", "اختر العميل أو المورد");
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        Customer? customer = null;
        Supplier? supplier = null;
        if (request.CustomerId is { } customerId)
        {
            await db.LockRowAsync("Customers", customerId, ct);
            customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, ct) ?? throw new NotFoundException("العميل غير موجود");
            if (customer.IsWalkIn) throw new BusinessRuleException("«زبون نقدي» لا يُربط بمورد");
            if (await db.Suppliers.AnyAsync(s => s.CustomerId == customerId, ct)) throw new BusinessRuleException($"«{customer.Name}» مربوط بمورد من قبل");
        }
        if (request.SupplierId is { } supplierId)
        {
            await db.LockRowAsync("Suppliers", supplierId, ct);
            supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("المورد غير موجود");
            if (supplier.CustomerId is not null) throw new BusinessRuleException($"المورد «{supplier.Name}» مربوط بعميل من قبل");
        }

        var created = false;
        if (customer is null)
        {
            // A customer from the supplier: same name, phone and address. A customer's phone is theirs alone.
            var phone = supplier!.Phone;
            if (phone is not null && await db.Customers.AnyAsync(c => c.Phone == phone, ct))
                throw new BusinessRuleException($"يوجد عميل برقم الهاتف {phone}؛ اربط المورد به بدل إنشاء عميل جديد");
            customer = new Customer
            {
                Code = await numbers.NextAsync(DocumentType.Customer, ct), Name = supplier.Name, NormalizedName = ArabicText.Normalize(supplier.Name),
                Phone = phone, Address = supplier.Address,
            };
            db.Customers.Add(customer);
            await db.SaveChangesAsync(ct);
            created = true;
        }
        else if (supplier is null)
        {
            var normalized = ArabicText.Normalize(customer.Name);
            if (await db.Suppliers.AnyAsync(s => s.NormalizedName == normalized, ct))
                throw new BusinessRuleException($"يوجد مورد بنفس الاسم «{customer.Name}»؛ اربط العميل به بدل إنشاء مورد جديد");
            supplier = new Supplier
            {
                Code = await numbers.NextAsync(DocumentType.Supplier, ct), Name = customer.Name, NormalizedName = normalized,
                Phone = customer.Phone, Address = customer.Address,
            };
            db.Suppliers.Add(supplier);
            created = true;
        }

        supplier!.CustomerId = customer.Id;
        audit.Log("Party.Link", "Supplier", supplier.Id == 0 ? null : supplier.Id.ToString(), null,
            new { CustomerId = customer.Id, customer.Code, CustomerName = customer.Name, Supplier = supplier.Code, SupplierName = supplier.Name, Created = created });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ForSupplierAsync(supplier.Id, ct);
    }

    public async Task<PartyLinkDto> UnlinkAsync(int supplierId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("Suppliers", supplierId, ct);
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, ct) ?? throw new NotFoundException("المورد غير موجود");
        if (supplier.CustomerId is not { } customerId) throw new BusinessRuleException("المورد غير مربوط بعميل");
        if (await db.PartyOffsets.AnyAsync(o => o.SupplierId == supplierId && o.CustomerId == customerId && o.Status == VoucherStatus.Posted, ct))
            throw new BusinessRuleException("بينهما مقاصة قائمة؛ ألغِ المقاصة أولًا ثم افصل الربط");
        supplier.CustomerId = null;
        audit.Log("Party.Unlink", "Supplier", supplierId.ToString(), new { CustomerId = customerId }, null);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ForSupplierAsync(supplierId, ct);
    }

    public async Task<PartyLinkDto> CreateOffsetAsync(CreateOffsetRequest request, CancellationToken ct = default)
    {
        const string operation = "Party.Offset";
        if (await idempotency.FindAsync(request.IdempotencyKey, operation, ct) is not null) return await ForSupplierAsync(request.SupplierId, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Both locked: two offsets at the same moment cannot both pass the «not more than either balance» check.
        await db.LockRowAsync("Suppliers", request.SupplierId, ct);
        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.SupplierId, ct) ?? throw new NotFoundException("المورد غير موجود");
        if (supplier.CustomerId is not { } customerId) throw new BusinessRuleException("اربط المورد بحسابه كعميل أولًا");
        await db.LockRowAsync("Customers", customerId, ct);
        var customer = await db.Customers.AsNoTracking().FirstAsync(c => c.Id == customerId, ct);

        if (customer.Balance <= 0.004m) throw new BusinessRuleException($"لا يوجد دين على «{customer.Name}» كعميل");
        if (supplier.Balance <= 0.004m) throw new BusinessRuleException($"لا يوجد مبلغ مستحق للمورد «{supplier.Name}»");
        var max = Math.Min(customer.Balance, supplier.Balance);
        if (request.Amount > max + 0.009m)
            throw new BusinessRuleException($"أكثر مبلغ للمقاصة {max:0.00} ₪ (الأقل من دينه كعميل {customer.Balance:0.00} والمستحق له كمورد {supplier.Balance:0.00})");

        var offset = new PartyOffset
        {
            Number = await numbers.NextAsync(DocumentType.PartyOffset, ct),
            Date = await DocumentDates.ToUtcAsync(request.Date, clock, db, ct),
            CustomerId = customerId,
            SupplierId = supplier.Id,
            Amount = request.Amount,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };
        db.PartyOffsets.Add(offset);
        await db.SaveChangesAsync(ct);

        await customers.PostAsync(customerId, CustomerEntryType.Offset, 0, offset.Amount,
            new LedgerSource("PartyOffset", offset.Id, offset.Number, $"مقاصة مع حسابه كمورد ({supplier.Code})"), offset.Date, ct);
        await suppliers.PostAsync(supplier.Id, SupplierEntryType.Offset, offset.Amount, 0,
            new LedgerSource("PartyOffset", offset.Id, offset.Number, $"مقاصة مع حسابه كعميل ({customer.Code})"), offset.Date, ct);
        await AllocateAsync(offset, ct);

        audit.Log("Party.Offset", "PartyOffset", offset.Id.ToString(), null,
            new { offset.Number, offset.Amount, Customer = customer.Code, Supplier = supplier.Code, offset.Notes });
        idempotency.Record(request.IdempotencyKey, operation, "PartyOffset", offset.Id.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ForSupplierAsync(supplier.Id, ct);
    }

    /// <summary>Pays the customer's debts as a collection does: their opening debt, then the oldest open invoices.</summary>
    private async Task AllocateAsync(PartyOffset offset, CancellationToken ct)
    {
        var customerId = offset.CustomerId;
        var open = await db.SaleInvoices.Where(s => s.CustomerId == customerId && s.Status != SaleStatus.Voided)
            .Select(s => new
            {
                s.Id, s.Date,
                Open = s.Total - s.PaidAmount - s.CollectedAmount
                    - (db.SaleReturns.Where(r => r.SaleInvoiceId == s.Id && r.Settlement == ReturnSettlement.ReduceBalance).Sum(r => (decimal?)r.Total) ?? 0),
            })
            .Where(x => x.Open > 0.004m).OrderBy(x => x.Date).ThenBy(x => x.Id).ToListAsync(ct);
        var openingDebt = await db.CustomerLedgerEntries.Where(e => e.CustomerId == customerId && e.Type == CustomerEntryType.Opening)
            .SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0;
        var openingPaid = (await db.ReceiptAllocations.Where(a => a.CustomerId == customerId && a.SaleInvoiceId == null).SumAsync(a => (decimal?)a.Amount, ct) ?? 0)
            + (await db.OffsetAllocations.Where(a => a.CustomerId == customerId && a.SaleInvoiceId == null).SumAsync(a => (decimal?)a.Amount, ct) ?? 0);

        var left = offset.Amount;
        void Take(int? invoiceId, decimal owed)
        {
            var amount = Math.Min(left, owed);
            if (amount <= 0.004m) return;
            db.OffsetAllocations.Add(new OffsetAllocation { PartyOffsetId = offset.Id, CustomerId = customerId, SaleInvoiceId = invoiceId, Amount = amount });
            left -= amount;
        }
        Take(null, openingDebt - openingPaid);
        foreach (var invoice in open)
        {
            var before = left;
            Take(invoice.Id, invoice.Open);
            if (before - left > 0)
                await db.SaleInvoices.Where(s => s.Id == invoice.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CollectedAmount, x => x.CollectedAmount + (before - left)), ct);
        }
    }

    public async Task<PartyLinkDto> VoidOffsetAsync(int id, VoidDocumentRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("PartyOffsets", id, ct);
        var offset = await db.PartyOffsets.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("المقاصة غير موجودة");
        if (offset.Status == VoucherStatus.Voided) throw new BusinessRuleException("المقاصة ملغاة من قبل");

        var now = clock.UtcNow;
        var reason = request.Reason.Trim();
        var source = new LedgerSource("PartyOffset", offset.Id, offset.Number, $"إلغاء مقاصة: {reason}");
        // Both owe again what they owed: the customer's debt back up, what the store owes the supplier back up.
        await customers.PostAsync(offset.CustomerId, CustomerEntryType.Reversal, offset.Amount, 0, source, now, ct);
        await suppliers.PostAsync(offset.SupplierId, SupplierEntryType.Reversal, 0, offset.Amount, source, now, ct);

        var allocations = await db.OffsetAllocations.Where(a => a.PartyOffsetId == id).ToListAsync(ct);
        foreach (var a in allocations.Where(a => a.SaleInvoiceId is not null))
            await db.SaleInvoices.Where(s => s.Id == a.SaleInvoiceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CollectedAmount, x => x.CollectedAmount - a.Amount), ct);
        db.OffsetAllocations.RemoveRange(allocations);

        offset.Status = VoucherStatus.Voided;
        offset.VoidedAt = now;
        offset.VoidedById = currentUser.UserId;
        offset.VoidReason = reason;
        audit.Log("Party.VoidOffset", "PartyOffset", id.ToString(), null, new { offset.Number, offset.Amount }, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ForSupplierAsync(offset.SupplierId, ct);
    }
}
