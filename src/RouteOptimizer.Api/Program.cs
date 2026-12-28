using RouteOptimizer.Api;
using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RouteOptimizer.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Logging.AddFilter("Microsoft",LogLevel.Warning);
var connection = new NpgsqlConnectionStringBuilder(
    builder.Configuration.GetConnectionString("Routes")
    ?? throw new InvalidOperationException("Потрібен рядок підключення ConnectionStrings:Routes."));
if (builder.Configuration["DB_PASSWORD"] is { } password)
    connection.Password = password;

builder.Services.AddDbContext<RoutingDb>(options => options.UseNpgsql(connection.ConnectionString));
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgres");
builder.Services.AddSingleton(Addresses.Create(builder.Configuration));
builder.Services.AddSingleton<IRoutingService>(builder.Configuration["RoutingUrl"] is {Length:>0} url
    ? new ExternalRoutingAdapter(new HttpClient(),new Uri(url.TrimEnd('/')+"/"),builder.Configuration.GetValue("MatrixTimeoutMs",5000))
    : new LocalRouting());
builder.Services.AddHostedService<PlanUpdates>();
var app = builder.Build();

var demo = app.Configuration.GetValue<bool>("DemoMode");
var reset = args.Contains("--reset-demo");
if ((reset && !demo) || (demo && connection.Database != "RouteOptimizerDemo"))
    throw new InvalidOperationException("Відновлення дозволене тільки для RouteOptimizerDemo у деморежимі.");

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RoutingDb>();
    await db.Database.MigrateAsync();
    if (!reset)
        await db.Database.ExecuteSqlRawAsync("UPDATE routing_jobs SET finished=now(),error='Розрахунок перервано перезапуском сервера.' WHERE finished IS NULL");
    if (demo) await DemoData.Seed(db, reset);
    if (reset)
    {
        Console.WriteLine("Демонстраційні дані компаній «Північ Експрес» і «Захід Карго» відновлено.");
        return;
    }
}

app.Use(async (context, next) =>
{
    context.TraceIdentifier=Guid.NewGuid().ToString("D");
    context.Response.Headers["X-Request-ID"]=context.TraceIdentifier;
    var start=System.Diagnostics.Stopwatch.GetTimestamp();
    context.Response.Headers.CacheControl="no-store";
    var failed=false;
    try { await next(); }
    catch { failed=true;throw; }
    finally
    {
        var status=failed?500:context.Response.StatusCode;
        context.Stage("request",start,1,status>=400?"HTTP_"+status:null);
    }
});

app.UseWebSockets(new WebSocketOptions {KeepAliveInterval=TimeSpan.FromSeconds(15)});
app.MapAccounts();
app.MapAddresses();
app.MapGet("/status", async (RoutingDb db) =>
{
    await db.Coordinates.AnyAsync();
    if (!demo) return Results.Ok(new { demo });
    var companies = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM companies WHERE demo_key IS NOT NULL").SingleAsync();
    var depots = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM depots d JOIN companies c ON c.id=d.company_id WHERE demo_key IS NOT NULL").SingleAsync();
    return Results.Ok(new { demo, companies, depots });
});

app.MapHealthChecks("/health");

app.MapPost("/coordinates", async (Coordinate coordinate, RoutingDb db, CancellationToken cancellation) =>
{
    if (!coordinate.IsValid() || coordinate.NormalizedAddress is null)
        return Results.BadRequest("Некоректні координати або адреса.");

    var entry = db.Coordinates.Add(coordinate);
    await db.SaveChangesAsync(cancellation);
    var id = entry.Property<long>("Id").CurrentValue;
    return Results.Created($"/coordinates/{id}", new { id, coordinate });
});

app.MapGet("/coordinates/{id:long}", async (long id, RoutingDb db, CancellationToken cancellation) =>
{
    var coordinate = await db.Coordinates.FindAsync([id], cancellation);
    return coordinate is null ? Results.NotFound() : Results.Ok(coordinate);
});

await app.RunAsync();
