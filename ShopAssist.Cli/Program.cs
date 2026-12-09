using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using ShopAssist.Core;
using ShopAssist.Core.Agents;
using ShopAssist.Core.Knowledge;
using ShopAssist.Core.Mcp;
using ShopAssist.Core.Memory;
using ShopAssist.Core.Planning;
using ShopAssist.Core.Team;
using ShopAssist.Core.Tools;
using ShopAssist.Core.Workflows;


var config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false)
                .AddEnvironmentVariables()
                .Build();

IChatClient chat = ChatClientFactory.Create(config);

var extractor = new CustomerMemoryExtractor(chat);


using var memory = new CustomerMemoryStore("shopassist.db");

// Hard-coded for the course. Day 12 replaces this with real authentication.
const string customerId = "cust-001";

// Policy knowledge: build the index once per session.
var embedder = ChatClientFactory.CreateEmbedder(config);
var policyIndex = new PolicyIndex(embedder);
var policyText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Knowledge", "policies.md"));
await policyIndex.BuildAsync(PolicyChunker.Chunk(policyText));

// Orders and products belong to the MCP server (a separate process owned by another team).
// The server project is found relative to the CLI's build output folder.
var ordersServerProject = Path.GetFullPath(
    Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ShopAssist.OrdersMcp", "ShopAssist.OrdersMcp.csproj"));
Console.WriteLine($"[mcp] starting orders server: {ordersServerProject}");

var (mcpClient, mcpTools) = await McpToolLoader.ConnectAsync(ordersServerProject);
await using var _mcp = mcpClient;

// Refunds: the workflow owns the rules and the case store.
using var refundCases = new RefundCaseStore("shopassist.db");
var refundWorkflow = new RefundWorkflow(refundCases, approvalLimit: 100m);



// Tools owned by ShopAssist itself: policy search and customer memory.
var localTools = new ShopTools(memory, customerId, policyIndex, refundWorkflow).AsAIFunctions();
var allTools = mcpTools.Concat(localTools).ToList();

// Load remembered facts at session start and place them in the system prompt.
var rememberedFacts = memory.Recall(customerId);
var factsText = rememberedFacts.Count == 0 ? "No remembered facts for this customer yet."
                : string.Join("\n", rememberedFacts.Select(f => $"- {f.Key}: {f.Value}"));

var team = new SupportTeam(chat, allTools, factsText);

Console.WriteLine("ShopAssist (multi-agent) ready.");
Console.WriteLine("Commands: /reset  /pending  /approve <id>  /reject <id>  /exit");


while (true)
{
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.Write("\nYou: ");
    Console.ResetColor();

    var input = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(input)) continue;
    if (input == "/exit") break;

    if (input == "/reset")
    {
        team.Reset();
        Console.WriteLine("(conversation cleared)");
        continue;
    }

    if (input == "/pending")
    {
        var pending = refundCases.Pending();
        if (pending.Count == 0) Console.WriteLine("  (no pending cases)");
        foreach (var c in pending)
            Console.WriteLine($"  {c.CaseId}  order {c.OrderNumber}  amount {c.Amount}  reason: {c.Reason}");
        continue;
    }

    if (input.StartsWith("/approve") || input.StartsWith("/reject"))
    {
        var parts = input.Split(' ', 2);
        var outcome = refundWorkflow.Decide(parts[1].Trim(), parts[0] == "/approve", managerId: "manager-01");
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine($"[workflow] {outcome.Decision}: {outcome.Message}");
        Console.ResetColor();
        continue;
    }

    try
    {
        // Long-term memory: pull durable facts out of what the customer just said.
        try
        {
            foreach (var fact in await extractor.ExtractAsync(input))
            {
                memory.Remember(customerId, fact.Key, fact.Value);
                Console.ForegroundColor = ConsoleColor.Blue;
                Console.WriteLine($"[remembered] {fact.Key} = {fact.Value}");
                Console.ResetColor();
            }
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"[memory extract skipped] {ex.Message}");
            Console.ResetColor();
        }

        var policySearched = false;

        var reply = await team.HandleAsync(input, msg =>
        {
            var isPolicyStep = msg.Contains("searchpolicies", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("search_policies", StringComparison.OrdinalIgnoreCase);
            if (isPolicyStep) policySearched = true;

            Console.ForegroundColor = isPolicyStep ? ConsoleColor.Yellow : ConsoleColor.DarkMagenta;
            Console.WriteLine(msg);
            Console.ResetColor();
        });

        // Guard: a reply that cites a policy must follow a real policy search in this turn.
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"[intent] {reply.Intent.Intent} ({reply.Intent.Confidence:P0}) order={reply.Intent.OrderNumber ?? "-"}");
        Console.WriteLine($"[route] {reply.Route}: {reply.RouteReason}");
        Console.ResetColor();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"ShopAssist: {reply.Reply}");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        if (reply.Run is not null)
            Console.WriteLine($"[steps: {reply.Run.Steps}, tool calls: {reply.Run.ToolCalls}, limit hit: {reply.Run.HitLimit}]");
        Console.ResetColor();

        // Guard from Day 10: a cited policy must come from a real search this turn.
        if (reply.Reply.Contains("(Source:") && !policySearched)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("[guard] reply cites a source, but SearchPolicies did not run this turn. Treat the citation as unverified.");
            Console.ResetColor();
        }
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[error] {ex.GetType().Name}: {ex.Message}");
        Console.ResetColor();
    }
}