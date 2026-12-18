# Runbook: responding to Server Health Monitor alerts

What each alert means, what to check first, and when to escalate. Written for whoever is on call.

**General rules**

- Check the dashboard first: one server or many? Many servers alerting at once usually points to a shared cause (network, storage, a bad update).
- Write down what you checked and what you found in the ticket as you go, even if it turns out to be nothing.
- If a fix needs a restart or change during business hours, confirm with the application owner before doing it.

---

## Disk (Warning 80%, Critical 90%)

**Means:** A drive is filling up. Windows, SQL Server and most apps misbehave or stop once a drive is full.

**First checks**

1. Look at the **Disk capacity forecast** table. "Full in 12 days" is more urgent than a drive sitting at 91% that isn't growing.
2. Find what's using the space:
   ```powershell
   Get-ChildItem D:\ -Directory | ForEach-Object {
       [pscustomobject]@{ Folder = $_.FullName
         SizeGB = [math]::Round((Get-ChildItem $_.FullName -Recurse -File -ErrorAction SilentlyContinue |
                  Measure-Object Length -Sum).Sum / 1GB, 1) }
   } | Sort-Object SizeGB -Descending | Select-Object -First 10
   ```
3. Common culprits: log files that never roll over, old backups never cleaned up, SQL Server transaction logs (`.ldf`) growing because log backups aren't running, temp folders.

**Safe quick wins:** Clear old IIS logs or app logs per the retention policy. Do **not** delete database files or backups without the owner's OK.

**Escalate when:** The forecast is under 14 days and there's nothing safe to clean up. Request more storage and attach the forecast.

---

## Service (Critical)

**Means:** A Windows service that should always run is stopped (or isn't installed, shown as `NotFound`).

**First checks**

1. Why did it stop? Check the System event log:
   ```powershell
   Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = (Get-Date).AddHours(-24) } |
       Select-Object TimeCreated, Id, Message -First 20
   ```
2. Was there a patch or reboot? `Get-HotFix | Sort-Object InstalledOn -Descending | Select-Object -First 5`
3. Try starting it: `Start-Service -Name W3SVC`. If it stops again right away, check the application's own log. The cause is usually a config problem, an expired password on the service account, or a missing dependency.

**Escalate when:** It won't stay running, or the service account's password/permissions need changing.

---

## Connectivity (Critical)

**Means:** This server can't open a TCP connection to a system it depends on (a database, an auth server, a vendor endpoint).

**First checks**

1. Run the connectivity tool from the affected server:
   ```powershell
   .\collector\Test-Connectivity.ps1 -ComputerName sql-reporting-01 -Port 1433
   ```
   It checks name lookup, ping and the port in order and says where the path breaks.
2. Follow its verdict:
   - **Name doesn't resolve:** DNS record missing or changed. Try the IP to confirm.
   - **Host up, port closed:** Is the service running on the target? Is it listening (`netstat -ano | findstr :1433`)? Then check Windows Firewall and antivirus rules on **both** machines. Antivirus updates that start blocking a port are a common cause.
   - **Host not answering at all:** Is it powered on and on the network? Is there a firewall in between?
3. If it's a vendor's system, collect the tool's output, timestamps and your server's public IP before opening a vendor ticket.

**Escalate when:** The block is on a network firewall you don't manage, or the vendor needs to act.

See the example write-up: [App lost connection to its database](incidents/2026-11-04-app-cannot-reach-database.md).

---

## Backup (Critical)

**Means:** The newest backup file is older than 26 hours, missing, or 0 MB.

**First checks**

1. Look at the backup job's history (Task Scheduler, SQL Agent, or the backup software). Did it run? Did it report success?
2. A 0 MB file with a "success" status means the job is failing silently. Treat it the same as no backup.
3. Check the backup destination has free space and the job's account can still write there.
4. Run the job manually once you've fixed the cause, and confirm a normal-sized file appears.

**Escalate when:** You can't get a good backup today. A missing backup is a data-loss risk, so tell the system owner the same day.

See: [Nightly backup wrote empty files](incidents/2026-10-15-backup-silent-failure.md).

---

## CPU / Memory (Warning 85%, Critical 95%)

**Means:** The server is busy. One high reading can be normal (a report running, patching). Sustained highs are the concern.

**First checks**

1. What's using it:
   ```powershell
   Get-Process | Sort-Object CPU -Descending | Select-Object -First 10 Name, Id, CPU, @{n='MemoryMB';e={[math]::Round($_.WorkingSet64/1MB)}}
   ```
2. Compare with the daily peaks report (`database/reports.sql`, report 5). Is this new, or a slow climb over weeks?
3. SQL Server normally uses most of the memory it's allowed. High memory on a SQL box is expected unless max server memory isn't set.

**Escalate when:** Sustained over 90% for more than an hour, or users report slowness. A steady climb over weeks is a capacity-planning conversation.

---

## Reporting / Not reporting (Critical)

**Means:** The server hasn't sent a health check in over 30 minutes. Either the server is down or the collector stopped.

**First checks**

1. Can you reach the server at all? (`Test-Connectivity.ps1 -ComputerName print-01 -Port 3389`)
2. If it's up, check the scheduled task: `Get-ScheduledTaskInfo -TaskName 'Server Health Monitor'` (look at `LastTaskResult`; 0 means success).
3. Run the collector by hand to see the error:
   ```powershell
   .\collector\Invoke-HealthCheck.ps1 -ApiUrl http://monitor-01:5000 -Verbose
   ```
4. If the API was down, checks are queued in `collector\queue\` and will resend automatically on the next run.
