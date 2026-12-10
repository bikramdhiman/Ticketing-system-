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
/// The coordinator of a purchase. Today it gets as far as asking for payment; the answer (and what to do
/// when none comes) is added later.
/// </summary>
public sealed class BookingSaga : MassTransitStateMachine<BookingState>
{
    public State AwaitingPayment { get; private set; } = null!;
    public State Cancelled { get; private set; } = null!;

    public Event<BookingStarted> Started { get; private set; } = null!;
    public Event<BookingCancelled> CancelledByBuyer { get; private set; } = null!;

    public BookingSaga()
    {
        InstanceState(state => state.CurrentState);

        Event(() => Started, e => e.CorrelateById(context => context.Message.ReservationId));
        Event(() => CancelledByBuyer, e => e.CorrelateById(context => context.Message.ReservationId));

        Initially(
            When(Started)
                .Then(context =>
                {
                    context.Saga.CustomerId = context.Message.CustomerId;
                    context.Saga.AmountMinorUnits = context.Message.AmountMinorUnits;
                    context.Saga.Currency = context.Message.Currency;
                    context.Saga.ExpiresAt = context.Message.ExpiresAt;
                })
                // Send, not publish: a command has one receiver, and it waits in that queue until Payment exists.
                .Send(new Uri($"queue:{Queues.RequestPayment}"), context => new RequestPayment(
                    context.Saga.CorrelationId, context.Saga.CustomerId,
                    context.Saga.AmountMinorUnits, context.Saga.Currency))
                .TransitionTo(AwaitingPayment),
            // Messages are not guaranteed to arrive in order: the cancellation can overtake the start.
            When(CancelledByBuyer)
                .TransitionTo(Cancelled));

        During(AwaitingPayment,
            When(CancelledByBuyer).TransitionTo(Cancelled),
            Ignore(Started));

        During(Cancelled,
            Ignore(Started),
            Ignore(CancelledByBuyer));
    }
}
