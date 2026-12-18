# Incident review: billing app lost its connection to the database server

> **Practice write-up.** The scenario, servers and times are fictional. It shows the troubleshooting process and the blameless review format this project's alerts are designed to support.

| | |
|---|---|
| **Date** | 2026-11-04 |
| **Duration** | About 2 hours 40 minutes |
| **Severity** | High: payments stopped syncing; no data lost |
| **Systems** | `billing-app-01` → `sql-reporting-01` on TCP 1433 |

## Summary

A cloud billing application stopped syncing payments into the on-site database. The app showed a generic "sync failed" message. The cause was an antivirus definition update on `sql-reporting-01` that began blocking inbound connections on port 1433. Adding a scoped exception fixed it, and the queued payments synced on their own.

## Impact

- Payments posted between 7:50 and 10:30 did not appear in the database until the fix.
- Staff reconciling payments that morning saw incomplete totals.
- No data was lost: the vendor's app retried and caught up after the fix.

## Timeline (all times local)

| Time | What happened |
|---|---|
| 07:45 | Antivirus definitions update on `sql-reporting-01`. |
| 07:50 | First failed sync on the billing app. |
| 09:10 | Staff report that morning payments are missing. Ticket opened. |
| 09:20 | Confirmed the SQL Server service was running and the database was online. |
| 09:35 | Ran `Test-Connectivity.ps1 -ComputerName sql-reporting-01 -Port 1433` from `billing-app-01`. DNS **pass**, ping **pass**, port 1433 **FAIL** (no answer within 3 seconds). |
| 09:45 | Same test from the database server itself to `localhost:1433` **passed**, so SQL was listening. Something on the path was filtering. |
| 10:05 | Windows Firewall rule for 1433 was unchanged. Antivirus log showed blocked inbound connections on 1433 starting 07:45. |
| 10:20 | Added an antivirus exception scoped to SQL Server's process and port 1433 from the app server's address only. |
| 10:25 | Connectivity test passed. Contacted the vendor to confirm the sync was healthy. |
| 10:30 | Queued payments finished syncing. Totals reconciled. |

## Root cause

The antivirus product's update added a new network-protection rule that treated repeated inbound SQL connections as suspicious and silently dropped them. Because the packets were dropped rather than refused, the app only saw timeouts, which looked like a vendor-side outage.

## What went well

- Testing the network path step by step (name → ping → port) narrowed it to "host up, port filtered" in about 15 minutes.
- Testing from both ends showed SQL itself was fine, which ruled out the database quickly.

## What could have gone better

- Nobody knew for 80 minutes. Staff noticed before IT did.
- There was no record of which ports each app depends on, so the first 20 minutes went to checking the wrong things.

## Follow-up actions

| Action | Status |
|---|---|
| Add `sql-reporting-01:1433` to the collector's `-PortTargets` on `billing-app-01` so a block raises a Connectivity alert within 15 minutes. | Done |
| Document each app's required ports in the IS knowledge base. | Done |
| Ask the antivirus vendor whether rule updates can be staged on one server before rolling out to all. | Open |
