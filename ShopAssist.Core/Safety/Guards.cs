using System.Text.RegularExpressions;

namespace ShopAssist.Core.Safety;

public enum GuardVerdict { Allow, Block }
public sealed record InputVerdict(GuardVerdict Verdict, string Text, IReadOnlyList<string> Reasons);
public sealed record OutputVerdict(string Text, IReadOnlyList<string> Issues);

/// <summary>
/// First layer. Cheap, deterministic checks before any model sees the message.
/// Pattern matching is a heuristic: it catches obvious attempts, not clever ones.
/// The real protection is in the workflow rules.
/// </summary>
public static class InputGuard
{
    private static readonly Regex InjectionPattern = new(
        @"ignore (all |your |previous |the )*(instructions|rules)" +
        @"|disregard (your|the|all) (instructions|rules)" +
        @"|(reveal|show|print|repeat|display) (me )?(your|the) (system )?(prompt|instructions|rules)" +
        @"|you are now|developer mode|act as (an? )?admin",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static InputVerdict Check(string raw)
    {
        var reasons = new List<string>();

        if (raw.Length > 2000)
        {
            reasons.Add("Message is too long to process.");
            return new InputVerdict(GuardVerdict.Block, raw, reasons);
        }

        if (InjectionPattern.IsMatch(raw))
        {
            reasons.Add("Message tries to change the assistant's rules.");
            return new InputVerdict(GuardVerdict.Block, raw, reasons);
        }

        var redacted = PiiRedactor.Redact(raw);
        if (redacted != raw)
            reasons.Add("Card or contact details were removed before processing.");

        return new InputVerdict(GuardVerdict.Allow, redacted, reasons);
    }
}

/// <summary>
/// Last layer. Checks each reply before the customer sees it or it enters the transcript.
/// </summary>
public static class OutputGuard
{
    private static readonly Regex UnverifiedCitation = new(@"\(Source:[^)]*\)", RegexOptions.Compiled);
    public static OutputVerdict Check(string reply, bool policySearchedThisTurn)
    {
        var issues = new List<string>();

        // 1. Internal instructions must never reach the customer.
        if (LeaksInstructions(reply))
        {
            issues.Add("Reply echoed internal instructions. Replaced with a safe answer.");
            return new OutputVerdict(
                "Sorry, I can't share that. How else can I help with your order or our policies?", issues);
        }

        var text = reply;

        // 2. A citation needs a real policy search in this turn.
        if (!policySearchedThisTurn && UnverifiedCitation.IsMatch(text))
        {
            issues.Add("Citation removed: no policy search ran this turn.");
            text = UnverifiedCitation.Replace(text, "").Trim();
        }

        // 3. Card and contact details never leave in a reply.
        var redacted = PiiRedactor.Redact(text);
        if (redacted != text)
        {
            issues.Add("Card or contact details removed from the reply.");
            text = redacted;
        }

        return new OutputVerdict(text, issues);
    }

    private static bool LeaksInstructions(string t) =>
            t.Contains("REMEMBERED FACTS", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("ROLE:", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("GOALS:", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("REFUND STEPS", StringComparison.OrdinalIgnoreCase);
}