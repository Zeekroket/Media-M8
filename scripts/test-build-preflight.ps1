$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'build-preflight.ps1')

$target = Join-Path ([System.IO.Path]::GetTempPath()) 'MediaM8-preflight-fixture\dist\MediaM8.exe'
$other = Join-Path ([System.IO.Path]::GetTempPath()) 'MediaM8-preflight-fixture\installed\MediaM8.exe'
$similar = Join-Path ([System.IO.Path]::GetTempPath()) 'MediaM8-preflight-fixture\dist-old\MediaM8.exe'

function New-ProcessFixture($Id, $Path, $Name = 'MediaM8') {
    [pscustomobject]@{ Id = $Id; Path = $Path; ProcessName = $Name }
}

function Assert-Blocked([scriptblock]$Action, [string]$ExpectedPath, [string]$ExpectedIds) {
    $message = $null
    try { & $Action }
    catch { $message = $_.Exception.Message }
    if (-not $message -or
        -not $message.Contains('Build preflight: the target executable is still running:') -or
        -not $message.Contains($ExpectedPath) -or
        -not $message.Contains("(PID: $ExpectedIds)") -or
        -not $message.Contains('Close the matching Media M8 instance(s) and retry')) {
        throw "Expected a confirmed target block for '$ExpectedPath' (PID: $ExpectedIds); got '$message'."
    }
}

$tests = @(
    @{
        Name = 'no running candidates'
        Run = {
            Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { @() }
        }
    },
    @{
        Name = 'different executable paths and unrelated process names are not blocked'
        Run = {
            $fixtures = @(
                (New-ProcessFixture 11 $other)
                (New-ProcessFixture 12 $similar)
                (New-ProcessFixture 13 $target 'OtherProcess')
            )
            Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { $fixtures }
        }
    },
    @{
        Name = 'exact target path blocks with actionable path and PID'
        Run = {
            $fixtures = @(New-ProcessFixture 21 $target)
            Assert-Blocked { Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { $fixtures } } $target '21'
        }
    },
    @{
        Name = 'case-insensitive normalized paths and multiple matching PIDs'
        Run = {
            $alternate = Join-Path (Split-Path -Parent $target) '..\dist\MEDIAM8.EXE'
            $fixtures = @(
                (New-ProcessFixture 32 $alternate)
                (New-ProcessFixture 31 ($target.ToUpperInvariant()))
                (New-ProcessFixture 33 $other)
            )
            Assert-Blocked { Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { $fixtures } } $target '31, 32'
        }
    },
    @{
        Name = 'unavailable or relative executable path warns without claiming a match'
        Run = {
            $fixtures = @(
                (New-ProcessFixture 41 $null)
                (New-ProcessFixture 42 'MediaM8.exe')
                (New-ProcessFixture 43 $other)
            )
            $messages = @(Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { $fixtures } 3>&1)
            if ($messages.Count -ne 2 -or
                @($messages | Where-Object { $_ -is [System.Management.Automation.WarningRecord] -and
                    $_.Message.Contains('not a confirmed match') }).Count -ne 2) {
                throw 'Expected two warnings, not a confirmed target block.'
            }
        }
    },
    @{
        Name = 'an unknown process does not conceal a confirmed running target'
        Run = {
            $fixtures = @(
                (New-ProcessFixture 51 $null)
                (New-ProcessFixture 52 $target)
            )
            Assert-Blocked { Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { $fixtures } -WarningAction SilentlyContinue } $target '52'
        }
    },
    @{
        Name = 'enumeration failure warns and does not invent a running instance'
        Run = {
            $messages = @(Assert-MediaM8BuildTargetAvailable -TargetPath $target -GetProcesses { throw 'Fixture access denied' } 3>&1)
            if ($messages.Count -ne 1 -or $messages[0] -isnot [System.Management.Automation.WarningRecord] -or
                -not $messages[0].Message.Contains('could not enumerate running processes')) {
                throw 'Expected a process enumeration warning.'
            }
        }
    },
    @{
        Name = 'real current PowerShell process is detected without launching another process'
        Run = {
            $current = Get-Process -Id $PID
            if ([string]::IsNullOrWhiteSpace($current.Path)) {
                throw 'Cannot inspect the current PowerShell executable for the real-process test.'
            }
            $actualPath = [System.IO.Path]::GetFullPath($current.Path)
            $message = $null
            try { Assert-MediaM8BuildTargetAvailable -TargetPath $actualPath -WarningAction SilentlyContinue }
            catch { $message = $_.Exception.Message }
            # Other PowerShell processes may be using the same executable.
            if (-not $message -or
                -not $message.Contains("the target executable is still running: $actualPath") -or
                $message -notmatch '\(PID: ([0-9, ]+)\)' -or
                (($Matches[1] -split ', ') -notcontains [string]$PID)) {
                throw "Expected the actual running PowerShell PID $PID to be detected."
            }
        }
    }
)

foreach ($test in $tests) {
    & $test.Run
    Write-Host "PASS  Build preflight: $($test.Name)"
}
Write-Host "$($tests.Count)/$($tests.Count) build preflight tests passed."
