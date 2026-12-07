using Microsoft.EntityFrameworkCore;
using Ticketing.EventCatalog.Domain;

namespace Ticketing.EventCatalog.Data;

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<Event> Events => Set<Event>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Venue>(venue =>
        {
            venue.Property(v => v.Id).ValueGeneratedNever();
            venue.Property(v => v.Name).HasMaxLength(200);
            venue.Property(v => v.City).HasMaxLength(100);
            venue.Ignore(v => v.DomainEvents);

            venue.OwnsMany(v => v.Seats, seat =>
            {
                seat.ToTable("Seats");
                seat.WithOwner().HasForeignKey("VenueId");
                seat.HasKey(s => s.Id);
                seat.Property(s => s.Id).ValueGeneratedNever();
                seat.Property(s => s.Section).HasMaxLength(50);
                seat.Property(s => s.Row).HasMaxLength(10);
                // The database enforces the rule too, in case two writers race past the check in code.
                seat.HasIndex("VenueId", nameof(Seat.Section), nameof(Seat.Row), nameof(Seat.Number)).IsUnique();
            });
        });

        model.Entity<Event>(evt =>
        {
            evt.Property(e => e.Id).ValueGeneratedNever();
            evt.Property(e => e.Name).HasMaxLength(200);
            evt.Ignore(e => e.DomainEvents);
            evt.HasIndex(e => e.StartsAt);
            evt.HasOne<Venue>().WithMany().HasForeignKey(e => e.VenueId).OnDelete(DeleteBehavior.Restrict);

            evt.OwnsMany(e => e.SectionPrices, price =>
            {
                price.ToTable("SectionPrices");
                price.WithOwner().HasForeignKey("EventId");
                price.HasKey("EventId", nameof(SectionPrice.Section));
                price.Property(p => p.Section).HasMaxLength(50);
                price.OwnsOne(p => p.Price, money =>
                {
                    money.Property(m => m.MinorUnits).HasColumnName("PriceMinorUnits");
                    money.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3);
                });
                price.Navigation(p => p.Price).IsRequired();
            });
        });
    }
}
