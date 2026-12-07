using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Domain;

/// <summary>A physical place and the seats it has. Whether a seat is taken is Booking's business, not ours.</summary>
public sealed class Venue : AggregateRoot<Guid>
{
    private readonly List<Seat> _seats = [];

    private Venue() { } // for EF Core

    public Venue(Guid id, string name, string city)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(city);
        Id = id;
        Name = name;
        City = city;
    }

    public string Name { get; private set; } = "";
    public string City { get; private set; } = "";
    public IReadOnlyList<Seat> Seats => _seats;

    public void AddSeat(Guid seatId, string section, string row, int number)
    {
        if (_seats.Any(s => s.Section == section && s.Row == row && s.Number == number))
            throw new InvalidOperationException($"Seat {section} {row}{number} already exists");

        _seats.Add(new Seat(seatId, section, row, number));
    }
}

public sealed class Seat : Entity<Guid>
{
    private Seat() { }

    internal Seat(Guid id, string section, string row, int number)
    {
        Id = id;
        Section = section;
        Row = row;
        Number = number;
    }

    public string Section { get; private set; } = "";
    public string Row { get; private set; } = "";
    public int Number { get; private set; }
}
