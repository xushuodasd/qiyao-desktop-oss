[CmdletBinding()]
param([switch]$CheckLoginWindow)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$tempParent = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
$run = Join-Path $tempParent ('Qiyao-account-check-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $run
try {
    $exe = Join-Path $run 'DesktopAccountChecks.exe'
    $options = @('/nologo','/target:exe','/platform:x64','/langversion:5','/codepage:65001',
        '/reference:System.Net.Http.dll','/reference:System.Security.dll','/reference:System.Web.Extensions.dll',
        '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll', ('/out:' + $exe),
        (Join-Path $project 'host/DesktopAccount.cs'), (Join-Path $project 'host/AccountLogin.cs'),
        (Join-Path $project 'host/WorkspaceDialog.cs'),
        (Join-Path $project 'host/CloudWorkbench.cs'), (Join-Path $project 'host/OfficialModels.cs'), (Join-Path $PSScriptRoot 'DesktopAccountChecks.cs'))
    & $compiler @options
    if ($LASTEXITCODE -ne 0) { throw 'Desktop account check compilation failed.' }
    $checks = @($run)
    if ($CheckLoginWindow) { $checks += '--login-window' }
    & $exe @checks
    if ($LASTEXITCODE -ne 0) { throw "Desktop account checks failed with exit code $LASTEXITCODE." }
} finally {
    $actual = (Resolve-Path -LiteralPath $run).Path
    if ($actual -eq $run -and [IO.Path]::GetDirectoryName($actual) -eq $tempParent) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
