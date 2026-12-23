using FluentValidation;
using Qwader.Application.Common;
using Qwader.Domain.Finance;

namespace Qwader.Application.Finance;

// ------------------------------------------------------------------ accounts

public sealed record AccountDto(
    int Id, string Name, FinancialAccountType Type, string? ProviderName, string? HolderName,
    /// <summary>Masked («•••• 1234») unless the caller may view account numbers.</summary>
    string? AccountNumber, decimal OpeningBalance, decimal CurrentBalance, bool IsActive, decimal PendingTransfers, Guid? LogoFileId = null);

public sealed record SaveAccountRequest(string Name, FinancialAccountType Type, string? ProviderName, string? HolderName, string? AccountNumber, bool IsActive = true,
    Guid? LogoFileId = null);

/// <summary>Sets the account's opening balance; the difference is posted as a documented «رصيد افتتاحي» movement.
/// Required: a request without it never zeroes the balance.</summary>
public sealed record SetOpeningBalanceRequest(decimal? OpeningBalance, string? Notes);

public sealed record AccountMovementDto(long Id, DateTime Date, MoneyDirection Direction, decimal Amount, decimal BalanceAfter,
    AccountTransactionCategory Category, string CategoryName, string SourceType, int? SourceId, string? SourceNumber, string? Description, string? UserName);

public sealed record AccountStatementDto(int AccountId, string AccountName, DateOnly? From, DateOnly To, decimal OpeningBalance,
    decimal TotalIn, decimal TotalOut, decimal ClosingBalance, PagedResult<AccountMovementDto> Movements);

public sealed record CreateAccountTransferRequest(Guid IdempotencyKey, int FromAccountId, int ToAccountId, decimal Amount, string? Notes);

/// <summary>One account over one day: Opening + In − Out = Closing.</summary>
/// <param name="OpeningAdjustments">Of the movement, what was an opening-balance correction (not money that came in or went out).</param>
public sealed record AccountDayDto(int AccountId, string Name, FinancialAccountType Type, Guid? LogoFileId, bool IsActive,
    decimal Opening, decimal In, decimal Out, decimal Closing, decimal OpeningAdjustments = 0);

/// <summary>Every account on a day, with the store's totals.</summary>
public sealed record AccountsDayDto(DateOnly From, DateOnly To, IReadOnlyList<AccountDayDto> Accounts, decimal Opening, decimal In, decimal Out, decimal Closing,
    AccountsDayBreakdown? Breakdown = null);

/// <summary>
/// The day's net (Closing − Opening), split so it ties to the reports: CashFlow is the reports' «صافي التدفق النقدي» (sales,
/// collections, expenses…); the rest is what the cash flow leaves out — opening balances set or corrected, documents voided
/// (an entry and its reversal; one from an earlier day brings its money back today) and transfers between the store's accounts.
/// </summary>
public sealed record AccountsDayBreakdown(decimal CashFlow, decimal OpeningBalances, decimal Voided, decimal Transfers);

public sealed record AccountTransferDto(int Id, string Number, DateTime Date, int FromAccountId, string FromAccountName,
    int ToAccountId, string ToAccountName, decimal Amount, string? Notes, string? CreatedByName,
    DateTime? VoidedAt = null, string? VoidReason = null);

// ------------------------------------------------------------------ incoming transfers

public sealed record CreateIncomingTransferRequest(
    Guid IdempotencyKey, string SenderName, string? SenderPhone, decimal Amount, string? Channel, int FinancialAccountId,
    string? ReferenceNo, DateOnly? TransferDate, Guid? ProofFileId, int? CustomerId, string? Notes);

public sealed record RejectTransferRequest(string Reason);

public sealed record IncomingTransferDto(
    int Id, string Number, string SenderName, string? SenderPhone, decimal Amount, string? Channel,
    int FinancialAccountId, string AccountName, string? ReferenceNo, DateTime TransferDate, Guid? ProofFileId,
    TransferStatus Status, int? CustomerId, string? CustomerName, int? SaleInvoiceId, string? SaleInvoiceNumber, string? Notes,
    string? RecordedByName, DateTime CreatedAt, string? ReviewedByName, DateTime? ReviewedAt, string? RejectReason,
    int? ReceiptVoucherId, string? ReceiptVoucherNumber);

public sealed class TransferListRequest : PagedRequest
{
    public TransferStatus? Status { get; set; }
    public int? AccountId { get; set; }
}

