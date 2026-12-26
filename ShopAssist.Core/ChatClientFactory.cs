using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OllamaSharp;
using OpenAI;

namespace ShopAssist.Core;

/// <summary>
/// Builds the IChatClient (our "connection to the LLM") from configuration.
/// Think of it like a database connection factory: the rest of the app
/// never knows which provider is behind the interface.
/// </summary>
public static class ChatClientFactory
{
    public static IChatClient Create(IConfiguration config)
    {
        var provider = config["Ai:Provider"] ?? "Ollama";

        return provider.ToLowerInvariant() switch
        {
            "claudegateway" => CreateClaudeGateway(config),
            "ollama" => CreateOllama(config),
            "githubmodels" => CreateGitHubModels(config),
            
            _ => throw new InvalidOperationException(
                $"Unknown Ai:Provider '{provider}'. Use 'Ollama', 'GitHubModels' or 'ClaudeGateway'.")
        };
    }
    private static IChatClient CreateOllama(IConfiguration config)
    {
        var endpoint = config["Ai:Ollama:Endpoint"] ?? "http://localhost:11434";
        var model = config["Ai:Ollama:Model"] ?? "llama3.2:3b";

        // OllamaApiClient implements IChatClient
        return new OllamaApiClient(new Uri(endpoint), model);
    }
    private static IChatClient CreateGitHubModels(IConfiguration config)
    {
        var token = config["GITHUB_TOKEN"]
            ?? throw new InvalidOperationException(
                "Set the GITHUB_TOKEN environment variable (token needs 'Models: read').");
        var model = config["Ai:GitHubModels:Model"] ?? "openai/gpt-4o-mini";

        // GitHub Models speaks the OpenAI protocol, so the OpenAI SDK works with a custom endpoint.
        var client = new OpenAIClient(
            new ApiKeyCredential(token),
            new OpenAIClientOptions { Endpoint = new Uri("https://models.github.ai/inference") });

        return client.GetChatClient(model).AsIChatClient();
    }
    /// <summary>
    /// The local Claude Code gateway (Claude_api_server). It speaks the OpenAI protocol,
    /// so the OpenAI SDK works with a custom endpoint, the same way as GitHub Models.
    /// The key is the gateway's own "gw-..." key, not an Anthropic key.
    /// </summary>
    private static IChatClient CreateClaudeGateway(IConfiguration config)
    {
        var endpoint = config["Ai:ClaudeGateway:Endpoint"] ?? "http://127.0.0.1:8002/v1";
        var apiKey = config["Ai:ClaudeGateway:ApiKey"]?? throw new InvalidOperationException("Set the Ai:ClaudeGateway:ApiKey environment variable.");
        var model = config["Ai:ClaudeGateway:Model"] ?? "claude-sonnet-5-5";

        // The gateway reads the effort from the model name: "claude-sonnet-5-5:medium".
        var effort = config["Ai:ClaudeGateway:ReasoningEffort"];
        if (!string.IsNullOrWhiteSpace(effort)) model = $"{model}:{effort.Trim().ToLowerInvariant()}";

        var client = new OpenAIClient(
            new ApiKeyCredential(apiKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(endpoint),
                // Each request is a full `claude -p` run (the gateway allows up to 180 s).
                NetworkTimeout = TimeSpan.FromSeconds(200),
                // Every retry is another run on your Claude plan, so retry at most once.
                RetryPolicy = new ClientRetryPolicy(maxRetries: 1),
            });

        return client.GetChatClient(model).AsIChatClient();
    }
    /// <summary>
    /// The gateway key: Ai:ClaudeGateway:ApiKey if set (e.g. the Ai__ClaudeGateway__ApiKey environment
    /// variable), otherwise read from the gateway's own gateway_key.txt (Ai:ClaudeGateway:KeyFile),
    /// so the key never has to be copied into this repo.
    /// </summary>
    private static string ReadGatewayKey(IConfiguration config)
    {
        var apiKey = config["Ai:ClaudeGateway:ApiKey"];
        if (!string.IsNullOrWhiteSpace(apiKey)) return apiKey.Trim();

        var keyFile = config["Ai:ClaudeGateway:KeyFile"];
        if (!string.IsNullOrWhiteSpace(keyFile))
        {
            keyFile = Environment.ExpandEnvironmentVariables(keyFile);
            if (File.Exists(keyFile))
            {
                var key = File.ReadAllText(keyFile).Trim();
                if (key.Length > 0) return key;
            }
            throw new InvalidOperationException(
                $"Gateway key file not found or empty: {keyFile}. Start the gateway once (it creates the file), " +
                "or fix Ai:ClaudeGateway:KeyFile in appsettings.json.");
        }
        throw new InvalidOperationException(
            "No gateway key. Set Ai:ClaudeGateway:KeyFile in appsettings.json to the gateway's gateway_key.txt, " +
            "or set the Ai__ClaudeGateway__ApiKey environment variable.");
    }
    // Embeddings always come from Ollama: the Claude gateway has no embeddings endpoint.
    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbedder(IConfiguration config)
    {
        var endpoint = config["Ai:Ollama:Endpoint"] ?? "http://localhost:11434";
        var model = config["Ai:Ollama:EmbeddingModel"] ?? "nomic-embed-text";
        return new OllamaApiClient(new Uri(endpoint), model);
    }
}