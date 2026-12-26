#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\OpenClock'),
    [switch]$RemoveData,
    [switch]$Quiet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ShortcutFileName = 'OpenClock (시계).lnk'
$UninstallKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenClock'
$AumidKeyPath = 'HKCU:\Software\Classes\AppUserModelId\OpenClock.App'
$DataDir = Join-Path $env:LOCALAPPDATA 'OpenClock'

function Write-Info {
    param([string]$Message)
    if (-not $Quiet) {
        Write-Host $Message
    }
}

function Assert-SafeTargetDirectory {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$ExpectedPrefix
    )

    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $root = [System.IO.Path]::GetPathRoot($full).TrimEnd('\')
    $forbidden = @(
        $root,
        [System.IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($env:APPDATA).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($env:USERPROFILE).TrimEnd('\'),
        [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs')).TrimEnd('\')
    )

    if ($forbidden -contains $full) {
        throw "안전하지 않은 삭제 경로입니다: $full"
    }
    if ((Split-Path -Leaf $full) -notmatch "^$ExpectedPrefix") {
        throw "예상하지 못한 삭제 대상 디렉터리입니다: $full"
    }
}

function Stop-RunningOpenClock {
    $procs = @(Get-Process -Name 'OpenClock' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return
    }

    Write-Info "실행 중인 OpenClock 프로세스($($procs.Count)개)를 종료합니다..."
    foreach ($proc in $procs) {
        try {
            if (-not $proc.HasExited) {
                $null = $proc.CloseMainWindow()
                if (-not $proc.WaitForExit(5000)) {
                    $proc.Kill()
                    $null = $proc.WaitForExit(3000)
                }
            }
        }
        catch {
            Write-Warning "프로세스 종료 중 경고 (PID $($proc.Id)): $($_.Exception.Message)"
        }
        finally {
            $proc.Dispose()
        }
    }
    Start-Sleep -Milliseconds 300
}

function Remove-DirectoryWithRetry {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    # Ensure current working directory does not lock the folder being deleted.
    $currentDir = [System.IO.Path]::GetFullPath((Get-Location).Path).TrimEnd('\')
    $targetFull = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($currentDir.StartsWith($targetFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        Set-Location -LiteralPath $env:TEMP
    }

    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force
            return
        }
        catch {
            if ($attempt -eq 3) {
                throw
            }
            Start-Sleep -Milliseconds 300
        }
    }
}

$resolvedInstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
Assert-SafeTargetDirectory -Path $resolvedInstallDir -ExpectedPrefix 'OpenClock'

# 1. Stop running app cleanly
Stop-RunningOpenClock

# 2. Remove Start Menu and Desktop shortcuts
$startMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$ShortcutFileName"
if (Test-Path -LiteralPath $startMenuShortcut) {
    Remove-Item -LiteralPath $startMenuShortcut -Force
    Write-Info "시작 메뉴 바로 가기 제거됨: $startMenuShortcut"
}

$desktopDir = [Environment]::GetFolderPath('Desktop')
if (-not [string]::IsNullOrWhiteSpace($desktopDir)) {
    $desktopShortcut = Join-Path $desktopDir $ShortcutFileName
    if (Test-Path -LiteralPath $desktopShortcut) {
        Remove-Item -LiteralPath $desktopShortcut -Force
        Write-Info "바탕 화면 바로 가기 제거됨: $desktopShortcut"
    }
}

# 3. Remove HKCU Uninstall and AUMID registry keys
if (Test-Path -LiteralPath $UninstallKeyPath) {
    Remove-Item -LiteralPath $UninstallKeyPath -Recurse -Force
    Write-Info "제거 레지스트리 키 제거됨: $UninstallKeyPath"
}

if (Test-Path -LiteralPath $AumidKeyPath) {
    Remove-Item -LiteralPath $AumidKeyPath -Recurse -Force
    Write-Info "AUMID 레지스트리 키 제거됨: $AumidKeyPath"
}

# 4. Remove installed binaries
if (Test-Path -LiteralPath $resolvedInstallDir) {
    Remove-DirectoryWithRetry -Path $resolvedInstallDir
    Write-Info "설치 디렉터리 제거됨: $resolvedInstallDir"
}

# 5. Optionally remove user data (%LOCALAPPDATA%\OpenClock)
if ($RemoveData) {
    $resolvedDataDir = [System.IO.Path]::GetFullPath($DataDir).TrimEnd('\')
    Assert-SafeTargetDirectory -Path $resolvedDataDir -ExpectedPrefix 'OpenClock'
    if (Test-Path -LiteralPath $resolvedDataDir) {
        Remove-DirectoryWithRetry -Path $resolvedDataDir
        Write-Info "사용자 데이터 제거됨: $resolvedDataDir"
    }
}
else {
    Write-Info "사용자 데이터는 유지되었습니다: $DataDir (함께 삭제하려면 -RemoveData 옵션을 사용하세요.)"
}

Write-Info ''
Write-Info '=== OpenClock 제거 완료 ==='
