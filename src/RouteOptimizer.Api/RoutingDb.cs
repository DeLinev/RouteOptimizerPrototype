using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace RouteOptimizer.Persistence;

public sealed class DatabaseHealthCheck(RoutingDb db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        await db.Coordinates.AnyAsync(cancellationToken);
        return HealthCheckResult.Healthy();
    }
}

public sealed class RoutingDb(DbContextOptions<RoutingDb> options) : DbContext(options)
{
    public DbSet<Coordinate> Coordinates => Set<Coordinate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var coordinates = modelBuilder.Entity<Coordinate>();
        coordinates.ToTable("coordinates");
        coordinates.Property<long>("Id").ValueGeneratedOnAdd();
        coordinates.HasKey("Id");
    }
}
