using ShopAssist.Core.Store;
using ShopAssist.Core.Workflows;

namespace ShopAssist.Core.Workflows;

public enum RefundDecision { Completed, AwaitingApproval, Rejected }
public sealed record RefundOutcome(RefundDecision Decision, string Message, string? CaseId);

/// <summary>
/// The refund process, written as code. The model cannot skip a step.
/// Rules live here, not in the prompt.
/// </summary>
public sealed class RefundWorkflow(RefundCaseStore cases, decimal approvalLimit = 100m)
{
    public decimal ApprovalLimit => approvalLimit;

    /// <summary>Step 1 of the workflow: a customer asks for a refund. We validate, then route.</summary>
    public RefundOutcome Request(string customerId, string orderNumber, string orderStatus,
                                    decimal amount, decimal orderTotal, string reason)
    {
        // Rule 0: money moves only for delivered orders. A damage claim on an order
        // the system still shows in transit goes to a human to reconcile.
        if (!string.Equals(orderStatus, "Delivered", StringComparison.OrdinalIgnoreCase))
            return new RefundOutcome(RefundDecision.Rejected,
                $"Order {orderNumber} is currently '{orderStatus}', so it cannot be refunded yet. " +
                "Offer to connect the customer with a human agent to review the damage report.", null);

        // Rule 1: the amount must be positive and not exceed what was paid.
        if (amount <= 0)
            return new RefundOutcome(RefundDecision.Rejected, "Refund amount must be greater than zero.", null);

        if (amount > orderTotal)
            return new RefundOutcome(RefundDecision.Rejected, $"Refund ({amount}) is more than the order total ({orderTotal}).", null);

        var caseId = Guid.NewGuid().ToString("N")[..10];

        var refundCase = new RefundCase(caseId, customerId, orderNumber, amount, reason,
                CaseStatus.PendingApproval, DateTime.UtcNow, null, null);

        // Rule 2: small refunds are approved automatically; large ones wait for a manager.
        if (amount <= approvalLimit)
        {
            refundCase = refundCase with { Status = CaseStatus.Approved };
            cases.Add(refundCase);
            return Execute(refundCase);
        }

        cases.Add(refundCase);
        return new RefundOutcome(RefundDecision.AwaitingApproval,
            $"Refund of {amount} needs manager approval (limit is {approvalLimit}). Case {caseId} is pending.", caseId);
    }

    /// <summary>Step 2: a manager approves or rejects a pending case.</summary>
    public RefundOutcome Decide(string caseId, bool approve, string managerId)
    {
        var target = approve ? CaseStatus.Approved : CaseStatus.Rejected;
        if (!cases.TryTransition(caseId, CaseStatus.PendingApproval, target, managerId))
            return new RefundOutcome(RefundDecision.Rejected,
                $"Case {caseId} is not pending (already decided or unknown).", caseId);

        if (!approve)
            return new RefundOutcome(RefundDecision.Rejected, $"Case {caseId} rejected by {managerId}.", caseId);

        var approved = cases.Get(caseId)!;
        return Execute(approved);
    }

    /// <summary>Step 3: run the refund. Only reachable for Approved cases, and only once.</summary>
    private RefundOutcome Execute(RefundCase c)
    {
        // Idempotency: mark Completed only if it is still Approved.
        if (!cases.TryTransition(c.CaseId, CaseStatus.Approved, CaseStatus.Completed, null))
            return new RefundOutcome(RefundDecision.Completed,
                $"Case {c.CaseId} was already completed. No second refund issued.", c.CaseId);

        // In a real system this calls the payment provider. Here we simulate it.
        return new RefundOutcome(RefundDecision.Completed,
            $"Refund of {c.Amount} for order {c.OrderNumber} issued (case {c.CaseId}).", c.CaseId);
    }
}
