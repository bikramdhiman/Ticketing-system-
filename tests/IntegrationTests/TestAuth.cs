using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Ticketing.ServiceDefaults;

namespace Ticketing.IntegrationTests;

public static class TestAuth
{
    /// <summary>Makes the client act as this customer, with a token signed by the service's development key.</summary>
    public static HttpClient SignIn(this HttpClient client, IServiceProvider services, string customer)
    {
        var configuration = (IConfiguration)services.GetService(typeof(IConfiguration))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", Identity.CreateToken(configuration, customer, TimeSpan.FromMinutes(10)));
        return client;
    }
}
