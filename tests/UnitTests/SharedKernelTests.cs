using Ticketing.SharedKernel;

namespace Ticketing.UnitTests;

public class SharedKernelTests
{
    private sealed record SomethingHappened : DomainEvent;

    private sealed class Order : AggregateRoot<Guid>
    {
        public Order(Guid id) => Id = id;
        public void DoSomething() => Raise(new SomethingHappened());
    }

    [Fact]
    public void Entities_are_equal_by_id()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new Order(id), new Order(id));
        Assert.NotEqual(new Order(id), new Order(Guid.NewGuid()));
        Assert.NotEqual(new Order(Guid.Empty), new Order(Guid.Empty));
    }

    [Fact]
    public void Aggregate_records_events_until_cleared()
    {
        var order = new Order(Guid.NewGuid());
        order.DoSomething();

        Assert.IsType<SomethingHappened>(Assert.Single(order.DomainEvents));
        order.ClearDomainEvents();
        Assert.Empty(order.DomainEvents);
    }

    [Fact]
    public void Failed_result_has_no_value()
    {
        var result = Result.Failure<int>(new Error("seat.taken", "Seat is already taken"));

        Assert.False(result.IsSuccess);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public void Money_compares_by_value_and_refuses_mixed_currencies()
    {
        Assert.Equal(new Money(500, "inr"), new Money(500, "INR"));
        Assert.Equal(new Money(700, "INR"), new Money(500, "INR") + new Money(200, "INR"));
        Assert.Throws<InvalidOperationException>(() => new Money(1, "INR") + new Money(1, "USD"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(-1, "INR"));
    }
}
