/*
    Handy reports for troubleshooting and capacity planning.
    Run any of these in SQL Server Management Studio or Azure Data Studio.
*/

-- 1. Current status board: latest numbers for every server, worst disk first.
SELECT s.ServerName,
       l.CollectedAtUtc,
       DATEDIFF(MINUTE, l.CollectedAtUtc, SYSUTCDATETIME()) AS MinutesSinceReport,
       l.CpuPercent,
       l.MemoryPercent,
       MAX(100.0 * (d.SizeGb - d.FreeGb) / d.SizeGb) AS WorstDiskUsedPercent
FROM dbo.vw_LatestHealthCheck l
JOIN dbo.MonitoredServer s ON s.ServerId = l.ServerId
LEFT JOIN dbo.DiskReading d ON d.HealthCheckId = l.HealthCheckId
GROUP BY s.ServerName, l.CollectedAtUtc, l.CpuPercent, l.MemoryPercent
ORDER BY WorstDiskUsedPercent DESC;

-- 2. Servers that have stopped reporting (no check in 30+ minutes).
SELECT ServerName, LastSeenUtc, DATEDIFF(MINUTE, LastSeenUtc, SYSUTCDATETIME()) AS MinutesSilent
FROM dbo.MonitoredServer
WHERE LastSeenUtc < DATEADD(MINUTE, -30, SYSUTCDATETIME())
ORDER BY LastSeenUtc;

-- 3. Services found stopped in the last 7 days, and how many checks they were down for.
SELECT s.ServerName, sr.ServiceName, COUNT(*) AS ChecksStopped,
       MIN(hc.CollectedAtUtc) AS FirstSeenStopped, MAX(hc.CollectedAtUtc) AS LastSeenStopped
FROM dbo.ServiceReading sr
JOIN dbo.HealthCheck hc ON hc.HealthCheckId = sr.HealthCheckId
JOIN dbo.MonitoredServer s ON s.ServerId = hc.ServerId
WHERE sr.Status <> N'Running'
  AND hc.CollectedAtUtc >= DATEADD(DAY, -7, SYSUTCDATETIME())
GROUP BY s.ServerName, sr.ServiceName
ORDER BY ChecksStopped DESC;

-- 4. Connectivity: failure rate and average latency per target over the last 24 hours.
SELECT s.ServerName, p.Target, p.Port,
       COUNT(*) AS Tests,
       SUM(CASE WHEN p.Reachable = 0 THEN 1 ELSE 0 END) AS Failures,
       CAST(100.0 * SUM(CASE WHEN p.Reachable = 0 THEN 1 ELSE 0 END) / COUNT(*) AS decimal(5,1)) AS FailurePercent,
       CAST(AVG(p.LatencyMs) AS decimal(10,1)) AS AvgLatencyMs
FROM dbo.PortReading p
JOIN dbo.HealthCheck hc ON hc.HealthCheckId = p.HealthCheckId
JOIN dbo.MonitoredServer s ON s.ServerId = hc.ServerId
WHERE hc.CollectedAtUtc >= DATEADD(HOUR, -24, SYSUTCDATETIME())
GROUP BY s.ServerName, p.Target, p.Port
HAVING SUM(CASE WHEN p.Reachable = 0 THEN 1 ELSE 0 END) > 0
ORDER BY FailurePercent DESC;

-- 5. Daily CPU and memory peaks for one server (for "is it getting busier?" questions).
DECLARE @Server nvarchar(100) = N'sql-reporting-01';

SELECT CAST(hc.CollectedAtUtc AS date) AS [Day],
       MAX(hc.CpuPercent) AS PeakCpu,
       CAST(AVG(hc.CpuPercent) AS decimal(5,1)) AS AvgCpu,
       MAX(hc.MemoryPercent) AS PeakMemory
FROM dbo.HealthCheck hc
JOIN dbo.MonitoredServer s ON s.ServerId = hc.ServerId
WHERE s.ServerName = @Server
  AND hc.CollectedAtUtc >= DATEADD(DAY, -30, SYSUTCDATETIME())
GROUP BY CAST(hc.CollectedAtUtc AS date)
ORDER BY [Day];

-- 6. Disk growth forecast (stored procedure in schema.sql).
EXEC dbo.usp_DiskGrowthReport @Days = 30;
