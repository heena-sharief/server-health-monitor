using HealthMonitor.Core;

namespace HealthMonitor.Tests;

public class AlertRulesTests
{
    private readonly AlertThresholds _limits = new();

    [Fact]
    public void Healthy_server_has_no_alerts_and_is_ok()
    {
        var alerts = AlertRules.Evaluate(TestData.HealthyCheck(), _limits, TestData.Now);

        Assert.Empty(alerts);
        Assert.Equal(ServerStatus.Ok, AlertRules.OverallStatus(alerts));
    }

    [Theory]
    [InlineData(84.9, null)]
    [InlineData(85, Severity.Warning)]
    [InlineData(94.9, Severity.Warning)]
    [InlineData(95, Severity.Critical)]
    public void Cpu_alert_matches_thresholds(double cpu, Severity? expected)
    {
        var check = TestData.HealthyCheck() with { CpuPercent = cpu };

        var cpuAlert = AlertRules.Evaluate(check, _limits, TestData.Now).SingleOrDefault(a => a.Category == "CPU");

        Assert.Equal(expected, cpuAlert?.Severity);
    }

    [Fact]
    public void Disk_at_91_percent_is_critical()
    {
        var check = TestData.HealthyCheck() with { Disks = [new DiskReading("E:", 1000, 90)] };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Equal(Severity.Critical, alert.Severity);
        Assert.Equal("Disk E:", alert.Category);
    }

    [Fact]
    public void Stopped_service_is_critical()
    {
        var check = TestData.HealthyCheck() with { Services = [new ServiceReading("W3SVC", "Stopped")] };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Equal("Service", alert.Category);
        Assert.Equal(ServerStatus.Critical, AlertRules.OverallStatus([alert]));
    }

    [Fact]
    public void Unreachable_port_is_critical()
    {
        var check = TestData.HealthyCheck() with { Ports = [new PortReading("db-01", 1433, false, null)] };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Equal("Connectivity", alert.Category);
    }

    [Fact]
    public void Old_backup_is_critical()
    {
        var check = TestData.HealthyCheck() with
        {
            Backup = new BackupReading(@"D:\Backups", TestData.Now.AddHours(-30), 500)
        };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Equal("Backup", alert.Category);
    }

    [Fact]
    public void Empty_backup_file_is_critical()
    {
        var check = TestData.HealthyCheck() with
        {
            Backup = new BackupReading(@"D:\Backups", TestData.Now.AddHours(-2), 0)
        };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Contains("empty", alert.Message);
    }

    [Fact]
    public void Missing_backup_files_is_critical()
    {
        var check = TestData.HealthyCheck() with { Backup = new BackupReading(@"D:\Backups", null, null) };

        var alert = Assert.Single(AlertRules.Evaluate(check, _limits, TestData.Now));

        Assert.Equal("Backup", alert.Category);
    }

    [Fact]
    public void Server_that_stopped_reporting_is_stale()
    {
        var check = TestData.HealthyCheck() with { CollectedAtUtc = TestData.Now.AddHours(-3) };

        var alerts = AlertRules.Evaluate(check, _limits, TestData.Now);

        Assert.Equal(ServerStatus.Stale, AlertRules.OverallStatus(alerts));
    }

    [Fact]
    public void Warning_only_gives_warning_status()
    {
        var check = TestData.HealthyCheck() with { MemoryPercent = 88 };

        var alerts = AlertRules.Evaluate(check, _limits, TestData.Now);

        Assert.Equal(ServerStatus.Warning, AlertRules.OverallStatus(alerts));
    }
}
