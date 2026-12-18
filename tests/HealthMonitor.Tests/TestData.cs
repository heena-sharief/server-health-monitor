using HealthMonitor.Core;

namespace HealthMonitor.Tests;

/// <summary>Builds a healthy check that each test can change one thing about.</summary>
public static class TestData
{
    public static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public static HealthCheck HealthyCheck() => new(
        ServerName: "app-01",
        CollectedAtUtc: Now.AddMinutes(-5),
        CpuPercent: 30,
        MemoryPercent: 50,
        UptimeHours: 100,
        Disks: [new DiskReading("C:", 100, 60)],
        Services: [new ServiceReading("W3SVC", "Running")],
        Ports: [new PortReading("db-01", 1433, true, 2)],
        Backup: new BackupReading(@"D:\Backups", Now.AddHours(-6), 500));
}
