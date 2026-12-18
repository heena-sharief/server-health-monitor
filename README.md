# Server Health Monitor

A small monitoring system for Windows servers in a healthcare IT environment. A PowerShell collector on each server reports CPU, memory, disk space, key services, network connectivity and backup status to a C# REST API. The API stores the data in SQL Server, raises alerts, forecasts when drives will fill up, and serves a live dashboard.

![Dashboard](docs/dashboard.png)

*All server names and data in this project are fictional sample data.*

## What it does

- **Collects** health data from each server every 15 minutes (PowerShell + Task Scheduler).
- **Alerts** on high CPU/memory/disk, stopped services, unreachable systems, old, missing or empty backups, and servers that stop reporting.
- **Forecasts capacity**: fits a trend line to 30 days of disk usage to estimate days until each drive is full.
- **Troubleshoots connectivity**: `Test-Connectivity.ps1` checks DNS → ping → TCP port and gives a plain-English verdict.
- **Documents the response**: a [runbook](docs/runbook.md) for every alert type and sample [incident reviews](docs/incidents/).

## How it fits together

```mermaid
flowchart LR
    subgraph Servers["Each monitored Windows server"]
        T[Task Scheduler<br/>every 15 min] --> C[Invoke-HealthCheck.ps1]
        C -. API down .-> Q[(Local queue)]
        Q -. next run .-> C
    end
    C -- "POST /api/checks (JSON)" --> API[ASP.NET Core<br/>REST API]
    API --> R[Alert rules +<br/>capacity forecast]
    API <--> DB[(SQL Server)]
    API --> D[Dashboard<br/>HTML / JS]
```

Servers never connect to the database directly. They only send JSON to the API, which validates it first. The API can swap its storage (in-memory for demos and tests, SQL Server for real use) without changing any endpoint code.

## Tech used

| Area | Tools |
|---|---|
| Collection & automation | PowerShell 5.1/7, CIM/WMI, Task Scheduler |
| API | C#, .NET 8, ASP.NET Core minimal APIs, REST/JSON |
| Database | Microsoft SQL Server: normalized schema, indexes, views, stored procedures |
| Front end | HTML, CSS, JavaScript |
| Quality | xUnit unit + integration tests, PSScriptAnalyzer, GitHub Actions CI |
| Process | User stories with acceptance criteria ([backlog](docs/backlog.md)), runbook, blameless incident reviews |

## Project layout

```
collector/                 PowerShell scripts that run on each server
  Invoke-HealthCheck.ps1     collects and sends one health check
  Register-HealthCheckTask.ps1  sets up the 15-minute scheduled task
  Test-Connectivity.ps1      step-by-step network troubleshooting tool
src/HealthMonitor.Core/    business rules: alerts, capacity forecast, validation (no web or DB code)
src/HealthMonitor.Api/     REST API, storage (in-memory + SQL Server), sample data, dashboard (wwwroot)
tests/HealthMonitor.Tests/ unit tests for the rules + end-to-end API tests
database/                  schema.sql (tables, indexes, view, procedures) and reports.sql
docs/                      runbook, incident reviews, backlog, screenshot
```

## Try it (no database needed)

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
git clone https://github.com/heena-sharief/server-health-monitor.git
cd server-health-monitor
dotnet run --project src/HealthMonitor.Api
```

Open http://localhost:5000. It starts with 30 days of sample data from five fictional servers, each showing a different problem:

| Server | What it demonstrates |
|---|---|
| `ehr-app-01` | Healthy baseline |
| `sql-reporting-01` | Disk only at a warning today, but the forecast says it's full in about 12 days |
| `file-imaging-01` | Drive past the 90% critical line |
| `web-portal-01` | Web service (W3SVC) stopped on the latest check |
| `print-01` | Stopped reporting two days ago; backup overdue |

Run the tests with `dotnet test`.

## Use it for real

**1. Create the database** (SQL Server 2016 or later, including free Express/Developer editions):

```powershell
sqlcmd -S localhost -E -Q "CREATE DATABASE HealthMonitor"
sqlcmd -S localhost -E -d HealthMonitor -i database/schema.sql
```

**2. Point the API at it** in `src/HealthMonitor.Api/appsettings.json`:

```json
"Storage": { "Provider": "SqlServer" },
"ConnectionStrings": { "HealthMonitor": "Server=localhost;Database=HealthMonitor;Trusted_Connection=True;TrustServerCertificate=True" },
"Collector": { "ApiKey": "choose-a-long-random-key" }
```

**3. Install the collector on each server** (elevated PowerShell):

```powershell
.\collector\Register-HealthCheckTask.ps1 -ApiUrl http://monitor-01:5000 -ApiKey choose-a-long-random-key `
    -Services W3SVC,MSSQLSERVER -PortTargets sql-01:1433,auth-01:443 -BackupPath D:\Backups
```

To see exactly what a server would send without sending it: `.\collector\Invoke-HealthCheck.ps1 -OutFile check.json`

## API

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/checks` | Collector sends a health check. Returns 201 with any alerts, 400 for invalid data, 401 without the API key. |
| `GET` | `/api/servers` | One summary row per server (status, CPU, memory, fullest disk, last report). |
| `GET` | `/api/servers/{name}` | Latest full check and alerts for one server. |
| `GET` | `/api/alerts` | All open alerts, critical first. |
| `GET` | `/api/capacity/disks?days=30` | Growth per day and days until full for every drive, soonest first. |
| `GET` | `/health` | Liveness check for the API itself. |

## Alert thresholds

Set in `appsettings.json` under `AlertThresholds`.

| Check | Warning | Critical |
|---|---|---|
| CPU | 85% | 95% |
| Memory | 85% | 95% |
| Disk used | 80% | 90% |
| Service not running | | Always |
| Port unreachable | | Always |
| Backup | | Older than 26 h, none found, or 0 MB |
| No report | | Over 30 min ("Not reporting") |

## Design decisions

- **Business rules in their own project.** `HealthMonitor.Core` has no web or database code, so the alert and forecast logic is easy to test and reuse.
- **Store and forward.** If the API is unreachable, the collector saves the check locally and resends it next run, so an outage doesn't leave gaps in history.
- **Check the output, not the job status.** Backups are judged by the newest file's age and size. A "successful" job that writes an empty file is still an alert. ([Why](docs/incidents/2026-10-15-backup-silent-failure.md))
- **Silence is an alert.** A server that stops reporting is flagged, because "no news" can mean the server is down.
- **UTC everywhere.** All times are stored in UTC so servers in different time zones line up.
- **Indexes match the queries.** `IX_HealthCheck_Server_Time` lets "latest check per server" and history lookups seek instead of scanning the whole table.
- **Parameterized SQL only.** No values are pasted into SQL text, which prevents SQL injection.

## Author

Heena Sharief · [GitHub](https://github.com/heena-sharief)
