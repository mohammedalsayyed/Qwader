using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Qwader.Domain.Administration;
using Qwader.Domain.Catalog;
using Qwader.Domain.Files;
using Qwader.Domain.Finance;
using Qwader.Domain.Inventory;
using Qwader.Domain.Payroll;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<Setting> Settings { get; }
    DbSet<ClosedYear> ClosedYears { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<IdempotencyRecord> IdempotencyRecords { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<Unit> Units { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<FinancialAccount> FinancialAccounts { get; }
    DbSet<ExpenseCategory> ExpenseCategories { get; }
    DbSet<AccountTransaction> AccountTransactions { get; }

    DbSet<Category> Categories { get; }
    DbSet<CategoryGroup> CategoryGroups { get; }
    DbSet<Brand> Brands { get; }
    DbSet<Product> Products { get; }
    DbSet<ProductUnit> ProductUnits { get; }
    DbSet<StockBalance> StockBalances { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<StockCount> StockCounts { get; }
    DbSet<StockCountLine> StockCountLines { get; }

    DbSet<Supplier> Suppliers { get; }
    DbSet<SupplierLedgerEntry> SupplierLedgerEntries { get; }
    DbSet<PurchaseInvoice> PurchaseInvoices { get; }
    DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines { get; }
    DbSet<PurchaseInvoicePayment> PurchaseInvoicePayments { get; }
    DbSet<PurchaseReturn> PurchaseReturns { get; }
    DbSet<PurchaseReturnLine> PurchaseReturnLines { get; }

    DbSet<StoredFile> StoredFiles { get; }

    DbSet<Customer> Customers { get; }
    DbSet<CustomerLedgerEntry> CustomerLedgerEntries { get; }
    DbSet<SaleInvoice> SaleInvoices { get; }
    DbSet<SaleInvoiceLine> SaleInvoiceLines { get; }
    DbSet<SalePayment> SalePayments { get; }
    DbSet<SaleReturn> SaleReturns { get; }
    DbSet<SaleReturnLine> SaleReturnLines { get; }

    DbSet<IncomingTransfer> IncomingTransfers { get; }
    DbSet<AccountTransfer> AccountTransfers { get; }
    DbSet<ReceiptVoucher> ReceiptVouchers { get; }
    DbSet<PaymentVoucher> PaymentVouchers { get; }
    DbSet<Expense> Expenses { get; }
    DbSet<ReceiptAllocation> ReceiptAllocations { get; }
    DbSet<OpeningCreditAllocation> OpeningCreditAllocations { get; }
    DbSet<ReturnCreditAllocation> ReturnCreditAllocations { get; }
    DbSet<PartyOffset> PartyOffsets { get; }
    DbSet<OffsetAllocation> OffsetAllocations { get; }
    DbSet<Domain.Sales.Quotation> Quotations { get; }
    DbSet<Domain.Sales.QuotationLine> QuotationLines { get; }
    DbSet<Employee> Employees { get; }
    DbSet<Domain.Notifications.UserNotification> UserNotifications { get; }
    DbSet<PayrollEntry> PayrollEntries { get; }
    DbSet<PayrollSettlement> PayrollSettlements { get; }

    /// <summary>Read-only use (names for history lists); user management goes through UserManager.</summary>
    DbSet<Domain.Identity.AppUser> Users { get; }

    DatabaseFacade Database { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ICurrentUser
{
    int? UserId { get; }
    string? UserName { get; }
    string? IpAddress { get; }
    bool HasPermission(string permission);

    int RequiredUserId => UserId ?? throw new InvalidOperationException("No authenticated user.");
}

public interface IClock
{
    DateTime UtcNow { get; }

    /// <summary>Palestine local time zone (Asia/Hebron).</summary>
    TimeZoneInfo LocalZone { get; }

    DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), LocalZone);

    DateOnly LocalToday => DateOnly.FromDateTime(ToLocal(UtcNow));

    /// <summary>UTC half-open range [start, end) covering local days <paramref name="from"/> through <paramref name="to"/> inclusive.</summary>
    (DateTime StartUtc, DateTime EndUtc) LocalDaysToUtcRange(DateOnly from, DateOnly to)
    {
        var start = TimeZoneInfo.ConvertTimeToUtc(from.ToDateTime(TimeOnly.MinValue), LocalZone);
        var end = TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue), LocalZone);
        return (start, end);
    }
}

public interface IDocumentNumberGenerator
{
    /// <summary>Allocates the next number for the type. Must run inside the caller's database transaction so a rollback releases nothing out of order.</summary>
    Task<string> NextAsync(DocumentType type, CancellationToken ct = default);
}

public interface IAuditService
{
    /// <summary>Queues an audit entry on the current unit of work; it is persisted by the same SaveChanges as the change itself.</summary>
    void Log(string action, string entityType, string? entityId, object? oldValues = null, object? newValues = null, string? reason = null);

    /// <summary>The same, for an action whose user is known but not yet signed in (the sign-in itself).</summary>
    void LogAs(int userId, string userName, string action, string entityType, string? entityId);
}

public sealed record FileUpload(Stream Content, string FileName, string ContentType, long Length);

public interface IFileStorage
{
    /// <summary>Validates (type by content, size) and stores the file; the metadata row is queued on the current unit of work.</summary>
    Task<StoredFile> SaveAsync(FileUpload upload, FilePurpose purpose, CancellationToken ct = default);
    Task<(StoredFile File, Stream Content)?> OpenAsync(Guid id, CancellationToken ct = default);

    /// <summary>Removes the bytes of a file whose metadata row is already gone; a missing file is ignored.</summary>
    void DeleteContent(string storagePath);
}

/// <param name="Choices">Offered as a drop-down list in the column's cells (other values may still be typed).</param>
public sealed record ExcelColumn(string Header, int Width = 16, IReadOnlyList<string>? Choices = null);

/// <summary>How a row of a report sheet looks: a title across the sheet, a table header, data, a bold total, or a grey note.</summary>
public enum ExcelRowKind { Normal, Title, Header, Total, Note, Blank, Brand, Subtitle, Section, Highlight }

public sealed record ExcelRow(ExcelRowKind Kind, IReadOnlyList<object?> Cells)
{
    public static ExcelRow Title(string text) => new(ExcelRowKind.Title, [text]);
    public static ExcelRow Header(params object?[] cells) => new(ExcelRowKind.Header, cells);
    public static ExcelRow Data(params object?[] cells) => new(ExcelRowKind.Normal, cells);
    public static ExcelRow Total(params object?[] cells) => new(ExcelRowKind.Total, cells);
    public static ExcelRow Note(string text) => new(ExcelRowKind.Note, [text]);
    public static readonly ExcelRow Blank = new(ExcelRowKind.Blank, []);
    /// <summary>The store's name, large, across the sheet.</summary>
    public static ExcelRow Brand(string text) => new(ExcelRowKind.Brand, [text]);
    public static ExcelRow Subtitle(string text) => new(ExcelRowKind.Subtitle, [text]);
    /// <summary>A band opening a section of a one-sheet report.</summary>
    public static ExcelRow Section(string text) => new(ExcelRowKind.Section, [text]);
    /// <summary>The figure the report is about (what is still owed), bold on a coloured band.</summary>
    public static ExcelRow Highlight(params object?[] cells) => new(ExcelRowKind.Highlight, cells);
}

/// <summary>One sheet of a report workbook: column widths and its rows, top to bottom (sections one under another).</summary>
/// <param name="Report">A printed-report look: tables framed and striped, no grid lines, centred on A4 with page numbers.</param>
public sealed record ExcelSheet(string Name, IReadOnlyList<int> Widths, IReadOnlyList<ExcelRow> Rows, bool Report = false);

public interface IExcelService
{
    /// <summary>A report of several right-to-left sheets (a statement, its invoices, its payments…), ready to print.</summary>
    byte[] WriteSheets(IReadOnlyList<ExcelSheet> sheets);

    /// <param name="listsSheet">
    /// Name of a visible second sheet listing every column's choices (the drop-downs read from it); null keeps that sheet hidden.
    /// </param>
    byte[] Write(string sheetName, IReadOnlyList<ExcelColumn> columns, IEnumerable<object?[]> rows, string? listsSheet = null);

    /// <summary>Reads the first sheet; header row values become the dictionary keys of every following row.</summary>
    IReadOnlyList<(int RowNumber, IReadOnlyDictionary<string, string?> Cells)> Read(Stream content);

    /// <summary>A named sheet read as lists: each header of its first row → the non-empty values under it. Empty when the sheet is missing.</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>> ReadColumns(Stream content, string sheetName);
}

public interface IIdempotencyService
{
    Task<IdempotencyRecord?> FindAsync(Guid key, string operation, CancellationToken ct = default);

    /// <summary>Queues the record on the current unit of work. A unique key guarantees a concurrent duplicate fails to commit.</summary>
    void Record(Guid key, string operation, string resultType, string resultId);
}
