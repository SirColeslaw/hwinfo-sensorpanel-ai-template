# fps-ignore.ps1 - pflegt die FPS-Ignorierliste des SensorPanels (fps-ignore.txt)
#
#   fps-ignore.ps1                 sperrt den Prozess, den das Panel gerade misst (Stream-Deck-Taste)
#   fps-ignore.ps1 -Undo           nimmt die zuletzt per Taste/Skript gesperrte Zeile zurueck (mehrfach = weiter zurueck)
#   fps-ignore.ps1 -Add name.exe   sperrt gezielt
#   fps-ignore.ps1 -Remove name.exe  gibt gezielt frei (auch fest eingetragene Zeilen)
#   fps-ignore.ps1 -List           zeigt die Liste
#
# Der Hilfsdienst uebernimmt Aenderungen nach spaetestens 5 s, ohne Neustart.
# Rueckmeldung als Windows-Benachrichtigung, Protokoll in logs\fps-ignore.log.
# Hinweis: Datei bewusst nur ASCII (Windows PowerShell 5.1 liest Skripte ohne BOM als ANSI).
[CmdletBinding(DefaultParameterSetName = 'Current')]
param(
  [Parameter(ParameterSetName = 'Undo')]   [switch]$Undo,
  [Parameter(ParameterSetName = 'Add')]    [string]$Add,
  [Parameter(ParameterSetName = 'Remove')] [string]$Remove,
  [Parameter(ParameterSetName = 'List')]   [switch]$List,
  [string]$Api = 'http://127.0.0.1:8090/api/panel',
  [switch]$NoToast
)
$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$file    = Join-Path $root 'fps-ignore.txt'
$logFile = Join-Path $root 'logs\fps-ignore.log'
$marker  = '# --- per Taste hinzugefuegt ---'
$tagRx   = '#\s*per (Taste|Skript) '
$ue = [char]0xFC; $ae = [char]0xE4

function Write-Log([string]$msg) {
  $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $msg
  try { Add-Content -Path $logFile -Value $line -Encoding UTF8 } catch { }
}

function Show-Toast([string]$title, [string]$text) {
  Write-Host "$title - $text"
  if ($NoToast) { return }
  try {
    [void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
    [void][Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
    $esc = { param($s) [Security.SecurityElement]::Escape($s) }
    $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
    $xml.LoadXml("<toast duration='short'><visual><binding template='ToastGeneric'><text>$(& $esc $title)</text><text>$(& $esc $text)</text></binding></visual><audio silent='true'/></toast>")
    $app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
    [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show([Windows.UI.Notifications.ToastNotification]::new($xml))
  } catch { Write-Log "Benachrichtigung fehlgeschlagen: $($_.Exception.Message)" }
}

function Read-Lines {
  if (-not (Test-Path $file)) {
    @('# FPS-Ignorierliste fuer das SensorPanel (PC1) - siehe tools\fps-ignore.ps1', '', $marker) |
      Set-Content -Path $file -Encoding ASCII
  }
  $l = New-Object 'System.Collections.Generic.List[string]'
  foreach ($x in @(Get-Content -Path $file -Encoding UTF8)) { $l.Add([string]$x) }
  return ,$l      # Komma: Liste nicht in ein festes Array auspacken
}
function Save-Lines($lines) {
  $tmp = "$file.tmp"
  [IO.File]::WriteAllLines($tmp, [string[]]$lines, (New-Object Text.UTF8Encoding($false)))
  Move-Item -Path $tmp -Destination $file -Force     # in einem Rutsch ersetzen, Hilfsdienst liest nie halbe Datei
}
function Get-Name([string]$line) { ($line -replace '#.*$', '').Trim() }
function Find-Entry($lines, [string]$name) {
  for ($i = 0; $i -lt $lines.Count; $i++) { if ((Get-Name $lines[$i]) -ieq $name) { return $i } }
  return -1
}
function Add-Entry([string]$name, [string]$how) {
  $name = $name.Trim()
  if ($name -notmatch '^[^\\/:*?"<>|#]+$') { Show-Toast 'FPS-Ignorierliste' "Ung${ue}ltiger Name: '$name'"; return }
  $lines = Read-Lines
  if ((Find-Entry $lines $name) -ge 0) { Show-Toast 'FPS-Ignorierliste' "$name steht schon auf der Liste."; return }
  if (-not ($lines -contains $marker)) { $lines.Add(''); $lines.Add($marker) }
  $lines.Add(('{0,-30} # per {1} {2:dd.MM.yyyy HH:mm}' -f $name, $how, (Get-Date)))
  Save-Lines $lines
  Write-Log "gesperrt: $name ($how)"
  Show-Toast "FPS: $name ignoriert" "R${ue}ckg${ae}ngig mit der Undo-Taste."
}

switch ($PSCmdlet.ParameterSetName) {
  'Current' {
    try { $j = Invoke-RestMethod -Uri $Api -TimeoutSec 5 }
    catch { Show-Toast 'FPS-Ignorierliste' "Hilfsdienst nicht erreichbar ($Api)."; Write-Log "API nicht erreichbar: $($_.Exception.Message)"; exit 1 }
    $proc = $j.fps.proc
    if (-not $j.fps -or [string]::IsNullOrWhiteSpace($proc)) { Show-Toast 'FPS-Ignorierliste' 'Gerade wird nichts gemessen - nichts gesperrt.'; exit 0 }
    if ($j.fps.src -ne 'pm') { Write-Log "Hinweis: Quelle $($j.fps.src)" }
    Add-Entry $proc 'Taste'
  }
  'Add' { Add-Entry $Add 'Skript' }
  'Undo' {
    $lines = Read-Lines
    $idx = -1
    for ($i = $lines.Count - 1; $i -ge 0; $i--) { if ($lines[$i] -match $tagRx -and (Get-Name $lines[$i])) { $idx = $i; break } }
    if ($idx -lt 0) { Show-Toast 'FPS-Ignorierliste' "Nichts zum Zur${ue}cknehmen - nur fest eingetragene Zeilen vorhanden."; exit 0 }
    $name = Get-Name $lines[$idx]
    $lines.RemoveAt($idx)
    Save-Lines $lines
    Write-Log "zurueckgenommen: $name"
    Show-Toast "FPS: $name wieder freigegeben" 'Wird ab sofort wieder gemessen.'
  }
  'Remove' {
    $lines = Read-Lines
    $idx = Find-Entry $lines $Remove.Trim()
    if ($idx -lt 0) { Show-Toast 'FPS-Ignorierliste' "$Remove steht nicht auf der Liste."; exit 0 }
    $lines.RemoveAt($idx)
    Save-Lines $lines
    Write-Log "entfernt: $Remove"
    Show-Toast "FPS: $Remove wieder freigegeben" 'Wird ab sofort wieder gemessen.'
  }
  'List' {
    $lines = Read-Lines
    $fixed = $true
    foreach ($l in $lines) {
      if ($l -eq $marker) { $fixed = $false; continue }
      $n = Get-Name $l
      if ($n) { '{0,-8} {1}' -f ($(if ($l -match $tagRx) { $Matches[1] } elseif ($fixed) { 'fest' } else { 'Hand' })), $l.Trim() }
    }
  }
}
