/*
    Server Health Monitor: SQL Server schema
    ----------------------------------------
    Run this once against an empty database named HealthMonitor:
        sqlcmd -S localhost -E -Q "CREATE DATABASE HealthMonitor"
        sqlcmd -S localhost -E -d HealthMonitor -i database/schema.sql

    Design notes
    - One row per server (MonitoredServer) and one row per check (HealthCheck).
    - Readings that come in lists (disks, services, ports) get their own child tables
      linked by HealthCheckId. This keeps the data normalized: no repeated columns
      like Disk1, Disk2, Disk3.
    - Times are stored in UTC (datetime2) so servers in different time zones line up.
    - Indexes match the queries the API actually runs (see the comments on each one).
*/

SET NOCOUNT ON;
GO

-- Servers being monitored ------------------------------------------------------
CREATE TABLE dbo.MonitoredServer (
    ServerId     int IDENTITY(1,1) NOT NULL CONSTRAINT PK_MonitoredServer PRIMARY KEY,
    ServerName   nvarchar(100)     NOT NULL,
    Environment  nvarchar(20)      NULL,     -- e.g. Production, Test
    LastSeenUtc  datetime2(0)      NULL,
    CreatedUtc   datetime2(0)      NOT NULL CONSTRAINT DF_MonitoredServer_CreatedUtc DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT UQ_MonitoredServer_ServerName UNIQUE (ServerName)
);
GO

-- One row each time the collector runs on a server ----------------------------
CREATE TABLE dbo.HealthCheck (
    HealthCheckId  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HealthCheck PRIMARY KEY,
    ServerId       int               NOT NULL CONSTRAINT FK_HealthCheck_Server REFERENCES dbo.MonitoredServer (ServerId),
    CollectedAtUtc datetime2(0)      NOT NULL,
    CpuPercent     float             NOT NULL CONSTRAINT CK_HealthCheck_Cpu CHECK (CpuPercent BETWEEN 0 AND 100),
    MemoryPercent  float             NOT NULL CONSTRAINT CK_HealthCheck_Memory CHECK (MemoryPercent BETWEEN 0 AND 100),
    UptimeHours    float             NOT NULL,
    ReceivedUtc    datetime2(0)      NOT NULL CONSTRAINT DF_HealthCheck_ReceivedUtc DEFAULT (SYSUTCDATETIME())
);
GO

-- "Latest check per server" and "history since X" both filter by server and time,
-- so this index lets SQL Server seek straight to the rows instead of scanning the table.
CREATE INDEX IX_HealthCheck_Server_Time
    ON dbo.HealthCheck (ServerId, CollectedAtUtc DESC)
    INCLUDE (CpuPercent, MemoryPercent, UptimeHours);
GO

-- Capacity history queries filter by time across all servers.
CREATE INDEX IX_HealthCheck_Time ON dbo.HealthCheck (CollectedAtUtc) INCLUDE (ServerId);
GO

-- Child tables ------------------------------------------------------------------
CREATE TABLE dbo.DiskReading (
    DiskReadingId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DiskReading PRIMARY KEY,
    HealthCheckId int          NOT NULL CONSTRAINT FK_DiskReading_HealthCheck REFERENCES dbo.HealthCheck (HealthCheckId) ON DELETE CASCADE,
    Drive         nvarchar(10) NOT NULL,
    SizeGb        float        NOT NULL CONSTRAINT CK_DiskReading_Size CHECK (SizeGb > 0),
    FreeGb        float        NOT NULL,
    CONSTRAINT CK_DiskReading_Free CHECK (FreeGb >= 0 AND FreeGb <= SizeGb)
);
CREATE INDEX IX_DiskReading_HealthCheck ON dbo.DiskReading (HealthCheckId) INCLUDE (Drive, SizeGb, FreeGb);
GO

CREATE TABLE dbo.ServiceReading (
    ServiceReadingId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ServiceReading PRIMARY KEY,
    HealthCheckId    int           NOT NULL CONSTRAINT FK_ServiceReading_HealthCheck REFERENCES dbo.HealthCheck (HealthCheckId) ON DELETE CASCADE,
    ServiceName      nvarchar(100) NOT NULL,
    Status           nvarchar(30)  NOT NULL
);
CREATE INDEX IX_ServiceReading_HealthCheck ON dbo.ServiceReading (HealthCheckId);
GO

CREATE TABLE dbo.PortReading (
    PortReadingId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PortReading PRIMARY KEY,
    HealthCheckId int           NOT NULL CONSTRAINT FK_PortReading_HealthCheck REFERENCES dbo.HealthCheck (HealthCheckId) ON DELETE CASCADE,
    Target        nvarchar(255) NOT NULL,
    Port          int           NOT NULL CONSTRAINT CK_PortReading_Port CHECK (Port BETWEEN 1 AND 65535),
    Reachable     bit           NOT NULL,
    LatencyMs     float         NULL
);
CREATE INDEX IX_PortReading_HealthCheck ON dbo.PortReading (HealthCheckId);
GO

