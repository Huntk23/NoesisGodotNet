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

    # How often each test scene runs. Some mistakes depend on the timing, for example of the garbage collector, so they do not always show.
    [int] $Rounds = 3,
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
    [pscustomobject] @{ Name = $LogName; Process = $process; Log = $log; Started = Get-Date; ExitCode = $null }
}

function Get-Seconds($Program) {
    [int] ((Get-Date) - $Program.Started).TotalSeconds
}

function Stop-Program($Program) {
    if ($system -eq 'macOS') {
        # Writes down what every thread is waiting for. GitHub allows sudo without a password.
        $threads = "$($Program.Log).threads"
        $answer = sudo -n sample $Program.Process.Id 1 -file $threads 2>&1
        if (!(Test-Path -LiteralPath $threads)) { $answer | Set-Content -LiteralPath $threads }
    }

    if ($system -eq 'Windows') { taskkill /PID $Program.Process.Id /T /F | Out-Null } else { $Program.Process.Kill($true) }
    $Program.ExitCode = 'none, because it took too long'
}

# Waits for the first of these programs that ends, or stops one that takes too long.
function Wait-Program([object[]] $Programs) {
    while ($true) {
        foreach ($program in $Programs) {
            if ($program.Process.WaitForExit(50)) {
                $program.ExitCode = $program.Process.ExitCode
                return $program
            }
            if ((Get-Seconds $program) -ge 150) {
                Stop-Program $program
                return $program
            }
        }
    }
}

# Shows the last lines with this pattern. A program that crashed or had to be stopped shows its last lines and where that was.
function Write-Log($Program, [string] $Pattern) {
    if ($Program.ExitCode -ne 1) { $Pattern = '.' }
    foreach ($file in @($Program.Log, "$($Program.Log).errors")) {
        Get-Content -LiteralPath $file | Where-Object { $_ -cmatch $Pattern } | Select-Object -Last 30 | ForEach-Object { Write-Host "  $_" }
    }

    if (Test-Path -LiteralPath "$($Program.Log).threads") {
        foreach ($line in Get-Content -LiteralPath "$($Program.Log).threads") {
            if ($line -like 'Binary Images:*') { break }
            Write-Host "  $line"
        }
    } elseif ($system -eq 'macOS' -and $Program.ExitCode -gt 128) {
        # After a crash, macOS writes a report. That takes a few seconds.
        for ($seconds = 0; $seconds -lt 30; $seconds += 3) {
            Start-Sleep -Seconds 3
            $reports = Get-ChildItem "$HOME/Library/Logs/DiagnosticReports/*.ips" -ErrorAction Ignore | Where-Object { $_.LastWriteTime -ge $Program.Started }
            if ($reports) { break }
        }
        $reports | Get-Content | Write-Host
    }
}

function Invoke-Step([string] $Name, [string] $Program, [string] $Arguments) {
    $step = Wait-Program @(Start-Program $Program $Arguments $Name)
    Write-Host "${Name}: exit code $($step.ExitCode) after $(Get-Seconds $step) s"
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

switch ($Platform) {
    'Linux' {
        $game = $gameFile
        $userData = if ($env:XDG_DATA_HOME) { "$env:XDG_DATA_HOME/godot" } else { "$HOME/.local/share/godot" }
    }
    'Windows' {
        $game = Join-Path $gameFolder 'NoesisTest.console.exe' # NoesisTest.exe does not wait and has no output
        $userData = "$env:APPDATA/Godot"
    }
    'macOS' {
        ditto -x -k $gameFile (Join-Path $output 'app')
        $game = (Get-ChildItem (Join-Path $output 'app/*.app/Contents/MacOS/*') | Select-Object -First 1).FullName
        $userData = "$HOME/Library/Application Support/Godot"
    }
}

$shaderCaches = @('shader_cache', 'vulkan') | ForEach-Object { "$userData/app_userdata/NoesisGodotNet Test/$_" }
if ($Platform -eq 'macOS') {
    $shaderCaches += Join-Path (getconf DARWIN_USER_CACHE_DIR) 'com.example.noesisgodotnet-test' # the one of Metal
}

$scenes = @('SmokeRunner', 'ViewInputRunner', 'RenderingRunner', 'TextureRunner')
$failed = @()
for ($round = 1; $round -le $Rounds; $round++) {
    # Every round starts like the first game of a player, whose computer has not compiled the shaders yet.
    $shaderCaches | Where-Object { Test-Path -LiteralPath $_ } | Remove-Item -Recurse -Force

    # In every second round, macOS and Linux overwrite memory that was freed, so a game that still uses it fails every time and not just sometimes.
    $env:MallocScribble = $env:MALLOC_PERTURB_ = if ($round % 2 -eq 0) { '165' } else { $null }
    $waiting = [System.Collections.Queue]::new($scenes)
    $running = @()
    while ($waiting.Count -gt 0 -or $running.Count -gt 0) {
        while ($waiting.Count -gt 0 -and $running.Count -lt $StartsAtOnce) {
            $scene = $waiting.Dequeue()
            $running += Start-Program $game "$RenderingArguments -- --scene=$scene" "$scene-$round"
        }

        $ended = Wait-Program $running
        $running = @($running | Where-Object { $_ -ne $ended })
        if ($ended.ExitCode -eq 0) {
            Write-Host "$($ended.Name): passed after $(Get-Seconds $ended) s"
        } else {
            $failed += $ended.Name
            Write-Host "$($ended.Name): FAILED after $(Get-Seconds $ended) s, exit code $($ended.ExitCode)"
            Write-Log $ended 'FAIL: |ERROR: |Exception: '
        }
    }
}

$runs = $Rounds * $scenes.Count
if ($failed.Count -gt 0) {
    throw "$($failed.Count) of $runs runs of the exported game failed: $($failed -join ', ')"
}
Write-Host "All $runs runs of the exported game passed."
