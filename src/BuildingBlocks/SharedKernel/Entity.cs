namespace Ticketing.SharedKernel;

/// <summary>An object with identity: two entities are equal when their ids are, whatever their other fields say.</summary>
public abstract class Entity<TId> where TId : notnull
{
    public TId Id { get; protected init; } = default!;

    public override bool Equals(object? obj) =>
        obj is Entity<TId> other
        && other.GetType() == GetType()
        && !EqualityComparer<TId>.Default.Equals(Id, default!)
        && EqualityComparer<TId>.Default.Equals(Id, other.Id);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}
