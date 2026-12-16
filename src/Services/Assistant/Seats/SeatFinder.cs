namespace Ticketing.Assistant.Seats;

public sealed record SeatDto(Guid SeatId, string Row, int Number);

public sealed record SectionDto(string Section, long PriceMinorUnits, string Currency, IReadOnlyList<SeatDto> Seats);

public sealed record SeatMapDto(Guid EventId, IReadOnlyList<SectionDto> Sections);

public sealed record SeatChoice(Guid SeatId, string Section, string Row, int Number, long PriceMinorUnits, string Currency);

public sealed record SeatOption(IReadOnlyList<SeatChoice> Seats)
{
    public long TotalMinorUnits => Seats.Sum(s => s.PriceMinorUnits);
}

public enum SeatPreference { Closest, Cheapest }

/// <summary>
/// Picks seats. The language model only says what the customer wants; this ordinary code does the choosing, so the
/// same wishes always give the same seats and the model cannot invent a seat or a price.
///
/// "Closest" assumes the dearest section is nearest the stage and that row A is the front row, which is how
/// the catalog is laid out today.
/// </summary>
public static class SeatFinder
{
    public static IReadOnlyList<SeatOption> Find(
        SeatMapDto map, IReadOnlySet<Guid> unavailable, int count, bool together, long? maxPricePerSeat,
        string? section, SeatPreference preference, int maxOptions = 3)
    {
        if (count < 1)
            return [];

        // Every free seat that fits the wishes, in the order "closest first".
        var free = map.Sections
            .Select((s, sectionIndex) => (s, sectionIndex))
            .Where(x => section is null || x.s.Section.Equals(section, StringComparison.OrdinalIgnoreCase))
            .Where(x => maxPricePerSeat is null || x.s.PriceMinorUnits <= maxPricePerSeat)
            .SelectMany(x => x.s.Seats
                .Where(seat => !unavailable.Contains(seat.SeatId))
                .Select(seat => (Choice: new SeatChoice(seat.SeatId, x.s.Section, seat.Row, seat.Number,
                        x.s.PriceMinorUnits, x.s.Currency),
                    x.sectionIndex)))
            .OrderBy(x => x.sectionIndex).ThenBy(x => x.Choice.Row, StringComparer.Ordinal).ThenBy(x => x.Choice.Number)
            .ToList();

        if (!together || count == 1)
        {
            var seats = (preference == SeatPreference.Cheapest
                    ? free.OrderBy(x => x.Choice.PriceMinorUnits)
                    : free.OrderBy(_ => 0))
                .Take(count).Select(x => x.Choice).ToList();
            return seats.Count == count ? [new SeatOption(seats)] : [];
        }

        // Together: a run of neighbouring numbers in one row.
        var windows = new List<(SeatOption Option, int SectionIndex, string Row)>();
        foreach (var row in free.GroupBy(x => (x.sectionIndex, x.Choice.Row)))
        {
            var inRow = row.Select(x => x.Choice).OrderBy(s => s.Number).ToList();
            for (var start = 0; start + count <= inRow.Count; start++)
            {
                if (inRow[start + count - 1].Number - inRow[start].Number == count - 1)
                    windows.Add((new SeatOption(inRow.GetRange(start, count)), row.Key.sectionIndex, row.Key.Row));
            }
        }

        var ranked = preference == SeatPreference.Cheapest
            ? windows.OrderBy(w => w.Option.TotalMinorUnits).ThenBy(w => w.SectionIndex)
            : windows.OrderBy(w => w.SectionIndex);
        ranked = ranked.ThenBy(w => w.Row, StringComparer.Ordinal).ThenBy(w => w.Option.Seats[0].Number);

        // Offer different places, not the same seats shifted by one.
        var chosen = new List<SeatOption>();
        var used = new HashSet<Guid>();
        foreach (var window in ranked)
        {
            if (window.Option.Seats.Any(s => used.Contains(s.SeatId)))
                continue;
            chosen.Add(window.Option);
            used.UnionWith(window.Option.Seats.Select(s => s.SeatId));
            if (chosen.Count == maxOptions)
                break;
        }
        return chosen;
    }
}
