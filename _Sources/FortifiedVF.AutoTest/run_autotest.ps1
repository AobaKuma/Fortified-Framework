<#
  Runs the in-game test of the BVR air defense x Vehicle Framework compatibility (FortifiedVF).

  Builds FortifiedVF and the harness (into <RimWorld>\Mods\_FFFVF_AutoTest), then starts RimWorld with its own
  save-data folder (_Sources\FortifiedVF.AutoTest\bin\run) so your real mod list, saves and settings are not
  touched. The game starts a quick test colony by itself, runs the checks, writes the report and quits.

  Report: _Sources\FortifiedVF.AutoTest\bin\run\FFFVF_AutoTest_Report.txt
  Usage:  powershell -ExecutionPolicy Bypass -File _Sources\FortifiedVF.AutoTest\run_autotest.ps1 [-Seed abc] [-TimeoutMinutes 15]
          [-WithDmse]                              (DMS core + Expedition: NPC settlement air defense, for the engagement checks)
          [-WithoutDlc ideology,anomaly,odyssey]   (leaves those DLCs out)
          [-ExtraMods some.package.id,other.id]    (more mods, loaded after Vehicle Framework)
#>
param(
    [string]$Seed = "fffvfautotest",
    [int]$TimeoutMinutes = 15,
    [switch]$WithDmse,
    [string[]]$WithoutDlc = @(),
    [string[]]$ExtraMods = @()
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$game = (Resolve-Path (Join-Path $here '..\..\..\..')).Path
$exe = Join-Path $game 'RimWorld.exe'
$data = Join-Path $here 'bin\run'
$report = Join-Path $data 'FFFVF_AutoTest_Report.txt'
$userConfig = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config'

if (Get-Process -Name RimWorld -ErrorAction SilentlyContinue) {
    throw 'RimWorld is running. Close it first: the game locks the mod assemblies.'
}

Write-Host 'Building FortifiedVF...'
dotnet build (Join-Path $here '..\FortifiedVF\FortifiedVF.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'FortifiedVF build failed.' }
Write-Host 'Building the harness...'
dotnet build (Join-Path $here 'FortifiedVF_AutoTest.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Harness build failed.' }

# A fresh profile each run, keeping only the shader and texture caches between runs.
New-Item -ItemType Directory -Force (Join-Path $data 'Config') | Out-Null
foreach ($stale in @('Saves', 'Config\ModsConfig.xml', 'FFFVF_AutoTest_Report.txt')) {
    $path = Join-Path $data $stale
    if (Test-Path $path) { Remove-Item -Recurse -Force $path }
}
$prefs = Join-Path $userConfig 'Prefs.xml'
if (Test-Path $prefs) { Copy-Item $prefs (Join-Path $data 'Config\Prefs.xml') -Force }

$version = '1.7'
$userMods = Join-Path $userConfig 'ModsConfig.xml'
if (Test-Path $userMods) { $version = ([xml](Get-Content -Raw -Encoding UTF8 $userMods)).ModsConfigData.version }

$mods = @(
    'brrainz.harmony',
    'ludeon.rimworld', 'ludeon.rimworld.royalty', 'ludeon.rimworld.ideology', 'ludeon.rimworld.biotech',
    'ludeon.rimworld.anomaly', 'ludeon.rimworld.odyssey'
)
# Through -File a comma list arrives as one string.
$leaveOut = @($WithoutDlc | ForEach-Object { $_ -split ',' } | ForEach-Object { 'ludeon.rimworld.' + $_.Trim().ToLowerInvariant() })
$mods = @($mods | Where-Object { $leaveOut -notcontains $_ })
$mods += 'aoba.framework'
# FortifiedVF and the harness are built against the workshop copy of Vehicle Framework. When a local copy with the
# same packageId sits in Mods (a source checkout, often without built assemblies), the game loads that one under the
# plain id and renames the workshop copy to <id>_steam, so pick the workshop copy by that name.
$localVf = @(Get-ChildItem (Join-Path $game 'Mods') -Directory | Where-Object {
    $about = Join-Path $_.FullName 'About\About.xml'
    (Test-Path $about) -and ([xml](Get-Content -Raw -Encoding UTF8 $about)).ModMetaData.packageId -eq 'SmashPhil.VehicleFramework'
})
if ($localVf.Count -gt 0) {
    Write-Host "Local Vehicle Framework copy found ($($localVf[0].FullName)); using the workshop copy instead."
    $mods += 'smashphil.vehicleframework_steam'
} else {
    $mods += 'smashphil.vehicleframework'
}
if ($WithDmse) { $mods += @('aoba.deadmanswitch.core', 'aoba.deadmanswitch.expedition') }
$mods += @($ExtraMods | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
$mods += 'aoba.framework.vfautotest'
$dlcs = @('ludeon.rimworld.royalty', 'ludeon.rimworld.ideology', 'ludeon.rimworld.biotech', 'ludeon.rimworld.anomaly', 'ludeon.rimworld.odyssey')

$xml = @('<?xml version="1.0" encoding="utf-8"?>', '<ModsConfigData>', "  <version>$version</version>", '  <activeMods>')
$xml += $mods | ForEach-Object { "    <li>$_</li>" }
$xml += @('  </activeMods>', '  <knownExpansions>')
$xml += $dlcs | ForEach-Object { "    <li>$_</li>" }
$xml += @('  </knownExpansions>', '</ModsConfigData>')
[IO.File]::WriteAllLines((Join-Path $data 'Config\ModsConfig.xml'), $xml, (New-Object Text.UTF8Encoding($false)))

Write-Host "Starting RimWorld (timeout $TimeoutMinutes min)..."
$arguments = @('-quicktest', '-fffvfautotest', "-savedatafolder=$data", "-fffvfreport=$report", "-fffvfseed=$Seed", "-fffvftimeout=$TimeoutMinutes")
$process = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList $arguments -PassThru
if (-not $process.WaitForExit(($TimeoutMinutes + 2) * 60 * 1000)) {
    Write-Warning 'RimWorld did not quit in time; stopping it.'
    Stop-Process -Id $process.Id -Force
}
Write-Host "RimWorld exited with code $($process.ExitCode)."

if (Test-Path $report) {
    Get-Content -Encoding UTF8 $report
} else {
    Write-Warning "No report was written ($report)."
}
