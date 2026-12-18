using System.Data;
using HealthMonitor.Core;
using Microsoft.Data.SqlClient;

namespace HealthMonitor.Api.Storage;

/// <summary>
/// Saves checks to SQL Server using the tables in database/schema.sql.
/// Every query uses parameters (@Name) instead of pasting values into the SQL text,
/// which prevents SQL injection.
/// </summary>
public class SqlServerHealthStore : IHealthStore
{
    private readonly string _connectionString;

    public SqlServerHealthStore(string connectionString) => _connectionString = connectionString;

    public async Task AddAsync(HealthCheck check, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        // One transaction: either the whole check (with its disks, services, etc.) is saved, or none of it is.
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

        // 1. Find or create the server, then add the check row and get its new ID.
        const string insertCheckSql = """
            DECLARE @ServerId int = (SELECT ServerId FROM dbo.MonitoredServer WHERE ServerName = @ServerName);
            IF @ServerId IS NULL
            BEGIN
                INSERT INTO dbo.MonitoredServer (ServerName) VALUES (@ServerName);
                SET @ServerId = CAST(SCOPE_IDENTITY() AS int);
            END;

            UPDATE dbo.MonitoredServer
            SET LastSeenUtc = @CollectedAtUtc
            WHERE ServerId = @ServerId AND (LastSeenUtc IS NULL OR LastSeenUtc < @CollectedAtUtc);

            INSERT INTO dbo.HealthCheck (ServerId, CollectedAtUtc, CpuPercent, MemoryPercent, UptimeHours)
            VALUES (@ServerId, @CollectedAtUtc, @CpuPercent, @MemoryPercent, @UptimeHours);

            SELECT CAST(SCOPE_IDENTITY() AS int);
            """;

        int healthCheckId;
        await using (var cmd = new SqlCommand(insertCheckSql, conn, tx))
        {
            AddParam(cmd, "@ServerName", SqlDbType.NVarChar, check.ServerName);
            AddParam(cmd, "@CollectedAtUtc", SqlDbType.DateTime2, check.CollectedAtUtc);
            AddParam(cmd, "@CpuPercent", SqlDbType.Float, check.CpuPercent);
            AddParam(cmd, "@MemoryPercent", SqlDbType.Float, check.MemoryPercent);
            AddParam(cmd, "@UptimeHours", SqlDbType.Float, check.UptimeHours);
            healthCheckId = (int)(await cmd.ExecuteScalarAsync(ct))!;
        }

        // 2. Child rows, all linked to the new HealthCheckId.
        foreach (var disk in check.Disks)
        {
            await ExecAsync(conn, tx, ct,
                "INSERT INTO dbo.DiskReading (HealthCheckId, Drive, SizeGb, FreeGb) VALUES (@Id, @Drive, @SizeGb, @FreeGb);",
                ("@Id", SqlDbType.Int, healthCheckId),
                ("@Drive", SqlDbType.NVarChar, disk.Drive),
                ("@SizeGb", SqlDbType.Float, disk.SizeGb),
                ("@FreeGb", SqlDbType.Float, disk.FreeGb));
        }

        foreach (var service in check.Services)
        {
            await ExecAsync(conn, tx, ct,
                "INSERT INTO dbo.ServiceReading (HealthCheckId, ServiceName, Status) VALUES (@Id, @Name, @Status);",
                ("@Id", SqlDbType.Int, healthCheckId),
                ("@Name", SqlDbType.NVarChar, service.Name),
                ("@Status", SqlDbType.NVarChar, service.Status));
        }

        foreach (var port in check.Ports)
        {
            await ExecAsync(conn, tx, ct,
                "INSERT INTO dbo.PortReading (HealthCheckId, Target, Port, Reachable, LatencyMs) VALUES (@Id, @Target, @Port, @Reachable, @LatencyMs);",
                ("@Id", SqlDbType.Int, healthCheckId),
                ("@Target", SqlDbType.NVarChar, port.Target),
                ("@Port", SqlDbType.Int, port.Port),
                ("@Reachable", SqlDbType.Bit, port.Reachable),
                ("@LatencyMs", SqlDbType.Float, port.LatencyMs));
        }

        if (check.Backup is not null)
        {
            await ExecAsync(conn, tx, ct,
                "INSERT INTO dbo.BackupReading (HealthCheckId, BackupPath, LastBackupUtc, LastBackupSizeMb) VALUES (@Id, @Path, @LastUtc, @SizeMb);",
                ("@Id", SqlDbType.Int, healthCheckId),
                ("@Path", SqlDbType.NVarChar, check.Backup.Path),
                ("@LastUtc", SqlDbType.DateTime2, check.Backup.LastBackupUtc),
                ("@SizeMb", SqlDbType.Float, check.Backup.LastBackupSizeMb));
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<HealthCheck>> GetLatestPerServerAsync(CancellationToken ct = default)
        => await LoadChecksAsync(serverName: null, ct);

    public async Task<HealthCheck?> GetLatestAsync(string serverName, CancellationToken ct = default)
        => (await LoadChecksAsync(serverName, ct)).FirstOrDefault();

    public async Task<IReadOnlyList<DiskHistoryRow>> GetDiskHistoryAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        const string sql = """
            SELECT s.ServerName, d.Drive, hc.CollectedAtUtc, d.SizeGb, d.FreeGb
            FROM dbo.DiskReading d
            JOIN dbo.HealthCheck hc ON hc.HealthCheckId = d.HealthCheckId
            JOIN dbo.MonitoredServer s ON s.ServerId = hc.ServerId
            WHERE hc.CollectedAtUtc >= @SinceUtc
            ORDER BY s.ServerName, d.Drive, hc.CollectedAtUtc;
            """;

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, conn);
        AddParam(cmd, "@SinceUtc", SqlDbType.DateTime2, sinceUtc);

        var rows = new List<DiskHistoryRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new DiskHistoryRow(
                reader.GetString(0),
                reader.GetString(1),
                Utc(reader.GetDateTime(2)),
                reader.GetDouble(3),
                reader.GetDouble(4)));
        }
        return rows;
    }

    /// <summary>
    /// Loads the latest check for every server (or one server) plus its child rows.
    /// Uses the dbo.vw_LatestHealthCheck view so "latest" is defined in one place.
    /// </summary>
    private async Task<IReadOnlyList<HealthCheck>> LoadChecksAsync(string? serverName, CancellationToken ct)
    {
        const string sql = """
            SELECT l.HealthCheckId, s.ServerName, l.CollectedAtUtc, l.CpuPercent, l.MemoryPercent, l.UptimeHours
            FROM dbo.vw_LatestHealthCheck l
            JOIN dbo.MonitoredServer s ON s.ServerId = l.ServerId
            WHERE @ServerName IS NULL OR s.ServerName = @ServerName;

            SELECT d.HealthCheckId, d.Drive, d.SizeGb, d.FreeGb
            FROM dbo.DiskReading d JOIN dbo.vw_LatestHealthCheck l ON l.HealthCheckId = d.HealthCheckId;

            SELECT sr.HealthCheckId, sr.ServiceName, sr.Status
            FROM dbo.ServiceReading sr JOIN dbo.vw_LatestHealthCheck l ON l.HealthCheckId = sr.HealthCheckId;

            SELECT p.HealthCheckId, p.Target, p.Port, p.Reachable, p.LatencyMs
            FROM dbo.PortReading p JOIN dbo.vw_LatestHealthCheck l ON l.HealthCheckId = p.HealthCheckId;

            SELECT b.HealthCheckId, b.BackupPath, b.LastBackupUtc, b.LastBackupSizeMb
            FROM dbo.BackupReading b JOIN dbo.vw_LatestHealthCheck l ON l.HealthCheckId = b.HealthCheckId;
            """;

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, conn);
        AddParam(cmd, "@ServerName", SqlDbType.NVarChar, serverName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        // The batch returns five result sets. Read the parent rows first, then attach children by ID.
        var parents = new List<(int Id, string Server, DateTime At, double Cpu, double Mem, double Uptime)>();
        while (await reader.ReadAsync(ct))
        {
            parents.Add((reader.GetInt32(0), reader.GetString(1), Utc(reader.GetDateTime(2)),
                reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5)));
        }

        var disks = new Dictionary<int, List<DiskReading>>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
            Bucket(disks, reader.GetInt32(0)).Add(new DiskReading(reader.GetString(1), reader.GetDouble(2), reader.GetDouble(3)));

        var services = new Dictionary<int, List<ServiceReading>>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
            Bucket(services, reader.GetInt32(0)).Add(new ServiceReading(reader.GetString(1), reader.GetString(2)));

        var ports = new Dictionary<int, List<PortReading>>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            Bucket(ports, reader.GetInt32(0)).Add(new PortReading(reader.GetString(1), reader.GetInt32(2),
                reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetDouble(4)));
        }

        var backups = new Dictionary<int, BackupReading>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            backups[reader.GetInt32(0)] = new BackupReading(reader.GetString(1),
                reader.IsDBNull(2) ? null : Utc(reader.GetDateTime(2)),
                reader.IsDBNull(3) ? null : reader.GetDouble(3));
        }

        return parents.Select(p => new HealthCheck(p.Server, p.At, p.Cpu, p.Mem, p.Uptime,
                disks.GetValueOrDefault(p.Id) ?? [],
                services.GetValueOrDefault(p.Id) ?? [],
                ports.GetValueOrDefault(p.Id) ?? [],
                backups.GetValueOrDefault(p.Id)))
            .OrderBy(c => c.ServerName)
            .ToList();
    }

    private static List<T> Bucket<T>(Dictionary<int, List<T>> map, int id)
    {
        if (!map.TryGetValue(id, out var list)) map[id] = list = new List<T>();
        return list;
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static void AddParam(SqlCommand cmd, string name, SqlDbType type, object? value)
        => cmd.Parameters.Add(name, type).Value = value ?? DBNull.Value;

    private static async Task ExecAsync(SqlConnection conn, SqlTransaction tx, CancellationToken ct,
        string sql, params (string Name, SqlDbType Type, object? Value)[] parameters)
    {
        await using var cmd = new SqlCommand(sql, conn, tx);
        foreach (var (name, type, value) in parameters) AddParam(cmd, name, type, value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
