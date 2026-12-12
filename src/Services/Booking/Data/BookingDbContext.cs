using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Booking.Domain;
using Ticketing.Booking.Sagas;

namespace Ticketing.Booking.Data;

public sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<BookingState> BookingStates => Set<BookingState>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        // MassTransit's tables: messages waiting to be sent, and messages already received.
        model.AddInboxStateEntity();
        model.AddOutboxMessageEntity();
        model.AddOutboxStateEntity();

        model.Entity<BookingState>(saga =>
        {
            saga.HasKey(s => s.CorrelationId);
            saga.Property(s => s.CorrelationId).ValueGeneratedNever();
            saga.Property(s => s.CurrentState).HasMaxLength(64);
            saga.Property(s => s.CustomerId).HasMaxLength(100);
            saga.Property(s => s.Currency).HasMaxLength(3);
            saga.HasIndex(s => new { s.CurrentState, s.ExpiresAt }); // for finding overdue purchases
        });

        model.Entity<Ticket>(ticket =>
        {
            ticket.Property(t => t.Id).ValueGeneratedNever();
            ticket.Property(t => t.CustomerId).HasMaxLength(100);
            ticket.HasIndex(t => new { t.EventId, t.SeatId }).IsUnique();
            ticket.HasIndex(t => t.ReservationId);
        });

        model.Entity<Reservation>(reservation =>
        {
            reservation.Property(r => r.Id).ValueGeneratedNever();
            reservation.Property(r => r.CustomerId).HasMaxLength(100);
            reservation.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            reservation.Property(r => r.RowVersion).IsRowVersion();
            reservation.Ignore(r => r.Total);
            reservation.Ignore(r => r.DomainEvents);
            reservation.HasIndex(r => r.CustomerId);
            // Keys are compared exactly (SQL Server ignores case by default), and belong to one customer.
            reservation.Property(r => r.IdempotencyKey)
                .HasMaxLength(ReservationErrors.MaxKeyLength).UseCollation("Latin1_General_BIN2");
            reservation.HasIndex(r => new { r.CustomerId, r.IdempotencyKey })
                .IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");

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
