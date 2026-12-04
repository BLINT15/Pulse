<#
.SYNOPSIS
  Control a running Pulse instance through its local named pipe.
.EXAMPLE
  .\scripts\pulsectl.ps1 status
  .\scripts\pulsectl.ps1 freeze-taskbar 8
  .\scripts\pulsectl.ps1 sensors
  .\scripts\pulsectl.ps1 flyout 0
  .\scripts\pulsectl.ps1 media
  .\scripts\pulsectl.ps1 media-flyout 1
  .\scripts\pulsectl.ps1 viz
  .\scripts\pulsectl.ps1 osd caps 1
.NOTES
  Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Command,
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)][string[]]$Arguments
)

$line = (@($Command) + @($Arguments | Where-Object { $_ })) -join ' '
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Pulse.Control', [System.IO.Pipes.PipeDirection]::InOut)
try {
    $pipe.Connect(3000)
    $writer = New-Object System.IO.StreamWriter($pipe, (New-Object System.Text.UTF8Encoding($false)))
    $writer.AutoFlush = $true
    $reader = New-Object System.IO.StreamReader($pipe, [System.Text.Encoding]::UTF8)
    $writer.WriteLine($line)
    while ($null -ne ($response = $reader.ReadLine())) {
        if ($response -eq '<END>') { break }
        $response
    }
}
catch [System.TimeoutException] {
    Write-Error 'Pulse is not running (pipe Pulse.Control not reachable).'
    exit 1
}
finally {
    $pipe.Dispose()
}
