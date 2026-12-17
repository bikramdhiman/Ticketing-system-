namespace Ticketing.Assistant;

public sealed record AssistantOptions
{
    /// <summary>"anthropic" or "gemini". Empty means: whichever key is configured.</summary>
    public string? Provider { get; init; }

    public string Model { get; init; } = "claude-sonnet-5-5";

    /// <summary>The Google model. This one answered a full booking chat on the free tier; Google retires names over time.</summary>
    public string GeminiModel { get; init; } = "gemini-3.1-flash-lite";

    /// <summary>The most the model may write in one answer. Bounds the cost of one message.</summary>
    public int MaxOutputTokens { get; init; } = 1024;

    public int MaxMessageChars { get; init; } = 500;

    /// <summary>Messages in one conversation. The whole history is sent each time, so it must stop somewhere.</summary>
    public int MaxTurnsPerConversation { get; init; } = 20;

    /// <summary>Tool calls the model may chain for one message, so it cannot loop forever.</summary>
    public int MaxToolRounds { get; init; } = 6;

    public TimeSpan ProposalLifetime { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan ConversationIdle { get; init; } = TimeSpan.FromMinutes(30);
}
