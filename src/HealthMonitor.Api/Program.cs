using System.Text.Json.Serialization;
using HealthMonitor.Api;
using HealthMonitor.Api.Storage;
using HealthMonitor.Core;

var builder = WebApplication.CreateBuilder(args);

// ---- Settings ---------------------------------------------------------------
// Alert limits come from appsettings.json ("AlertThresholds"), with safe defaults.
var thresholds = builder.Configuration.GetSection("AlertThresholds").Get<AlertThresholds>() ?? new AlertThresholds();
builder.Services.AddSingleton(thresholds);
builder.Services.AddSingleton(TimeProvider.System);

// Pick storage: "InMemory" (demo, no database) or "SqlServer" (real use).
var storageProvider = builder.Configuration["Storage:Provider"] ?? "InMemory";
var useSqlServer = storageProvider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase);
if (useSqlServer)
{
    var connectionString = builder.Configuration.GetConnectionString("HealthMonitor")
        ?? throw new InvalidOperationException("Storage:Provider is SqlServer but ConnectionStrings:HealthMonitor is missing.");
    builder.Services.AddSingleton<IHealthStore>(new SqlServerHealthStore(connectionString));
}
else
{
    builder.Services.AddSingleton<IHealthStore, InMemoryHealthStore>();
}

// Send enums as words ("Critical") instead of numbers (1) so the JSON is readable.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

if (!useSqlServer && app.Configuration.GetValue<bool>("Storage:SeedSampleData"))
{
    await SampleData.SeedAsync(app.Services.GetRequiredService<IHealthStore>(), DateTime.UtcNow);
}

// Serve the dashboard (wwwroot/index.html) at the site root.
app.UseDefaultFiles();
app.UseStaticFiles();

// Simple "is the API up?" check that a load balancer or monitor can call.
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var api = app.MapGroup("/api");

// ---- POST /api/checks : the PowerShell collector sends a health check here ----
api.MapPost("/checks", async (HealthCheck check, HttpRequest request, IHealthStore store,
    AlertThresholds limits, IConfiguration config, TimeProvider clock, CancellationToken ct) =>
{
    // Only collectors that know the shared key may write data (skipped if no key is configured).
    var expectedKey = config["Collector:ApiKey"];
    if (!string.IsNullOrEmpty(expectedKey) &&
        !string.Equals(request.Headers["X-Api-Key"].ToString(), expectedKey, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    // Missing lists in the JSON become empty lists instead of nulls.
    check = check with
    {
        Disks = check.Disks ?? [],
        Services = check.Services ?? [],
        Ports = check.Ports ?? [],
    };

    var now = clock.GetUtcNow().UtcDateTime;
    var errors = HealthCheckValidator.Validate(check, now);
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    await store.AddAsync(check, ct);

    var alerts = AlertRules.Evaluate(check, limits, now);
    return Results.Created($"/api/servers/{Uri.EscapeDataString(check.ServerName)}",
        new { check.ServerName, Status = AlertRules.OverallStatus(alerts), Alerts = alerts });
});

// ---- GET /api/servers : one summary row per server for the dashboard table ----
api.MapGet("/servers", async (IHealthStore store, AlertThresholds limits, TimeProvider clock, CancellationToken ct) =>
{
    var now = clock.GetUtcNow().UtcDateTime;
    var latest = await store.GetLatestPerServerAsync(ct);

    return latest.Select(check =>
    {
        var alerts = AlertRules.Evaluate(check, limits, now);
        return new ServerSummary(
            check.ServerName,
            AlertRules.OverallStatus(alerts),
            check.CollectedAtUtc,
            check.CpuPercent,
            check.MemoryPercent,
            check.Disks.Count == 0 ? null : check.Disks.Max(d => d.UsedPercent),
            alerts.Count);
    });
});

// ---- GET /api/servers/{name} : full detail for one server ----
api.MapGet("/servers/{name}", async (string name, IHealthStore store, AlertThresholds limits,
    TimeProvider clock, CancellationToken ct) =>
{
    var check = await store.GetLatestAsync(name, ct);
    if (check is null) return Results.NotFound(new { message = $"No reports from '{name}' yet." });

    var alerts = AlertRules.Evaluate(check, limits, clock.GetUtcNow().UtcDateTime);
    return Results.Ok(new { Status = AlertRules.OverallStatus(alerts), LatestCheck = check, Alerts = alerts });
});

// ---- GET /api/alerts : every open problem, most serious first ----
api.MapGet("/alerts", async (IHealthStore store, AlertThresholds limits, TimeProvider clock, CancellationToken ct) =>
{
    var now = clock.GetUtcNow().UtcDateTime;
    var latest = await store.GetLatestPerServerAsync(ct);

    return latest
        .SelectMany(check => AlertRules.Evaluate(check, limits, now))
        .OrderByDescending(a => a.Severity)
        .ThenBy(a => a.ServerName);
});

// ---- GET /api/capacity/disks?days=30 : when will each drive fill up? ----
api.MapGet("/capacity/disks", async (IHealthStore store, TimeProvider clock, CancellationToken ct, int days = 30) =>
{
    days = Math.Clamp(days, 1, 365);
    var since = clock.GetUtcNow().UtcDateTime.AddDays(-days);
    var rows = await store.GetDiskHistoryAsync(since, ct);

    return rows
        .GroupBy(r => (r.ServerName, r.Drive))
        .Select(g => CapacityForecast.ForecastDisk(g.Key.ServerName, g.Key.Drive,
            g.Select(r => new DiskSample(r.CollectedAtUtc, r.SizeGb - r.FreeGb, r.SizeGb)).ToList()))
        .Where(f => f is not null)
        .OrderBy(f => f!.DaysUntilFull ?? double.MaxValue) // soonest-to-fill first
        .ToList();
});

app.Run();

/// <summary>One row of the dashboard's server table.</summary>
public record ServerSummary(
    string ServerName,
    ServerStatus Status,
    DateTime LastSeenUtc,
    double CpuPercent,
    double MemoryPercent,
    double? WorstDiskPercent,
    int AlertCount);

// Lets the test project start the API in memory (WebApplicationFactory<Program>).
public partial class Program;
