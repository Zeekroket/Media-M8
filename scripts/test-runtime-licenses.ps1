$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'runtime-licenses.ps1')

$repoRoot = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path ([System.IO.Path]::GetTempPath()) ('MediaM8-LicenseTests-' + [guid]::NewGuid())
$passed = 0

function Assert-Throws($Name, [scriptblock]$Action, $ExpectedMessage) {
    $caught = $null
    try { & $Action | Out-Null } catch { $caught = $_ }
    if (-not $caught -or $caught.Exception.Message -notlike $ExpectedMessage) {
        throw "FAIL: $Name"
    }
    $script:passed++
    Write-Host "PASS  Runtime licences: $Name"
}

try {
    $source = Join-Path $repoRoot 'licenses\dotnet-10.0.15'
    $root = Join-Path $fixture 'licenses\dotnet-10.0.15'
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $source -File) {
        Copy-Item -LiteralPath $file.FullName -Destination $root
    }

    $inventory = @(Get-MediaM8RuntimeLicenseInventory -RepoRoot $fixture)
    if ($inventory.Count -ne 3) { throw 'FAIL: reviewed source inventory' }
    $passed++
    Write-Host 'PASS  Runtime licences: reviewed source inventory'

    # This is an inert text fixture, never a Windows executable.
    $sample = Join-Path $fixture 'sample.bin'
    Set-Content -LiteralPath $sample -Value 'fixture' -Encoding ASCII
    $stampPath = Join-Path $fixture 'MediaM8.license-inputs.json'

    Assert-Throws 'missing build evidence' {
        Assert-MediaM8RuntimeLicenseBuild -RepoRoot $fixture -Executable $sample
    } '*build evidence is missing*'

    $stamp = [ordered]@{
        DistributionModel = 'framework-dependent'
        HostVersion = '10.0.15'
        ExecutableSHA256 = (Get-FileHash -LiteralPath $sample -Algorithm SHA256).Hash.ToLowerInvariant()
        Files = $inventory
    }
    $stamp | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $stampPath -Encoding UTF8
    Assert-MediaM8RuntimeLicenseBuild -RepoRoot $fixture -Executable $sample
    $passed++
    Write-Host 'PASS  Runtime licences: matching build evidence'

    Add-Content -LiteralPath $sample -Value 'changed' -Encoding ASCII
    Assert-Throws 'changed application' {
        Assert-MediaM8RuntimeLicenseBuild -RepoRoot $fixture -Executable $sample
    } '*does not match the application*'
    Set-Content -LiteralPath $sample -Value 'fixture' -Encoding ASCII

    $stamp.HostVersion = '10.0.16'
    $stamp | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $stampPath -Encoding UTF8
    Assert-Throws 'different host evidence' {
        Assert-MediaM8RuntimeLicenseBuild -RepoRoot $fixture -Executable $sample
    } '*does not match the application*'
    $stamp.HostVersion = '10.0.15'
    $stamp | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $stampPath -Encoding UTF8

    $readme = Join-Path $root 'README.txt'
    Add-Content -LiteralPath $readme -Value 'changed' -Encoding ASCII
    Assert-Throws 'changed inventory information' {
        Assert-MediaM8RuntimeLicenseBuild -RepoRoot $fixture -Executable $sample
    } '*sources changed after build*'
    Copy-Item -LiteralPath (Join-Path $source 'README.txt') -Destination $readme -Force

    $notice = Join-Path $root 'NETCore-THIRD-PARTY-NOTICES.txt'
    Add-Content -LiteralPath $notice -Value 'changed' -Encoding ASCII
    Assert-Throws 'changed reviewed notice' {
        Get-MediaM8RuntimeLicenseInventory -RepoRoot $fixture
    } '*license hash mismatch*'
    Copy-Item -LiteralPath (Join-Path $source 'NETCore-THIRD-PARTY-NOTICES.txt') -Destination $notice -Force

    Remove-Item -LiteralPath $notice
    Assert-Throws 'missing reviewed notice' {
        Get-MediaM8RuntimeLicenseInventory -RepoRoot $fixture
    } '*Unexpected runtime license inventory contents*'
    Copy-Item -LiteralPath (Join-Path $source 'NETCore-THIRD-PARTY-NOTICES.txt') -Destination $notice

    Set-Content -LiteralPath (Join-Path $root 'unexpected.txt') -Value 'fixture'
    Assert-Throws 'unexpected file' {
        Get-MediaM8RuntimeLicenseInventory -RepoRoot $fixture
    } '*Unexpected runtime license inventory contents*'


    # Exercise report validation without running a fixture executable.
    $reportInventory = @(Get-MediaM8RuntimeLicenseInventory -RepoRoot $repoRoot)
    $valid = @{ Files = $reportInventory } | ConvertTo-Json -Depth 4 -Compress
    Assert-MediaM8EmbeddedLicenseReport -Json $valid -Inventory $reportInventory
    $passed++
    Write-Host 'PASS  Runtime licences: matching embedded report'

    $short = @{ Files = @($reportInventory | Select-Object -First 2) } | ConvertTo-Json -Depth 4 -Compress
    Assert-Throws 'missing embedded resource' {
        Assert-MediaM8EmbeddedLicenseReport -Json $short -Inventory $reportInventory
    } '*report structure or file count*'

    $changed = $valid | ConvertFrom-Json
    $changed.Files[0].SHA256 = '0' * 64
    Assert-Throws 'changed embedded resource' {
        Assert-MediaM8EmbeddedLicenseReport -Json ($changed | ConvertTo-Json -Depth 4) -Inventory $reportInventory
    } '*Unexpected or changed embedded licence*'

    $changed = $valid | ConvertFrom-Json
    $changed.Files[0].Name = 'unexpected.txt'
    Assert-Throws 'unexpected embedded resource' {
        Assert-MediaM8EmbeddedLicenseReport -Json ($changed | ConvertTo-Json -Depth 4) -Inventory $reportInventory
    } '*Unexpected or changed embedded licence*'

    $changed = $valid | ConvertFrom-Json
    $changed.Files[1] = $changed.Files[0]
    Assert-Throws 'duplicate embedded resource' {
        Assert-MediaM8EmbeddedLicenseReport -Json ($changed | ConvertTo-Json -Depth 4) -Inventory $reportInventory
    } '*Duplicate embedded licence report entry*'

    $changed = $valid | ConvertFrom-Json
    $changed.Files[0].SHA256 = 'not-a-hash'
    Assert-Throws 'invalid embedded resource digest' {
        Assert-MediaM8EmbeddedLicenseReport -Json ($changed | ConvertTo-Json -Depth 4) -Inventory $reportInventory
    } '*Invalid embedded licence report entry*'

    if ($passed -ne 15) { throw "Expected 15 runtime license checks, got $passed." }
    Write-Host "$passed/15 runtime license tests passed."
}
finally {
    if (Test-Path -LiteralPath $fixture) {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
