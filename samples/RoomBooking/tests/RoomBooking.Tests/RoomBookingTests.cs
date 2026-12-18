using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using RoomBooking.Core;
using RoomBooking.Web;

namespace RoomBooking.Tests;

public sealed class RoomBookingTests
{
    private static readonly DateOnly Day = new(2026, 10, 12);
    private static readonly Guid FirstId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondId = Guid.Parse("10000000-0000-0000-0000-000000000002");

    [Fact]
    public void BookingRechecksAvailabilityWhenAnotherWriterWins()
    {
        var competingBooking = new Booking(FirstId, 600, 660);
        var store = new CompetingWriter(competingBooking);
        var schedule = new ScheduleService(store);

        Assert.Equal(BookingStatus.Conflict, schedule.Book("Quarry", Day, 630, null, SecondId).Status);
        Assert.Equal(competingBooking, Assert.Single(schedule.List("quarry", Day)));
        Assert.Equal(1, store.ReplaceAttempts);
    }

    [Fact]
    public void BookingReplayAndCancellationAreScopedToRoomAndDay()
    {
        var schedule = new ScheduleService(new InMemoryScheduleStore());

        Assert.Equal(BookingStatus.Invalid, schedule.Book("unsafe name", Day, 600, null, FirstId).Status);
        Assert.Equal(BookingStatus.Created, schedule.Book("Quarry", Day, 600, null, FirstId).Status);
        Assert.Equal(BookingStatus.Existing, schedule.Book("quarry", Day, 600, 660, FirstId).Status);
        Assert.Equal(BookingStatus.Conflict, schedule.Book("quarry", Day, 660, null, FirstId).Status);
        Assert.Equal(BookingStatus.Created, schedule.Book("quarry", Day.AddDays(1), 600, null, FirstId).Status);
        Assert.Equal(BookingStatus.Created, schedule.Book("lobby", Day, 600, null, FirstId).Status);
        Assert.Equal(BookingStatus.Created, schedule.Book("quarry", Day, 660, null, SecondId).Status);
        Assert.Equal([FirstId, SecondId], schedule.List("quarry", Day).Select(static booking => booking.Id));

        Assert.True(schedule.Cancel("QUARRY", Day, FirstId));
        Assert.False(schedule.Cancel("quarry", Day, FirstId));
        Assert.Equal(BookingStatus.Gone, schedule.Book("quarry", Day, 600, null, FirstId).Status);
        Assert.Equal(SecondId, Assert.Single(schedule.List("quarry", Day)).Id);
        Assert.Equal(FirstId, Assert.Single(schedule.List("quarry", Day.AddDays(1))).Id);
        Assert.Equal(FirstId, Assert.Single(schedule.List("lobby", Day)).Id);
    }

    [Fact]
    public async Task ConcurrentHttpRequestsCannotDoubleBookTheSameWindow()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRoomBooking();

        await using WebApplication app = builder.Build();
        app.MapRoomBooking();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string path = "/rooms/studio-a/bookings/2026-10-12";

        using HttpResponseMessage malformed = await client.PostAsJsonAsync(path, new { id = FirstId });
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);

        Task<HttpResponseMessage> firstRequest = client.PostAsJsonAsync(path, new BookRequest(FirstId, 600, null));
        Task<HttpResponseMessage> secondRequest = client.PostAsJsonAsync(path, new BookRequest(SecondId, 630, null));
        await Task.WhenAll(firstRequest, secondRequest);
        using HttpResponseMessage first = await firstRequest;
        using HttpResponseMessage second = await secondRequest;

        HttpResponseMessage created = Assert.Single(new[] { first, second }, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(new[] { first, second }, response => response.StatusCode == HttpStatusCode.Conflict);
        Uri? location = created.Headers.Location;
        Assert.NotNull(location);
        Booking? booking = await client.GetFromJsonAsync<Booking>(location);
        Assert.NotNull(booking);
        Assert.Equal(60, booking.End - booking.Start);

        using HttpResponseMessage deleted = await client.DeleteAsync(location);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<Booking[]>(path))!);
        using HttpResponseMessage replay = await client.PostAsJsonAsync(path, new BookRequest(booking.Id, booking.Start, booking.End));
        Assert.Equal(HttpStatusCode.Gone, replay.StatusCode);
        using HttpResponseMessage rebooked = await client.PostAsJsonAsync(path, new BookRequest(
            booking.Id == FirstId ? SecondId : FirstId, booking.Start, booking.End));
        Assert.Equal(HttpStatusCode.Created, rebooked.StatusCode);
    }

    private sealed class CompetingWriter(Booking booking) : IScheduleStore
    {
        private ScheduleSnapshot _current = ScheduleSnapshot.Empty;
        public int ReplaceAttempts { get; private set; }

        public ScheduleSnapshot Read(string room, DateOnly day) => _current;

        public bool TryReplace(string room, DateOnly day, ScheduleSnapshot expected, ScheduleSnapshot replacement)
        {
            ReplaceAttempts++;
            _current = _current with { Active = [booking] };
            return false;
        }
    }
}
