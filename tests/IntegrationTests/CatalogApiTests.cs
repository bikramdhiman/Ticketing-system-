using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticketing.EventCatalog.Data;
using Ticketing.EventCatalog.Features;

namespace Ticketing.IntegrationTests;

/// <summary>Runs the real service in memory against a throwaway SQL database.</summary>
public sealed class CatalogApi : WebApplicationFactory<CatalogDbContext>, IAsyncLifetime
{
    private readonly string _database = $"CatalogTests_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var server = Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION")
            ?? @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true";

        builder.UseEnvironment("Development"); // applies migrations and seed data
        builder.UseSetting("ConnectionStrings:Catalog", $"{server};Database={_database}");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.EnsureDeletedAsync();

        await DisposeAsync();
    }
}

public sealed class CatalogApiTests(CatalogApi api) : IClassFixture<CatalogApi>
{
    private readonly HttpClient _client = api.CreateClient();

    [Fact]
    public async Task Lists_events_soonest_first_with_the_cheapest_price()
    {
        var events = await _client.GetFromJsonAsync<List<EventSummary>>("/events");

        Assert.Equal(
            [CatalogSeeder.ComedyShowId, CatalogSeeder.RockNightId, CatalogSeeder.CricketFinalId],
            events!.Select(e => e.Id));
        Assert.Equal(59_900, events![0].FromPriceMinorUnits);
        Assert.Equal("INR", events[0].Currency);
    }

    [Fact]
    public async Task Searches_by_name_and_pages()
    {
        var found = await _client.GetFromJsonAsync<List<EventSummary>>("/events?search=cricket");
        var secondPage = await _client.GetFromJsonAsync<List<EventSummary>>("/events?page=2&pageSize=2");

        Assert.Equal(CatalogSeeder.CricketFinalId, Assert.Single(found!).Id);
        Assert.Equal(CatalogSeeder.CricketFinalId, Assert.Single(secondPage!).Id);
    }

    [Fact]
    public async Task Gets_one_event_with_its_prices()
    {
        var details = await _client.GetFromJsonAsync<EventDetails>($"/events/{CatalogSeeder.RockNightId}");

        Assert.Equal("Riverside Arena", details!.Venue);
        Assert.Equal(["VIP", "Floor", "Balcony"], details.Prices.Select(p => p.Section));
    }

    [Fact]
    public async Task Seat_map_groups_every_seat_under_its_priced_section()
    {
        var map = await _client.GetFromJsonAsync<SeatMap>($"/events/{CatalogSeeder.RockNightId}/seats");

        Assert.Equal([20, 50, 30], map!.Sections.Select(s => s.Seats.Count));
        Assert.Equal(100, map.Sections.SelectMany(s => s.Seats).Select(s => s.SeatId).Distinct().Count());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/seats")]
    public async Task Unknown_event_is_404(string suffix)
    {
        var response = await _client.GetAsync($"/events/{Guid.NewGuid()}{suffix}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
