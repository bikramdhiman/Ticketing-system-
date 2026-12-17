using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Ticketing.Assistant;

namespace Ticketing.UnitTests;

public sealed class ModelProviderTests
{
    private static IConfiguration Keys(string? anthropic, string? gemini) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Anthropic:ApiKey"] = anthropic,
            ["Gemini:ApiKey"] = gemini
        }).Build();

    private static string? Endpoint(IChatClient client) =>
        client.GetService<ChatClientMetadata>()?.ProviderUri?.ToString();

    [Fact]
    public void Gemini_is_chosen_by_name_and_talks_to_googles_endpoint()
    {
        var client = ModelProvider.Create(Keys("a", "g"), new AssistantOptions { Provider = "gemini" });

        Assert.NotNull(client);
        Assert.Equal(ModelProvider.GeminiEndpoint, Endpoint(client));
    }

    [Fact]
    public void A_gemini_key_alone_is_enough_when_no_provider_is_named()
    {
        var client = ModelProvider.Create(Keys(null, "g"), new AssistantOptions());

        Assert.Equal(ModelProvider.GeminiEndpoint, Endpoint(client!));
    }

    [Fact]
    public void Claude_comes_first_when_both_keys_exist_and_no_provider_is_named()
    {
        var client = ModelProvider.Create(Keys("a", "g"), new AssistantOptions());

        Assert.NotNull(client);
        Assert.NotEqual(ModelProvider.GeminiEndpoint, Endpoint(client));
    }

    [Fact]
    public void Naming_a_provider_without_its_key_switches_the_assistant_off()
    {
        Assert.Null(ModelProvider.Create(Keys("a", null), new AssistantOptions { Provider = "gemini" }));
        Assert.Null(ModelProvider.Create(Keys("a", "g"), new AssistantOptions { Provider = "unknown" }));
    }
}
