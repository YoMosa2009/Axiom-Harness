# Updates the published version to a finished new one, as installed copies do, and compares every file. Only for a
# throw-away Windows such as GitHub's: it installs, updates and removes the real program under this account.
# Kind: full (ZIP), delta (small package), setup (new installer over the old one), installed (small package in an installed copy).
param([string]$Kind, [string]$Old, [string]$New, [string]$From, [string]$To)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Not on this computer.' }
$work = Join-Path $env:RUNNER_TEMP "update-$Kind"; $out = Join-Path $env:RUNNER_TEMP 'results'
New-Item -ItemType Directory -Force $work, $out | Out-Null
$report = Join-Path $out 'report.txt'; $failed = 0
function Write-Check([string]$Name, [bool]$Good, [string]$More = '') {
    if (-not $Good) { $script:failed++ }
    $line = ('PASS', 'FAIL')[[int](-not $Good)] + " $Kind/$Name $More"; Write-Host $line; Add-Content $report $line -Encoding utf8
}
function Wait-Quiet([string]$Root) {
    $end = (Get-Date).AddMinutes(9); $quiet = 0
    while ((Get-Date) -lt $end -and $quiet -lt 6) {
        Start-Sleep 3
        $mine = @(Get-Process | Where-Object { $_.Path -and ($_.Path.StartsWith($Root, 'OrdinalIgnoreCase') -or $_.Path.StartsWith($env:AXIOM_UPDATE_DIR, 'OrdinalIgnoreCase')) })
        if ($mine.Count -eq 0) { $quiet++ } else { $quiet = 0 }
    }
    if ($quiet -lt 6) { Write-Check 'the program closes' $false (($mine | ForEach-Object ProcessName) -join ' '); $mine | Stop-Process -Force }
}
function Get-Tree([string]$Root) {
    $tree = @{}
    Get-ChildItem $Root -Recurse -File -Force | ForEach-Object { $tree[$_.FullName.Substring($Root.Length + 1)] = (Get-FileHash $_.FullName).Hash }
    $tree
}
function Get-Shortcuts { @(Get-ChildItem ([Environment]::GetFolderPath('Programs')), ([Environment]::GetFolderPath('Desktop')) -Filter *.lnk | ForEach-Object Name | Where-Object { $_ -match 'Axiom|Yardcat' }) }
function Get-Entry { Get-ChildItem HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall | Get-ItemProperty | Where-Object { $_.PSChildName -like '{6F3A2C1E-*' } }
function Install-Setup([string]$File) {
    $done = Start-Process $File '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS=desktopicon' -Wait -PassThru
    Write-Check "$(Split-Path $File -Leaf) installs" ($done.ExitCode -eq 0) "exit $($done.ExitCode)"
}

$installed = $Kind -in 'setup', 'installed'
$app = if ($installed) { Join-Path $env:LOCALAPPDATA 'Programs\Axiom' } else { Join-Path $work 'app' }
$expected = Join-Path $work 'expected'
Expand-Archive (Join-Path $New "Axiom-v$To-win-x64-clean.zip") $expected
if ($installed) { Install-Setup (Join-Path $Old "Axiom-Setup-v$From-win-x64.exe"); Write-Host "shortcuts: $(Get-Shortcuts)" }
else { Expand-Archive (Join-Path $Old "Axiom-v$From-win-x64-clean.zip") $app }

