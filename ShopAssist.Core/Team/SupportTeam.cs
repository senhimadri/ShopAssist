using Microsoft.Extensions.AI;
using ShopAssist.Core.Agents;
using ShopAssist.Core.Memory;
using ShopAssist.Core.Models;
using ShopAssist.Core.Planning;
using ShopAssist.Core.Safety;

namespace ShopAssist.Core.Team;

public sealed record TeamReply(CustomerIntent Intent,Route Route,string RouteReason,string Reply, AgentRunResult? Run, IReadOnlyList<string> OutputIssues);

/// <summary>
/// Triage plus specialists. The team owns the customer-visible transcript.
/// Each specialist sees that transcript and only its own tools.
/// Tool outputs stay inside the specialist that produced them.
/// </summary>
/// 
public sealed class SupportTeam
{
    private readonly IntentClassifier _classifier;
    private readonly Planner _planner;
    private readonly ConversationCompactor _compactor;
    private readonly string _factsText;
    private readonly Dictionary<Route, (SpecialistSpec Spec, SupportAgent Agent)> _specialists;

    // Index 0 is a system note, so the compactor can use the same layout as Day 5.
    private readonly List<ChatMessage> _transcript =
        [new ChatMessage(ChatRole.System, "Conversation so far (customer-visible turns only).")];
    public SupportTeam(IChatClient chat, IReadOnlyList<AIFunction> allTools, string factsText)
    {
        _classifier = new IntentClassifier(chat);
        _planner = new Planner(chat);
        _compactor = new ConversationCompactor(chat);
        _factsText = factsText;

        _specialists = new()
        {
            [Route.Orders] = (Specialists.Orders, Build(chat, allTools, Specialists.Orders)),
            [Route.Returns] = (Specialists.Returns, Build(chat, allTools, Specialists.Returns)),
            [Route.General] = (Specialists.General, Build(chat, allTools, Specialists.General)),
        };
    }

    public async Task<TeamReply> HandleAsync(string input, Action<string>? trace = null, CancellationToken ct = default)
    {
        CustomerIntent intent;
        try
        {
            intent = await _classifier.ClassifyIntentAsync(input, ct);
        }
        catch (Exception ex)
        {
            // If classification fails, send the case to general support rather than guessing.
            intent = new CustomerIntent(IntentType.Unknown, 0, null, false, $"Classification failed: {ex.Message}");
        }
        var decision = TriageRouter.Decide(intent);

        if (decision.Route == Route.Human)
        {
            const string handoff = "I'm connecting you with a member of our team, who can review this with you.";
            Record(input, handoff);
            return new TeamReply(intent, decision.Route, decision.Reason, handoff, null, []);
        }

        var (spec, agent) = _specialists[decision.Route];

        await _compactor.CompactIfNeededAsync(_transcript, ct);

        // The specialist's own working notes: its prompt, the shared transcript, and this question.
        var local = new List<ChatMessage>
        {
            new(ChatRole.System, spec.Prompt + "\n\nREMEMBERED FACTS:\n" + _factsText)
        };

        local.AddRange(_transcript.Skip(1));
        local.Add(new ChatMessage(ChatRole.User, input));

        var plan = await _planner.PlanAsync(input, ct);

        if (plan.NeedsPlan)
        {
            trace?.Invoke($"[plan] {plan.Goal}");
            SupportAgent.AttachPlan(local, plan);
        }

        // Watch the trace so the output guard knows whether a policy search really ran.
        var policySearched = false;
        void Observe(string msg)
        {
            if (msg.Contains("searchpolicies", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("search_policies", StringComparison.OrdinalIgnoreCase))
                policySearched = true;
            trace?.Invoke(msg);
        }

        var run = await agent.RunAsync(local, Observe, ct);
        var checkedReply = OutputGuard.Check(run.Reply, policySearched);
        Record(input, checkedReply.Text);

        return new TeamReply(intent, decision.Route, decision.Reason,
            checkedReply.Text, run, checkedReply.Issues);
    }
    public void Reset() => _transcript.RemoveRange(1, _transcript.Count - 1);
    private void Record(string customerMessage, string reply)
    {
        _transcript.Add(new ChatMessage(ChatRole.User, customerMessage));
        _transcript.Add(new ChatMessage(ChatRole.Assistant, reply));
    }

    private static SupportAgent Build(IChatClient chat, IReadOnlyList<AIFunction> allTools, SpecialistSpec spec)
    {
        // Least privilege: each specialist receives only the tools named in its spec.
        var mine = allTools.Where(t => spec.ToolNames.Any(n => SameName(n, t.Name))).ToList();
        return new SupportAgent(chat, mine);
    }

    // MCP tools are snake_case (get_order_status), local tools are PascalCase (RequestRefund).
    // Comparing with underscores removed and case ignored matches both.
    private static bool SameName(string a, string b) =>
        string.Equals(a.Replace("_", ""), b.Replace("_", ""), StringComparison.OrdinalIgnoreCase);
}
