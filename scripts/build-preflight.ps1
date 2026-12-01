# Build-only guard. Never terminate processes or modify output/user data here.
function Assert-MediaM8BuildTargetAvailable {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$TargetPath,
        [scriptblock]$GetProcesses = { Get-Process -ErrorAction Stop }
    )

    $target = [System.IO.Path]::GetFullPath($TargetPath)
    $processName = [System.IO.Path]::GetFileNameWithoutExtension($target)
    $blockingIds = @()

    try {
        $candidates = @(& $GetProcesses)
    }
    catch {
        Write-Warning "Build preflight could not enumerate running processes: $($_.Exception.Message). Continuing; publish errors will still be reported."
        return
    }

    foreach ($candidate in $candidates) {
        try {
            if ($candidate.ProcessName -ine $processName) {
                continue
            }

            $candidatePath = $candidate.Path
            if ([string]::IsNullOrWhiteSpace($candidatePath) -or
                -not [System.IO.Path]::IsPathRooted($candidatePath)) {
                throw 'Executable path is unavailable.'
            }

            $candidatePath = [System.IO.Path]::GetFullPath($candidatePath)
        }
        catch {
            Write-Warning "Build preflight could not verify the executable path of $processName (PID $($candidate.Id)): $($_.Exception.Message). This process is not a confirmed match."
            continue
        }

        if ([string]::Equals($candidatePath, $target, [System.StringComparison]::OrdinalIgnoreCase)) {
            $blockingIds += $candidate.Id
        }
    }

    if ($blockingIds.Count -gt 0) {
        $ids = ($blockingIds | Sort-Object -Unique) -join ', '
        throw "Build preflight: the target executable is still running: $target (PID: $ids). Close the matching Media M8 instance(s) and retry the build. No build output was modified."
    }
}
