using RoomBooking.Web;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddRoomBooking();

WebApplication app = builder.Build();
app.MapRoomBooking();
app.Run();
