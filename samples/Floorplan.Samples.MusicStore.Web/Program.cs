using Floorplan.Samples.MusicStore.Web;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddMusicStoreServices();

WebApplication app = builder.Build();
app.UseExceptionHandler();
app.MapMusicStoreEndpoints();
app.Run();
