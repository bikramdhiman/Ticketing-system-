using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Ticketing.Assistant;

/// <summary>
/// Gemini 3 models attach a "thought signature" to each tool call and insist it comes back when the conversation is
/// sent again. The OpenAI client library does not know about it and drops it, so Gemini answers 400.
/// This handler sits between the library and Google: it remembers the signature of each tool call it sees in a
/// response and puts it back into later requests. For a call it never saw (for example after a restart) it sends
/// Google's documented placeholder, which Google accepts with a note that quality may suffer slightly.
/// </summary>
public sealed class GeminiSignatureHandler : DelegatingHandler
{
    private const string Placeholder = "skip_thought_signature_validator";
    private readonly ConcurrentDictionary<string, string> _signatures = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Content is { } content && await content.ReadAsStringAsync(ct) is { Length: > 0 } text
            && JsonNode.Parse(text) is JsonObject body)
        {
            Restore(body);
            var replacement = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            request.Content = replacement;
        }

        var response = await base.SendAsync(request, ct);

        var json = await response.Content.ReadAsStringAsync(ct);
        Remember(json);
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "application/json";
        response.Content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue(mediaType));
        return response;
    }

    private void Restore(JsonObject body)
    {
        if (body["messages"] is not JsonArray messages)
            return;
        foreach (var message in messages.OfType<JsonObject>())
        {
            if (message["tool_calls"] is not JsonArray calls)
                continue;
            foreach (var call in calls.OfType<JsonObject>())
            {
                var signature = call["id"]?.GetValue<string>() is { } id && _signatures.TryGetValue(id, out var known)
                    ? known : Placeholder;
                call["extra_content"] = new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = signature } };
            }
        }
    }

    private void Remember(string json)
    {
        try
        {
            if (JsonNode.Parse(json)?["choices"] is not JsonArray choices)
                return;
            foreach (var call in choices.OfType<JsonObject>()
                         .Select(c => c["message"]?["tool_calls"] as JsonArray).Where(c => c is not null)
                         .SelectMany(c => c!.OfType<JsonObject>()))
            {
                if (call["id"]?.GetValue<string>() is { } id
                    && call["extra_content"]?["google"]?["thought_signature"]?.GetValue<string>() is { } signature)
                    _signatures[id] = signature;
            }
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException)
        {
            // Not a chat answer (for example an error page): nothing to remember.
        }
    }
}
