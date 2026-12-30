#requires -Version 7.3
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('win-x64','win-arm64','linux-x64','linux-arm64','linux-arm','osx-x64','osx-arm64')]
    [string[]]$RuntimeIdentifier = @([System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier)
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Desktop/ChisFlash.Desktop.csproj'
$output = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../../.build/desktop/publish/ChisFlash.Desktop'))

function Write-MacIcon([string]$contents) {
    # 原 ICO 的各尺寸均为 PNG，直接封装为 ICNS，保留原像素与透明度。
    $ico = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot '../Assets/ChisFlash-Cartridge.ico'))
    $types = @{ 16 = 'icp4'; 32 = 'icp5','ic11'; 64 = 'icp6','ic12'; 128 = 'ic07'; 256 = 'ic08','ic13' }
    $resources = [IO.Directory]::CreateDirectory((Join-Path $contents 'Resources'))
    $writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $resources.FullName 'ChisFlash-Cartridge.icns')))
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('icns'))
        $writer.Write([int]0)
        for ($i = 0; $i -lt [BitConverter]::ToUInt16($ico, 4); $i++) {
            $entry = 6 + 16 * $i
            $pixels = [int]$ico[$entry]
            if ($pixels -eq 0) { $pixels = 256 }
            $length = [BitConverter]::ToInt32($ico, $entry + 8)
            $offset = [BitConverter]::ToInt32($ico, $entry + 12)
            foreach ($type in $types[$pixels]) {
                $writer.Write([Text.Encoding]::ASCII.GetBytes($type))
                $writer.Write([Net.IPAddress]::HostToNetworkOrder([int]($length + 8)))
                $writer.Write($ico, $offset, $length)
            }
        }
        $writer.BaseStream.Position = 4
        $writer.Write([Net.IPAddress]::HostToNetworkOrder([int]$writer.BaseStream.Length))
    } finally { $writer.Dispose() }
}

