<#
.SYNOPSIS
    Step-by-step connectivity check from this machine to another system, with a plain-English verdict.

.DESCRIPTION
    The first thing to run when "the app can't connect." Works through the network
    in order (name lookup, then ping, then each TCP port) and says where the path
    breaks and what to check next. Paste the output into the ticket.

.PARAMETER ComputerName
    Name or IP address of the system you're trying to reach.

.PARAMETER Port
    One or more TCP ports the application uses, for example 1433 for SQL Server or 443 for HTTPS.

.EXAMPLE
    .\Test-Connectivity.ps1 -ComputerName sql-01 -Port 1433

.EXAMPLE
    .\Test-Connectivity.ps1 -ComputerName billing.example.com -Port 443, 8443
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ComputerName,
    [Parameter(Mandatory)]
    [ValidateRange(1, 65535)]
    [int[]]$Port,
    [int]$TimeoutMs = 3000
)

$results = [System.Collections.Generic.List[object]]::new()

function Add-Result {
    param([string]$Step, [bool]$Passed, [string]$Detail)
    $outcome = 'FAIL'
    if ($Passed) { $outcome = 'Pass' }
    $results.Add([pscustomobject]@{ Step = $Step; Result = $outcome; Detail = $Detail })
}

# ---- Step 1: Can we turn the name into an IP address? -----------------------
$dnsOk = $false
try {
    $addresses = [System.Net.Dns]::GetHostAddresses($ComputerName) | ForEach-Object { $_.IPAddressToString }
    $dnsOk = $true
    Add-Result -Step '1. Name lookup (DNS)' -Passed $true -Detail ($addresses -join ', ')
}
catch {
    Add-Result -Step '1. Name lookup (DNS)' -Passed $false -Detail $_.Exception.InnerException.Message
}

# ---- Step 2: Does the host answer ping? ------------------------------------------
# Many servers block ping on purpose, so a failure here is a clue, not proof of a problem.
$pingOk = $false
if ($dnsOk) {
    $pingOk = [bool](Test-Connection -ComputerName $ComputerName -Count 2 -Quiet -ErrorAction SilentlyContinue)
    $pingDetail = 'Host replied'
    if (-not $pingOk) { $pingDetail = 'No reply (may just be blocked by a firewall)' }
    Add-Result -Step '2. Ping (ICMP)' -Passed $pingOk -Detail $pingDetail
}

# ---- Step 3: Can we open each TCP port the application needs? ------------------
$closedPorts = @()
if ($dnsOk) {
    foreach ($p in $Port) {
        $client = [System.Net.Sockets.TcpClient]::new()
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        $open = $false
        $detail = ''
        try {
            $attempt = $client.ConnectAsync($ComputerName, $p)
            if ($attempt.Wait($TimeoutMs) -and $client.Connected) {
                $open = $true
                $detail = 'Connected in {0:N0} ms' -f $timer.Elapsed.TotalMilliseconds
            }
            else {
                $detail = "No answer within $TimeoutMs ms (likely filtered by a firewall)"
            }
        }
        catch {
            $message = $_.Exception.Message
            if ($_.Exception.InnerException) { $message = $_.Exception.InnerException.Message }
            $detail = "Refused or failed: $message"
        }
        finally {
            $client.Dispose()
        }

        if (-not $open) { $closedPorts += $p }
        Add-Result -Step "3. TCP port $p" -Passed $open -Detail $detail
    }
}

# ---- Report ------------------------------------------------------------------------
Write-Output ''
Write-Output "Connectivity check: $env:COMPUTERNAME -> $ComputerName  ($((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')))"
Write-Output ($results | Format-Table -AutoSize -Wrap | Out-String).TrimEnd()
Write-Output ''

$verdict = if (-not $dnsOk) {
    "The name '$ComputerName' doesn't resolve. Check the spelling, then the DNS record. Try the IP address directly to confirm."
}
elseif ($closedPorts.Count -eq 0) {
    'The network path is fine: every port connected. If the application still fails, look at the application itself: is its service running, are the credentials right, and what do its logs say?'
}
elseif ($pingOk) {
    "The host is up, but port(s) $($closedPorts -join ', ') didn't connect. Check that the service is running and listening on the target (netstat -ano | findstr :$($closedPorts[0])), then check Windows Firewall and antivirus rules on both machines."
}
else {
    "The host isn't answering ping or port(s) $($closedPorts -join ', '). Check that it's powered on and on the network, and whether a firewall between the two machines blocks the traffic."
}

Write-Output "Verdict: $verdict"
