using ShopAssist.Core.Models;

namespace ShopAssist.Core.Team;

public enum Route { Orders, Returns, General, Human }
public sealed record RouteDecision(Route Route, string Reason);

/// <summary>
/// Deterministic routing. The LLM labelled the message; this code decides where it goes.
/// That makes every routing decision testable and easy to audit.
/// </summary>
public static class TriageRouter
{
    public static RouteDecision Decide(CustomerIntent intent)
    {
        // Safety first: the classifier's handoff flag always wins.
        if (intent.NeedsHumanHandoff)
            return new RouteDecision(Route.Human, "Flagged for a person (anger, legal threat, or safety).");

        return intent.Intent switch
        {
            IntentType.OrderStatus => new RouteDecision(Route.Orders, "Order status question."),
            IntentType.Return or IntentType.Refund => new RouteDecision(Route.Returns, "Return or refund request."),
            _ => new RouteDecision(Route.General, $"{intent.Intent} goes to general support.")
        };
    }
}
