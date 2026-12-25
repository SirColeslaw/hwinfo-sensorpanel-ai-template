# Baut den HWiNFO-REST-Filter (.flt) aus der SDB: nur die Werte, die das SensorPanel braucht, sind "monitoring".
# Aufruf:  .\build-filter.ps1            -> schreibt panel.flt.json (Vorschau)
#          .\build-filter.ps1 -Apply     -> schickt den Filter zusaetzlich an HWiNFO
param([switch]$Apply, [string]$Server = '127.0.0.1:8080')
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# Whitelist: Gruppen-Regex -> Liste exakter Messwertnamen (Unterwerte erben)
$want = [ordered]@{
  '^System: '                       = @('Physical Memory Used','Physical Memory Available','Physical Memory Load')
  '^CPU \[#0\]: [^:]+$'            = @('Core Usage','Total CPU Usage','Core Clocks')
  '^CPU \[#0\]: .*: Enhanced$'      = @('CPU (Tctl/Tdie)','CPU Package Power','CPU VDDCR_SOC Voltage (SVI3 TFN)',
                                        'CPU CCD1 (Tdie)','CPU CCD2 (Tdie)','CPU PPT Limit','CPU TDC Limit','CPU EDC Limit',
                                        'Thermal Throttling (HTC)','DRAM Read Bandwidth','DRAM Write Bandwidth')
  '^dGPU \[#0\]: '                  = @('GPU Temperature','GPU Memory Junction Temperature','GPU Clock','GPU Power',
                                        'GPU Core Load','GPU Video Engine Load','GPU Memory Usage',
                                        'GPU Memory Allocated','GPU Memory Available',
                                        'GPU Hot Spot Temperature','GPU Memory Clock','Total GPU Power [% of TDP]',
                                        'GPU Performance Limiters')
  '^Drive: '                        = @('Read Rate','Write Rate')
  '^(Network|Netzwerk): '           = @('Current DL rate','Current UP rate')
  '^Aqua Computer D5 Next$'         = @('Water Temperature','Pump')   # Flow entfernt: Sensor haengt am Octo
  '^Aqua Computer Octo$'            = @('Temperature 3','Temperature 4','Soft. Temperature 2','Fan 2','Fan 3','Fan 4','Flow')
  '^Aqua Computer AMPINEL$'         = @('Connector Currents','Connector Power','Total Power','Connector In Temperature',
                                        'Connector Out Temperature','HotSpot Temperature','Alarm Level')
  # PresentMon in HWiNFO aus (Settings > Safety > PresentMon Support, INI PresentMon=0) - FPS kommen aus der eigenen Messung im Hilfsdienst.
  # Bei Rueckkehr zu HWiNFO-PresentMon wieder einkommentieren:
  # '^PresentMon$'                  = @('Framerate Displayed (avg)','Framerate Displayed (1% low)','Framerate Displayed (0.1% low)')
}

function Test-Flags($n) { $n -is [psobject] -and ($n.PSObject.Properties.Name -contains 'monitoring' -or $n.PSObject.Properties.Name -contains 'hide') }

$script:on = 0; $script:off = 0
function Build($node, [bool]$keep) {
  $out = [ordered]@{}
  foreach ($p in $node.PSObject.Properties) {
    $v = $p.Value
    if ($v -isnot [psobject]) { continue }
    $o = [ordered]@{}
    if (Test-Flags $v) {
      $o.hide = 0; $o.logging = 0
      if ($keep) { $o.monitoring = 1; $script:on++ } else { $o.monitoring = 0; $script:off++ }
    }
    foreach ($kv in (Build $v $keep).GetEnumerator()) { $o[$kv.Key] = $kv.Value }
    $out[$p.Name] = $o
  }
  return $out
}

$sdb = (Invoke-WebRequest "http://$Server/api/sensors/sdb" -UseBasicParsing).Content | ConvertFrom-Json
$flt = [ordered]@{ Version = 1 }
$found = @{}
foreach ($g in $sdb.PSObject.Properties) {
  if ($g.Value -isnot [psobject]) { continue }
  $list = $null; $pat = $null
  foreach ($k in $want.Keys) { if ($g.Name -match $k) { $list = $want[$k]; $pat = $k; break } }
  $go = [ordered]@{}
  if (Test-Flags $g.Value) { $go.hide = 0; $go.logging = 0; $go.monitoring = [int]($null -ne $list) }
  foreach ($r in $g.Value.PSObject.Properties) {
    if ($r.Value -isnot [psobject]) { continue }
    $keep = [bool]($list -and ($list -contains $r.Name))
    if ($keep) { $found["$pat|$($r.Name)"] = 1 }
    $wrap = New-Object psobject; $wrap | Add-Member -NotePropertyName $r.Name -NotePropertyValue $r.Value
    foreach ($kv in (Build $wrap $keep).GetEnumerator()) { $go[$kv.Key] = $kv.Value }
  }
  $flt[$g.Name] = $go
}

# Kontrolle: jede Whitelist-Zeile muss mindestens einmal getroffen worden sein
$missing = foreach ($k in $want.Keys) { foreach ($n in $want[$k]) { if (-not $found.ContainsKey("$k|$n")) { "$k -> $n" } } }
$json = $flt | ConvertTo-Json -Depth 30 -Compress
[IO.File]::WriteAllText((Join-Path $here 'panel.flt.json'), $json, [Text.UTF8Encoding]::new($false))
"Messwerte an: $script:on   aus: $script:off"
if ($missing) { "NICHT GEFUNDEN:"; $missing } else { "Alle Whitelist-Eintraege gefunden." }

if ($Apply) {
  $res = Invoke-WebRequest "http://$Server/api/sensors/filter/apply" -Method Post -ContentType 'text/plain' -Body ([Text.Encoding]::UTF8.GetBytes($json)) -UseBasicParsing
  "Apply: $($res.StatusCode) $($res.Content)"
}
