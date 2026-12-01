# Reviewed runtime notice inventory for the current Windows single-file release.
# These files are a partial technical inventory; legal release acceptance is separate.

function Get-MediaM8RuntimeLicenseInventory {
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $root = Join-Path $RepoRoot 'licenses\dotnet-10.0.15'
    $expected = [ordered]@{
        'NETCore-LICENSE.txt' = 'd7a68596ab69b06f51ca278a6545148e4269a9381c26d597c13df5d88e08cf5b'
        'NETCore-THIRD-PARTY-NOTICES.txt' = '6d15e10a101c6bfff2ab4429ed061bf76c456fc4b23ad6b03e0d0f8377148a21'
        'WindowsDesktop-LICENSE.txt' = 'a89886665765362eb77e0f8e26602c924520041d1711b2eedc136434fe4d01ab'
        'WinForms-THIRD-PARTY-NOTICES.txt' = '2ffe89f325685881e9fb3a64451632abe784db07a193a2633b241ea8d85e7a85'
        'README.txt' = $null
    }

    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw 'Reviewed .NET runtime license inventory is missing.'
    }

    $files = @(Get-ChildItem -LiteralPath $root -Force)
    if ($files.Count -ne $expected.Count) {
        throw 'Unexpected runtime license inventory contents.'
    }

    foreach ($name in $expected.Keys) {
        $path = Join-Path $root $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "Missing or empty runtime license file: $name"
        }
        $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($expected[$name] -and $digest -cne $expected[$name]) {
            throw "Reviewed runtime license hash mismatch: $name"
        }
        [PSCustomObject]@{ Name = $name; SHA256 = $digest }
    }
}

function Assert-MediaM8RuntimeLicenseBuild {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Executable
    )

    $inventory = @(Get-MediaM8RuntimeLicenseInventory -RepoRoot $RepoRoot)
    $stampPath = Join-Path (Split-Path -Parent $Executable) 'MediaM8.license-inputs.json'
    if (-not (Test-Path -LiteralPath $stampPath -PathType Leaf)) {
        throw 'Runtime license build evidence is missing. Run build.ps1 first.'
    }
    $stamp = Get-Content -LiteralPath $stampPath -Raw | ConvertFrom-Json
    $appHash = (Get-FileHash -LiteralPath $Executable -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($stamp.RuntimeVersion -cne '10.0.15' -or
        $stamp.ExecutableSHA256 -cne $appHash -or
        @($stamp.Files).Count -ne $inventory.Count) {
        throw 'Runtime license build evidence does not match the application. Rebuild Media M8.'
    }
    for ($i = 0; $i -lt $inventory.Count; $i++) {
        if ($stamp.Files[$i].Name -cne $inventory[$i].Name -or
            $stamp.Files[$i].SHA256 -cne $inventory[$i].SHA256) {
            throw 'Runtime license sources changed after build. Rebuild Media M8.'
        }
    }
}
