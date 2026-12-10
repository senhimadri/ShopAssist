namespace ShopAssist.Evals;

public sealed record CheckResult(string Name, bool Passed, string? Detail = null);

public static class Check
{
    public static CheckResult That(string name, bool condition, string? detail = null) =>
        new(name, condition, condition ? null : detail);

    // Tool names differ in case and underscores between the trace, the MCP server and the specs.
    public static string Normalize(string s) => s.Replace("_", "").ToLowerInvariant();
}