// ------------------------------------------------------------------ vouchers & expenses

public sealed record CreateReceiptRequest(
    Guid IdempotencyKey, ReceiptPurpose Purpose, int? CustomerId, string? PayerName, string? PayerPhone,
    decimal Amount, int FinancialAccountId, string? Reference, string? Notes, Guid? AttachmentFileId, bool ConfirmDuplicate = false,
    /// <summary>The day the money came in (today when left out; not in the future, not before the system started).</summary>
    DateOnly? Date = null);

public sealed record CreatePaymentRequest(
    Guid IdempotencyKey, PaymentPurpose Purpose, int? SupplierId, string? BeneficiaryName,
    decimal Amount, int FinancialAccountId, string? Reference, string? Notes, Guid? AttachmentFileId, bool ConfirmDuplicate = false, int? CustomerId = null,
    /// <summary>The owner's expenses and supplier payments only: the day it was paid (today when left out; not in the future, not before the system started).</summary>
    DateOnly? Date = null,
    /// <summary>
    /// A supplier payment made ahead, for goods not arrived yet: may be more than the store owes them (the rest stays «لنا عنده»
    /// until the goods come).
    /// </summary>
    bool Advance = false);

/// <param name="PurchaseInvoiceId">A cost of this purchase invoice (transport…); or <paramref name="SaleInvoiceId"/> of this sale (delivery, packaging…).</param>
public sealed record CreateExpenseRequest(
    Guid IdempotencyKey, int ExpenseCategoryId, string Description, decimal Amount, int FinancialAccountId,
    DateOnly? Date, Guid? AttachmentFileId, int? PurchaseInvoiceId = null, int? SaleInvoiceId = null);

public sealed record VoidDocumentRequest(string Reason = "");

public sealed record VoucherDto(
    int Id, string Number, DateTime Date, string PartyName, string? PartyPhone, int? CustomerId, int? SupplierId,
    decimal Amount, int FinancialAccountId, string AccountName, string Purpose, string PurposeName,
    string? Reference, string? Notes, Guid? AttachmentFileId, VoucherStatus Status, string? CreatedByName,
    DateTime? VoidedAt, string? VoidReason, int? IncomingTransferId, int? SaleInvoiceId, string? ExpenseCategoryName);

public sealed record ExpenseDto(
    int Id, string Number, DateTime Date, int ExpenseCategoryId, string CategoryName, string Description, decimal Amount,
    int FinancialAccountId, string AccountName, Guid? AttachmentFileId, int PaymentVoucherId, string PaymentVoucherNumber,
    VoucherStatus Status, string? CreatedByName,
    int? PurchaseInvoiceId = null, string? PurchaseInvoiceNumber = null, int? SaleInvoiceId = null, string? SaleInvoiceNumber = null,
    /// <summary>Why it was voided (an edit says which expense took its place).</summary>
    string? VoidReason = null);

public sealed class VoucherListRequest : PagedRequest
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int? AccountId { get; set; }
    public decimal? MinAmount { get; set; }
    public decimal? MaxAmount { get; set; }
    public bool? IncludeVoided { get; set; }
    public int? CustomerId { get; set; }
    public int? SupplierId { get; set; }
    public int? CategoryId { get; set; }
    /// <summary>Expenses of these kinds only, comma separated ("3,5"): several kinds picked at once.</summary>
    public string? CategoryIds { get; set; }
    /// <summary>Expenses of every kind but these, comma separated: «المصروفات» without the rent and the maintenance,
    /// which have their own pages (a kind switched off later still shows).</summary>
    public string? ExcludeCategoryIds { get; set; }

    /// <summary>"3, 5,x" → [3, 5]: what is not a number is left out.</summary>
    public static int[] ParseIds(string? ids) =>
        (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.TryParse(x, out var id) ? id : (int?)null).OfType<int>().Distinct().ToArray();
    /// <summary>Payment vouchers of one kind only (e.g. «مسحوبات شخصية»: the owner's expenses).</summary>
    public PaymentPurpose? Purpose { get; set; }
    /// <summary>Payment vouchers to this name only (an owner's expenses).</summary>
    public string? Beneficiary { get; set; }
    /// <summary>Expenses of this purchase invoice / this sale invoice only.</summary>
    public int? PurchaseInvoiceId { get; set; }
    public int? SaleInvoiceId { get; set; }
}

public sealed record OwnerTotalRow(string Name, int Count, decimal Total);

