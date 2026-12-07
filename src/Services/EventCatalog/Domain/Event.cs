using Ticketing.SharedKernel;

namespace Ticketing.EventCatalog.Domain;

/// <summary>A show at a venue. It points to the venue by id: one aggregate never holds another.</summary>
public sealed class Event : AggregateRoot<Guid>
{
    private readonly List<SectionPrice> _sectionPrices = [];

    private Event() { } // for EF Core

    public Event(Guid id, string name, Guid venueId, DateTimeOffset startsAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        Name = name;
        VenueId = venueId;
        StartsAt = startsAt;
    }

    public string Name { get; private set; } = "";
    public Guid VenueId { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public IReadOnlyList<SectionPrice> SectionPrices => _sectionPrices;

    public void SetPrice(string section, Money price)
    {
        if (_sectionPrices.Any(p => p.Price.Currency != price.Currency))
            throw new InvalidOperationException("All prices of an event use one currency");

        _sectionPrices.RemoveAll(p => p.Section == section);
        _sectionPrices.Add(new SectionPrice(section, price));
    }
}

public sealed class SectionPrice
{
    private SectionPrice() { }

    internal SectionPrice(string section, Money price)
    {
        Section = section;
        Price = price;
    }

    public string Section { get; private set; } = "";
    public Money Price { get; private set; } = null!;
}
