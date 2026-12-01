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

# Verify the actual embedded resource bytes reported by a trusted local build.
# The report must have exactly the reviewed names and byte-exact SHA-256 values.
function Assert-MediaM8EmbeddedLicenseReport {
    param(
        [Parameter(Mandatory = $true)][string]$Json,
        [Parameter(Mandatory = $true)][object[]]$Inventory
    )
    $report = ConvertFrom-Json -InputObject $Json -ErrorAction Stop
    if ($null -eq $report -or @($report.PSObject.Properties.Name).Count -ne 1 -or
        @($report.PSObject.Properties.Name) -cnotcontains 'Files' -or
        @($report.Files).Count -ne $Inventory.Count) {
        throw 'Unexpected embedded licence report structure or file count.'
    }
    $seen = @{}
    foreach ($entry in $report.Files) {
        if ($null -eq $entry -or @($entry.PSObject.Properties.Name).Count -ne 2 -or
            @($entry.PSObject.Properties.Name) -cnotcontains 'Name' -or
            @($entry.PSObject.Properties.Name) -cnotcontains 'SHA256' -or
            $entry.Name -isnot [string] -or $entry.SHA256 -isnot [string] -or
            $entry.SHA256 -cnotmatch '^[0-9a-f]{64}$') {
            throw 'Invalid embedded licence report entry.'
        }
        if ($seen.ContainsKey($entry.Name)) {
            throw 'Duplicate embedded licence report entry.'
        }
        $matches = @($Inventory | Where-Object { $_.Name -ceq $entry.Name })
        if ($matches.Count -ne 1 -or $matches[0].SHA256 -cne $entry.SHA256) {
            throw "Unexpected or changed embedded licence: $($entry.Name)"
        }
        $seen.Add($entry.Name, $true)
    }
}

# WinExe processes need explicit redirected standard handles. Do not rely on
# PowerShell's native command waiting rules or launch the GUI accidentally.
function Invoke-MediaM8EmbeddedLicenseProbe {
    param(
        [Parameter(Mandatory = $true)][string]$Executable,
        [switch]$InvalidArguments
    )
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = (Get-Item -LiteralPath $Executable -ErrorAction Stop).FullName
    $start.WorkingDirectory = Split-Path -Parent $start.FileName
    $start.Arguments = '--verify-embedded-licenses'
    if ($InvalidArguments) { $start.Arguments += ' unexpected' }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw 'Could not start embedded licence probe.' }
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) {
            $process.Kill()
            $process.WaitForExit()
            throw 'Embedded licence probe timed out.'
        }
        if (-not $output.Wait(5000) -or -not $errors.Wait(5000)) {
            throw 'Embedded licence probe output did not close.'
        }
        [PSCustomObject]@{
            ExitCode = $process.ExitCode
            Stdout = $output.Result
            Stderr = $errors.Result
        }
    }
    finally { $process.Dispose() }
}

function Assert-MediaM8EmbeddedLicenses {
    param(
        [Parameter(Mandatory = $true)][string]$Executable,
        [Parameter(Mandatory = $true)][object[]]$Inventory
    )
    $result = Invoke-MediaM8EmbeddedLicenseProbe -Executable $Executable
    if ($result.ExitCode -ne 0 -or $result.Stderr.Trim().Length -ne 0) {
        throw "Embedded licence probe failed (exit $($result.ExitCode)): $($result.Stderr)"
    }
    Assert-MediaM8EmbeddedLicenseReport -Json $result.Stdout -Inventory $Inventory
}
