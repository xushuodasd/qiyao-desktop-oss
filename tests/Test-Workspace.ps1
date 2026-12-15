[CmdletBinding()]
param([string]$AppPackage)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$tempParent = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
$run = Join-Path $tempParent ('Qiyao-workspace-check-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $run
try {
    $exe = Join-Path $run 'WorkspaceChecks.exe'
    $data = Join-Path $run 'data'
    $null = New-Item -ItemType Directory -Path $data
    if ($AppPackage) {
        $components = (Resolve-Path -LiteralPath (Join-Path $AppPackage 'automation')).Path
        $fixture = (New-Item -Path (Join-Path $run 'automation') -ItemType Directory).FullName
        foreach ($file in @('node.exe','mcp-local-json.cjs')) {
            Copy-Item -LiteralPath (Join-Path $components $file) -Destination $fixture
        }
    }
    $options = @('/nologo','/target:exe','/platform:x64','/langversion:5','/codepage:65001',
        '/reference:System.Net.Http.dll','/reference:System.Security.dll','/reference:System.Web.Extensions.dll','/reference:System.Xml.Linq.dll','/reference:System.IO.Compression.dll',
        '/reference:System.Drawing.dll', ('/out:' + $exe), (Join-Path $project 'host/GitDefaults.cs'), (Join-Path $project 'host/Services.cs'), (Join-Path $project 'host/NetworkServices.cs'), (Join-Path $project 'host/PiTransport.cs'), (Join-Path $project 'host/ModelProviders.cs'), (Join-Path $project 'host/ChatImages.cs'), (Join-Path $project 'host/LiveSearch.cs'), (Join-Path $project 'host/WebImages.cs'), (Join-Path $project 'host/LocalImageAssets.cs'),
        (Join-Path $project 'host/WebImage.cs'), (Join-Path $project 'host/OpenverseImages.cs'), (Join-Path $project 'host/LocalOperations.cs'), (Join-Path $project 'host/PreviewFile.cs'), (Join-Path $project 'host/WorkbookFile.cs'), (Join-Path $project 'host/ProjectCommand.cs'), (Join-Path $project 'host/AutomationProcess.cs'), (Join-Path $project 'host/WorkflowHttp.cs'),
        (Join-Path $project 'host/LibraryStore.cs'), (Join-Path $project 'host/DesktopAccount.cs'), (Join-Path $project 'host/CloudWorkbench.cs'),
        (Join-Path $project 'host/OfficialModels.cs'), (Join-Path $project 'host/OfficialModelTransport.cs'), (Join-Path $project 'host/UsageLedger.cs'),
        (Join-Path $project 'host/McpOAuth.cs'), (Join-Path $project 'host/McpLoopback.cs'), (Join-Path $project 'host/McpAgentStore.cs'),
        (Join-Path $project 'host/McpAgentService.cs'), (Join-Path $project 'host/McpStdio.cs'),
        (Join-Path $project 'host/FeishuReports.cs'),
        (Join-Path $project 'host/CodingGit.cs'), (Join-Path $project 'host/CodingWork.cs'), (Join-Path $project 'host/CodingChanges.cs'), (Join-Path $PSScriptRoot 'CodingWorkChecks.cs'),
        (Join-Path $project 'host/LocalProjectReview.cs'), (Join-Path $project 'host/ProjectReview.cs'), (Join-Path $project 'host/ProjectGit.cs'), (Join-Path $PSScriptRoot 'ProjectReviewChecks.cs'),
        (Join-Path $project 'host/ProjectDiagnostics.cs'), (Join-Path $project 'host/ProjectPatch.cs'),
        (Join-Path $project 'host/CodingPublication.cs'), (Join-Path $project 'host/CodingTaskGit.cs'), (Join-Path $project 'host/CodingTaskProcess.cs'), (Join-Path $project 'host/CodingTaskAcceptance.cs'),
        (Join-Path $project 'host/CodingTaskPublication.cs'), (Join-Path $PSScriptRoot 'CodingTaskGitChecks.cs'),
        (Join-Path $project 'host/CodingTaskActivity.cs'), (Join-Path $PSScriptRoot 'CodingTaskActivityChecks.cs'),
        (Join-Path $project 'host/ScheduledRuns.cs'), (Join-Path $PSScriptRoot 'LocalOperationsChecks.cs'), (Join-Path $PSScriptRoot 'AutomationProcessChecks.cs'), (Join-Path $PSScriptRoot 'WebImageChecks.cs'), (Join-Path $PSScriptRoot 'UsageLedgerChecks.cs'), (Join-Path $PSScriptRoot 'WorkspaceChecks.cs'))
    & $compiler @options
    if ($LASTEXITCODE -ne 0) { throw 'Workspace check compilation failed.' }
    & $exe $data
    if ($LASTEXITCODE -ne 0) { throw "Workspace checks failed with exit code $LASTEXITCODE." }
} finally {
    $actual = (Resolve-Path -LiteralPath $run).Path
    if ($actual -eq $run -and [IO.Path]::GetDirectoryName($actual) -eq $tempParent) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
