using HealthMonitor.Core;

namespace HealthMonitor.Tests;

public class ValidatorTests
{
    [Fact]
    public void Healthy_check_is_valid()
    {
        Assert.Empty(HealthCheckValidator.Validate(TestData.HealthyCheck(), TestData.Now));
    }

    [Fact]
    public void Bad_values_are_all_reported()
    {
        var check = TestData.HealthyCheck() with
        {
            ServerName = "",
            CpuPercent = 140,
            CollectedAtUtc = TestData.Now.AddHours(1),
            Disks = [new DiskReading("C:", 100, 150)],
            Ports = [new PortReading("db-01", 70000, true, 1)],
        };

        var errors = HealthCheckValidator.Validate(check, TestData.Now);

        Assert.Contains("ServerName", errors.Keys);
        Assert.Contains("CpuPercent", errors.Keys);
        Assert.Contains("CollectedAtUtc", errors.Keys);
        Assert.Contains("Disks", errors.Keys);
        Assert.Contains("Ports", errors.Keys);
    }

    [Fact]
    public void Small_clock_drift_is_allowed()
    {
        var check = TestData.HealthyCheck() with { CollectedAtUtc = TestData.Now.AddMinutes(2) };

        Assert.Empty(HealthCheckValidator.Validate(check, TestData.Now));
    }
}
