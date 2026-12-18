using HealthMonitor.Core;

namespace HealthMonitor.Tests;

public class CapacityForecastTests
{
    private static List<DiskSample> Growing(double startUsedGb, double gbPerDay, int days, double sizeGb = 500) =>
        Enumerable.Range(0, days + 1)
            .Select(d => new DiskSample(TestData.Now.AddDays(d - days), startUsedGb + d * gbPerDay, sizeGb))
            .ToList();

    [Fact]
    public void Slope_of_a_straight_line_is_exact()
    {
        var slope = CapacityForecast.Slope([0, 1, 2, 3], [10, 12, 14, 16]);

        Assert.Equal(2, slope, precision: 6);
    }

    [Fact]
    public void Drive_growing_5gb_a_day_with_50gb_free_is_full_in_10_days()
    {
        // 300 GB used growing 5 GB/day for 30 days = 450 GB used, 50 GB free.
        var forecast = CapacityForecast.ForecastDisk("sql-01", "D:", Growing(300, 5, 30));

        Assert.NotNull(forecast);
        Assert.Equal(5, forecast.GrowthGbPerDay, precision: 2);
        Assert.Equal(10, forecast.DaysUntilFull);
        Assert.StartsWith("Act now", forecast.Outlook);
    }

    [Fact]
    public void Flat_usage_has_no_full_date()
    {
        var forecast = CapacityForecast.ForecastDisk("app-01", "C:", Growing(100, 0, 10));

        Assert.NotNull(forecast);
        Assert.Null(forecast.DaysUntilFull);
        Assert.Equal("Stable", forecast.Outlook);
    }

    [Fact]
    public void Too_few_samples_gives_no_forecast()
    {
        Assert.Null(CapacityForecast.ForecastDisk("app-01", "C:", Growing(100, 1, 1)));
    }

    [Fact]
    public void Samples_out_of_order_give_the_same_answer()
    {
        var samples = Growing(300, 5, 30);
        var shuffled = samples.OrderBy(s => s.UsedGb % 7).ToList();

        Assert.Equal(
            CapacityForecast.ForecastDisk("x", "D:", samples)!.DaysUntilFull,
            CapacityForecast.ForecastDisk("x", "D:", shuffled)!.DaysUntilFull);
    }
}
