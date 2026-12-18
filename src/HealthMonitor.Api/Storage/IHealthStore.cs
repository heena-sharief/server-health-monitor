using HealthMonitor.Core;

namespace HealthMonitor.Api.Storage;

/// <summary>One drive reading from history, used for capacity forecasting.</summary>
public record DiskHistoryRow(string ServerName, string Drive, DateTime CollectedAtUtc, double SizeGb, double FreeGb);

/// <summary>
/// Where health checks are saved. The API only talks to this interface, so the
/// storage can be swapped (in-memory for demos and tests, SQL Server for real use)
/// without changing any endpoint code.
/// </summary>
public interface IHealthStore
{
    Task AddAsync(HealthCheck check, CancellationToken ct = default);

    /// <summary>The most recent check from every server.</summary>
    Task<IReadOnlyList<HealthCheck>> GetLatestPerServerAsync(CancellationToken ct = default);

    /// <summary>The most recent check from one server, or null if it has never reported.</summary>
    Task<HealthCheck?> GetLatestAsync(string serverName, CancellationToken ct = default);

    /// <summary>Every drive reading since a point in time, for trend analysis.</summary>
    Task<IReadOnlyList<DiskHistoryRow>> GetDiskHistoryAsync(DateTime sinceUtc, CancellationToken ct = default);
}
