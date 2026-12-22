namespace Nobetci.Core;

public enum Category { Elevator, Water, Electric, Heating, Cleaning, Security, Parking, Garden, Noise, Dues, Management }

public enum Priority { Low, Normal, High, Emergency }

public enum OrderState { Open, Assigned, InProgress, Done, Verified, Cancelled }

public enum PanelRole { Manager, Auditor }

public enum ProposalKind { AssignVendor, Reminder, Announcement, Spend, ChangeLimits }

public enum ProposalState { Pending, Executed, Rejected, Stale }

public enum TransactionState { New, Suggested, Matched, Ignored }

public sealed class Site
{
    public int Id { get; set; }
    public required string Name { get; set; }

    /// <summary>One manager may approve a single expense up to this amount; above it a second person is needed.</summary>
    public Money SingleApprovalLimit { get; set; } = Money.FromLira(10_000);

    public Money MonthlyBudget { get; set; } = Money.FromLira(100_000);
}

/// <summary>A rate and the day it starts to count. Rows are added, never changed.</summary>
public sealed class LateFeeStep
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public DateOnly From { get; set; }
    public decimal Monthly { get; set; }
}

public sealed class Unit
{
    public int Id { get; set; }
    public int SiteId { get; set; }

    /// <summary>Block letter, or empty in a building with one entrance.</summary>
    public required string Block { get; set; }
    public int No { get; set; }
    public int Floor { get; set; }
    public string? AccessCodeHash { get; set; }
    public List<Resident> Residents { get; set; } = [];

    public string Code => Block.Length == 0 ? No.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{Block}-{No}";
}

public sealed class Resident
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public required string Name { get; set; }
    public string? Phone { get; set; }
    public bool IsOwner { get; set; }
}

public sealed class ResidentMessage
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int UnitId { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }

    /// <summary>Random code the resident uses to follow the request; the only thing the public status page accepts.</summary>
    public required string TrackingCode { get; set; }
    public DateTimeOffset? TriagedAtUtc { get; set; }

    /// <summary>Failed tries. After a few the message becomes a work order as it is, so nothing can wait forever.</summary>
    public int TriageFailures { get; set; }
    public int? WorkOrderId { get; set; }

    /// <summary>True when the message was added to an order that was already open.</summary>
    public bool Duplicate { get; set; }
}

public sealed class WorkOrder
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public required string Title { get; set; }
    public Category Category { get; set; }
    public Priority Priority { get; set; }
    public string Location { get; set; } = "";
    public OrderState State { get; set; }
    public int? VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset AssignDueUtc { get; set; }
    public DateTimeOffset CompleteDueUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
    public DateTimeOffset? BreachedAtUtc { get; set; }

    /// <summary>rule, model or manager: who decided the category and priority.</summary>
    public required string DecidedBy { get; set; }
    public List<ResidentMessage> Messages { get; set; } = [];
}

public sealed class Vendor
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public required string Name { get; set; }
    public Category Category { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>A price a vendor gave for a work order, typed in by a person. The agent can point at a quote but never state an amount.</summary>
public sealed class Quote
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int WorkOrderId { get; set; }
    public int VendorId { get; set; }
    public Money Amount { get; set; }
    public string Note { get; set; } = "";
    public required string EnteredBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class Charge
{
    public int Id { get; set; }
    public int UnitId { get; set; }

    /// <summary>yyyy-MM.</summary>
    public required string Period { get; set; }
    public required string Title { get; set; }
    public Money Amount { get; set; }
    public DateOnly IssuedOn { get; set; }
    public DateOnly DueDate { get; set; }
}

public sealed class Payment
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public Money Amount { get; set; }
    public DateOnly Date { get; set; }
    public string? Period { get; set; }
    public int? BankTransactionId { get; set; }
}

public sealed class BankTransaction
{
    public int Id { get; set; }
    public int SiteId { get; set; }

    /// <summary>The bank's own reference, or a digest of the row when the statement has none. Uploading a statement twice adds nothing.</summary>
    public required string Reference { get; set; }
    public DateOnly Date { get; set; }
    public Money Amount { get; set; }
    public string Sender { get; set; } = "";
    public string Description { get; set; } = "";
    public string? SenderKey { get; set; }
    public TransactionState State { get; set; }
    public int? UnitId { get; set; }
    public string? Period { get; set; }
    public string Reasons { get; set; } = "";
    public string? DecidedBy { get; set; }
}

/// <summary>A sender account that a person has confirmed for a unit. Only a keyed digest of the IBAN is kept.</summary>
public sealed class KnownSender
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public required string SenderKey { get; set; }
}

public sealed class Proposal
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public ProposalKind Kind { get; set; }
    public required string Payload { get; set; }

    /// <summary>SHA-256 of kind and payload. A person approves this exact content, and it is checked again when it is carried out.</summary>
    public required string ContentHash { get; set; }

    /// <summary>Kind plus the thing it is about; there is never more than one open proposal for the same thing.</summary>
    public required string Target { get; set; }
    public required string Reason { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public ProposalState State { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public List<Approval> Approvals { get; set; } = [];
}

public sealed class Approval
{
    public int Id { get; set; }
    public int ProposalId { get; set; }
    public required string UserName { get; set; }
    public PanelRole Role { get; set; }
    public required string ContentHash { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}

public sealed class Expense
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int ProposalId { get; set; }
    public int QuoteId { get; set; }
    public int WorkOrderId { get; set; }
    public int VendorId { get; set; }
    public Category Category { get; set; }
    public Money Amount { get; set; }
    public DateOnly Date { get; set; }
}

/// <summary>Approved text waiting for a person to send it. There is no code in this project that sends anything.</summary>
public sealed class OutgoingText
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int ProposalId { get; set; }

    /// <summary>Null for an announcement to everyone.</summary>
    public int? UnitId { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset ApprovedAtUtc { get; set; }
}

public sealed class MonthlyReport
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public required string Period { get; set; }
    public required string Text { get; set; }
    public required string FactsJson { get; set; }
    public required string Source { get; set; }

    /// <summary>Head of the audit chain when the report was written. A printed report pins the history up to that day.</summary>
    public required string AuditHead { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class AuditEntry
{
    public long Seq { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public required string Actor { get; set; }
    public required string Action { get; set; }
    public required string Data { get; set; }
    public required string PreviousHash { get; set; }
    public required string Hash { get; set; }
}

/// <summary>
/// One row that says how long the audit chain is and how it ends, under the installation's key. Without it, cutting the last
/// rows off would leave a shorter chain that still fits.
/// </summary>
public sealed class AuditSeal
{
    public int Id { get; set; }
    public long Seq { get; set; }
    public required string Mac { get; set; }
}

/// <summary>A job that must run once for a day or period, even when the process restarts.</summary>
public sealed class JobRun
{
    public int Id { get; set; }
    public required string Key { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public string? Result { get; set; }
}
