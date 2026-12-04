namespace ShopAssist.Core.Workflows;

public enum CaseStatus { PendingApproval, Approved, Rejected, Completed }

/// <summary>
/// One refund request. It is a record of a decision, not the refund itself.
/// The status controls what can happen next.
/// </summary>
public sealed record RefundCase(
    string CaseId,
    string CustomerId,
    string OrderNumber,
    decimal Amount,
    string Reason,
    CaseStatus Status,
    DateTime CreatedUtc,
    string? DecidedBy,
    DateTime? DecidedUtc);

