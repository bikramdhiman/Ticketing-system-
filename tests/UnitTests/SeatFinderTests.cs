using Ticketing.Assistant.Seats;

namespace Ticketing.UnitTests;

public sealed class SeatFinderTests
{
    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    // VIP (dear, near the stage) has rows A and B of 6 seats; Floor (cheaper) has row A of 6.
    private static SeatMapDto Map() => new(Guid.NewGuid(),
    [
        new SectionDto("VIP", 10_000, "INR", [.. Row("A", 6), .. Row("B", 6)]),
        new SectionDto("Floor", 5_000, "INR", Row("A", 6))
    ]);

    private static List<SeatDto> Row(string row, int seats) =>
        [.. Enumerable.Range(1, seats).Select(n => new SeatDto(Guid.NewGuid(), row, n))];

    [Fact]
    public void Closest_is_the_front_row_of_the_dearest_section()
    {
        var first = SeatFinder.Find(Map(), None, 2, together: true, null, null, SeatPreference.Closest)[0];

        Assert.All(first.Seats, s => Assert.True(s is { Section: "VIP", Row: "A" }));
        Assert.Equal([1, 2], first.Seats.Select(s => s.Number));
    }

    [Fact]
    public void Cheapest_picks_the_cheaper_section()
    {
        var best = SeatFinder.Find(Map(), None, 2, together: true, null, null, SeatPreference.Cheapest)[0];
        Assert.All(best.Seats, s => Assert.Equal("Floor", s.Section));
        Assert.Equal(10_000, best.TotalMinorUnits);
    }

    [Fact]
    public void A_budget_per_seat_keeps_the_dear_section_out()
    {
        var options = SeatFinder.Find(Map(), None, 2, together: true, maxPricePerSeat: 6_000, null, SeatPreference.Closest);
        Assert.NotEmpty(options);
        Assert.All(options.SelectMany(o => o.Seats), s => Assert.True(s.PriceMinorUnits <= 6_000));
    }

    [Fact]
    public void Together_means_neighbouring_numbers_even_when_a_seat_between_is_taken()
    {
        var map = Map();
        var taken = map.Sections[0].Seats.Where(s => s is { Row: "A", Number: 3 }).Select(s => s.SeatId).ToHashSet();

        var options = SeatFinder.Find(map, taken, 3, together: true, null, "VIP", SeatPreference.Closest);

        foreach (var option in options)
        {
            var numbers = option.Seats.Select(s => s.Number).Order().ToList();
            Assert.Equal(numbers[0] + 2, numbers[2]);
            Assert.DoesNotContain(option.Seats, s => s.SeatId == taken.Single());
            Assert.Single(option.Seats.Select(s => s.Row).Distinct());
        }
    }

    [Fact]
    public void Options_do_not_share_seats()
    {
        var options = SeatFinder.Find(Map(), None, 2, together: true, null, null, SeatPreference.Closest);

        Assert.Equal(options.Sum(o => o.Seats.Count), options.SelectMany(o => o.Seats).Select(s => s.SeatId).Distinct().Count());
    }

    [Fact]
    public void Nothing_is_offered_when_nothing_fits()
    {
        Assert.Empty(SeatFinder.Find(Map(), None, 7, together: true, null, null, SeatPreference.Closest));
        Assert.Empty(SeatFinder.Find(Map(), None, 2, together: true, maxPricePerSeat: 100, null, SeatPreference.Closest));
        Assert.Empty(SeatFinder.Find(Map(), None, 0, together: true, null, null, SeatPreference.Closest));
    }

    [Fact]
    public void Apart_is_allowed_when_the_customer_does_not_mind()
    {
        var map = Map();
        var everyOtherSeat = map.Sections.SelectMany(s => s.Seats).Where(s => s.Number % 2 == 1)
            .Select(s => s.SeatId).ToHashSet();
        var taken = map.Sections.SelectMany(s => s.Seats).Select(s => s.SeatId).Except(everyOtherSeat).ToHashSet();

        Assert.Empty(SeatFinder.Find(map, taken, 2, together: true, null, null, SeatPreference.Closest));
        Assert.Single(SeatFinder.Find(map, taken, 2, together: false, null, null, SeatPreference.Closest));
    }
}
