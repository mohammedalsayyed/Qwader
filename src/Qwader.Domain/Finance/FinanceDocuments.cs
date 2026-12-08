using Qwader.Domain.Common;
using Qwader.Domain.Purchasing;
using Qwader.Domain.Sales;

namespace Qwader.Domain.Finance;

public enum TransferStatus
{
    /// <summary>Recorded but not yet seen in the bank/wallet: not money received.</summary>
    Pending = 1,
    Confirmed = 2,
    Rejected = 3,
}

/// <summary>A bank/wallet transfer someone says they sent. It only becomes money once a reviewer confirms it.</summary>
public class IncomingTransfer : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public string NormalizedSenderName { get; set; } = string.Empty;
    public string? SenderPhone { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Bank or wallet the sender used (free text, e.g. «بنك فلسطين»).</summary>
    public string? Channel { get; set; }
    public int FinancialAccountId { get; set; }
    public string? ReferenceNo { get; set; }
    public DateTime TransferDate { get; set; }
    public Guid? ProofFileId { get; set; }
    public TransferStatus Status { get; set; } = TransferStatus.Pending;

    /// <summary>When set, confirmation reduces this customer's debt.</summary>
    public int? CustomerId { get; set; }
    /// <summary>Set when the transfer was taken as (part of) payment at the till.</summary>
    public int? SaleInvoiceId { get; set; }
    public string? Notes { get; set; }

    public int? ReviewedById { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectReason { get; set; }
    /// <summary>The receipt voucher created on confirmation.</summary>
    public int? ReceiptVoucherId { get; set; }

    public FinancialAccount FinancialAccount { get; set; } = null!;
    public Customer? Customer { get; set; }
}

/// <summary>Money moved between two of the store's own accounts: neither income nor expense.</summary>
public class AccountTransfer : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public int FromAccountId { get; set; }
    public int ToAccountId { get; set; }
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string? Notes { get; set; }
    /// <summary>Cancelled: the money went back to the account it left (opposite entries on both accounts).</summary>
    public DateTime? VoidedAt { get; set; }
    public int? VoidedById { get; set; }
    public string? VoidReason { get; set; }

    public FinancialAccount FromAccount { get; set; } = null!;
    public FinancialAccount ToAccount { get; set; } = null!;
}

public enum VoucherStatus
{
    Posted = 1,
    Voided = 2,
}

public enum ReceiptPurpose
{
    /// <summary>A customer paying (part of) what they owe — not a new sale.</summary>
    DebtCollection = 1,
    OtherIncome = 2,
    /// <summary>Money a customer leaves with the store (change not taken, an advance on an order): it becomes their credit
    /// («له»), pays their next purchases on credit, or is paid back («إعادة رصيد»).</summary>
    CustomerDeposit = 3,
    /// <summary>«إضافة رأس مال»: money the owner puts into the store — capital, not income.</summary>
    CapitalContribution = 4,
}

public class ReceiptVoucher : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string PayerName { get; set; } = string.Empty;
    public string? PayerPhone { get; set; }
    public int? CustomerId { get; set; }
    public int? SaleInvoiceId { get; set; }
    public decimal Amount { get; set; }
    public int FinancialAccountId { get; set; }
    public ReceiptPurpose Purpose { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public Guid? AttachmentFileId { get; set; }
    public int? IncomingTransferId { get; set; }
    public VoucherStatus Status { get; set; } = VoucherStatus.Posted;
    public DateTime? VoidedAt { get; set; }
    public int? VoidedById { get; set; }
    public string? VoidReason { get; set; }

    public FinancialAccount FinancialAccount { get; set; } = null!;
    public Customer? Customer { get; set; }
}

public enum PaymentPurpose
{
    SupplierPayment = 1,
    /// <summary>Created by an expense; the expense is what reports count.</summary>
    Expense = 2,
    Other = 3,
    /// <summary>Money paid back to a customer who has credit («له»).</summary>
    CustomerRefund = 4,
    /// <summary>An advance to an employee: money out now, owed by the employee until their next settlement takes it off the salary.</summary>
    EmployeeAdvance = 5,
    /// <summary>«مسحوبات شخصية»: money the owner takes for themself — off the capital, not an expense.</summary>
    OwnerWithdrawal = 6,
}

