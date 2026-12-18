using HealthMonitor.Api.Storage;
using HealthMonitor.Core;

namespace HealthMonitor.Api;

/// <summary>
/// Fills the in-memory store with 30 days of made-up readings from five fictional
/// hospital servers, so the dashboard has something to show in a demo.
/// Each server is set up to show a different kind of problem.
/// </summary>
public static class SampleData
{
    public static async Task SeedAsync(IHealthStore store, DateTime nowUtc)
    {
        var random = new Random(42); // fixed seed = the same demo data every run
        var start = nowUtc.AddDays(-30);

        for (var t = start; t <= nowUtc; t = t.AddHours(6))
        {
            var day = (t - start).TotalDays;
            var isLatest = t.AddHours(6) > nowUtc;

            // 1. ehr-app-01: healthy. The "everything is fine" baseline.
            await store.AddAsync(new HealthCheck(
                "ehr-app-01", t,
                CpuPercent: Noise(random, 35, 15),
                MemoryPercent: Noise(random, 62, 6),
                UptimeHours: 24 * day + 100,
                Disks: [new DiskReading("C:", 250, Math.Round(115 - day * 0.2, 1))],
                Services: [new ServiceReading("EHR Interface Engine", "Running"), new ServiceReading("W3SVC", "Running")],
                Ports: [new PortReading("sql-reporting-01", 1433, true, Noise(random, 2, 1))],
                Backup: new BackupReading(@"D:\Backups", t.AddHours(-4), 5120)));

            // 2. sql-reporting-01: disk filling fast. Only a warning today, but the
            //    forecast says it will be full in under 2 weeks.
            await store.AddAsync(new HealthCheck(
                "sql-reporting-01", t,
                CpuPercent: Noise(random, 50, 15),
                MemoryPercent: Noise(random, 80, 5),
                UptimeHours: 24 * day + 400,
                Disks: [
                    new DiskReading("C:", 120, 70),
                    new DiskReading("D:", 500, Math.Round(Math.Max(0, 200 - day * 4.8 + random.NextDouble() * 3), 1))
                ],
                Services: [new ServiceReading("MSSQLSERVER", "Running"), new ServiceReading("SQLSERVERAGENT", "Running")],
                Ports: [],
                Backup: new BackupReading(@"E:\SQLBackups", t.AddHours(-3), 48_000)));

            // 3. file-imaging-01: drive already past the critical line.
            await store.AddAsync(new HealthCheck(
                "file-imaging-01", t,
                CpuPercent: Noise(random, 20, 10),
                MemoryPercent: Noise(random, 45, 8),
                UptimeHours: 24 * day + 50,
                Disks: [new DiskReading("C:", 120, 80), new DiskReading("E:", 2000, Math.Round(200 - day * 1.0, 1))],
                Services: [new ServiceReading("LanmanServer", "Running")],
                Ports: [],
                Backup: new BackupReading(@"\\backup-01\imaging", t.AddHours(-10), 250_000)));

            // 4. web-portal-01: fine until the latest check, when its web service stopped.
            await store.AddAsync(new HealthCheck(
                "web-portal-01", t,
                CpuPercent: Noise(random, 30, 10),
                MemoryPercent: Noise(random, 55, 8),
                UptimeHours: 24 * day + 10,
                Disks: [new DiskReading("C:", 200, 120)],
                Services: [new ServiceReading("W3SVC", isLatest ? "Stopped" : "Running")],
                Ports: [new PortReading("auth-01", 443, true, Noise(random, 8, 3))],
                Backup: null));

            // 5. print-01: stopped reporting about two days ago.
            if (t < nowUtc.AddHours(-48))
            {
                await store.AddAsync(new HealthCheck(
                    "print-01", t,
                    CpuPercent: Noise(random, 10, 5),
                    MemoryPercent: Noise(random, 40, 5),
                    UptimeHours: 24 * day + 5,
                    Disks: [new DiskReading("C:", 100, 60)],
                    Services: [new ServiceReading("Spooler", "Running")],
                    Ports: [],
                    Backup: new BackupReading(@"D:\Backups", t.AddHours(-20), 300)));
            }
        }
    }

    /// <summary>A value near <paramref name="center"/>, kept between 0 and 100.</summary>
    private static double Noise(Random random, double center, double spread) =>
        Math.Round(Math.Clamp(center + (random.NextDouble() * 2 - 1) * spread, 0, 100), 1);
}
