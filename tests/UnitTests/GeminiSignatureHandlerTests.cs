using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ticketing.Assistant;

namespace Ticketing.UnitTests;

public sealed class GeminiSignatureHandlerTests
{
    private sealed class Fake(Func<string, string> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add(body);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer(body), Encoding.UTF8, "application/json")
            };
        }
    }

    private const string ToolCallAnswer = """
        {"choices":[{"message":{"role":"assistant","tool_calls":[
          {"id":"call-1","type":"function","function":{"name":"search_events","arguments":"{}"},
           "extra_content":{"google":{"thought_signature":"SIG-ONE"}}}]}}]}
        """;

    private static string Conversation(string callId) => $$$"""
        {"model":"m","messages":[{"role":"user","content":"hi"},
          {"role":"assistant","tool_calls":[{"id":"{{{callId}}}","type":"function","function":{"name":"search_events","arguments":"{}"}}]},
          {"role":"tool","tool_call_id":"{{{callId}}}","content":"[]"}]}
        """;

    private static string SignatureSent(string request) =>
        JsonNode.Parse(request)!["messages"]![1]!["tool_calls"]![0]!["extra_content"]!["google"]!["thought_signature"]!
            .GetValue<string>();

    private static async Task Send(HttpMessageInvoker client, string body) =>
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "http://google.test/chat")
            { Content = new StringContent(body, Encoding.UTF8, "application/json") }, default);

    [Fact]
    public async Task A_signature_from_an_answer_is_sent_back_with_the_same_tool_call()
    {
        var inner = new Fake(_ => ToolCallAnswer);
        using var client = new HttpClient(new GeminiSignatureHandler { InnerHandler = inner });

        await Send(client, """{"model":"m","messages":[{"role":"user","content":"hi"}]}""");
        await Send(client, Conversation("call-1"));

        Assert.Equal("SIG-ONE", SignatureSent(inner.Requests[1]));
    }

    [Fact]
    public async Task A_tool_call_it_never_saw_gets_googles_placeholder_so_the_request_is_still_accepted()
    {
        var inner = new Fake(_ => """{"choices":[]}""");
        using var client = new HttpClient(new GeminiSignatureHandler { InnerHandler = inner });

        await Send(client, Conversation("unknown"));

        Assert.Equal("skip_thought_signature_validator", SignatureSent(inner.Requests[0]));
    }

    [Fact]
    public async Task An_error_page_passes_through_untouched()
    {
        var inner = new Fake(_ => "<html>busy</html>");
        using var client = new HttpClient(new GeminiSignatureHandler { InnerHandler = inner });

        var response = await client.PostAsync("http://google.test/chat", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal("<html>busy</html>", await response.Content.ReadAsStringAsync());
    }
}