public class PaymentVoucher : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string BeneficiaryName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int FinancialAccountId { get; set; }
    public PaymentPurpose Purpose { get; set; }
    public int? SupplierId { get; set; }
    public int? CustomerId { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public Guid? AttachmentFileId { get; set; }
    public VoucherStatus Status { get; set; } = VoucherStatus.Posted;
    public DateTime? VoidedAt { get; set; }
    public int? VoidedById { get; set; }
    public string? VoidReason { get; set; }

    public FinancialAccount FinancialAccount { get; set; } = null!;
    public Supplier? Supplier { get; set; }
    public Customer? Customer { get; set; }
}

public class Expense : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public int ExpenseCategoryId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int FinancialAccountId { get; set; }
    public Guid? AttachmentFileId { get; set; }
    /// <summary>Every expense is paid through exactly one payment voucher (no double counting).</summary>
    public int PaymentVoucherId { get; set; }
    /// <summary>A cost of one purchase invoice (transport of its goods…) or one sale invoice (delivery, packaging…); at most one.</summary>
    public int? PurchaseInvoiceId { get; set; }
    public int? SaleInvoiceId { get; set; }
    public VoucherStatus Status { get; set; } = VoucherStatus.Posted;

    public ExpenseCategory Category { get; set; } = null!;
    public FinancialAccount FinancialAccount { get; set; } = null!;
    public PaymentVoucher PaymentVoucher { get; set; } = null!;
}

/// <summary>
/// Which debt a collection paid. Money a customer pays later goes to the invoice it was for (a confirmed till transfer),
/// then to the opening balance, then to the oldest unpaid invoices; anything left is the customer's credit.
/// </summary>
/// <summary>
/// Which invoice a customer's old credit («رصيد سابق — له», from before the system) paid: it pays their credit purchases as an
/// advance would. No money moves (it came in before the system); the invoice shows it paid. Σ per customer ≤ their opening credit.
/// </summary>
public class OpeningCreditAllocation
{
    public long Id { get; set; }
    public int CustomerId { get; set; }
    public int SaleInvoiceId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// Which invoice a customer's credit from a return paid. A return «على الحساب» first takes off the debt of its own invoice; what
/// is left over (returned more than was owed on it) is the customer's credit, and pays their other invoices left open — older
/// ones when the return is made, later ones when they are sold — as an advance would. No money moves; the invoice shows it paid.
/// Σ per source invoice ≤ what its returns left over.
/// </summary>
public class ReturnCreditAllocation
{
    public long Id { get; set; }
    public int CustomerId { get; set; }
    /// <summary>The invoice whose return left the credit.</summary>
    public int SourceSaleInvoiceId { get; set; }
    /// <summary>The invoice it paid.</summary>
    public int SaleInvoiceId { get; set; }
    public decimal Amount { get; set; }
}

public class ReceiptAllocation
{
    public long Id { get; set; }
    public int ReceiptVoucherId { get; set; }
    public int CustomerId { get; set; }
    /// <summary>Null: the customer's opening balance (debt from before the system).</summary>
    public int? SaleInvoiceId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// «مقاصة»: a customer who is also a supplier owes the store and is owed by it; the smaller cancels out of both. Their debt as a
/// customer goes down and what the store owes them as a supplier goes down by the same amount. No money moves, so it is neither
/// money received nor paid. Cancelled by a reversal, never deleted.
/// </summary>
public class PartyOffset : AuditableEntity
{
    public string Number { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public int CustomerId { get; set; }
    public int SupplierId { get; set; }
    public decimal Amount { get; set; }
    public string? Notes { get; set; }
    public VoucherStatus Status { get; set; } = VoucherStatus.Posted;
    public DateTime? VoidedAt { get; set; }
    public int? VoidedById { get; set; }
    public string? VoidReason { get; set; }

    public Customer Customer { get; set; } = null!;
    public Supplier Supplier { get; set; } = null!;
}

/// <summary>Which of the customer's debts an offset paid, as a receipt's allocations: null = their opening balance.</summary>
public class OffsetAllocation
{
    public long Id { get; set; }
    public int PartyOffsetId { get; set; }
    public int CustomerId { get; set; }
    public int? SaleInvoiceId { get; set; }
    public decimal Amount { get; set; }
}
