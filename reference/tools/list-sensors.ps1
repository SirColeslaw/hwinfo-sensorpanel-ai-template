# Lists the sensors HWiNFO currently serves via its REST API: group > reading path = value.
# Read-only. Drive serial numbers are redacted, so the output can be pasted into an AI chat.
#   .\list-sensors.ps1                    all groups
#   .\list-sensors.ps1 -Match '^dGPU'     only groups matching a regex
# Shows only values that are active in the API filter. Keep this file ASCII (PowerShell 5.1).
param([string]$Match = '.', [string]$Server = '127.0.0.1:8080')
$ErrorActionPreference = 'Stop'

function Hide-Serial([string]$name) {
  if ($name -match '^(Drive|S\.M\.A\.R\.T\.): ') { return ($name -replace ' \([^()]*\)(?=( \[[^\]]*\])?$)', ' (REDACTED)') }
  return $name
}
function Show-Node($node, [string]$path) {
  if ($node.PSObject.Properties.Name -contains 'Value') { '  {0} = {1}' -f $path, $node.Value; return }
  foreach ($p in $node.PSObject.Properties) {
    if ($p.Value -isnot [System.Management.Automation.PSCustomObject]) { continue }
    # numeric keys are the reading type (1 = temperature, 5 = power, ...), not part of the name
    if ($p.Name -match '^\d+$') { $next = $path } elseif ($path) { $next = "$path > $($p.Name)" } else { $next = $p.Name }
    Show-Node $p.Value $next
  }
}

try { $raw = (Invoke-WebRequest "http://$Server/api/sensors/read" -UseBasicParsing -TimeoutSec 10).Content }
catch { Write-Error "HWiNFO REST API not reachable at $Server. Start it: HWiNFO > Sensors > Remote Center > API > Start. ($($_.Exception.Message))" }
foreach ($g in ($raw | ConvertFrom-Json).PSObject.Properties) {
  if ($g.Value -isnot [System.Management.Automation.PSCustomObject] -or $g.Name -notmatch $Match) { continue }
  ''; Hide-Serial $g.Name
  Show-Node $g.Value ''
}
