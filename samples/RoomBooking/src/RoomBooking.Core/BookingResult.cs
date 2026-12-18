namespace RoomBooking.Core;

public readonly record struct BookingResult(BookingStatus Status, Booking? Booking);

public enum BookingStatus
{
    Invalid,
    Conflict,
    Gone,
    Created,
    Existing,
}
