using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Ticketing.ServiceDefaults;

namespace Ticketing.IntegrationTests;

public static class TestAuth
{
    /// <summary>A token for this customer, for things that are not an HttpClient, such as a live connection.</summary>
    public static string Token(IServiceProvider services, string customer) =>
        Identity.CreateToken((IConfiguration)services.GetService(typeof(IConfiguration))!, customer, TimeSpan.FromMinutes(10));

    /// <summary>Makes the client act as this customer, with a token signed by the service's development key.</summary>
    public static HttpClient SignIn(this HttpClient client, IServiceProvider services, string customer)
    {
        var configuration = (IConfiguration)services.GetService(typeof(IConfiguration))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", Identity.CreateToken(configuration, customer, TimeSpan.FromMinutes(10)));
        return client;
    }
}
