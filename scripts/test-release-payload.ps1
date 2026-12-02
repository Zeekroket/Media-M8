param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [switch]$InstallOnHostedRunner,
    [switch]$Sign,
    [string]$CertificateSubject = 'CN=Zeekroket'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $repoRoot 'dist'
$app = Join-Path $dist 'MediaM8.exe'
$zip = Join-Path $dist "MediaM8-$Version-win-x64-portable.zip"
$setup = Join-Path $dist "MediaM8-$Version-win-x64-setup.exe"

# Never install silently on the maintainer's PC or a self-hosted runner.
if ($InstallOnHostedRunner) {
    if ($env:GITHUB_ACTIONS -cne 'true' -or
        $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
        $env:RUNNER_OS -cne 'Windows' -or -not $env:RUNNER_TEMP) {
        throw 'Installer payload testing is restricted to disposable GitHub-hosted Windows runners.'
    }
    # This unattended test is only for the MIT-only application installer.
    # A future agreement flow requires a separate review of this test.
    $iss = Get-Content -LiteralPath (Join-Path $repoRoot 'installer\MediaM8.iss') -Raw
    if ([regex]::Matches($iss, '(?m)^LicenseFile=\.\.\\LICENSE\r?$').Count -ne 1) {
        throw 'Installer license presentation changed. Review the CI installation test first.'
    }
    foreach ($key in @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Zeekroket.MediaM8_is1',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Zeekroket.MediaM8_is1',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Zeekroket.MediaM8_is1'
    )) {
        if (Test-Path -LiteralPath $key) {
            throw 'An existing Media M8 installation was detected. Use a fresh hosted runner.'
        }
    }
}

. (Join-Path $PSScriptRoot 'runtime-licenses.ps1')
& (Join-Path $PSScriptRoot 'release-preflight.ps1') -Version $Version -Stage Packages -Sign:$Sign -CertificateSubject $CertificateSubject
$inventory = @(Get-MediaM8RuntimeLicenseInventory -RepoRoot $repoRoot)
$appHash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
$mitHash = (Get-FileHash -LiteralPath (Join-Path $repoRoot 'LICENSE') -Algorithm SHA256).Hash

function Assert-PayloadHash($Path, $Expected, $Label) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Missing $Label : $Path"
    }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Expected) {
        throw "Hash mismatch: $Label"
    }
}

function Assert-LicenseDirectory($Directory) {
    $items = @(Get-ChildItem -LiteralPath $Directory -Force)
    if ($items.Count -ne $inventory.Count) {
        throw 'Unexpected licence payload contents.'
    }
    foreach ($entry in $inventory) {
        Assert-PayloadHash (Join-Path $Directory $entry.Name) $entry.SHA256 $entry.Name
    }
}

# Running the exact locally built executable is explicit, separate from the
# non-executing archive preflight. Compare its self-report to the source files.
Assert-MediaM8EmbeddedLicenses -Executable $app -Inventory $inventory
Write-Host 'PASS: actual build embedded licence hashes'
$bad = Invoke-MediaM8EmbeddedLicenseProbe -Executable $app -InvalidArguments
if ($bad.ExitCode -ne 2 -or $bad.Stdout.Trim().Length -ne 0) {
    throw 'Invalid embedded licence probe arguments were not rejected.'
}
Write-Host 'PASS: invalid embedded licence probe arguments rejected'

if ($InstallOnHostedRunner) {
    $tempBase = $env:RUNNER_TEMP
} else {
    $tempBase = [System.IO.Path]::GetTempPath()
}
$workspace = Join-Path $tempBase ('MediaM8-Payload-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $workspace | Out-Null
$portable = Join-Path $workspace 'portable'
$installed = Join-Path $workspace 'installed'
$dataPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Media M8'

function Get-PayloadSnapshot($Directory) {
    @(Get-ChildItem -LiteralPath $Directory -Recurse -Force -File |
        Sort-Object FullName | ForEach-Object {
            $_.FullName.Substring($Directory.Length + 1) + '|' +
                (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }) -join "\n"
}

try {
    # The archive has already passed exact entry/hash validation; extract only
    # to this newly created workspace, never to an existing portable copy.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $portable)
    $portableExe = Join-Path $portable 'MediaM8.exe'
    Assert-PayloadHash $portableExe $appHash 'portable application'
    Assert-PayloadHash (Join-Path $portable 'LICENSE') $mitHash 'portable MIT licence'
    Assert-LicenseDirectory (Join-Path $portable 'dotnet-licenses')
    $before = Get-PayloadSnapshot $portable
    Assert-MediaM8EmbeddedLicenses -Executable $portableExe -Inventory $inventory
    if ((Get-PayloadSnapshot $portable) -cne $before) {
        throw 'Embedded licence inspection changed the portable file payload.'
    }
    Write-Host 'PASS: actual portable executable, embedded resources and sidecars agree'

    if ($InstallOnHostedRunner) {
        if (Test-Path -LiteralPath $dataPath) {
            throw 'Existing application data detected on runner. Refusing installation test.'
        }
        $log = Join-Path $workspace 'setup.log'
        $arguments = @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/SP-', '/NORESTART',
            '/NOCLOSEAPPLICATIONS', '/NORESTARTAPPLICATIONS', '/NOICONS',
            ('/DIR="' + $installed + '"'), ('/LOG="' + $log + '"'),
            '/RESTARTEXITCODE=3010'
        )
        $process = Start-Process -FilePath $setup -ArgumentList $arguments -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            if (Test-Path -LiteralPath $log) {
                Get-Content -LiteralPath $log -Tail 30 | Write-Host
            }
            throw "Installer payload test failed (exit $($process.ExitCode))."
        }
        $installedExe = Join-Path $installed 'MediaM8.exe'
        Assert-PayloadHash $installedExe $appHash 'installed application'
        Assert-PayloadHash (Join-Path $installed 'LICENSE') $mitHash 'installed MIT licence'
        Assert-LicenseDirectory (Join-Path $installed 'dotnet-licenses')
        if (Test-Path -LiteralPath (Join-Path $installed 'portable.flag')) {
            throw 'Installed payload unexpectedly contains a portable marker.'
        }
        $before = Get-PayloadSnapshot $installed
        Assert-MediaM8EmbeddedLicenses -Executable $installedExe -Inventory $inventory
        if ((Get-PayloadSnapshot $installed) -cne $before -or
            (Test-Path -LiteralPath $dataPath)) {
            throw 'Installed inspection created or changed application data.'
        }
        Write-Host 'PASS: actual installer executable, embedded resources and sidecars agree'
        Write-Host 'PASS: no normal application startup or user-data creation observed'
    }
}
finally {
    if ($InstallOnHostedRunner) {
        # The disposable runner is destroyed after the job. Leave the real
        # installer/uninstaller registration intact for runner teardown.
        Write-Host 'Hosted runner test workspace is left for runner teardown.'
    } else {
        Remove-Item -LiteralPath $workspace -Recurse -Force
    }
}
