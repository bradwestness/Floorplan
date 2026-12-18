using RoomBooking.Core;

namespace RoomBooking.Web;

public static class RoomBookingEndpoints
{
    public static void AddRoomBooking(this IServiceCollection services)
    {
        services.AddSingleton<IScheduleStore, InMemoryScheduleStore>();
        services.AddSingleton<ScheduleService>();
    }

    public static void MapRoomBooking(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder routes = endpoints.MapGroup("/rooms/{room}/bookings/{day}");
        routes.MapGet("", (string room, DateOnly day, ScheduleService schedule) => schedule.List(room, day));
        routes.MapPost("", Create);
        routes.MapGet("/{id:guid}", (string room, DateOnly day, Guid id, ScheduleService schedule) =>
            schedule.Find(room, day, id) is { } booking ? Results.Ok(booking) : Results.NotFound());
        routes.MapDelete("/{id:guid}", (string room, DateOnly day, Guid id, ScheduleService schedule) =>
            schedule.Cancel(room, day, id) ? Results.NoContent() : Results.NotFound());
    }

    private static IResult Create(string room, DateOnly day, BookRequest request, ScheduleService schedule)
    {
        BookingResult result = schedule.Book(room, day, request.Start, request.End, request.Id);
        return result.Status switch
        {
            BookingStatus.Created => Results.Created(
                FormattableString.Invariant($"/rooms/{room}/bookings/{day:yyyy-MM-dd}/{request.Id:D}"), result.Booking),
            BookingStatus.Existing => Results.Ok(result.Booking),
            BookingStatus.Conflict => Results.Conflict(),
            BookingStatus.Gone => Results.StatusCode(StatusCodes.Status410Gone),
            _ => Results.BadRequest(),
        };
    }
}
