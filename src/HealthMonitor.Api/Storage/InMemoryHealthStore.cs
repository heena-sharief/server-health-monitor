using HealthMonitor.Core;

namespace HealthMonitor.Api.Storage;

/// <summary>
/// Keeps checks in memory. Used for local demos (with sample data) so the project
/// runs without a database. Everything is lost when the API stops.
/// </summary>
public class InMemoryHealthStore : IHealthStore
{
    private readonly List<HealthCheck> _checks = new();
    private readonly object _lock = new(); // several requests can arrive at once

    public Task AddAsync(HealthCheck check, CancellationToken ct = default)
    {
        lock (_lock) _checks.Add(check);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<HealthCheck>> GetLatestPerServerAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<HealthCheck> latest = _checks
                .GroupBy(c => c.ServerName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(c => c.CollectedAtUtc)!)
                .OrderBy(c => c.ServerName)
                .ToList();
            return Task.FromResult(latest);
        }
    }

    public Task<HealthCheck?> GetLatestAsync(string serverName, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var latest = _checks
                .Where(c => string.Equals(c.ServerName, serverName, StringComparison.OrdinalIgnoreCase))
                .MaxBy(c => c.CollectedAtUtc);
            return Task.FromResult(latest);
        }
    }

    public Task<IReadOnlyList<DiskHistoryRow>> GetDiskHistoryAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<DiskHistoryRow> rows = _checks
                .Where(c => c.CollectedAtUtc >= sinceUtc)
                .SelectMany(c => c.Disks.Select(d =>
                    new DiskHistoryRow(c.ServerName, d.Drive, c.CollectedAtUtc, d.SizeGb, d.FreeGb)))
                .ToList();
            return Task.FromResult(rows);
        }
    }
}
