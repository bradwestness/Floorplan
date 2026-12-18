using System.Collections.Concurrent;
using RoomBooking.Core;

namespace RoomBooking.Web;

public sealed class InMemoryScheduleStore : IScheduleStore
{
    private readonly ConcurrentDictionary<(string Room, DateOnly Day), ScheduleSnapshot> _days = new();

    public ScheduleSnapshot Read(string room, DateOnly day) => _days.GetValueOrDefault((room, day), ScheduleSnapshot.Empty);

    public bool TryReplace(string room, DateOnly day, ScheduleSnapshot expected, ScheduleSnapshot replacement)
    {
        (string, DateOnly) key = (room, day);
        return _days.TryUpdate(key, replacement, expected)
            || (ReferenceEquals(expected, ScheduleSnapshot.Empty) && _days.TryAdd(key, replacement));
    }
}
