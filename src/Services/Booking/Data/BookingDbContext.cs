using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Domain;

namespace Ticketing.Booking.Data;

public sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public DbSet<Reservation> Reservations => Set<Reservation>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Reservation>(reservation =>
        {
            reservation.Property(r => r.Id).ValueGeneratedNever();
            reservation.Property(r => r.CustomerId).HasMaxLength(100);
            reservation.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            reservation.Property(r => r.RowVersion).IsRowVersion();
            reservation.Ignore(r => r.Total);
            reservation.Ignore(r => r.DomainEvents);
            reservation.HasIndex(r => r.CustomerId);

            reservation.OwnsMany(r => r.Seats, seat =>
            {
                seat.ToTable("ReservationSeats");
                seat.WithOwner().HasForeignKey("ReservationId");
                seat.HasKey("ReservationId", nameof(ReservationSeat.SeatId));
                seat.Property(s => s.SeatId).ValueGeneratedNever();
                seat.Property(s => s.Section).HasMaxLength(50);
                seat.OwnsOne(s => s.Price, money =>
                {
                    money.Property(m => m.MinorUnits).HasColumnName("PriceMinorUnits");
                    money.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3);
                });
                seat.Navigation(s => s.Price).IsRequired();
            });
        });
    }
}
