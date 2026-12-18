using System.Collections.Immutable;

namespace RoomBooking.Core;

public sealed record ScheduleSnapshot(ImmutableArray<Booking> Active, ImmutableHashSet<Guid> Cancelled)
{
    public static ScheduleSnapshot Empty { get; } = new([], ImmutableHashSet<Guid>.Empty);
}
