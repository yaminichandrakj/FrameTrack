# Runs real FrameTrack updates on this machine: installs, replaces and restarts the app.
# Meant for the GitHub Actions runner only (it installs to Program Files and stops FrameTrack).
param([Parameter(Mandatory)][ValidateSet('in-app', 'notice', 'damaged', 'locked', 'from-released')][string]$Scenario)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only run this on GitHub Actions: it installs and removes FrameTrack.' }

$work = "$PWD\update-test"; $logs = "$work\logs"
New-Item -ItemType Directory -Force $logs | Out-Null
$app = "$env:ProgramFiles\FrameTrack"; $exe = "$app\FrameTrack.exe"
$data = "$env:APPDATA\FrameTrack"
$new = ([xml](Get-Content FrameTrack/FrameTrack.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$newSetup = (Get-Item "dist\FrameTrack-Setup-$new.exe").FullName

function Installed { (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*' }
function Running { @(Get-Process FrameTrack -ErrorAction SilentlyContinue) }
function Wait-Until($what, $seconds, [scriptblock]$test) {
  $end = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $end) { if (& $test) { Write-Host "  ok: $what"; return }; Start-Sleep -Milliseconds 500 }
  throw "FAILED: $what"
}
function Save-Logs($name) {
  Copy-Item "$data\frametrack.log" "$logs\$name-app.log" -ErrorAction SilentlyContinue
  Copy-Item "$data\update-install.log" "$logs\$name-setup.log" -ErrorAction SilentlyContinue
}
function Reset-App {
  Running | Stop-Process -Force
  Start-Sleep 2
  if (Test-Path "$app\unins000.exe") { Start-Process "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait }
  Start-Sleep 3
  Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
function Install($setup) {
  $p = Start-Process $setup '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=""' -PassThru
  if (-not $p.WaitForExit(300000)) { throw "Installing $setup hung" }
  if ($p.ExitCode -ne 0) { throw "Installing $setup failed: $($p.ExitCode)" }
}
function Log-Has($text) { (Test-Path "$data\frametrack.log") -and (Select-String -Path "$data\frametrack.log" -SimpleMatch $text -Quiet) }

$oldSetup = "$PWD\old-setup\FrameTrack-Setup-0.0.1.exe"

New-Item -ItemType Directory -Force "$work\feed" | Out-Null
Copy-Item $newSetup "$work\feed"
$server = Start-Process python "-m http.server 8765 --bind 127.0.0.1 --directory `"$work\feed`"" -PassThru -WindowStyle Hidden
function Write-Feed($sha) {
  @{ tag_name = "v$new"; html_url = 'https://github.com/yaminichandrakj/FrameTrack/releases'; body = ''; assets = @(@{
      name = "FrameTrack-Setup-$new.exe"; state = 'uploaded'; size = (Get-Item $newSetup).Length; digest = "sha256:$sha"
      browser_download_url = "http://127.0.0.1:8765/FrameTrack-Setup-$new.exe" }) } |
    ConvertTo-Json -Depth 5 | Set-Content "$work\feed\latest.json" -Encoding utf8
}
$sha = (Get-FileHash $newSetup).Hash
$env:FRAMETRACK_TEST_FEED = 'http://127.0.0.1:8765/latest.json'

try {
  if ($Scenario -eq 'in-app') {
  Write-Host 'Update from inside the app'
  Reset-App; Install $oldSetup; Write-Feed $sha
  # A setting changed in the app after installing must survive the update.
  New-Item -ItemType Directory -Force $data | Out-Null
  '{ "SettingsVersion": 3, "StartWithWindows": true, "Scale": 1.35 }' | Set-Content "$data\settings.json"
  Start-Process $exe
  Wait-Until "version $new installed" 120 { (Installed) -eq $new }
  Wait-Until 'new version reports the update' 60 { Log-Has "Updated to $new" }
  Wait-Until 'exactly one copy running' 30 { (Running).Count -eq 1 }
  if (-not (Log-Has 'Closing for an update')) { throw 'FAILED: the old version was killed instead of closing itself' }
  $s = Get-Content "$data\settings.json" -Raw | ConvertFrom-Json
  if (-not $s.StartWithWindows -or $s.Scale -ne 1.35) { throw 'FAILED: settings changed during the update' }
  schtasks /Query /TN FrameTrack | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'FAILED: Start with Windows was lost' }
  Write-Host '  ok: settings and Start with Windows kept'
  $id = (Running)[0].Id; Start-Sleep 25
  if ((Running).Count -ne 1 -or (Running)[0].Id -ne $id) { throw 'FAILED: the new version did not stay open' }
  Write-Host '  ok: new version still running after its temporary files were cleaned up'
  if (Test-Path "$env:TEMP\FrameTrack-update") { throw 'FAILED: downloaded installer left behind' }
  Save-Logs '1-in-app'
  }

  if ($Scenario -eq 'notice') {
  Write-Host 'Nobody asks: FrameTrack finds the update itself, shows the card, and its button works'
  $env:FRAMETRACK_TEST_NOTICE = '1'
  Reset-App; Install $oldSetup; Write-Feed $sha
  Start-Process $exe
  Wait-Until 'the card appears by itself' 45 { Log-Has "Update notice shown: $new" }
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
  $by = { param($n) New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $n) }
  $card = $null
  Wait-Until 'the card is on screen' 20 { $script:card = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', (& $by 'FrameTrack update')); $null -ne $script:card }
  Start-Sleep 1
  $r = [System.Windows.Forms.SystemInformation]::VirtualScreen
  $bmp = New-Object System.Drawing.Bitmap $r.Width, $r.Height
  [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($r.Location, [System.Drawing.Point]::Empty, $r.Size); $bmp.Save("$logs\notice.png")
  $b = $script:card.Current.BoundingRectangle; Write-Host "  card at $b on $r"
  if ($b.Right -gt $r.Right -or $b.Bottom -gt $r.Bottom -or $b.Left -lt $r.Left) { throw 'FAILED: the card is partly off the screen' }
  Start-Sleep 70
  if ($null -eq [System.Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', (& $by 'FrameTrack update'))) { throw 'FAILED: the card went away by itself' }
  Write-Host '  ok: it is still there after a minute'
  $button = $script:card.FindFirst('Descendants', (& $by 'Update now'))
  $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  Wait-Until "version $new installed" 120 { (Installed) -eq $new }
  Wait-Until 'new version reports the update' 60 { Log-Has "Updated to $new" }
  Save-Logs '5-notice'
  }

  if ($Scenario -eq 'damaged') {
  Write-Host 'Damaged download'
  Reset-App; Install $oldSetup; Write-Feed ('0' * 64)
  Start-Process $exe
  Wait-Until 'damaged download refused' 60 { Log-Has "doesn't match the release's checksum" }
  if ((Installed) -ne '0.0.1' -or (Running).Count -ne 1) { throw 'FAILED: the old version should still be running' }
  Write-Host '  ok: old version still running'
  Save-Logs '2-damaged'
  }

  if ($Scenario -eq 'locked') {
  Write-Host 'A file that cannot be replaced'
  Reset-App; Install $oldSetup; Write-Feed $sha
  $lock = [IO.File]::Open("$app\PresentMon.exe", 'Open', 'Read', 'Read')
  try {
    Start-Process $exe
    Wait-Until 'old version closed for the update' 60 { Log-Has 'Closing for an update' }
    Wait-Until 'old version came back and says so' 90 { Log-Has "didn't install" }
    if ((Installed) -ne '0.0.1' -or (Running).Count -ne 1) { throw 'FAILED: the old version should be running again' }
    Write-Host '  ok: old version restarted, nothing half-installed'
  } finally { $lock.Dispose() }
  Save-Logs '3-locked'
  }

  if ($Scenario -eq 'from-released') {
  Write-Host 'Update from the released 0.3.3, the way its updater does it'
  Remove-Item Env:FRAMETRACK_TEST_FEED
  Reset-App
  Invoke-WebRequest 'https://github.com/yaminichandrakj/FrameTrack/releases/download/v0.3.3/FrameTrack-Setup-0.3.3.exe' -OutFile "$work\0.3.3.exe"
  Install "$work\0.3.3.exe"
  Start-Process $exe
  Wait-Until '0.3.3 running with PresentMon' 60 { Log-Has 'PresentMon started' }
  Start-Process $newSetup '/SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP'
  Wait-Until "version $new installed" 120 { (Installed) -eq $new }
  Wait-Until 'new version running' 60 { (Running).Count -eq 1 }
  Start-Sleep 10
  if ((Running).Count -ne 1) { throw 'FAILED: the new version did not stay open' }
  Write-Host '  ok: still running'
  Save-Logs '4-from-0.3.3'
  }
  Write-Host "Update test '$Scenario' passed."
}
catch { Save-Logs 'failed'; Get-Content "$data\frametrack.log" -Tail 30 -ErrorAction SilentlyContinue; Get-Content "$data\update-install.log" -Tail 40 -ErrorAction SilentlyContinue; throw }
finally { Stop-Process $server -Force -ErrorAction SilentlyContinue; Running | Stop-Process -Force }
