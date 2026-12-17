using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Ticketing.Assistant;

/// <summary>
/// Chooses which language model the assistant talks to. Everything else only knows IChatClient, so changing
/// provider changes nothing else.
///
///   Assistant:Provider = "anthropic" (Claude) or "gemini" (Google, has a free tier).
///   Left empty, it uses whichever key it finds, Anthropic first.
///
/// Keys come from user-secrets or environment variables, never from a file of the repository.
/// </summary>
public static class ModelProvider
{
    public const string GeminiEndpoint = "https://generativelanguage.googleapis.com/v1beta/openai/";

    /// <summary>Null when no key is configured: the assistant is then simply off.</summary>
    public static IChatClient? Create(IConfiguration configuration, AssistantOptions options)
    {
        var anthropicKey = Key(configuration["Anthropic:ApiKey"], "ANTHROPIC_API_KEY");
        var geminiKey = Key(configuration["Gemini:ApiKey"], "GEMINI_API_KEY");

        var provider = (options.Provider ?? "").Trim().ToLowerInvariant();
        if (provider == "")
            provider = anthropicKey is not null ? "anthropic" : geminiKey is not null ? "gemini" : "";

        return provider switch
        {
            "anthropic" when anthropicKey is not null =>
                new AnthropicClient { ApiKey = anthropicKey }.AsIChatClient(options.Model, options.MaxOutputTokens),
            "gemini" when geminiKey is not null =>
                new OpenAIClient(new ApiKeyCredential(geminiKey), new OpenAIClientOptions
                {
                    Endpoint = new Uri(GeminiEndpoint),
                    Transport = new HttpClientPipelineTransport(
                        new HttpClient(new GeminiSignatureHandler { InnerHandler = new HttpClientHandler() }))
                }).GetChatClient(options.GeminiModel).AsIChatClient(),
            _ => null
        };
    }

    private static string? Key(string? configured, string environmentVariable)
    {
        var key = string.IsNullOrWhiteSpace(configured) ? Environment.GetEnvironmentVariable(environmentVariable) : configured;
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
