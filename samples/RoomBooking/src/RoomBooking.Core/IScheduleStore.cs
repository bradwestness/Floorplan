using Floorplan;

namespace RoomBooking.Core;

/// <summary>Stores immutable snapshots keyed by normalized room name and calendar day.</summary>
[FloorplanCapability(Capability = "db")]
public interface IScheduleStore
{
    ScheduleSnapshot Read(string room, DateOnly day);

    /// <summary>Replaces the expected snapshot atomically. Returns false when a newer snapshot exists.</summary>
    bool TryReplace(string room, DateOnly day, ScheduleSnapshot expected, ScheduleSnapshot replacement);
}