function Write-PortablePackage([string]$rid, [string]$directory) {
    $useTar = !$rid.StartsWith('win-')
    $mac = $rid.StartsWith('osx-')
    $extension = if ($useTar) { '.tar.gz' } else { '.zip' }
    $prefix = if ($mac) { 'ChisFlash Water.app/Contents/MacOS/' } else { 'ChisFlash Water/' }
    $program = if ($rid.StartsWith('win-')) { 'ChisFlash.Desktop.exe' } else { 'ChisFlash.Desktop' }
    $target = Join-Path $output ("ChisFlash-Water-$releaseTag-$rid" + $extension)
    $staged = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    # 白名单仅收运行文件，不遍历用户的封面、字体、配置或缓存目录。
    $entries = [ordered]@{}
    if ($mac) {
        $contents = Split-Path -Parent $directory
        $entries['ChisFlash Water.app/Contents/Info.plist'] = Join-Path $contents 'Info.plist'
        $entries['ChisFlash Water.app/Contents/Resources/ChisFlash-Cartridge.icns'] = Join-Path $contents 'Resources/ChisFlash-Cartridge.icns'
    }
    foreach ($relative in @($program, 'save_types.ini', 'Languages/zh_CN.ini', 'Languages/en_US.ini',
        'Assets/menu_NS.gba', 'Assets/menu_NSLite.gba', 'Assets/menu-version.txt', 'Assets/lk_multimenu.gba', 'Assets/wl_magic_menu.gba',
        'Assets/menu_en.gb', 'Assets/menu_zh.gb', 'Assets/menu_legacy_en.gb', 'Assets/menu_legacy_zh.gb',
        'Assets/batteryless_payload.bin', 'Assets/batteryless_payload_flash4_compat.bin',
        'LICENSES/GB-Link-NOTICE.txt', 'LICENSES/GBA-menu-GPL-3.0.txt', 'LICENSES/Fusion-Pixel-OFL-1.1.txt',
        'LICENSES/Mesen-LICENSE', 'LICENSES/NOTICE.txt', 'LICENSES/dotnet-runtime-LICENSE.txt', 'LICENSES/dotnet-runtime-THIRD-PARTY-NOTICES.txt')) {
        $entries[$prefix + $relative] = Join-Path $directory $relative
    }
    if ($rid -eq 'win-x64') {
        $entries[$prefix + 'CH347DLLA64.DLL'] = Join-Path $directory 'CH347DLLA64.DLL'
        foreach ($drv in @('CH341WDM.INF', 'CH341WDM.CAT', 'CH341W64.SYS', 'CH341M64.SYS', 'CH341WDM.SYS',
            'CH341DLL.DLL', 'CH341DLLA64.DLL', 'CH347DLL.DLL', 'CH347DLLA64.DLL')) {
            $entries[$prefix + 'Drivers/CH347/' + $drv] = Join-Path $directory ('Drivers/CH347/' + $drv)
        }
    }
    $entries[$prefix + 'covers/'] = $null
    $entries[$prefix + 'Assets/Fonts/'] = $null
    $entries[$prefix + 'Cores/'] = $null
    $stream = [IO.File]::Open($staged, [IO.FileMode]::CreateNew)
    try {
        if ($useTar) {
            $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionLevel]::Fastest, $true)
            $archive = [System.Formats.Tar.TarWriter]::new($gzip, $true)
        } else {
            $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        }
        try {
            foreach ($pair in $entries.GetEnumerator()) {
                $folder = $null -eq $pair.Value
                $mode = if ($folder -or $pair.Key -eq $prefix + $program) { 493 } else { 420 }
                if ($useTar) {
                    $type = if ($folder) { 'Directory' } else { 'RegularFile' }
                    $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]$type, $pair.Key)
                    $entry.Mode = [IO.UnixFileMode]$mode
                    if (!$folder) { $entry.DataStream = [IO.File]::OpenRead($pair.Value) }
                    try { $archive.WriteEntry($entry) }
                    finally { if (!$folder) { $entry.DataStream.Dispose() } }
                } else {
                    if ($folder) { $entry = $archive.CreateEntry($pair.Key) }
                    else {
                        $entry = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $pair.Value, $pair.Key,
                            [IO.Compression.CompressionLevel]::Fastest)
                    }
                    $kind = if ($folder) { 0x4000 } else { 0x8000 }
                    $entry.ExternalAttributes = ($kind -bor $mode) -shl 16
                }
            }
        } finally {
            $archive.Dispose()
            if ($useTar) { $gzip.Dispose() }
        }
    } finally { $stream.Dispose() }
    [IO.File]::Move($staged, $target, $true)
    Write-Host $target
}

if ($Configuration -eq 'Debug') {
    & dotnet build $project -c Debug
    if ($LASTEXITCODE -ne 0) { throw 'Avalonia 构建失败' }
    return
}
# 包名及 macOS 版本均取自桌面工程，和窗口标题、Windows 文件版本共用修订号。
$metadata = & dotnet msbuild $project -nologo -p:Configuration=Release -getProperty:VersionPrefix,ClientRevision,InformationalVersion
if ($LASTEXITCODE -ne 0) { throw '读取桌面版版本信息失败' }
$version = ($metadata | ConvertFrom-Json).Properties
$releaseTag = $version.InformationalVersion.Replace(' ', '-')
foreach ($rid in $RuntimeIdentifier) {
    $directory = Join-Path $output $rid
    if ($rid.StartsWith('osx-')) {
        $directory = Join-Path $directory 'ChisFlash Water.app/Contents/MacOS'
    }
    & dotnet publish $project -c Release -r $rid --self-contained true -o $directory `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "跨平台发布失败 $rid" }
    if ($rid.StartsWith('osx-')) {
        $contents = Split-Path -Parent $directory
        $plist = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Desktop/Info.plist') -Raw -Encoding utf8
        $plist = $plist.Replace('@VersionPrefix@', $version.VersionPrefix).Replace('@ClientRevision@', $version.ClientRevision)
        Set-Content -LiteralPath (Join-Path $contents 'Info.plist') -Value $plist -Encoding utf8NoBOM -NoNewline
        Write-MacIcon $contents
    }
    Write-PortablePackage $rid $directory
}
