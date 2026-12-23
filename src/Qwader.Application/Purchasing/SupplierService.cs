using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Qwader.Application.Abstractions;
using Qwader.Application.Common;
using Qwader.Application.Ledgers;
using Qwader.Domain.Administration;
using Qwader.Domain.Purchasing;

namespace Qwader.Application.Purchasing;

public sealed record SupplierDto(
    int Id, string Code, string Name, string? Phone, string? Address, string? Notes, decimal Balance, bool IsActive,
    decimal TotalPurchases, decimal TotalPayments, DateTime CreatedAt);

/// <param name="IsCustomer">Linked to a customer record: the same person buys from the store too («عميل كمان»).</param>
public sealed record SupplierListItemDto(int Id, string Code, string Name, string? Phone, decimal Balance, bool IsActive, bool IsCustomer = false);

/// <param name="OpeningIsAdvance">The opening balance is money the store paid the supplier ahead (goods not arrived yet): theirs to deliver, not ours to pay.</param>
/// <param name="LinkCustomerId">On creation: the customer this supplier is (the same person), linked at once. Needs «ربط العميل بالمورد».</param>
public sealed record SaveSupplierRequest(string Name, string? Phone, string? Address, string? Notes, bool IsActive = true, decimal OpeningBalance = 0,
    bool OpeningIsAdvance = false, int? LinkCustomerId = null);

/// <summary>
/// An old balance from before the system, added to an existing supplier: owed to them («علينا له», OwedToSupplier = true) or
/// paid to them ahead for goods not arrived yet («لنا عنده»).
/// </summary>
public sealed record SupplierOldBalanceRequest(decimal Amount, bool OwedToSupplier, string? Notes);

public sealed class SupplierOldBalanceRequestValidator : AbstractValidator<SupplierOldBalanceRequest>
{
    public SupplierOldBalanceRequestValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("أدخل مبلغًا أكبر من صفر").LessThanOrEqualTo(10_000_000).WithMessage("المبلغ كبير جدًا");
        RuleFor(x => x.Notes).MaximumLength(300);
    }
}

public sealed class SupplierListRequest : PagedRequest
{
    public bool? IsActive { get; set; }
    public bool? WithBalance { get; set; }
}

/// <summary>One item of an invoice on a statement: Quantity 0 and a negative Total for a discount on the whole invoice.</summary>
public sealed record StatementItemDto(string Name, decimal Quantity, string? Unit, decimal Price, decimal Total);

/// <param name="Items">An invoice's items (purchase invoice on a supplier's statement, sale invoice on a customer's); null for other lines.</param>
public sealed record StatementLineDto(DateTime Date, string Type, string? Reference, string SourceType, int? SourceId, string? Description, decimal Debit, decimal Credit, decimal Balance,
    IReadOnlyList<StatementItemDto>? Items = null);

public sealed record StatementDto(
    int PartyId, string PartyName, DateOnly? From, DateOnly To, decimal OpeningBalance,
    decimal TotalDebit, decimal TotalCredit, decimal ClosingBalance, IReadOnlyList<StatementLineDto> Lines);

public interface ISupplierService
{
    Task<PagedResult<SupplierListItemDto>> ListAsync(SupplierListRequest request, CancellationToken ct = default);
    Task<SupplierDto> GetAsync(int id, CancellationToken ct = default);
    Task<SupplierDto> CreateAsync(SaveSupplierRequest request, CancellationToken ct = default);
    Task<SupplierDto> UpdateAsync(int id, SaveSupplierRequest request, CancellationToken ct = default);
    /// <summary>Adds an old balance (owed to them, or paid to them ahead) to an existing supplier.</summary>
    Task<SupplierDto> AddOldBalanceAsync(int id, SupplierOldBalanceRequest request, CancellationToken ct = default);
    Task<StatementDto> StatementAsync(int id, DateOnly? from, DateOnly? to, CancellationToken ct = default);
}

public sealed class SaveSupplierRequestValidator : AbstractValidator<SaveSupplierRequest>
{
    public SaveSupplierRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("اسم المورد مطلوب").MaximumLength(150);
        RuleFor(x => x.Phone).MaximumLength(20).WithMessage("رقم الجوال طويل جدًا").Must(Customers.PhoneNumbers.IsValid).WithMessage(Customers.PhoneNumbers.Invalid);
        RuleFor(x => x.Address).MaximumLength(200);
        RuleFor(x => x.Notes).MaximumLength(500);
        RuleFor(x => x.OpeningBalance).GreaterThanOrEqualTo(0).WithMessage("الرصيد الافتتاحي لا يمكن أن يكون سالبًا");
    }
}

