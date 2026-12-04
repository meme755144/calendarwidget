# End-to-end test of "CalendarWidget.exe --add-local-event" with the real exe (not part of run-all: it starts the GUI).
# Usage:  ./tests/cli-e2e.ps1            (needs a built bin\Release\net48\CalendarWidget.exe)
# It copies the exe to a temp folder and uses an isolated data folder (CALENDARWIDGET_DATA), so it never touches your real calendar.
# This file is ASCII only on purpose: Windows PowerShell 5.1 reads UTF-8 scripts without a BOM as ANSI and garbles Chinese text.
param([string]$Repo = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'   # a script error must fail the run, never be skipped silently

$work = Join-Path $env:TEMP 'calendarwidget-cli-e2e'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null
$src = Join-Path $Repo 'bin\Release\net48'
Copy-Item "$src\CalendarWidget.exe*" $work
$exe = Join-Path $work 'CalendarWidget.exe'
$data = Join-Path $work 'data'
New-Item -ItemType Directory $data | Out-Null
$env:CALENDARWIDGET_DATA = $data

$fails = 0
function Check($name, $ok, $detail = '') {
  if ($ok) { "PASS $name" } else { "FAIL $name  -> $detail"; $script:fails++ }
}
# A GUI exe: PowerShell only waits for it (and only sets $LASTEXITCODE) when its output is piped.
function Add-Event([string[]]$a) {
  $out = (& $exe --add-local-event @a | Out-String).Trim()
  [pscustomobject]@{ Code = $LASTEXITCODE; Out = $out; Json = $(try { $out | ConvertFrom-Json } catch { $null }) }
}
function Count-Widgets { @(Get-Process CalendarWidget -ErrorAction SilentlyContinue | ? { $_.Path -like "$work*" }).Count }
function Saved-Lines { if (Test-Path "$data\local-events.txt") { @(Get-Content "$data\local-events.txt" -Encoding UTF8) } else { @() } }

try {
$title = -join ([char[]](0x6E2C,0x8A66,0x4E2D,0x6587,0xFF08,0x6392,0x7A0B,0xFF09))   # Chinese title built from code points
$today = Get-Date -Format 'yyyy-MM-dd'

# --- A. no widget running: the command writes the data file directly
$r = Add-Event @('--date', '2026-12-10', '--start', '14:00', '--end', '15:00', '--title', $title)
Check 'A: exit code 0, ok, via=file' ($r.Code -eq 0 -and $r.Json.ok -eq $true -and $r.Json.via -eq 'file' -and $r.Json.id.Length -gt 0) $r.Out
Check 'A: output is ASCII' (($r.Out.ToCharArray() | ? { [int]$_ -gt 126 }).Count -eq 0)
$lines = @(Saved-Lines)
Check 'A: one line saved with the same Chinese title' ($lines.Count -eq 1 -and $lines[0].Split("`t")[6] -eq $title -and $lines[0].Split("`t")[0] -eq $r.Json.id) ($lines -join '|')
Check 'A: no process left behind' ((Count-Widgets) -eq 0)

# --- B. widget running: the command hands the request to it (no second widget)
$widget = Start-Process $exe -PassThru
Start-Sleep 5
$r = Add-Event @('--date', $today, '--all-day', '--title', $title)
Check 'B: via=widget' ($r.Code -eq 0 -and $r.Json.ok -eq $true -and $r.Json.via -eq 'widget') $r.Out
$r2 = Add-Event @('--date', $today, '--end-date', (Get-Date).AddDays(2).ToString('yyyy-MM-dd'), '--start', '22:00', '--end', '06:00', '--title', 'overnight')
Check 'B: a multi-day timed event is accepted' ($r2.Code -eq 0 -and $r2.Json.via -eq 'widget') $r2.Out
Start-Sleep 1
Check 'B: still exactly one widget process' ((Count-Widgets) -eq 1) (Count-Widgets)
$lines = @(Saved-Lines)
Check 'B: the widget saved both events (3 lines in total) with the Chinese title intact' ($lines.Count -eq 3 -and $lines[1].Split("`t")[6] -eq $title) ($lines -join '|')

# --- C. bad input: exit code 1, ok=false, nothing added
$bad = @(
  ,@('--date', '2026-13-40', '--all-day', '--title', 'x')
  ,@('--date', $today, '--start', '15:00', '--end', '14:00', '--title', 'x')
  ,@('--date', $today, '--all-day')
  ,@('--date', $today, '--title', 'x')
  ,@('--date', $today, '--all-day', '--title', 'x', '--bogus', '1')
  ,@('--date', $today, '--end-date', '2030-01-01', '--all-day', '--title', 'x')
)
$allBad = $true
foreach ($case in $bad) {
  $r = Add-Event $case
  if (-not ($r.Code -eq 1 -and $r.Json.ok -eq $false -and $r.Json.error.Length -gt 0)) { $allBad = $false; "   unexpected: $($case -join ' ') => $($r.Code) $($r.Out)" }
}
Check "C: $($bad.Count) bad requests all fail with exit code 1 and an error message" $allBad
Check 'C: nothing was added by the bad requests' ((Saved-Lines).Count -eq 3)

}
catch {
  "FAIL script error: $($_.Exception.Message)"
  $fails++
}
finally {
  Get-Process CalendarWidget -ErrorAction SilentlyContinue | ? { $_.Path -like "$work*" } | Stop-Process -Force
  Remove-Item Env:CALENDARWIDGET_DATA -ErrorAction SilentlyContinue
}
"----"
if ($fails -eq 0) { 'ALL OK'; exit 0 } else { "$fails FAILED"; exit 1 }
