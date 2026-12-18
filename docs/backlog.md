# Backlog

User stories for this project, written the way an Agile team would track them. Each one has acceptance criteria: the checks that prove it's done.

## Done

### 1. Collect server health on a schedule
**As a** systems engineer, **I want** each server to report its CPU, memory, disks, key services, connections and backups every 15 minutes, **so that** I don't have to log in to each server to check it.

- [x] One script collects everything and sends it as JSON (`Invoke-HealthCheck.ps1`).
- [x] Works on Windows PowerShell 5.1 and PowerShell 7.
- [x] A setup script registers a scheduled task that runs as SYSTEM (`Register-HealthCheckTask.ps1`).
- [x] If the API is down, checks are queued locally and resent later.

### 2. Store checks through an API
**As a** developer, **I want** the collector to send data to a REST API instead of writing to the database directly, **so that** servers never need database credentials and bad data is rejected at the door.

- [x] `POST /api/checks` validates input and returns 400 with clear messages for bad data.
- [x] Optional shared API key (`X-Api-Key`).
- [x] Storage sits behind an interface: in-memory for demos and tests, SQL Server for real use.

### 3. Alert on problems
**As the** on-call engineer, **I want** clear alerts with a severity, **so that** I know what to look at first.

- [x] Warning and critical thresholds for CPU, memory and disk, configurable in `appsettings.json`.
- [x] Critical alerts for stopped services, unreachable ports, old/missing/empty backups.
- [x] Servers that stop reporting are flagged as "Not reporting".

### 4. Forecast disk capacity
**As a** systems engineer, **I want** to know when each drive will fill up, **so that** I can request storage before it becomes an outage.

- [x] Linear trend over the last 30 days, shown as GB/day and days until full.
- [x] Same calculation available in SQL (`usp_DiskGrowthReport`) for reporting.

### 5. Dashboard
**As a** team lead, **I want** one page showing every server's status, **so that** I can see the state of the environment at a glance.

- [x] Status counts, server table, open alerts, capacity forecast.
- [x] Refreshes every 60 seconds; usable on a phone.

### 6. Documentation
- [x] Runbook for every alert type.
- [x] Sample incident write-ups.
- [x] Automated build, tests and PowerShell lint on every push (GitHub Actions).

## To do

### 7. Notify the on-call person
**As the** on-call engineer, **I want** new critical alerts sent to Teams or email, **so that** I don't have to watch the dashboard.

- [ ] Send a message only when an alert is **new** (no repeat messages every 15 minutes).
- [ ] Send a "resolved" message when it clears.

### 8. Sign-in for the dashboard
- [ ] Require organization sign-in (Microsoft Entra ID) to view the dashboard.

### 9. History view per server
- [ ] Click a server to see 30-day CPU, memory and disk charts.

### 10. Scheduled data cleanup
- [ ] Run `usp_PurgeOldChecks` weekly via SQL Agent; keep 180 days.
