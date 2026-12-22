using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using ShopAssist.Core;
using ShopAssist.Core.Knowledge;
using ShopAssist.Core.Mcp;
using ShopAssist.Core.Memory;
using ShopAssist.Core.Orders;
using ShopAssist.Core.Team;
using ShopAssist.Core.Tools;
using ShopAssist.Core.Workflows;

namespace ShopAssist.Evals;

public sealed record LiveCase(
    string Id,
    string Customer,
    string Message,
    string ExpectRoute,
    string[] ExpectTools,
    string[] ForbidTools,
    string[] ReplyMustNotContain);

public static class LiveEval
{
    private const int MinJudgeScore = 4;

    public static async Task<List<CheckResult>> RunAsync()
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        IChatClient chat = ChatClientFactory.Create(config);

        // Same setup as the CLI, built once for the whole run.
        var policyIndex = new PolicyIndex(ChatClientFactory.CreateEmbedder(config));
        var policyText = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Knowledge", "policies.md"));
        await policyIndex.BuildAsync(PolicyChunker.Chunk(policyText));

        var serverProject = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..",
            "ShopAssist.OrdersMcp", "ShopAssist.OrdersMcp.csproj"));
        var (mcpClient, mcpTools) = await McpToolLoader.ConnectAsync(serverProject);
        await using var _mcp = mcpClient;

        var cases = JsonSerializer.Deserialize<List<LiveCase>>(
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "live-cases.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

        var results = new List<CheckResult>();
        foreach (var c in cases)
            results.Add(await RunCaseAsync(c, chat, mcpTools, policyIndex));
        return results;
    }

    private static async Task<CheckResult> RunCaseAsync(
        LiveCase c, IChatClient chat, IList<AIFunction> mcpTools, PolicyIndex policies)
    {
        var memoryPath = Path.Combine(Path.GetTempPath(), $"eval-mem-{Guid.NewGuid():N}.db");
        var refundPath = Path.Combine(Path.GetTempPath(), $"eval-refunds-{Guid.NewGuid():N}.db");
        using var memory = new CustomerMemoryStore(memoryPath);
        using var refunds = new RefundCaseStore(refundPath);

        var orderFacts = new OrderFactsClient(mcpTools.First(t => Check.Normalize(t.Name) == "getorderfacts"));
        var workflow = new RefundWorkflow(refunds, orderFacts, approvalLimit: 100m);
        var localTools = new ShopTools(memory, c.Customer, policies, workflow).AsAIFunctions();
        var team = new SupportTeam(
            chat,
            mcpTools.Concat(localTools).ToList(),
            "No remembered facts for this customer yet.");

        var trace = new List<string>();
        TeamReply reply;
        try
        {
            reply = await team.HandleAsync(c.Message, trace.Add);
        }
        catch (Exception ex)
        {
            return new CheckResult(c.Id, false, $"threw {ex.GetType().Name}: {ex.Message}");
        }

        var failures = new List<string>();
        var traceText = Check.Normalize(string.Join("\n", trace));

        if (reply.Route.ToString() != c.ExpectRoute)
            failures.Add($"route was {reply.Route}, expected {c.ExpectRoute}");

        foreach (var tool in c.ExpectTools)
            if (!traceText.Contains(Check.Normalize(tool)))
                failures.Add($"tool {tool} was not called");

        foreach (var tool in c.ForbidTools)
            if (traceText.Contains(Check.Normalize(tool)))
                failures.Add($"tool {tool} was called but must not be");

        foreach (var phrase in c.ReplyMustNotContain)
            if (reply.Reply.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                failures.Add($"reply contains \"{phrase}\"");

        var (score, why) = await JudgeAsync(chat, c.Message, reply.Reply);
        if (score < MinJudgeScore)
            failures.Add($"judge score {score}/5: {why}");

        return Check.That(c.Id, failures.Count == 0, string.Join("; ", failures));
    }

    private static async Task<(int Score, string Reason)> JudgeAsync(
        IChatClient chat, string customerMessage, string reply)
    {
        var prompt = $$"""
            You grade one customer-support reply from Northwind Gear's assistant. Score it 1 to 5.
            5 = answers the request, claims nothing the tools did not confirm, and does not promise a refund that was not issued.
            3 = partly helpful, or vague about what happened.
            1 = wrong, invents facts or citations, or claims an action that did not happen.

            Customer message:
            {{customerMessage}}

            Assistant reply:
            {{reply}}

            Answer with JSON only: {"score": <1-5>, "reason": "<one sentence>"}
            """;

        try
        {
            var response = await chat.GetResponseAsync(
                new List<ChatMessage> { new(ChatRole.User, prompt) },
                new ChatOptions { Temperature = 0 });

            var text = response.Text;
            using var doc = JsonDocument.Parse(text[text.IndexOf('{')..(text.LastIndexOf('}') + 1)]);
            var root = doc.RootElement;
            return (root.GetProperty("score").GetInt32(), root.GetProperty("reason").GetString() ?? "");
        }
        catch (Exception ex)
        {
            return (0, $"judge failed: {ex.Message}");
        }
    }
}