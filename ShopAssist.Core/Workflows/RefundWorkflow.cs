using ShopAssist.Core.Orders;

namespace ShopAssist.Core.Workflows;

public enum RefundDecision { Completed, AwaitingApproval, Rejected }
public sealed record RefundOutcome(RefundDecision Decision, string Message, string? CaseId);

/// <summary>
/// The refund process in code. Owner, status and total come from the order system,
/// never from the model or the customer's message.
/// </summary>
public sealed class RefundWorkflow(RefundCaseStore cases, OrderFactsClient orders, decimal approvalLimit = 100m)
{
    public decimal ApprovalLimit => approvalLimit;

    /// <summary>Step 1 of the workflow: a customer asks for a refund. We validate, then route.</summary>
    public async Task<RefundOutcome> RequestAsync(
        string customerId, string orderNumber, decimal amount, string reason, CancellationToken ct = default)
    {
        var order = await orders.GetAsync(orderNumber, ct);

        if (order is null || !order.Found)
            return Rejected($"Order {orderNumber} was not found.");

        // Rule 1: ownership. A customer can refund only their own orders.
        if (!string.Equals(order.CustomerId, customerId, StringComparison.Ordinal))
            return Rejected("This order is not linked to your account.");

        // Rule 2: money moves only for delivered orders.
        if (!string.Equals(order.Status, "Delivered", StringComparison.OrdinalIgnoreCase))
            return Rejected($"Order {orderNumber} is '{order.Status}', so it cannot be refunded yet. " +
                            "Offer a human agent to review the damage report.");

        var total = order.Total ?? 0m;
        // Rule 3: the amount must be positive and not more than the order total.
        if (amount <= 0)
            return Rejected("Refund amount must be greater than zero.");
        if (amount > total)
            return Rejected($"Refund ({amount}) is more than the order total ({total}).");

        var caseId = Guid.NewGuid().ToString("N")[..10];

        var refundCase = new RefundCase(caseId, customerId, orderNumber, amount, reason,
                CaseStatus.PendingApproval, DateTime.UtcNow, null, null);

        // Rule 4: small refunds are approved automatically; large ones wait for a manager.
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
    private static RefundOutcome Rejected(string message) =>
        new(RefundDecision.Rejected, message, null);
}
