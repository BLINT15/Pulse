<#
.SYNOPSIS
  Summarize Pulse's periodic "Perf:" log lines (written every 10 minutes) as a table, to check
  CPU use and look for memory or handle leaks over a long run.
.EXAMPLE
  .\scripts\perflog.ps1            # all log files
  .\scripts\perflog.ps1 -Last 2    # only the two newest log files
.NOTES
  Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
#>
param([int]$Last = 0)

$dir = Join-Path $env:LOCALAPPDATA 'Pulse\logs'
$files = Get-ChildItem $dir -Filter 'pulse-*.log' | Sort-Object Name
if ($Last -gt 0) { $files = $files | Select-Object -Last $Last }

$rows = foreach ($file in $files) {
    foreach ($line in (Get-Content $file.FullName -Encoding UTF8)) {
        if ($line -notmatch 'Perf( at exit)?: ') { continue }
        $time = $line.Substring(0, 19)
        $field = @{}
        foreach ($m in [regex]::Matches($line, '(\w+(?:/\w+)*)=([^\s]+)')) { $field[$m.Groups[1].Value] = $m.Groups[2].Value }
        [pscustomobject]@{
            Time      = $time
            Uptime    = $field['uptime']
            AvgCpu    = $field['avgCpu']
            LastCpu   = $field['sinceLast']
            WorkingMB = [int]$field['workingSet']
            PrivateMB = [int]$field['private']
            HeapMB    = [int]$field['managedHeap']
            Threads   = [int]$field['threads']
            Handles   = [int]$field['handles']
        }
    }
}

if (-not $rows) { Write-Output "No Perf lines found in $dir (Pulse writes one every 10 minutes)."; exit 0 }
$rows | Format-Table -AutoSize

$first = $rows | Select-Object -First 1
$lastRow = $rows | Select-Object -Last 1
Write-Output ("Change first -> last: private {0:+#;-#;0} MB, heap {1:+#;-#;0} MB, handles {2:+#;-#;0}, threads {3:+#;-#;0}" -f `
    ($lastRow.PrivateMB - $first.PrivateMB), ($lastRow.HeapMB - $first.HeapMB), ($lastRow.Handles - $first.Handles), ($lastRow.Threads - $first.Threads))
