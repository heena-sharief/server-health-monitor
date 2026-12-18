namespace HealthMonitor.Core;

/// <summary>
/// The limits that decide when a reading becomes a warning or a critical alert.
/// They live in one place (and in appsettings.json) so a team can tune them
/// without changing code.
/// </summary>
public class AlertThresholds
{
    public double CpuWarningPercent { get; set; } = 85;
    public double CpuCriticalPercent { get; set; } = 95;
    public double MemoryWarningPercent { get; set; } = 85;
    public double MemoryCriticalPercent { get; set; } = 95;
    public double DiskWarningPercent { get; set; } = 80;
    public double DiskCriticalPercent { get; set; } = 90;

    /// <summary>Nightly backups should never be older than this. 26 hours allows for a late-running job.</summary>
    public double BackupMaxAgeHours { get; set; } = 26;

    /// <summary>A server that hasn't reported for this long is marked Stale.</summary>
    public double StaleAfterMinutes { get; set; } = 30;
}

/// <summary>
/// Turns a health check into a list of alerts. This class has no database or web
/// code in it, which makes it easy to unit test.
/// </summary>
public static class AlertRules
{
    public static IReadOnlyList<Alert> Evaluate(HealthCheck check, AlertThresholds limits, DateTime nowUtc)
    {
        var alerts = new List<Alert>();
        var server = check.ServerName;

        // CPU and memory
        AddIfOver(alerts, server, "CPU", check.CpuPercent, limits.CpuWarningPercent, limits.CpuCriticalPercent);
        AddIfOver(alerts, server, "Memory", check.MemoryPercent, limits.MemoryWarningPercent, limits.MemoryCriticalPercent);

        // Each drive
        foreach (var disk in check.Disks)
        {
            AddIfOver(alerts, server, $"Disk {disk.Drive}", disk.UsedPercent,
                limits.DiskWarningPercent, limits.DiskCriticalPercent,
                extra: $" ({disk.FreeGb:0.#} GB free)");
        }

        // Services that should be running but aren't
        foreach (var service in check.Services.Where(s => !s.IsRunning))
        {
            alerts.Add(new Alert(server, Severity.Critical, "Service",
                $"Service '{service.Name}' is {service.Status}, expected Running."));
        }

        // Systems this server can't reach
        foreach (var port in check.Ports.Where(p => !p.Reachable))
        {
            alerts.Add(new Alert(server, Severity.Critical, "Connectivity",
                $"Cannot reach {port.Target} on port {port.Port}."));
        }

        // Backups
        if (check.Backup is not null)
        {
            if (check.Backup.LastBackupUtc is null)
            {
                alerts.Add(new Alert(server, Severity.Critical, "Backup",
                    $"No backup files found in {check.Backup.Path}."));
            }
            else
            {
                var ageHours = (nowUtc - check.Backup.LastBackupUtc.Value).TotalHours;
                if (ageHours > limits.BackupMaxAgeHours)
                {
                    alerts.Add(new Alert(server, Severity.Critical, "Backup",
                        $"Last backup is {ageHours:0} hours old (limit {limits.BackupMaxAgeHours:0})."));
                }
                else if (check.Backup.LastBackupSizeMb is <= 0)
                {
                    alerts.Add(new Alert(server, Severity.Critical, "Backup",
                        "Latest backup file is empty (0 MB). The job may have failed silently."));
                }
            }
        }

        // A server that stopped reporting
        var minutesSinceReport = (nowUtc - check.CollectedAtUtc).TotalMinutes;
        if (minutesSinceReport > limits.StaleAfterMinutes)
        {
            alerts.Add(new Alert(server, Severity.Critical, "Reporting",
                $"No report for {FormatDuration(minutesSinceReport)}. The server or the collector may be down."));
        }

        return alerts;
    }

    /// <summary>Rolls a list of alerts up into one status for the dashboard.</summary>
    public static ServerStatus OverallStatus(IReadOnlyList<Alert> alerts)
    {
        if (alerts.Any(a => a.Category == "Reporting")) return ServerStatus.Stale;
        if (alerts.Any(a => a.Severity == Severity.Critical)) return ServerStatus.Critical;
        if (alerts.Any(a => a.Severity == Severity.Warning)) return ServerStatus.Warning;
        return ServerStatus.Ok;
    }

    private static void AddIfOver(List<Alert> alerts, string server, string category,
        double value, double warning, double critical, string extra = "")
    {
        if (value >= critical)
        {
            alerts.Add(new Alert(server, Severity.Critical, category, $"{category} at {value:0.#}%{extra}."));
        }
        else if (value >= warning)
        {
            alerts.Add(new Alert(server, Severity.Warning, category, $"{category} at {value:0.#}%{extra}."));
        }
    }

    private static string FormatDuration(double minutes) =>
        minutes >= 120 ? $"{minutes / 60:0} hours" : $"{minutes:0} minutes";
}
