<#
.SYNOPSIS
Exports a game that uses the release package of the addon, and runs the test scenes in it.

.DESCRIPTION
An exported game reads its files in another way than the editor, so some mistakes show only there. This puts tests/Game, the test scenes and the
package of the addon into a new project, exports it for this system and starts the game many times. Godot needs its export templates.

The exported game is also for tests by hand on a real computer. Start it without arguments for that.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Godot,

    # Gets the project, the game and the logs. It must not exist yet.
    [string] $OutputDirectory = 'dist/game',

    # The default is this system. For another one, the game is only exported and not started.
    [ValidateSet('', 'Linux', 'Windows', 'macOS')]
    [string] $Platform = '',

    # Without these, the game uses the versions in tests/Game/TestGame.csproj.
    [string] $NoesisVersion = '',
    [string] $NoesisThemeVersion = '',

    # For the game, for example '--rendering-method gl_compatibility'.
    [string] $RenderingArguments = '',

    # Some mistakes depend on when the garbage collector runs, so they do not show in every start.
    [int] $Starts = 6,
    [int] $StartsAtOnce = 1
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$output = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $repositoryRoot $OutputDirectory }
$output = [System.IO.Path]::GetFullPath($output)
if (Test-Path -LiteralPath $output) {
    throw "'$output' already exists."
}

# Windows PowerShell does not know $IsMacOS, but it does not get that far.
$system = if ($env:OS -eq 'Windows_NT') { 'Windows' } elseif ($IsMacOS) { 'macOS' } else { 'Linux' }
if ($Platform -eq '') {
    $Platform = $system
}

# Godot's console program for Windows ends only after everything that it started. A build leaves programs of .NET running for the next one.
$Godot = $Godot -replace '_console\.exe$', '.exe'

$project = Join-Path $output 'project'
$gameFolder = Join-Path $output 'game'
$logFolder = Join-Path $output 'logs'
$gameFile = Join-Path $gameFolder @{ Linux = 'NoesisTest.x86_64'; Windows = 'NoesisTest.exe'; macOS = 'NoesisTest.zip' }[$Platform]

function Start-Program([string] $Program, [string] $Arguments, [string] $LogName) {
    $log = Join-Path $logFolder "$LogName.log"
    $process = Start-Process -FilePath $Program -ArgumentList $Arguments -WorkingDirectory $project -PassThru -NoNewWindow `
        -RedirectStandardOutput $log -RedirectStandardError "$log.errors"
    $null = $process.Handle # without this, Windows PowerShell loses the exit code
    [pscustomobject] @{ Name = $LogName; Process = $process; Log = $log; EndsAt = (Get-Date).AddMinutes(3); ExitCode = $null }
}

# Waits for the first of these programs that ends, or stops one that takes too long.
function Wait-Program([object[]] $Programs) {
    while ($true) {
        foreach ($program in $Programs) {
            if ($program.Process.WaitForExit(50)) {
                $program.ExitCode = $program.Process.ExitCode
                return $program
            }
            if ((Get-Date) -gt $program.EndsAt) {
                if ($system -eq 'Windows') { taskkill /PID $program.Process.Id /T /F | Out-Null } else { $program.Process.Kill($true) }
                $program.ExitCode = 'none, because it took too long'
                return $program
            }
        }
    }
}

function Write-Log($Program, [string] $Pattern) {
    Get-Content -LiteralPath $Program.Log, "$($Program.Log).errors" | Where-Object { $_ -cmatch $Pattern } | Select-Object -Last 30 | ForEach-Object { Write-Host "  $_" }
}

function Invoke-Step([string] $Name, [string] $Program, [string] $Arguments) {
    $started = Get-Date
    $step = Wait-Program @(Start-Program $Program $Arguments $Name)
    Write-Host ("{0}: exit code {1} after {2:0} s" -f $Name, $step.ExitCode, ((Get-Date) - $started).TotalSeconds)
    if ($step.ExitCode -ne 0) {
        Write-Log $step '.'
        throw "The step '$Name' failed."
    }
}

New-Item -ItemType Directory -Force $project, $gameFolder, $logFolder | Out-Null
Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'tests/Game') -Force | Where-Object { $_.Name -notin @('.godot', 'addons', 'bin', 'obj') } |
    Copy-Item -Destination $project -Recurse
foreach ($folder in @('Properties', 'tests/Smoke')) {
    $target = Join-Path $project $folder
    New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repositoryRoot $folder) -Destination $target -Recurse
}

$package = Join-Path $output 'addon.zip'
& (Join-Path $PSScriptRoot 'New-AddonPackage.ps1') -OutputPath $package
Expand-Archive -LiteralPath $package -DestinationPath $project

# The build that Godot starts for the export reads these, too.
if ($NoesisVersion -ne '') { $env:NoesisVersion = $NoesisVersion }
if ($NoesisThemeVersion -ne '') { $env:NoesisThemeVersion = $NoesisThemeVersion }
Invoke-Step 'build' 'dotnet' 'build TestGame.csproj -c Debug'
Invoke-Step 'import' $Godot '--headless --path . --import'
Invoke-Step 'export' $Godot "--headless --path . --export-release $Platform `"$gameFile`""
if (!(Test-Path -LiteralPath $gameFile)) {
    Get-Content -LiteralPath (Join-Path $logFolder 'export.log.errors') | Write-Host
    throw 'Godot did not export the game.'
}

if ($Platform -ne $system) {
    Write-Host "Exported '$gameFile'. Only $Platform can start it."
    return
}

$game = switch ($Platform) {
    'Linux' { $gameFile }
    'Windows' { Join-Path $gameFolder 'NoesisTest.console.exe' } # NoesisTest.exe does not wait and has no output
    'macOS' {
        ditto -x -k $gameFile (Join-Path $output 'app')
        (Get-ChildItem (Join-Path $output 'app/*.app/Contents/MacOS/*') | Select-Object -First 1).FullName
    }
}

$waiting = [System.Collections.Queue]::new()
foreach ($scene in @('SmokeRunner', 'ViewInputRunner', 'RenderingRunner', 'TextureRunner')) {
    $waiting.Enqueue(@($scene, $scene))
}
for ($start = 1; $start -le $Starts; $start++) {
    $waiting.Enqueue(@("start-$start", 'SmokeRunner'))
}

$running = @()
$failed = @()
while ($waiting.Count -gt 0 -or $running.Count -gt 0) {
    while ($waiting.Count -gt 0 -and $running.Count -lt $StartsAtOnce) {
        $name, $scene = $waiting.Dequeue()
        $running += Start-Program $game "$RenderingArguments -- --scene=$scene" $name
    }

    $ended = Wait-Program $running
    $running = @($running | Where-Object { $_ -ne $ended })
    if ($ended.ExitCode -eq 0) {
        Write-Host "$($ended.Name): passed"
    } else {
        $failed += $ended.Name
        Write-Host "$($ended.Name): FAILED, exit code $($ended.ExitCode)"
        Write-Log $ended 'FAIL: |ERROR: |Exception: '
    }
}

if ($failed.Count -gt 0) {
    throw "$($failed.Count) of $($Starts + 4) runs of the exported game failed: $($failed -join ', ')"
}
Write-Host "All $($Starts + 4) runs of the exported game passed."
