using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Domain;
using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Data;

/// <summary>Made-up demo data with fixed ids, so scripts and tests can rely on them.</summary>
public static class CatalogSeeder
{
    public static readonly Guid ArenaId = new("11111111-0000-0000-0000-000000000001");
    public static readonly Guid HallId = new("11111111-0000-0000-0000-000000000002");
    public static readonly Guid RockNightId = new("22222222-0000-0000-0000-000000000001");
    public static readonly Guid CricketFinalId = new("22222222-0000-0000-0000-000000000002");
    public static readonly Guid ComedyShowId = new("22222222-0000-0000-0000-000000000003");

    public static async Task SeedAsync(CatalogDbContext db, CancellationToken ct = default)
    {
        if (await db.Venues.AnyAsync(ct)) return; // safe to run on every start

        var arena = new Venue(ArenaId, "Riverside Arena", "Mumbai");
        AddSection(arena, 1, "VIP", rows: 2, seatsPerRow: 10);
        AddSection(arena, 2, "Floor", rows: 5, seatsPerRow: 10);
        AddSection(arena, 3, "Balcony", rows: 3, seatsPerRow: 10);

        var hall = new Venue(HallId, "Lakeview Hall", "Pune");
        AddSection(hall, 4, "Stalls", rows: 4, seatsPerRow: 10);
        AddSection(hall, 5, "Circle", rows: 2, seatsPerRow: 10);

        db.Venues.AddRange(arena, hall);
        db.Events.AddRange(
            NewEvent(RockNightId, "Midnight Static Live", ArenaId, new(2027, 2, 13, 19, 0, 0, TimeSpan.FromHours(5.5)),
                ("VIP", 8000), ("Floor", 4500), ("Balcony", 2000)),
            NewEvent(CricketFinalId, "City Cricket Final", ArenaId, new(2027, 3, 6, 15, 0, 0, TimeSpan.FromHours(5.5)),
                ("VIP", 6000), ("Floor", 3000), ("Balcony", 1200)),
            NewEvent(ComedyShowId, "Open Mic Comedy Special", HallId, new(2027, 1, 23, 20, 0, 0, TimeSpan.FromHours(5.5)),
                ("Stalls", 999), ("Circle", 599)));

        await db.SaveChangesAsync(ct);
    }

    private static void AddSection(Venue venue, int sectionNumber, string section, int rows, int seatsPerRow)
    {
        for (var row = 0; row < rows; row++)
        for (var number = 1; number <= seatsPerRow; number++)
        {
            var id = new Guid($"33333333-0000-0000-{sectionNumber:D4}-{row * 100 + number:D12}");
            venue.AddSeat(id, section, ((char)('A' + row)).ToString(), number);
        }
    }

    private static Event NewEvent(Guid id, string name, Guid venueId, DateTimeOffset startsAt,
        params (string Section, long Rupees)[] prices)
    {
        var evt = new Event(id, name, venueId, startsAt);
        foreach (var (section, rupees) in prices)
            evt.SetPrice(section, new Money(rupees * 100, "INR"));
        return evt;
    }
}
