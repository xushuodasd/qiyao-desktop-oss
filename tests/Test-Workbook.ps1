[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$parent = [IO.Directory]::CreateDirectory((Join-Path $project 'dist')).FullName
$run = Join-Path $parent ('workbook-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $run
try {
    $exe = Join-Path $run 'WorkbookChecks.exe'
    & $compiler /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 ('/out:' + $exe) `
        /reference:System.Web.Extensions.dll /reference:System.Xml.Linq.dll /reference:System.IO.Compression.dll /reference:System.Drawing.dll /reference:System.Security.dll `
        (Join-Path $project 'host/WebImage.cs') (Join-Path $project 'host/LocalImageAssets.cs') `
        (Join-Path $project 'host/WorkbookFile.cs') (Join-Path $project 'host/LocalOperations.cs') `
        (Join-Path $project 'host/LocalProjectReview.cs') (Join-Path $project 'host/ProjectReview.cs') (Join-Path $project 'host/CodingChanges.cs') (Join-Path $project 'host/ProjectPatch.cs') `
        (Join-Path $project 'host/PreviewFile.cs') (Join-Path $PSScriptRoot 'WorkbookChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Workbook check compilation failed.' }
    & $exe $run
    if ($LASTEXITCODE -ne 0) { throw "Workbook checks failed with exit code $LASTEXITCODE." }
} finally {
    $actual = (Resolve-Path -LiteralPath $run).Path
    if ($actual -eq $run -and [IO.Path]::GetDirectoryName($actual) -eq $parent) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