/// <summary>The owner's expenses over a period: how many and how much (vouchers not voided), and the same for each owner.</summary>
public sealed record OwnerExpensesTotalDto(int Count, decimal Total, IReadOnlyList<OwnerTotalRow>? ByOwner = null);

public sealed record SaveExpenseCategoryRequest(string Name, bool IsActive = true);

public sealed record ExpenseCategoryDto(int Id, string Name, bool IsActive, int ExpenseCount);

public static class FinanceNames
{
    public static string Category(AccountTransactionCategory c) => c switch
    {
        AccountTransactionCategory.SaleReceipt => "مقبوضات مبيعات",
        AccountTransactionCategory.DebtCollection => "تحصيل دين",
        AccountTransactionCategory.OtherIncome => "إيراد آخر",
        AccountTransactionCategory.CustomerDeposit => "دفعة مقدمة من عميل",
        AccountTransactionCategory.CapitalContribution => "إضافة رأس مال",
        AccountTransactionCategory.OwnerWithdrawal => "مسحوبات شخصية",
        AccountTransactionCategory.SupplierPayment => "دفعة لمورد",
        AccountTransactionCategory.SupplierRefund => "استرداد من مورد",
        AccountTransactionCategory.Expense => "مصروف",
        AccountTransactionCategory.SaleRefund => "استرداد لعميل",
        AccountTransactionCategory.OtherPayment => "صرف آخر",
        AccountTransactionCategory.EmployeeAdvance => "سلف موظفين",
        AccountTransactionCategory.TransferIn => "تحويل وارد من حساب",
        AccountTransactionCategory.TransferOut => "تحويل صادر إلى حساب",
        AccountTransactionCategory.Reversal => "قيد عكسي",
        AccountTransactionCategory.OpeningBalance => "رصيد افتتاحي",
        _ => c.ToString(),
    };

    public static string Receipt(ReceiptPurpose p) => p switch
    {
        ReceiptPurpose.DebtCollection => "تحصيل دين من عميل",
        ReceiptPurpose.CustomerDeposit => "دفعة مقدمة / رصيد للعميل",
        ReceiptPurpose.CapitalContribution => "إضافة رأس مال",
        _ => "إيراد آخر",
    };

    public static string Payment(PaymentPurpose p) => p switch
    {
        PaymentPurpose.SupplierPayment => "دفعة لمورد",
        PaymentPurpose.Expense => "مصروف",
        PaymentPurpose.CustomerRefund => "إعادة رصيد لعميل",
        PaymentPurpose.EmployeeAdvance => "سلفة موظف",
        PaymentPurpose.OwnerWithdrawal => "مسحوبات شخصية",
        _ => "صرف آخر",
    };
}

// ------------------------------------------------------------------ validators

public sealed class SaveAccountRequestValidator : AbstractValidator<SaveAccountRequest>
{
    public SaveAccountRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("اسم الحساب مطلوب").MaximumLength(100);
        RuleFor(x => x.Type).IsInEnum().WithMessage("اختر نوع الحساب");
        RuleFor(x => x.ProviderName).MaximumLength(100);
        RuleFor(x => x.HolderName).MaximumLength(100);
        RuleFor(x => x.AccountNumber).MaximumLength(50);
    }
}

public sealed class SetOpeningBalanceRequestValidator : AbstractValidator<SetOpeningBalanceRequest>
{
    public SetOpeningBalanceRequestValidator()
    {
        RuleFor(x => x.OpeningBalance).NotNull().WithMessage("اكتب الرصيد الافتتاحي")
            .GreaterThanOrEqualTo(0).WithMessage("الرصيد الافتتاحي لا يمكن أن يكون سالبًا");
        RuleFor(x => x.Notes).MaximumLength(300);
    }
}

public sealed class CreateAccountTransferRequestValidator : AbstractValidator<CreateAccountTransferRequest>
{
    public CreateAccountTransferRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Common.Decimals.Money).WithMessage(Common.Decimals.MoneyMessage);
        RuleFor(x => x.ToAccountId).NotEqual(x => x.FromAccountId).WithMessage("اختر حسابين مختلفين");
        RuleFor(x => x.Notes).MaximumLength(300);
    }
}

