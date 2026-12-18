namespace HealthMonitor.Core;

/// <summary>One drive's used space at one point in time.</summary>
public record DiskSample(DateTime CollectedAtUtc, double UsedGb, double SizeGb);

/// <summary>How fast a drive is filling up and roughly when it will be full.</summary>
public record DiskForecast(
    string ServerName,
    string Drive,
    double CurrentUsedPercent,
    double GrowthGbPerDay,
    double? DaysUntilFull,
    string Outlook);

/// <summary>
/// Capacity planning: estimates when a drive will run out of space by fitting a
/// straight line through its usage history (simple linear regression).
/// </summary>
public static class CapacityForecast
{
    /// <summary>Need at least this many samples before a trend means anything.</summary>
    public const int MinimumSamples = 3;

    public static DiskForecast? ForecastDisk(string serverName, string drive, IReadOnlyList<DiskSample> history)
    {
        if (history.Count < MinimumSamples) return null;

        var ordered = history.OrderBy(s => s.CollectedAtUtc).ToList();
        var first = ordered[0].CollectedAtUtc;
        var latest = ordered[^1];

        // x = days since the first sample, y = GB used
        var xs = ordered.Select(s => (s.CollectedAtUtc - first).TotalDays).ToList();
        var ys = ordered.Select(s => s.UsedGb).ToList();

        // Samples all at the same moment can't show a trend.
        if (xs[^1] - xs[0] < 0.5) return null;

        var slopeGbPerDay = Slope(xs, ys);
        var freeGb = latest.SizeGb - latest.UsedGb;
        var usedPercent = latest.SizeGb <= 0 ? 0 : Math.Round(latest.UsedGb / latest.SizeGb * 100, 1);

        double? daysUntilFull = slopeGbPerDay > 0.001
            ? Math.Round(freeGb / slopeGbPerDay, 1)
            : null; // flat or shrinking: no "full" date

        return new DiskForecast(serverName, drive, usedPercent, Math.Round(slopeGbPerDay, 2),
            daysUntilFull, DescribeOutlook(daysUntilFull));
    }

    /// <summary>Least-squares slope: how much y changes for each 1 unit of x.</summary>
    public static double Slope(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        if (xs.Count != ys.Count) throw new ArgumentException("xs and ys must be the same length.");

        var n = xs.Count;
        var meanX = xs.Average();
        var meanY = ys.Average();

        double numerator = 0, denominator = 0;
        for (var i = 0; i < n; i++)
        {
            numerator += (xs[i] - meanX) * (ys[i] - meanY);
            denominator += (xs[i] - meanX) * (xs[i] - meanX);
        }

        return denominator == 0 ? 0 : numerator / denominator;
    }

    private static string DescribeOutlook(double? daysUntilFull) => daysUntilFull switch
    {
        null => "Stable",
        < 14 => "Act now: full in under 2 weeks",
        < 60 => "Plan expansion: full within 2 months",
        _ => "Healthy",
    };
}
