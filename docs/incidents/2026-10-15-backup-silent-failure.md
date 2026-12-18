# Incident review: nightly backup "succeeded" but wrote empty files

> **Practice write-up.** The scenario, servers and times are fictional. It explains why the monitor treats a 0 MB backup file as a critical alert, not a success.

| | |
|---|---|
| **Date found** | 2026-10-15 |
| **Exposure** | 6 nights without a usable backup |
| **Severity** | High: no data lost, but no way to restore for 6 days |
| **System** | `file-imaging-01` nightly backup job |

## Summary

The backup job on `file-imaging-01` reported "completed successfully" every night, but the files it produced were 0 bytes. The backup destination share had a quota added the week before, and the backup tool treated the quota error as a warning rather than a failure. Nothing alerted because the job's status was green.

## How it was found

During a routine restore test, the newest backup file wouldn't open. Every file from the previous 6 nights was 0 bytes.

## Root cause

1. A storage quota was added to the backup share during a cleanup project.
2. The backup tool hit the quota, wrote an empty file, and logged a warning, not an error.
3. Monitoring only checked "did the job say it succeeded?", not "is there a real file?"

## Fix

- Raised the share quota for the backup folder and ran the job manually. A normal-sized file was produced and test-restored.
- Configured the backup tool to treat quota and disk-full warnings as failures.

## Lessons

Don't trust a job's own success message. Check the **output**: the file exists, it's recent, and it's a sensible size.

## Follow-up actions

| Action | Status |
|---|---|
| Collector checks the newest backup file's age **and size**. A 0 MB file raises a Critical alert. | Done (`AlertRules.cs`) |
| Monthly restore test on one server per month, rotating. | Done |
| Storage changes to backup destinations go through change review with the backup owner. | Open |