public sealed class CreateIncomingTransferRequestValidator : AbstractValidator<CreateIncomingTransferRequest>
{
    public CreateIncomingTransferRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.SenderName).NotEmpty().WithMessage("اسم صاحب الحوالة مطلوب").MaximumLength(150);
        RuleFor(x => x.SenderPhone).MaximumLength(20).Must(Customers.PhoneNumbers.IsValid).WithMessage(Customers.PhoneNumbers.Invalid);
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Common.Decimals.Money).WithMessage(Common.Decimals.MoneyMessage);
        RuleFor(x => x.Channel).MaximumLength(100);
        RuleFor(x => x.FinancialAccountId).GreaterThan(0).WithMessage("اختر الحساب المستلم");
        RuleFor(x => x.ReferenceNo).MaximumLength(100);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public sealed class RejectTransferRequestValidator : AbstractValidator<RejectTransferRequest>
{
    public RejectTransferRequestValidator() => RuleFor(x => x.Reason).NotEmpty().WithMessage("سبب الرفض مطلوب").MaximumLength(300);
}

public sealed class CreateReceiptRequestValidator : AbstractValidator<CreateReceiptRequest>
{
    public CreateReceiptRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.Purpose).IsInEnum();
        RuleFor(x => x.CustomerId).NotNull().When(x => x.Purpose is ReceiptPurpose.DebtCollection or ReceiptPurpose.CustomerDeposit).WithMessage("اختر العميل");
        RuleFor(x => x.PayerName).NotEmpty().When(x => x.CustomerId is null).WithMessage("اسم الدافع مطلوب");
        RuleFor(x => x.PayerName).MaximumLength(150);
        RuleFor(x => x.PayerPhone).MaximumLength(20).Must(Customers.PhoneNumbers.IsValid).WithMessage(Customers.PhoneNumbers.Invalid);
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Common.Decimals.Money).WithMessage(Common.Decimals.MoneyMessage);
        RuleFor(x => x.FinancialAccountId).GreaterThan(0).WithMessage("اختر الحساب المستلم");
        RuleFor(x => x.Reference).MaximumLength(100);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public sealed class CreatePaymentRequestValidator : AbstractValidator<CreatePaymentRequest>
{
    public CreatePaymentRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.Purpose).Must(p => p is PaymentPurpose.SupplierPayment or PaymentPurpose.Other or PaymentPurpose.CustomerRefund or PaymentPurpose.OwnerWithdrawal)
            .WithMessage("لتسجيل مصروف استخدم شاشة المصروفات");
        RuleFor(x => x.SupplierId).NotNull().When(x => x.Purpose == PaymentPurpose.SupplierPayment).WithMessage("اختر المورد");
        RuleFor(x => x.CustomerId).NotNull().When(x => x.Purpose == PaymentPurpose.CustomerRefund).WithMessage("اختر العميل");
        RuleFor(x => x.BeneficiaryName).NotEmpty().When(x => x.SupplierId is null && x.CustomerId is null).WithMessage("اسم المستفيد مطلوب");
        RuleFor(x => x.BeneficiaryName).MaximumLength(150);
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Common.Decimals.Money).WithMessage(Common.Decimals.MoneyMessage);
        RuleFor(x => x.FinancialAccountId).GreaterThan(0).WithMessage("اختر الحساب الذي ستخرج منه الأموال");
        RuleFor(x => x.Reference).MaximumLength(100);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public sealed class CreateExpenseRequestValidator : AbstractValidator<CreateExpenseRequest>
{
    public CreateExpenseRequestValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty();
        RuleFor(x => x.ExpenseCategoryId).GreaterThan(0).WithMessage("اختر نوع المصروف");
        RuleFor(x => x.Description).NotEmpty().WithMessage("وصف المصروف مطلوب").MaximumLength(300);
        RuleFor(x => x.Amount).GreaterThan(0).WithMessage("المبلغ يجب أن يكون أكبر من صفر")
            .Must(Common.Decimals.Money).WithMessage(Common.Decimals.MoneyMessage);
        RuleFor(x => x.FinancialAccountId).GreaterThan(0).WithMessage("اختر الحساب الذي دُفع منه");
    }
}

public sealed class VoidDocumentRequestValidator : AbstractValidator<VoidDocumentRequest>
{
    public VoidDocumentRequestValidator() => RuleFor(x => x.Reason).NotEmpty().WithMessage("سبب الإلغاء مطلوب").MaximumLength(300);
}

public sealed class SaveExpenseCategoryRequestValidator : AbstractValidator<SaveExpenseCategoryRequest>
{
    public SaveExpenseCategoryRequestValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("اسم النوع مطلوب").MaximumLength(50);
}
