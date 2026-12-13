using Microsoft.EntityFrameworkCore;

namespace AlMotaheda.Modules.Projects.Data;

/// <summary>
/// A site engineer's day of transactions (معاملات اليوم): a queue of entries that are posted one by one through the
/// module that owns each of them. Private to the user who made it. See docs/project-workspace/24-daily-transactions.md.
/// </summary>
/// <remarks>A batch and its entries are never a balance: nothing here is a cost, a payable or a payment.</remarks>
internal sealed class DailyBatch
{
    public int Id { get; set; }

    /// <summary>The engineer (Access user) who owns the batch. Nobody else sees it.</summary>
    public int UserId { get; set; }

    /// <summary>The project the batch was started on; each entry keeps its own project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The working day the batch is for; each entry keeps its own date.</summary>
    public DateOnly BatchDate { get; set; }

    public DailyBatchStatus Status { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? ClosedAt { get; set; }

    public List<DailyEntry> Entries { get; set; } = [];

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// One transaction of the day, kept as the exact request its module takes (<see cref="Payload"/>) until it is posted
/// through that module's own endpoint with <see cref="IdempotencyKey"/>.
/// </summary>
internal sealed class DailyEntry
{
    public int Id { get; set; }

    public int BatchId { get; set; }
    public DailyBatch Batch { get; set; } = null!;

    /// <summary>A key of <c>DailyCapabilities</c>, for example <c>subcontractors.work</c>.</summary>
    public string Capability { get; set; } = string.Empty;

    public int ProjectId { get; set; }

    public DateOnly EntryDate { get; set; }

    public DailyEntryState State { get; set; }

    /// <summary>JSON <c>{"route": {...}, "body": {...}}</c>: the module request, without its idempotency key.</summary>
    public string Payload { get; set; } = "{}";

    /// <summary>How the hub totals the entry, decided by the server from the capability and the payload.</summary>
    public DailyAmountKind AmountKind { get; set; }

    // What the queue shows, as typed. Never an authoritative amount: the module computes the real one.
    public string? EntityLabel { get; set; }
    public string? Description { get; set; }
    public decimal? Amount { get; set; }
    public decimal? Quantity { get; set; }
    public string? Unit { get; set; }

    /// <summary>JSON array of Archive document ids uploaded for this entry while drafting.</summary>
    public string? DocumentIds { get; set; }

    /// <summary>True once every document is linked to the posted record.</summary>
    public bool DocumentsLinked { get; set; }

    /// <summary>Made with the entry and never changed: every attempt sends it, so the module records the entry once.</summary>
    public Guid IdempotencyKey { get; set; }

    public int Attempts { get; set; }
    public DateTime? LastAttemptAt { get; set; }

    public DateTime? PostedAt { get; set; }
    public int? PostedBy { get; set; }

    /// <summary>What the module made, for example <c>PaymentRequest</c> 412 or <c>Expense</c> 88.</summary>
    public string? PostedRecordType { get; set; }
    public int? PostedRecordId { get; set; }

    /// <summary>The module endpoint the entry was posted to (resolved route).</summary>
    public string? PostedRoute { get; set; }

    /// <summary>The record's status as the module answered (Recorded, Submitted, Pending…).</summary>
    public string? ModuleStatus { get; set; }

    /// <summary>The amount the module computed, when its answer showed one to the caller.</summary>
    public decimal? PostedAmount { get; set; }

    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>JSON object of the module's field errors (field → messages).</summary>
    public string? ErrorFields { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>Stored by name.</summary>
internal enum DailyBatchStatus
{
    Open,
    Closed,
}

/// <summary>Stored by name.</summary>
internal enum DailyEntryState
{
    /// <summary>Saved, but not complete enough to post.</summary>
    Draft,

    /// <summary>Complete; waiting for submit.</summary>
    Ready,

    /// <summary>Sent to its module; the answer is not recorded yet.</summary>
    Processing,

    /// <summary>The module recorded it and it counts (or needs nothing more).</summary>
    Posted,

    /// <summary>The module recorded it; it waits for someone else's approval there.</summary>
    PendingApproval,

    /// <summary>The module refused it with a reason; nothing was recorded. Edit it and submit again.</summary>
    NeedsCorrection,

    /// <summary>No clear answer (network or server error): the module may hold it. Retry only, with the same key.</summary>
    Failed,
}

/// <summary>How an entry is totalled. The kinds are never added together.</summary>
internal enum DailyAmountKind
{
    None,

    /// <summary>The company now owes someone (work done, machine hours, a purchase on credit).</summary>
    Obligation,

    /// <summary>Money paid, or asked to be paid, to someone.</summary>
    Payment,

    /// <summary>A cost paid on site (from custody, or by the company for fuel).</summary>
    Expense,

    /// <summary>Money moving between custodies: never an expense.</summary>
    Transfer,
}

/// <summary>The daily transactions hub.</summary>
internal sealed partial class ProjectsDbContext
{
    public DbSet<DailyBatch> DailyBatches => Set<DailyBatch>();
    public DbSet<DailyEntry> DailyEntries => Set<DailyEntry>();
}