public sealed class SupplierService(
    IAppDbContext db,
    IDocumentNumberGenerator numbers,
    ISupplierLedger ledger,
    IClock clock,
    IAuditService audit,
    ICurrentUser currentUser) : ISupplierService
{
    public static readonly IReadOnlyDictionary<SupplierEntryType, string> EntryNames = new Dictionary<SupplierEntryType, string>
    {
        [SupplierEntryType.Opening] = "رصيد سابق",
        [SupplierEntryType.Purchase] = "فاتورة شراء",
        [SupplierEntryType.Payment] = "دفعة للمورد",
        [SupplierEntryType.Return] = "مردود مشتريات",
        [SupplierEntryType.Reversal] = "قيد عكسي",
        [SupplierEntryType.Refund] = "استرداد من المورد",
        [SupplierEntryType.Offset] = "مقاصة مع حسابه كعميل",
    };

    public async Task<PagedResult<SupplierListItemDto>> ListAsync(SupplierListRequest request, CancellationToken ct = default)
    {
        var query = db.Suppliers.AsNoTracking();
        if (request.IsActive is { } active) query = query.Where(s => s.IsActive == active);
        if (request.WithBalance == true) query = query.Where(s => s.Balance != 0);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var raw = request.Search.Trim();
            foreach (var term in ArabicText.Normalize(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                query = query.Where(s => s.NormalizedName.Contains(term) || s.Phone!.Contains(term) || s.Code == raw);
        }

        return await query.OrderByDescending(s => s.IsActive).ThenBy(s => s.Name)
            .Select(s => new SupplierListItemDto(s.Id, s.Code, s.Name, s.Phone, s.Balance, s.IsActive, s.CustomerId != null))
            .ToPagedAsync(request, ct);
    }

    public async Task<SupplierDto> GetAsync(int id, CancellationToken ct = default) =>
        await db.Suppliers.AsNoTracking().Where(s => s.Id == id)
            .Select(s => new SupplierDto(s.Id, s.Code, s.Name, s.Phone, s.Address, s.Notes, s.Balance, s.IsActive,
                // Net purchases: posted invoices minus returns.
                (db.PurchaseInvoices.Where(p => p.SupplierId == s.Id && p.Status == PurchaseStatus.Posted).Sum(p => (decimal?)p.Total) ?? 0)
                    - (db.PurchaseReturns.Where(r => r.SupplierId == s.Id).Sum(r => (decimal?)r.Total) ?? 0),
                // Payments made, minus payments reversed by voiding an invoice (the only source of reversal credits).
                (db.SupplierLedgerEntries.Where(e => e.SupplierId == s.Id && (e.Type == SupplierEntryType.Payment || e.Type == SupplierEntryType.Offset)).Sum(e => (decimal?)e.Debit) ?? 0)
                    - (db.SupplierLedgerEntries.Where(e => e.SupplierId == s.Id && e.Type == SupplierEntryType.Reversal).Sum(e => (decimal?)e.Credit) ?? 0),
                s.CreatedAt))
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("المورد غير موجود");

    public async Task<SupplierDto> CreateAsync(SaveSupplierRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var supplier = new Supplier { Code = await numbers.NextAsync(DocumentType.Supplier, ct) };
        Apply(supplier, request);
        await EnsureUniqueNameAsync(supplier, ct);
        // «هو نفسه العميل …»: linked in the same step.
        if (request.LinkCustomerId is { } customerId)
        {
            if (!currentUser.HasPermission(Domain.Identity.Permissions.PartiesOffset))
                throw new ForbiddenException("ربط المورد بعميل يحتاج صلاحية «ربط العميل بالمورد والمقاصة بينهما»");
            await db.LockRowAsync("Customers", customerId, ct);
            var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct)
                ?? throw new ValidationFailedException("linkCustomerId", "العميل غير موجود");
            if (customer.IsWalkIn) throw new BusinessRuleException("«زبون نقدي» لا يُربط بمورد");
            if (await db.Suppliers.AnyAsync(s => s.CustomerId == customerId, ct)) throw new BusinessRuleException($"«{customer.Name}» مربوط بمورد من قبل");
            supplier.CustomerId = customerId;
        }
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync(ct);

        if (request.OpeningBalance > 0)
            await ledger.PostAsync(supplier.Id, SupplierEntryType.Opening,
                request.OpeningIsAdvance ? request.OpeningBalance : 0, request.OpeningIsAdvance ? 0 : request.OpeningBalance,
                new LedgerSource("Supplier", supplier.Id, supplier.Code,
                    request.OpeningIsAdvance ? "دفعة مقدمة للمورد قبل استخدام النظام (لحين وصول البضاعة)" : "رصيد افتتاحي مستحق للمورد"), clock.UtcNow, ct);

        if (supplier.CustomerId is { } linked)
            audit.Log("Party.Link", "Supplier", supplier.Id.ToString(), null, new { CustomerId = linked, Supplier = supplier.Code, SupplierName = supplier.Name, Created = "Supplier" });
        audit.Log("Supplier.Create", "Supplier", supplier.Id.ToString(), null, request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(supplier.Id, ct);
    }

    public async Task<SupplierDto> UpdateAsync(int id, SaveSupplierRequest request, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("المورد غير موجود");
        var before = new { supplier.Name, supplier.Phone, supplier.Address, supplier.IsActive };
        Apply(supplier, request);
        await EnsureUniqueNameAsync(supplier, ct);
        audit.Log("Supplier.Update", "Supplier", id.ToString(), before, new { supplier.Name, supplier.Phone, supplier.Address, supplier.IsActive });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<SupplierDto> AddOldBalanceAsync(int id, SupplierOldBalanceRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockRowAsync("Suppliers", id, ct);
        var supplier = await db.Suppliers.AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Id, s.Code }).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("المورد غير موجود");
        var amount = Domain.Inventory.CostMath.RoundMoney(request.Amount);
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        var description = (request.OwedToSupplier ? "رصيد سابق مستحق للمورد قبل استخدام النظام" : "دفعة مقدمة للمورد قبل استخدام النظام (لحين وصول البضاعة)")
            + (notes is null ? "" : $" — {notes}");
        await ledger.PostAsync(id, SupplierEntryType.Opening, request.OwedToSupplier ? 0 : amount, request.OwedToSupplier ? amount : 0,
            new LedgerSource("Supplier", id, supplier.Code, description), clock.UtcNow, ct);
        audit.Log("Supplier.OldBalance", "Supplier", id.ToString(), null, new { amount, request.OwedToSupplier, notes });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<StatementDto> StatementAsync(int id, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers.AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Id, s.Name }).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("المورد غير موجود");
        var end = to ?? clock.LocalToday;
        var (startUtc, endUtc) = clock.LocalDaysToUtcRange(from ?? new DateOnly(2000, 1, 1), end);

        var entries = db.SupplierLedgerEntries.AsNoTracking().Where(e => e.SupplierId == id);
        var opening = from is null ? 0 : await entries.Where(e => e.Date < startUtc).SumAsync(e => e.Credit - e.Debit, ct);
        var rows = await entries.Where(e => e.Date >= startUtc && e.Date < endUtc).OrderBy(e => e.Date).ThenBy(e => e.Id)
            .Select(e => new { e.Date, e.Type, e.SourceNumber, e.SourceType, e.SourceId, e.Description, e.Debit, e.Credit })
            .ToListAsync(ct);

        // Under each purchase invoice, what it was made of.
        static bool IsInvoice(SupplierEntryType type, string sourceType) => type == SupplierEntryType.Purchase && sourceType == "PurchaseInvoice";
        var items = await StatementItems.PurchasesAsync(db,
            rows.Where(r => IsInvoice(r.Type, r.SourceType) && r.SourceId is not null).Select(r => r.SourceId!.Value).ToList(), ct);

        var running = opening;
        var lines = rows.Select(r =>
        {
            running += r.Credit - r.Debit;
            return new StatementLineDto(r.Date, EntryNames[r.Type], r.SourceNumber, r.SourceType, r.SourceId, r.Description, r.Debit, r.Credit, running,
                IsInvoice(r.Type, r.SourceType) && r.SourceId is { } invoiceId ? items.GetValueOrDefault(invoiceId) : null);
        }).ToList();

        return new StatementDto(supplier.Id, supplier.Name, from, end, opening, rows.Sum(r => r.Debit), rows.Sum(r => r.Credit), running, lines);
    }

    private static void Apply(Supplier supplier, SaveSupplierRequest r)
    {
        supplier.Name = r.Name.Trim();
        supplier.NormalizedName = ArabicText.Normalize(r.Name);
        supplier.Phone = Customers.PhoneNumbers.Normalize(r.Phone);
        supplier.Address = string.IsNullOrWhiteSpace(r.Address) ? null : r.Address.Trim();
        supplier.Notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim();
        supplier.IsActive = r.IsActive;
    }

    private async Task EnsureUniqueNameAsync(Supplier supplier, CancellationToken ct)
    {
        if (await db.Suppliers.AnyAsync(s => s.Id != supplier.Id && s.NormalizedName == supplier.NormalizedName, ct))
            throw new ValidationFailedException("name", "يوجد مورد بنفس الاسم");
    }
}
