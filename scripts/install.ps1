#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\OpenClock'),
    [string]$Configuration = 'Release',
    [switch]$SkipBuild,
    [switch]$NoDesktopShortcut
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$AppName = 'OpenClock (시계)'
$AppVersion = '1.0.0'
$Publisher = 'OpenClock (Open Source)'
$AppUserModelId = 'OpenClock.App'
$AumidDisplayName = '시계 (OpenClock)'
$ShortcutFileName = 'OpenClock (시계).lnk'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'OpenClock\OpenClock.csproj'
$uninstallSrc = Join-Path $PSScriptRoot 'uninstall.ps1'

if (-not (Test-Path -LiteralPath $csprojPath)) {
    throw "프로젝트 파일을 찾을 수 없습니다: $csprojPath"
}
if (-not (Test-Path -LiteralPath $uninstallSrc)) {
    throw "제거 스크립트를 찾을 수 없습니다: $uninstallSrc"
}

function Stop-RunningOpenClock {
    $procs = @(Get-Process -Name 'OpenClock' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return
    }

    Write-Host "실행 중인 OpenClock 프로세스($($procs.Count)개)를 종료합니다..."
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

function Set-ShortcutAppUserModelId {
    param(
        [Parameter(Mandatory = $true)][string]$ShortcutPath,
        [Parameter(Mandatory = $true)][string]$AppId
    )

    if (-not ('OpenClock.Installer.ShortcutPropertyHelper' -as [type])) {
        $csharp = @'
using System;
using System.Runtime.InteropServices;

namespace OpenClock.Installer
{
    public static class ShortcutPropertyHelper
    {
        private const uint GPS_READWRITE = 0x00000002;
        private const ushort VT_LPWSTR = 31;

        private static readonly Guid IPropertyStoreGuid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
        private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public IntPtr ptrVal;
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            int Commit();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHGetPropertyStoreFromParsingName(
            string pszPath,
            IntPtr pbc,
            uint flags,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);

        [DllImport("ole32.dll", PreserveSig = true)]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        public static void SetAppUserModelId(string shortcutPath, string appId)
        {
            Guid iid = IPropertyStoreGuid;
            IPropertyStore store;
            int hr = SHGetPropertyStoreFromParsingName(shortcutPath, IntPtr.Zero, GPS_READWRITE, ref iid, out store);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            try
            {
                PROPERTYKEY key = PKEY_AppUserModel_ID;
                PROPVARIANT pv = new PROPVARIANT
                {
                    vt = VT_LPWSTR,
                    ptrVal = Marshal.StringToCoTaskMemUni(appId)
                };

                try
                {
                    hr = store.SetValue(ref key, ref pv);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    hr = store.Commit();
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        public static string GetAppUserModelId(string shortcutPath)
        {
            Guid iid = IPropertyStoreGuid;
            IPropertyStore store;
            int hr = SHGetPropertyStoreFromParsingName(shortcutPath, IntPtr.Zero, 0, ref iid, out store);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            try
            {
                PROPERTYKEY key = PKEY_AppUserModel_ID;
                PROPVARIANT pv;
                hr = store.GetValue(ref key, out pv);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    if (pv.vt == VT_LPWSTR && pv.ptrVal != IntPtr.Zero)
                    {
                        return Marshal.PtrToStringUni(pv.ptrVal) ?? string.Empty;
                    }
                    return string.Empty;
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
    }
}
'@
        Add-Type -TypeDefinition $csharp -Language CSharp
    }

    [OpenClock.Installer.ShortcutPropertyHelper]::SetAppUserModelId($ShortcutPath, $AppId)
}

function New-AppShortcut {
    param(
        [Parameter(Mandatory = $true)][string]$ShortcutPath,
        [Parameter(Mandatory = $true)][string]$TargetPath,
        [Parameter(Mandatory = $true)][string]$WorkingDirectory,
        [Parameter(Mandatory = $true)][string]$IconPath,
        [Parameter(Mandatory = $true)][string]$Description,
        [Parameter(Mandatory = $true)][string]$AppId
    )

    $parent = Split-Path -Parent $ShortcutPath
    if (-not (Test-Path -LiteralPath $parent)) {
        $null = New-Item -ItemType Directory -Path $parent -Force
    }

    $wsh = New-Object -ComObject WScript.Shell
    try {
        $shortcut = $wsh.CreateShortcut($ShortcutPath)
        $shortcut.TargetPath = $TargetPath
        $shortcut.WorkingDirectory = $WorkingDirectory
        $shortcut.IconLocation = "$IconPath,0"
        $shortcut.Description = $Description
        $shortcut.WindowStyle = 1
        $shortcut.Save()
    }
    finally {
        $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($wsh)
    }

    try {
        Set-ShortcutAppUserModelId -ShortcutPath $ShortcutPath -AppId $AppId
    }
    catch {
        Write-Warning "바로 가기 AppUserModelID 설정에 실패했습니다 ($ShortcutPath): $($_.Exception.Message)"
    }
}

function Assert-SafeInstallDirectory {
    param([Parameter(Mandatory = $true)][string]$Path)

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
        throw "안전하지 않은 설치 경로입니다: $full"
    }
    if ((Split-Path -Leaf $full) -notmatch '^OpenClock') {
        throw "설치 디렉터리 이름은 OpenClock으로 시작해야 합니다: $full"
    }
}

$resolvedInstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
Assert-SafeInstallDirectory -Path $resolvedInstallDir

# 1. Stop running instance before overwriting files
Stop-RunningOpenClock

# 2. Build Release x64 (WindowsAppSDKSelfContained=true kept intact)
if (-not $SkipBuild) {
    Write-Host "OpenClock ($Configuration, x64) 빌드 중..."
    $buildArgs = @(
        'build',
        $csprojPath,
        '-c', $Configuration,
        '-p:Platform=x64',
        '-p:WindowsAppSDKSelfContained=true',
        '--nologo'
    )
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build 실패 (종료 코드: $LASTEXITCODE)"
    }
}

$buildOutput = Join-Path $repoRoot "OpenClock\bin\x64\$Configuration\net8.0-windows10.0.22000.0\win-x64"
if (-not (Test-Path -LiteralPath $buildOutput)) {
    throw "빌드 출력 디렉터리를 찾을 수 없습니다: $buildOutput"
}

$requiredRelativeFiles = @(
    'OpenClock.exe',
    'Microsoft.WindowsAppRuntime.dll',
    'Assets\OpenClock.ico',
    'Assets\OpenClock.png',
    'Assets\openclock-icon.svg'
)

foreach ($rel in $requiredRelativeFiles) {
    $src = Join-Path $buildOutput $rel
    if (-not (Test-Path -LiteralPath $src)) {
        throw "필수 빌드 산출물이 누락되었습니다: $src"
    }
}

# 3. Copy files cleanly into per-user install directory
Write-Host "설치 경로 준비 중: $resolvedInstallDir"
if (Test-Path -LiteralPath $resolvedInstallDir) {
    Get-ChildItem -LiteralPath $resolvedInstallDir -Force | Remove-Item -Recurse -Force
}
else {
    $null = New-Item -ItemType Directory -Path $resolvedInstallDir -Force
}

Write-Host "프로그램 파일 복사 중..."
Copy-Item -Path (Join-Path $buildOutput '*') -Destination $resolvedInstallDir -Recurse -Force

$installedUninstall = Join-Path $resolvedInstallDir 'uninstall.ps1'
Copy-Item -LiteralPath $uninstallSrc -Destination $installedUninstall -Force

foreach ($rel in $requiredRelativeFiles) {
    $dst = Join-Path $resolvedInstallDir $rel
    if (-not (Test-Path -LiteralPath $dst)) {
        throw "설치 파일 검증 실패 (누락): $dst"
    }
}

$installedExe = Join-Path $resolvedInstallDir 'OpenClock.exe'
$installedIco = Join-Path $resolvedInstallDir 'Assets\OpenClock.ico'
$installedPng = Join-Path $resolvedInstallDir 'Assets\OpenClock.png'

# 4. Calculate installed file count and size
$installedFiles = @(Get-ChildItem -LiteralPath $resolvedInstallDir -Recurse -File)
$fileCount = $installedFiles.Count
$totalBytes = ($installedFiles | Measure-Object -Property Length -Sum).Sum
$totalMB = [math]::Round($totalBytes / 1MB, 2)
$estimatedSizeKB = [int][math]::Ceiling($totalBytes / 1KB)

# 5. Create Start Menu and Desktop shortcuts with AppUserModelID
$startMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$ShortcutFileName"
Write-Host "시작 메뉴 바로 가기 생성 중: $startMenuShortcut"
New-AppShortcut `
    -ShortcutPath $startMenuShortcut `
    -TargetPath $installedExe `
    -WorkingDirectory $resolvedInstallDir `
    -IconPath $installedIco `
    -Description 'OpenClock (시계) - Windows 11 스타일 클린룸 시계 앱' `
    -AppId $AppUserModelId

$desktopShortcut = $null
if (-not $NoDesktopShortcut) {
    $desktopDir = [Environment]::GetFolderPath('Desktop')
    if (-not [string]::IsNullOrWhiteSpace($desktopDir)) {
        $desktopShortcut = Join-Path $desktopDir $ShortcutFileName
        Write-Host "바탕 화면 바로 가기 생성 중: $desktopShortcut"
        New-AppShortcut `
            -ShortcutPath $desktopShortcut `
            -TargetPath $installedExe `
            -WorkingDirectory $resolvedInstallDir `
            -IconPath $installedIco `
            -Description 'OpenClock (시계) - Windows 11 스타일 클린룸 시계 앱' `
            -AppId $AppUserModelId
    }
}

# 6. Pre-register HKCU AppUserModelID pointing IconUri to installed Assets\OpenClock.png
$aumidKeyPath = "HKCU:\Software\Classes\AppUserModelId\$AppUserModelId"
Write-Host "HKCU AppUserModelID 등록 중: $aumidKeyPath"
$null = New-Item -Path $aumidKeyPath -Force
Set-ItemProperty -Path $aumidKeyPath -Name 'DisplayName' -Value $AumidDisplayName -Type String
Set-ItemProperty -Path $aumidKeyPath -Name 'ShowInSettings' -Value 1 -Type DWord
Set-ItemProperty -Path $aumidKeyPath -Name 'IconUri' -Value $installedPng -Type String
Set-ItemProperty -Path $aumidKeyPath -Name 'IconBackgroundColor' -Value '00000000' -Type String

# 7. Register HKCU Uninstall entry (no admin rights required)
$uninstallKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenClock'
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installedUninstall`""
$quietUninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installedUninstall`" -Quiet"

Write-Host "HKCU 제거 항목 등록 중: $uninstallKeyPath"
$null = New-Item -Path $uninstallKeyPath -Force
Set-ItemProperty -Path $uninstallKeyPath -Name 'DisplayName' -Value $AppName -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'DisplayVersion' -Value $AppVersion -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'Publisher' -Value $Publisher -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'DisplayIcon' -Value "$installedIco,0" -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'InstallLocation' -Value $resolvedInstallDir -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'InstallDate' -Value (Get-Date -Format 'yyyyMMdd') -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'UninstallString' -Value $uninstallCmd -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'QuietUninstallString' -Value $quietUninstallCmd -Type String
Set-ItemProperty -Path $uninstallKeyPath -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKeyPath -Name 'NoRepair' -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKeyPath -Name 'EstimatedSize' -Value $estimatedSizeKB -Type DWord

Write-Host ''
Write-Host '=== OpenClock 설치 완료 ===' -ForegroundColor Green
Write-Host "설치 경로   : $resolvedInstallDir"
Write-Host "파일 수/크기: ${fileCount}개 / $totalMB MB ($estimatedSizeKB KB)"
Write-Host "시작 메뉴   : $startMenuShortcut"
if ($desktopShortcut) {
    Write-Host "바탕 화면   : $desktopShortcut"
}
Write-Host "AUMID 키    : $aumidKeyPath (IconUri = $installedPng)"
Write-Host "제거 키     : $uninstallKeyPath"
Write-Host "제거 명령   : $uninstallCmd"
Write-Host "데이터 보존 : 사용자 데이터($env:LOCALAPPDATA\OpenClock)는 별도 유지됩니다."
