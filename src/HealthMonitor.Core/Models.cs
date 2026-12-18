namespace HealthMonitor.Core;

// These records describe one "health check": a snapshot of a server taken by the
// PowerShell collector and sent to the API as JSON. A record is a simple C# type
// whose main job is to hold data.

/// <summary>One snapshot of a server's health at a point in time.</summary>
public record HealthCheck(
    string ServerName,
    DateTime CollectedAtUtc,
    double CpuPercent,
    double MemoryPercent,
    double UptimeHours,
    IReadOnlyList<DiskReading> Disks,
    IReadOnlyList<ServiceReading> Services,
    IReadOnlyList<PortReading> Ports,
    BackupReading? Backup);

/// <summary>Size and free space for one drive (for example C:).</summary>
public record DiskReading(string Drive, double SizeGb, double FreeGb)
{
    public double UsedGb => Math.Round(SizeGb - FreeGb, 2);

    public double UsedPercent => SizeGb <= 0 ? 0 : Math.Round((SizeGb - FreeGb) / SizeGb * 100, 1);
}

/// <summary>Status of a Windows service the server is expected to run.</summary>
public record ServiceReading(string Name, string Status)
{
    public bool IsRunning => string.Equals(Status, "Running", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Result of testing whether this server can reach another system on a TCP port.</summary>
public record PortReading(string Target, int Port, bool Reachable, double? LatencyMs);

/// <summary>The newest backup file found in the server's backup folder.</summary>
public record BackupReading(string Path, DateTime? LastBackupUtc, double? LastBackupSizeMb);

public enum Severity
{
    Warning,
    Critical
}

/// <summary>A problem found in a health check that someone should look at.</summary>
public record Alert(string ServerName, Severity Severity, string Category, string Message);

/// <summary>Overall status shown for a server on the dashboard.</summary>
public enum ServerStatus
{
    Ok,
    Warning,
    Critical,
    Stale // the server stopped reporting, which is itself a problem
}
