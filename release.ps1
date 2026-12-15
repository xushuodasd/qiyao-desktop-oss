[CmdletBinding()]
param([string]$OutputDirectory, [string]$AccountServer)
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$appName = ([string][char]0x4e03) + [char]0x66dc
$sourceLabel = ([string][char]0x6e90) + [char]0x7801
if (!$OutputDirectory) { $OutputDirectory = Join-Path (Split-Path -Parent $project) 'outputs' }
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
function Assert-OutputFolder([string]$Path) {
    if ($Path -eq $project -or $Path.StartsWith($project + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose an output folder outside the source tree.'
    }
}
Assert-OutputFolder $outputRoot
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Copy-PackageFiles([string]$From, [string]$To, [switch]$IncludeRuntimeDependencies) {
    $null = [IO.Directory]::CreateDirectory($To)
    foreach ($item in Get-ChildItem -LiteralPath $From -Recurse -File) {
        $relative = $item.FullName.Substring($From.Length + 1)
        if ($relative -match '(^|[\\/])(__pycache__|\.git)([\\/]|$)' -or $item.Extension -eq '.pyc') { continue }
        if (!$IncludeRuntimeDependencies -and $relative -match '(^|[\\/])node_modules([\\/]|$)') { continue }
        $target = Join-Path $To $relative
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($item.FullName, $target, $true)
    }
}

function New-CheckedZip([string]$From, [string]$ZipPath) {
    $utf8 = [Text.Encoding]::UTF8
    $files = @(Get-ChildItem -LiteralPath $From -Recurse -File | Sort-Object FullName)
    $rootName = [IO.Path]::GetFileName($From)
    $writer = [IO.Compression.ZipFile]::Open($ZipPath, [IO.Compression.ZipArchiveMode]::Create, $utf8)
    try {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($From.Length + 1).Replace('\','/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($writer, $file.FullName,
                ($rootName + '/' + $relative), [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $writer.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($From.Length + 1).Replace('\','/')
            $entry = $archive.GetEntry($rootName + '/' + $relative)
            if (!$entry) { throw ("Missing archive entry " + $rootName + '/' + $relative + '. First archived entry: ' + $archive.Entries[0].FullName) }
            if ($entry.Length -ne $file.Length) { throw ("Archive length mismatch for " + $relative + ': ' + $entry.Length + ' / ' + $file.Length) }
            $stream = $entry.Open()
            try { $zipHash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
            finally { $stream.Dispose() }
            if ($zipHash -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) { throw "Corrupt archive entry: $relative" }
        }
    } finally { $sha.Dispose(); $archive.Dispose() }
}

function Publish-Archive([string]$From, [string]$To) {
    $temp = $To + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::Copy($From, $temp)
        if ([IO.File]::Exists($To)) { [IO.File]::Replace($temp, $To, [NullString]::Value) }
        else { [IO.File]::Move($temp, $To) }
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}

$stageParent = [IO.Directory]::CreateDirectory((Join-Path $project 'dist')).FullName
$stage = Join-Path $stageParent ('.release-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
try {
    $appStage = Join-Path $stage $appName
    $srcStage = Join-Path $stage 'qiyao'
    $exe = & (Join-Path $project 'build.ps1') -OutputDirectory $appStage -AccountServer $AccountServer
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
    if ($version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') { throw 'Invalid product version in the executable.' }
    $versionFolder = 'v' + $version
    $outDir = if ((Split-Path -Leaf $outputRoot) -eq $versionFolder) { $outputRoot } else { Join-Path $outputRoot $versionFolder }
    Assert-OutputFolder $outDir
    $prefix = $appName + '-v' + $version + '-'
    $binaryZip = $prefix + 'Windows-x64.zip'
    $sourceZip = $prefix + $sourceLabel + '.zip'
    foreach ($directory in @('host','web','vendor','tests','docs','tools')) {
        $from = Join-Path $project $directory
        if (Test-Path -LiteralPath $from -PathType Container) { Copy-PackageFiles $from (Join-Path $srcStage $directory) }
    }
    foreach ($file in Get-ChildItem -LiteralPath $project -File) {
        $publicNotice = $file.Name -match '^(LICENSE|NOTICE|THIRD[_.-]PARTY[\w.-]*)(\.(txt|md))?$'
        if ($publicNotice -or $file.Extension -in @('.ps1','.md')) { [IO.File]::Copy($file.FullName, (Join-Path $srcStage $file.Name)) }
        if ($publicNotice -or $file.Name -like 'README*.md') { [IO.File]::Copy($file.FullName, (Join-Path $appStage $file.Name)) }
    }
    if (Test-Path -LiteralPath (Join-Path $project 'docs') -PathType Container) {
        Copy-PackageFiles (Join-Path $project 'docs') (Join-Path $appStage 'docs')
    }
    New-CheckedZip $appStage (Join-Path $stage $binaryZip)
    New-CheckedZip $srcStage (Join-Path $stage $sourceZip)
    $null = [IO.Directory]::CreateDirectory($outDir)
    $appOut = Join-Path $outDir $appName
    Copy-PackageFiles $appStage $appOut -IncludeRuntimeDependencies
    if (!$AccountServer) { [IO.File]::Delete((Join-Path $appOut 'account-server.txt')) }
    foreach ($name in @($binaryZip, $sourceZip)) { Publish-Archive (Join-Path $stage $name) (Join-Path $outDir $name) }
    Write-Output (Join-Path $appOut ($appName + '.exe'))
    Write-Output (Join-Path $outDir $binaryZip)
    Write-Output (Join-Path $outDir $sourceZip)
} finally {
    $actual = (Resolve-Path -LiteralPath $stage).Path
    if ($actual -eq $stage -and [IO.Path]::GetDirectoryName($actual) -eq $stageParent) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
