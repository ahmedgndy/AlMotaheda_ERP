namespace AlMotaheda.Modules.Finance.Contracts;

/// <summary>Who is paid. Stored by name.</summary>
public static class PayeeTypes
{
    public const string Supplier = "Supplier";
    public const string Worker = "Worker";
    public const string Subcontractor = "Subcontractor";

    /// <summary>The employees of one HR salary sheet, paid as one batch; the payee id is the sheet's id.</summary>
    public const string Employees = "Employees";

    /// <summary>A person given cash to spend on a project (a site engineer's custody, "العهدة"); the payee id is the user id.</summary>
    public const string CustodyHolder = "CustodyHolder";

    /// <summary>
    /// A custody account of the company's treasury hierarchy (<c>finance.CustodyAccount</c>): the counterparty of an
    /// internal transfer (money handed to the accountant, a payroll batch, a vehicle), never a payee of an expense.
    /// </summary>
    public const string CustodyAccount = "CustodyAccount";

    /// <summary>The company office's cash custody (Office module); the payee id is the office custody account's id.</summary>
    public const string OfficeCustody = "OfficeCustody";

    /// <summary>An equipment owner or rental company (Fleet, <c>fleet.EquipmentOwner</c>); never a supplier.</summary>
    public const string EquipmentOwner = "EquipmentOwner";

    public static IReadOnlyList<string> All { get; } = [Supplier, Worker, Subcontractor, Employees, CustodyHolder, CustodyAccount, OfficeCustody, EquipmentOwner];
}

/// <summary>What a payment is for. Stored by name; reports group by it.</summary>
public static class PaymentPurposes
{
    public const string SupplierInvoices = "SupplierInvoices";
    public const string WorkerWages = "WorkerWages";
    public const string SubcontractWork = "SubcontractWork";
    public const string SubcontractAdvance = "SubcontractAdvance";
    public const string EquipmentCost = "EquipmentCost";

    /// <summary>A monthly salary sheet of office employees, engineers and staff (HR). Company overhead: no project.</summary>
    public const string Salaries = "Salaries";

    /// <summary>
    /// Cash handed to a person's custody for a project. Money out of the company, but not a project cost: the cost is
    /// recognized from the purchases and wages paid out of the custody, each once.
    /// </summary>
    public const string CustodyAdvance = "CustodyAdvance";

    /// <summary>Cash handed back from a custody to the treasury. Money in, never income: it undoes an advance.</summary>
    public const string CustodyReturn = "CustodyReturn";

    /// <summary>
    /// Cash handed to the company office's custody for office expenses. Money out of the company, but not yet a cost:
    /// the office expenses paid out of it are recognized one by one when they are approved (Office module).
    /// </summary>
    public const string OfficeCustodyAdvance = "OfficeCustodyAdvance";

    /// <summary>Rented equipment paid to its owner: approved work, charges and owner-billed fuel less deductions (Fleet).</summary>
    public const string EquipmentRental = "EquipmentRental";

    public static IReadOnlyList<string> All { get; } = [SupplierInvoices, WorkerWages, SubcontractWork, SubcontractAdvance, EquipmentCost, Salaries, CustodyAdvance, CustodyReturn, OfficeCustodyAdvance, EquipmentRental];

    /// <summary>
    /// Money put into the treasury from outside (owner capital, a loan, a client's payment): money in, never income and
    /// never a payment. Only a ledger entry's purpose: a deposit is not a payment request.
    /// </summary>
    public const string TreasuryDeposit = "TreasuryDeposit";

    /// <summary>An internal movement between the treasury and a custody, or between custodies: counted zero times as expense.</summary>
    public static bool IsInternalTransfer(string purpose) => purpose is CustodyAdvance or CustodyReturn;
}

/// <summary>How money leaves. Cash is paid by hand; bank transfers and cheques go through the bank and wait for its confirmation.</summary>
public static class PaymentMethods
{
    public const string BankTransfer = "BankTransfer";
    public const string Cheque = "Cheque";
    public const string Cash = "Cash";

    public static IReadOnlyList<string> All { get; } = [BankTransfer, Cheque, Cash];

    public static bool GoesThroughBank(string method) => method is BankTransfer or Cheque;
}

/// <summary>The payment kinds a source module settles (<see cref="IPaymentSource.SourceType"/>).</summary>
public static class PaymentSourceTypes
{
    public const string SupplierPayment = "SupplierPayment";
    public const string WorkerPayment = "WorkerPayment";
    public const string SubcontractPayment = "SubcontractPayment";
    public const string EquipmentCostPayment = "EquipmentCostPayment";
    public const string SalarySheetPayment = "SalarySheetPayment";

    /// <summary>Cash handed to a custody (Projects writes the custody funding when the request is paid).</summary>
    /// <summary>A deposit into the treasury (Finance's own <c>TreasuryDeposit</c>); also the counterparty type of its entry.</summary>
    public const string TreasuryDeposit = "TreasuryDeposit";

    public const string CustodyFunding = "CustodyFunding";

    /// <summary>
    /// An internal transfer between the treasury and the custody hierarchy, written by Finance itself. Only a ledger
    /// entry's <c>SourceType</c>: a transfer is never a payment request.
    /// </summary>
    public const string CustodyTransfer = "CustodyTransfer";

    /// <summary>Cash handed to the office custody (Office records the disbursement when the request is paid).</summary>
    public const string OfficeCustodyFunding = "OfficeCustodyFunding";

    /// <summary>A payment to an equipment owner over one or more usage-billed agreements (Fleet writes it when paid).</summary>
    public const string EquipmentOwnerPayment = "EquipmentOwnerPayment";

    /// <summary>The source types a payment request may have (a custody transfer is not one).</summary>
    public static IReadOnlyList<string> All { get; } = [SupplierPayment, WorkerPayment, SubcontractPayment, EquipmentCostPayment, SalarySheetPayment, CustodyFunding, OfficeCustodyFunding, EquipmentOwnerPayment];
}

/// <summary>The records a request's lines point to (what each part of the money pays for).</summary>
public static class PaidRecordTypes
{
    public const string ProjectExpense = "ProjectExpense";
    public const string AttendanceLine = "AttendanceLine";
    public const string SubContract = "SubContract";
    public const string EquipmentCost = "EquipmentCost";

    /// <summary>A usage-billed equipment rental agreement (Fleet): what part of an owner payment settles it.</summary>
    public const string EquipmentRentalAgreement = "EquipmentRentalAgreement";
}

/// <summary>The request statuses. Stored by name and returned to the client.</summary>
public static class PaymentRequestStatuses
{
    public const string Submitted = "Submitted";
    public const string Approved = "Approved";
    public const string SentToBank = "SentToBank";
    public const string Paid = "Paid";
    public const string Rejected = "Rejected";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Reversed = "Reversed";
}

/// <summary>Database names the source modules recognise when two identical forms race (a lost race becomes the first answer).</summary>
public static class PaymentRequestIndexes
{
    public const string IdempotencyKey = "UX_PaymentRequest_IdempotencyKey";
}
