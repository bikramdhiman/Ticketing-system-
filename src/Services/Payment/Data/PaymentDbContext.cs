using MassTransit;
using Microsoft.EntityFrameworkCore;
using Ticketing.Payment.Domain;

namespace Ticketing.Payment.Data;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    public DbSet<PaymentOrder> Payments => Set<PaymentOrder>();

    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();

    public DbSet<WebhookReceipt> WebhookReceipts => Set<WebhookReceipt>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.AddInboxStateEntity();
        model.AddOutboxMessageEntity();
        model.AddOutboxStateEntity();

        model.Entity<PaymentOrder>(payment =>
        {
            payment.ToTable("Payments");
            payment.Property(p => p.Id).ValueGeneratedNever();
            payment.Property(p => p.CustomerId).HasMaxLength(100);
            payment.Property(p => p.Currency).HasMaxLength(3);
            payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            payment.Property(p => p.ProviderChargeId).HasMaxLength(100);
            payment.Property(p => p.FailureReason).HasMaxLength(200);
            payment.Property(p => p.RowVersion).IsRowVersion();
            // The last line of defence against paying twice for one reservation.
            payment.HasIndex(p => p.ReservationId).IsUnique();
        });

        model.Entity<WebhookReceipt>(receipt =>
        {
            receipt.HasKey(r => r.ProviderEventId);
            receipt.Property(r => r.ProviderEventId).HasMaxLength(100);
        });

        model.Entity<LedgerEntry>(entry =>
        {
            entry.Property(e => e.Kind).HasMaxLength(20);
            entry.Property(e => e.Account).HasMaxLength(50);
            entry.Property(e => e.Currency).HasMaxLength(3);
            // The same charge cannot be booked twice.
            entry.HasIndex(e => new { e.PaymentId, e.Kind, e.Account }).IsUnique();
            entry.HasOne<PaymentOrder>().WithMany().HasForeignKey(e => e.PaymentId).OnDelete(DeleteBehavior.Restrict);
            entry.ToTable("LedgerEntries", table => table.HasCheckConstraint("CK_LedgerEntries_OneSide",
                "([DebitMinorUnits] > 0 AND [CreditMinorUnits] = 0) OR ([DebitMinorUnits] = 0 AND [CreditMinorUnits] > 0)"));
        });
    }
}
