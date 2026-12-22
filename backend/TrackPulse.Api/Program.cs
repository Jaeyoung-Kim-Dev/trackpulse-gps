using System.Net;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Data;
using TrackPulse.Api.Hubs;
using TrackPulse.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSignalR()
    .AddJsonProtocol(o =>
    {
        o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddDbContext<TrackPulseDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

builder.Services.AddHttpClient("OsrmRouting", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(25);
        client.DefaultRequestVersion = HttpVersion.Version11;
        client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TrackPulseGPS/1.0 (Calgary Fleet Demo)");
        client.DefaultRequestHeaders.ConnectionClose = true;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.Zero
    });

builder.Services.AddSingleton<GeoDispatchService>();
builder.Services.AddSingleton<FleetStateCoordinator>();
builder.Services.AddSingleton<CalgaryRoadRouteProvider>();
builder.Services.AddHttpClient<IFleetAiTriageService, FleetAiTriageService>();
builder.Services.AddHostedService<TelemetrySimulatorService>();

var allowedOrigins = builder.Configuration.GetSection("AllowedOrigins").Get<string[]>()
                     ?? ["http://localhost:4200"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendCors", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials(); // Required for SignalR WebSockets
    });
});

var app = builder.Build();

// Apply EF Core migrations and seed Calgary fleet data on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TrackPulseDbContext>();
    await db.Database.MigrateAsync();
    await TrackPulseSeeder.SeedAsync(db);
}

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors("FrontendCors");
app.MapControllers();
app.MapHub<FleetHub>("/hubs/fleet");

app.Run();