using System.Net.Http.Json;
using System.Text;

namespace Ticketing.IntegrationTests;

/// <summary>
/// The local RabbitMQ. Tests work in virtual hosts of their own, so a running copy of the app and the tests
/// never see each other's messages.
/// </summary>
public static class TestBroker
{
    private static readonly string Address =
        Environment.GetEnvironmentVariable("TEST_RABBITMQ_CONNECTION") ?? "amqp://127.0.0.1:5672/";

    // RabbitMQ's management API, used to create virtual hosts and to look inside queues.
    private static readonly HttpClient Api = new()
    {
        BaseAddress = new Uri(Environment.GetEnvironmentVariable("TEST_RABBITMQ_API") ?? "http://127.0.0.1:15672/api/"),
        DefaultRequestHeaders = { Authorization = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("guest:guest"))) }
    };

    public static string BrokerAddress => Address;

    /// <summary>Pass another address to reach the broker some other way, for example through a FaultProxy.</summary>
    public static string ConnectionString(string virtualHost, string? address = null) =>
        $"{address ?? Address}{virtualHost}";

    public static async Task CreateAsync(string virtualHost)
    {
        (await Api.PutAsync($"vhosts/{virtualHost}", null)).EnsureSuccessStatusCode();
        (await Api.PutAsJsonAsync($"permissions/{virtualHost}/guest",
            new { configure = ".*", write = ".*", read = ".*" })).EnsureSuccessStatusCode();
    }

    public static Task DeleteAsync(string virtualHost) => Api.DeleteAsync($"vhosts/{virtualHost}");

    /// <summary>The messages sitting in a queue; they stay there.</summary>
    public static async Task<string> PeekAsync(string virtualHost, string queue)
    {
        var response = await Api.PostAsJsonAsync($"queues/{virtualHost}/{queue}/get",
            new { count = 100, ackmode = "ack_requeue_true", encoding = "auto" });
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : "";
    }

    /// <summary>Messages are handled in the background, so wait for the effect instead of expecting it at once.</summary>
    public static async Task Eventually(Func<Task<bool>> condition, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {expected}");
            await Task.Delay(100);
        }
    }
}
