namespace HealthMonitor.Core;

/// <summary>
/// Checks incoming data before it is saved, so a broken collector can't fill the
/// database with impossible numbers. Returns field name -> list of problems.
/// </summary>
public static class HealthCheckValidator
{
    public static Dictionary<string, string[]> Validate(HealthCheck check, DateTime nowUtc)
    {
        var errors = new Dictionary<string, List<string>>();

        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var list)) errors[field] = list = new List<string>();
            list.Add(message);
        }

        if (string.IsNullOrWhiteSpace(check.ServerName))
            Add(nameof(check.ServerName), "Server name is required.");
        else if (check.ServerName.Length > 100)
            Add(nameof(check.ServerName), "Server name must be 100 characters or fewer.");

        if (check.CpuPercent is < 0 or > 100)
            Add(nameof(check.CpuPercent), "CPU percent must be between 0 and 100.");

        if (check.MemoryPercent is < 0 or > 100)
            Add(nameof(check.MemoryPercent), "Memory percent must be between 0 and 100.");

        if (check.UptimeHours < 0)
            Add(nameof(check.UptimeHours), "Uptime can't be negative.");

        // Allow a little clock drift between the server and the API.
        if (check.CollectedAtUtc > nowUtc.AddMinutes(5))
            Add(nameof(check.CollectedAtUtc), "Collection time is in the future. Check the server's clock.");

        foreach (var disk in check.Disks ?? [])
        {
            if (disk.SizeGb <= 0)
                Add("Disks", $"Drive '{disk.Drive}': size must be greater than 0.");
            else if (disk.FreeGb < 0 || disk.FreeGb > disk.SizeGb)
                Add("Disks", $"Drive '{disk.Drive}': free space must be between 0 and the drive size.");
        }

        foreach (var port in check.Ports ?? [])
        {
            if (port.Port is < 1 or > 65535)
                Add("Ports", $"{port.Target}: port {port.Port} is not a valid TCP port.");
        }

        return errors.ToDictionary(e => e.Key, e => e.Value.ToArray());
    }
}
