using MassTransit;
using Ticketing.Contracts;

namespace Ticketing.Booking.Sagas;

/// <summary>What the saga remembers about one purchase between messages. One row per reservation.</summary>
public sealed class BookingState : SagaStateMachineInstance
{
    /// <summary>The reservation id: every message about this purchase carries it.</summary>
    public Guid CorrelationId { get; set; }

    public string CurrentState { get; set; } = "";
    public string CustomerId { get; set; } = "";
    public long AmountMinorUnits { get; set; }
    public string Currency { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// The coordinator of a purchase: pay, then issue tickets; if either fails, undo what was done.
///
/// Started -> AwaitingPayment -> IssuingTickets -> Confirmed
///                |                    |
///                |                    +-> Refunding -> Refunded     (seat already sold, or buyer cancelled)
///                +-> Declined / Cancelled / Expired
///                          Cancelled or Expired, then paid after all -> Refunding
/// </summary>
public sealed class BookingSaga : MassTransitStateMachine<BookingState>
{
    public State AwaitingPayment { get; private set; } = null!;
    public State IssuingTickets { get; private set; } = null!;
    public State Confirmed { get; private set; } = null!;
    public State Declined { get; private set; } = null!;
    public State Cancelled { get; private set; } = null!;
    public State Expired { get; private set; } = null!;
    public State Refunding { get; private set; } = null!;
    public State Refunded { get; private set; } = null!;

    public Event<BookingStarted> Started { get; private set; } = null!;
    public Event<BookingCancelled> CancelledByBuyer { get; private set; } = null!;
    public Event<BookingExpired> TimedOut { get; private set; } = null!;
    public Event<PaymentSucceeded> Paid { get; private set; } = null!;
    public Event<PaymentFailed> Refused { get; private set; } = null!;
    public Event<TicketsIssued> Ticketed { get; private set; } = null!;
    public Event<TicketsRejected> TicketsRefused { get; private set; } = null!;
    public Event<PaymentRefunded> MoneyReturned { get; private set; } = null!;

    public BookingSaga()
    {
        InstanceState(state => state.CurrentState);

        Event(() => Started, e => e.CorrelateById(context => context.Message.ReservationId));
        Event(() => CancelledByBuyer, e => e.CorrelateById(context => context.Message.ReservationId));
        // These only make sense for a purchase that exists; for an unknown id they are dropped.
        Event(() => TimedOut, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => Paid, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => Refused, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => Ticketed, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => TicketsRefused, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => MoneyReturned, e => { e.CorrelateById(c => c.Message.ReservationId); e.OnMissingInstance(m => m.Discard()); });

        Initially(
            When(Started)
                .Then(context =>
                {
                    context.Saga.CustomerId = context.Message.CustomerId;
                    context.Saga.AmountMinorUnits = context.Message.AmountMinorUnits;
                    context.Saga.Currency = context.Message.Currency;
                    context.Saga.ExpiresAt = context.Message.ExpiresAt;
                })
                // Send, not publish: a command has exactly one receiver.
                .Send(new Uri($"queue:{Queues.RequestPayment}"), context => new RequestPayment(
                    context.Saga.CorrelationId, context.Saga.CustomerId,
                    context.Saga.AmountMinorUnits, context.Saga.Currency))
                .TransitionTo(AwaitingPayment),
            // Messages are not guaranteed to arrive in order: the cancellation can overtake the start.
            When(CancelledByBuyer)
                .TransitionTo(Cancelled));

        During(AwaitingPayment,
            When(Paid)
                .Send(new Uri("queue:issue-tickets"), context => new IssueTickets(context.Saga.CorrelationId))
                .TransitionTo(IssuingTickets),
            When(Refused)
                .Send(new Uri("queue:close-reservation"), context => new CloseReservation(context.Saga.CorrelationId, false))
                .TransitionTo(Declined),
            When(TimedOut)
                .Send(new Uri("queue:close-reservation"), context => new CloseReservation(context.Saga.CorrelationId, true))
                .TransitionTo(Expired),
            When(CancelledByBuyer).TransitionTo(Cancelled),
            Ignore(Started));

        During(IssuingTickets,
            When(Ticketed)
                .Publish(context => new BookingConfirmed(context.Saga.CorrelationId, context.Saga.CustomerId))
                .TransitionTo(Confirmed),
            When(TicketsRefused)
                .Send(new Uri($"queue:{Queues.RefundPayment}"),
                    context => new RefundPayment(context.Saga.CorrelationId, context.Message.Reason))
                .TransitionTo(Refunding),
            // The money is already here. Whether a late cancel wins is decided by the reservation row.
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Paid));

        // The payment was already on its way when we gave up: give it back.
        During(Cancelled, Expired,
            When(Paid)
                .Send(new Uri($"queue:{Queues.RefundPayment}"),
                    context => new RefundPayment(context.Saga.CorrelationId, "paid after the booking closed"))
                .TransitionTo(Refunding),
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Refused));

        During(Declined,
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Refused));

        During(Confirmed,
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Paid), Ignore(Ticketed));

        During(Refunding,
            When(MoneyReturned).TransitionTo(Refunded),
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Paid), Ignore(TicketsRefused));

        During(Refunded,
            Ignore(Started), Ignore(CancelledByBuyer), Ignore(TimedOut), Ignore(Paid),
            Ignore(TicketsRefused), Ignore(MoneyReturned));
    }
}
