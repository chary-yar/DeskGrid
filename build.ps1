# 桌面格子 DeskGrid - 一键编译脚本
# 使用 Windows 自带的 .NET Framework 4.x C# 编译器，无需安装 Visual Studio 或 .NET SDK
param(
    [switch]$NoDesktopShortcut
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) { throw '未找到 Windows 自带的 csc.exe 编译器。' }

$outDir = Join-Path $root '桌面格子'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$exePath = Join-Path $outDir '桌面格子.exe'

# 若旧进程正在运行则先退出，避免文件被占用（仅结束本软件进程）
Get-Process -Name '桌面格子' -ErrorAction SilentlyContinue | ForEach-Object {
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$icon = Join-Path $root 'assets\icon.ico'
$manifest = Join-Path $root 'src\app.manifest'

$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$runtimeDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$refs = @(
    'mscorlib.dll',
    'System.dll',
    'System.Core.dll',
    'System.Data.dll',
    'System.Xml.dll',
    'PresentationCore.dll',
    'PresentationFramework.dll',
    'WindowsBase.dll',
    'System.Xaml.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.IO.Compression.dll'
)

$argsList = @('/noconfig', '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001', ('/lib:' + $runtimeDir + ';' + $wpfDir), ('/win32manifest:' + $manifest), ('/out:' + $exePath))
if (Test-Path $icon) { $argsList += ('/win32icon:' + $icon) }
foreach ($r in $refs) {
    $p = Join-Path $wpfDir $r
    if (Test-Path $p) { $argsList += ('/r:' + $p) }
    else {
        $gacDir = 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\' + [System.IO.Path]::GetFileNameWithoutExtension($r)
        $dll = Get-ChildItem $gacDir -Recurse -Filter $r -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        if ($dll) { $argsList += ('/r:' + $dll) } else { $argsList += ('/r:' + $r) }
    }
}
$argsList += $sources

& $csc $argsList
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Copy-Item (Join-Path $root '使用说明.txt') (Join-Path $outDir '使用说明.txt') -Force

if (-not $NoDesktopShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $lnkPath = Join-Path $desktop '桌面格子.lnk'
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($lnkPath)
    $sc.TargetPath = $exePath
    $sc.WorkingDirectory = $outDir
    $sc.IconLocation = "$exePath,0"
    $sc.Description = '桌面格子 - 把桌面分成格子整理快捷方式'
    $sc.Save()
}

Write-Host "编译成功：$exePath" -ForegroundColor Green
