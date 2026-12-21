using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Models;

namespace TrackPulse.Api.Data;

public class TrackPulseDbContext(DbContextOptions<TrackPulseDbContext> options) : DbContext(options)
{
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<TelemetryPoint> TelemetryPoints => Set<TelemetryPoint>();
    public DbSet<FleetAlert> Alerts => Set<FleetAlert>();
    public DbSet<GeofenceZone> GeofenceZones => Set<GeofenceZone>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Vehicle>(entity =>
        {
            entity.HasIndex(v => v.AssetCode).IsUnique();
        });

        modelBuilder.Entity<TelemetryPoint>(entity =>
        {
            entity.HasIndex(t => new { t.VehicleId, t.RecordedAtUtc });
            entity.HasOne(t => t.Vehicle)
                .WithMany(v => v.TelemetryPoints)
                .HasForeignKey(t => t.VehicleId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FleetAlert>(entity =>
        {
            entity.HasIndex(a => new { a.Status, a.CreatedAtUtc });
            entity.HasOne(a => a.Vehicle)
                .WithMany(v => v.Alerts)
                .HasForeignKey(a => a.VehicleId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