CREATE TABLE dbo.BackupReading (
    BackupReadingId  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_BackupReading PRIMARY KEY,
    HealthCheckId    int           NOT NULL CONSTRAINT FK_BackupReading_HealthCheck REFERENCES dbo.HealthCheck (HealthCheckId) ON DELETE CASCADE,
    BackupPath       nvarchar(260) NOT NULL,
    LastBackupUtc    datetime2(0)  NULL,     -- NULL = no backup files found
    LastBackupSizeMb float         NULL
);
CREATE INDEX IX_BackupReading_HealthCheck ON dbo.BackupReading (HealthCheckId);
GO

-- Views --------------------------------------------------------------------------

-- The newest check for each server. The API and reports both use this, so
-- "latest" is defined in exactly one place.
CREATE VIEW dbo.vw_LatestHealthCheck
AS
SELECT HealthCheckId, ServerId, CollectedAtUtc, CpuPercent, MemoryPercent, UptimeHours
FROM (
    SELECT hc.HealthCheckId, hc.ServerId, hc.CollectedAtUtc, hc.CpuPercent, hc.MemoryPercent, hc.UptimeHours,
           ROW_NUMBER() OVER (PARTITION BY hc.ServerId ORDER BY hc.CollectedAtUtc DESC, hc.HealthCheckId DESC) AS rn
    FROM dbo.HealthCheck hc
) ranked
WHERE rn = 1;
GO

-- Stored procedures ----------------------------------------------------------------

/*
    Disk growth report: for each drive, how many GB per day it is growing and
    roughly how many days until it's full. Uses a least-squares line through the
    readings from the last @Days days (same math as the API's CapacityForecast class).

    EXEC dbo.usp_DiskGrowthReport @Days = 30;
*/
CREATE PROCEDURE dbo.usp_DiskGrowthReport
    @Days int = 30
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @SinceUtc datetime2(0) = DATEADD(DAY, -@Days, SYSUTCDATETIME());

    WITH Samples AS (
        SELECT s.ServerName,
               d.Drive,
               CAST(DATEDIFF(MINUTE, @SinceUtc, hc.CollectedAtUtc) AS float) / 1440.0 AS DayNumber,
               d.SizeGb - d.FreeGb AS UsedGb,
               d.SizeGb,
               d.FreeGb,
               ROW_NUMBER() OVER (PARTITION BY s.ServerId, d.Drive ORDER BY hc.CollectedAtUtc DESC) AS NewestFirst
        FROM dbo.DiskReading d
        JOIN dbo.HealthCheck hc ON hc.HealthCheckId = d.HealthCheckId
        JOIN dbo.MonitoredServer s ON s.ServerId = hc.ServerId
        WHERE hc.CollectedAtUtc >= @SinceUtc
    ),
    Trend AS (
        SELECT ServerName,
               Drive,
               COUNT(*) AS SampleCount,
               -- slope = (n*Sxy - Sx*Sy) / (n*Sxx - Sx^2)
               (COUNT(*) * SUM(DayNumber * UsedGb) - SUM(DayNumber) * SUM(UsedGb))
                 / NULLIF(COUNT(*) * SUM(DayNumber * DayNumber) - SUM(DayNumber) * SUM(DayNumber), 0) AS GrowthGbPerDay,
               MAX(CASE WHEN NewestFirst = 1 THEN FreeGb END) AS FreeGbNow,
               MAX(CASE WHEN NewestFirst = 1 THEN SizeGb END) AS SizeGbNow
        FROM Samples
        GROUP BY ServerName, Drive
        HAVING COUNT(*) >= 3
    )
    SELECT ServerName,
           Drive,
           SampleCount,
           CAST(ROUND(100.0 * (SizeGbNow - FreeGbNow) / SizeGbNow, 1) AS decimal(5,1)) AS UsedPercentNow,
           CAST(ROUND(GrowthGbPerDay, 2) AS decimal(10,2)) AS GrowthGbPerDay,
           CASE WHEN GrowthGbPerDay > 0.001
                THEN CAST(ROUND(FreeGbNow / GrowthGbPerDay, 1) AS decimal(10,1)) END AS DaysUntilFull
    FROM Trend
    ORDER BY CASE WHEN GrowthGbPerDay > 0.001 THEN FreeGbNow / GrowthGbPerDay ELSE 999999 END;
END;
GO

/*
    Housekeeping: delete checks older than @KeepDays so the database doesn't grow
    forever. Child rows are removed automatically by ON DELETE CASCADE.
    Deletes in batches so it never locks the table for long.

    EXEC dbo.usp_PurgeOldChecks @KeepDays = 180;
*/
CREATE PROCEDURE dbo.usp_PurgeOldChecks
    @KeepDays  int = 180,
    @BatchSize int = 5000
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @CutoffUtc datetime2(0) = DATEADD(DAY, -@KeepDays, SYSUTCDATETIME());
    DECLARE @Deleted int = 1, @Total int = 0;

    WHILE @Deleted > 0
    BEGIN
        DELETE TOP (@BatchSize) FROM dbo.HealthCheck WHERE CollectedAtUtc < @CutoffUtc;
        SET @Deleted = @@ROWCOUNT;
        SET @Total = @Total + @Deleted;
    END;

    SELECT @Total AS ChecksDeleted;
END;
GO