dotnet build (Join-Path $PSScriptRoot 'uphook.csproj') -c Release -o (Join-Path $work 'hook') -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The hook does not build.' }
$server = Start-Process python (Join-Path $PSScriptRoot '..\..\limac\fake_server.py'), 18080 -PassThru -WindowStyle Hidden
$env:AXIOM_UPDATE_DIR = Join-Path $work 'updates'; $env:UP_OUT = $work; $env:UP_SEED = Join-Path $work 'seeded'
$downloads = New-Item -ItemType Directory -Force (Join-Path $env:AXIOM_UPDATE_DIR 'downloads')
$env:HTTP_PROXY = $env:HTTPS_PROXY = 'http://127.0.0.1:9'; $env:NO_PROXY = '127.0.0.1,localhost'
if ($Kind -eq 'full') { Copy-Item (Join-Path $New "Axiom-v$To-win-x64-clean.zip") $downloads; $env:UP_ZIP = Join-Path $downloads "Axiom-v$To-win-x64-clean.zip" }
elseif ($Kind -ne 'setup') { Copy-Item (Join-Path $New "Axiom-v$To-delta-from-v$From.axdelta") $downloads; $env:UP_DELTA = Join-Path $downloads "Axiom-v$To-delta-from-v$From.axdelta" }
$env:UP_TO = $To
$env:DOTNET_STARTUP_HOOKS = Join-Path $work 'hook\uphook.dll'
# First start: a key and a model. Second: a chat, and the update unless the installer does it.
if ($Kind -eq 'setup') { $env:UP_STAY = '1' }
foreach ($round in 1, 2) { Start-Process (Join-Path $app 'Axiom Harness.exe') -WorkingDirectory $app; Wait-Quiet $app }
if ($Kind -eq 'setup') {
    Remove-Item Env:UP_STAY; $hook = $env:DOTNET_STARTUP_HOOKS; Remove-Item Env:DOTNET_STARTUP_HOOKS
    Install-Setup (Join-Path $New "Yardcat-Setup-v$To-win-x64.exe"); Wait-Quiet $app
    $env:DOTNET_STARTUP_HOOKS = $hook
    Start-Process (Join-Path $app 'Yardcat.exe') -WorkingDirectory $app; Wait-Quiet $app
}
Remove-Item Env:DOTNET_STARTUP_HOOKS
Stop-Process $server -Force
$text = @(Get-Content (Join-Path $work 'report.txt')); $text | ForEach-Object { Write-Host "  $_" }; Add-Content $report $text -Encoding utf8
Copy-Item (Join-Path $work '*.png') $out
$last = $text | Select-Object -Last 3
Write-Check "$To is running" ([bool]($last -match "^window .* version $([regex]::Escape($To))\+"))
Write-Check 'the chat is still there' ([bool]($last -match '^chat on screen: True')) # One of the last three lines is the new version's.
Write-Check 'the key is still there' ([bool]($last -match '^key kept: True'))
Write-Check 'no error' (-not ($text -match 'UNHANDLED|HOOK |PREPARE '))

$want = Get-Tree $expected; $have = Get-Tree $app
$own = @($have.Keys | Where-Object { $installed -and $_ -match '^unins\d+\.(exe|dat|msg)$' })
$missing = @($want.Keys | Where-Object { -not $have.ContainsKey($_) }); $extra = @($have.Keys | Where-Object { -not $want.ContainsKey($_) -and $_ -notin $own })
$different = @($want.Keys | Where-Object { $have.ContainsKey($_) -and $have[$_] -ne $want[$_] })
Write-Check 'every file is that of the package' ($missing.Count + $extra.Count + $different.Count -eq 0) "$($want.Count) files; missing $($missing.Count): $($missing | Select-Object -First 5); extra $($extra.Count): $($extra | Select-Object -First 5); different $($different.Count): $($different | Select-Object -First 5)"

if ($installed) {
    $links = @(Get-Shortcuts); $entry = Get-Entry
    Write-Check 'shortcuts have the new name' ($links.Count -eq 2 -and -not ($links -ne 'Yardcat.lnk')) "$links"
    Write-Check 'Windows lists the new name' ($entry.DisplayName -like 'Yardcat*' -and $entry.DisplayVersion -eq $To) "$($entry.DisplayName) $($entry.DisplayVersion)"
    $data = Join-Path $env:LOCALAPPDATA 'Axiom'; $before = @(Get-ChildItem $data -Recurse -File).Count
    $done = Start-Process ($entry.UninstallString.Trim('"')) '/VERYSILENT', '/SUPPRESSMSGBOXES' -Wait -PassThru; Start-Sleep 5
    Write-Check 'it can be removed' ($done.ExitCode -eq 0 -and -not (Test-Path (Join-Path $app 'Yardcat.exe')) -and $null -eq (Get-Entry)) "exit $($done.ExitCode), left: $(@(Get-ChildItem $app -Recurse -File -ErrorAction SilentlyContinue).Count) files"
    # Known limit: 1.18.0's own uninstaller stays in place and only knows the shortcuts by their former name.
    Write-Host "INFO $Kind/shortcuts left by the uninstaller of $From`: $(Get-Shortcuts)"
    Write-Check 'chats and settings stay' ($before -gt 0 -and @(Get-ChildItem $data -Recurse -File).Count -eq $before) "$before files"
}
Write-Host "$Kind`: $failed failed"
exit [Math]::Min($failed, 1)
