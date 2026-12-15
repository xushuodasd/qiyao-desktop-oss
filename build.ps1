[CmdletBinding()]
param([string]$OutputDirectory, [string]$AccountServer)
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$appName = ([string][char]0x4e03) + [char]0x66dc
if (!$OutputDirectory) { $OutputDirectory = Join-Path (Join-Path $project 'dist') $appName }
$dest = [IO.Path]::GetFullPath($OutputDirectory)
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$vendor = Join-Path $project 'vendor/webview2'
$hostDir = Join-Path $project 'host'
$webDir = Join-Path $project 'web'
if ($AccountServer) {
  $accountEndpoint = $null
  if (![Uri]::TryCreate($AccountServer.Trim(), [UriKind]::Absolute, [ref]$accountEndpoint) -or
      ($accountEndpoint.Scheme -ne 'https' -and !($accountEndpoint.Scheme -eq 'http' -and $accountEndpoint.IsLoopback)) -or
      $accountEndpoint.AbsolutePath -ne '/' -or $accountEndpoint.UserInfo -or $accountEndpoint.Query -or $accountEndpoint.Fragment) {
    throw 'AccountServer must be an HTTPS origin or a loopback HTTP origin.'
  }
}
if (!(Test-Path -LiteralPath $csc)) { throw '.NET Framework 4.x x64 compiler is required.' }
if (!(Test-Path -LiteralPath (Join-Path $webDir 'index.html'))) { throw 'Missing web/index.html.' }
if (!$dest -or [string]::Equals($dest.TrimEnd('\'), $project.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose a separate output directory.' }
$hashes = @{
  'Microsoft.Web.WebView2.Core.dll' = '43319ABB99F77A74CC7E05C987E8E3DC9029BFD95BB2BBB9EEF61C4976998313'
  'Microsoft.Web.WebView2.WinForms.dll' = 'AD7FA76950F997368C17E8CC83CBAA2E75F8F9B4E66AD793CED7DB82CB66CAEC'
  'WebView2Loader.dll' = '37996D81F0F3A13E93549F74F722FCE25D70B00E93E4A470C34B75D7231BFD1D'
}
foreach ($dll in $hashes.Keys) {
  if ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $vendor $dll)).Hash -ne $hashes[$dll]) { throw "WebView2 SDK integrity check failed for $dll." }
}
[IO.Directory]::CreateDirectory($dest) | Out-Null
$binary = Join-Path $dest ($appName + '.exe')
$arguments = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001','/utf8output','/langversion:5',
  ('/win32manifest:' + (Join-Path $hostDir 'desktop.manifest')), ('/win32icon:' + (Join-Path $hostDir 'app.ico')), ('/out:' + $binary))
$frameworks = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','System.Security.dll','System.Net.Http.dll','System.Xml.dll','System.Xml.Linq.dll','System.IO.Compression.dll','System.IO.Compression.FileSystem.dll')
foreach ($framework in $frameworks) { $arguments += '/reference:' + $framework }
foreach ($dll in @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll')) { $arguments += '/reference:' + (Join-Path $vendor $dll) }
$arguments += @(Get-ChildItem -LiteralPath $hostDir -Filter '*.cs' -File | Sort-Object Name | ForEach-Object FullName)
& $csc @arguments
if ($LASTEXITCODE -ne 0) { throw 'Qiyao build failed.' }
$accountServerFile = Join-Path $dest 'account-server.txt'
if ($AccountServer) { [IO.File]::WriteAllText($accountServerFile, $accountEndpoint.AbsoluteUri) }
else { [IO.File]::Delete($accountServerFile) }
$automationSource = Join-Path $project 'tools/automation'
$browserPackage = Join-Path $automationSource 'node_modules/playwright-core'
$readabilityPackage = Join-Path $automationSource 'node_modules/@mozilla/readability'
$sourceParser = Join-Path $automationSource 'node_modules/@babel/parser'
$jsonParser = Join-Path $automationSource 'node_modules/jsonc-parser'
$nodeRuntime = Join-Path $automationSource 'node_modules/node-win-x64/bin/node.exe'
$browserManifest = Join-Path $browserPackage 'package.json'
$automationManifest = Get-Content -LiteralPath (Join-Path $automationSource 'package.json') -Raw | ConvertFrom-Json
$installedBrowserVersion = if (Test-Path -LiteralPath $browserManifest) { (Get-Content -LiteralPath $browserManifest -Raw | ConvertFrom-Json).version }
$readabilityManifest = Join-Path $readabilityPackage 'package.json'
$installedReadabilityVersion = if (Test-Path -LiteralPath $readabilityManifest) { (Get-Content -LiteralPath $readabilityManifest -Raw | ConvertFrom-Json).version }
$installedSourceParserVersion = if (Test-Path -LiteralPath (Join-Path $sourceParser 'package.json')) { (Get-Content -LiteralPath (Join-Path $sourceParser 'package.json') -Raw | ConvertFrom-Json).version }
$installedJsonParserVersion = if (Test-Path -LiteralPath (Join-Path $jsonParser 'package.json')) { (Get-Content -LiteralPath (Join-Path $jsonParser 'package.json') -Raw | ConvertFrom-Json).version }
if ($installedBrowserVersion -ne $automationManifest.dependencies.'playwright-core' -or
    $installedReadabilityVersion -ne $automationManifest.dependencies.'@mozilla/readability' -or
    $installedSourceParserVersion -ne $automationManifest.dependencies.'@babel/parser' -or
    $installedJsonParserVersion -ne $automationManifest.dependencies.'jsonc-parser' -or
    !(Test-Path -LiteralPath $nodeRuntime)) {
  & npm.cmd ci --prefix $automationSource --ignore-scripts --no-audit --no-fund | Out-Host
  if ($LASTEXITCODE -ne 0) { throw 'The locked automation dependencies could not be installed.' }
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $nodeRuntime).Hash -ne '5C976096E04E5C2C1F091938926234CC9FBEBFE9787DDD149351B3B0ECC707B5') {
  throw 'Node.js runtime does not match the official Windows x64 release.'
}
$automation = Join-Path $dest 'automation'
[IO.Directory]::CreateDirectory($automation) | Out-Null
$worker = Join-Path $automation 'Qiyao.DesktopWorker.exe'
$wpf = Join-Path (Split-Path -Parent $csc) 'WPF'
& $csc /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /utf8output /langversion:5 ('/out:' + $worker) /reference:System.Web.Extensions.dll `
  ('/reference:' + (Join-Path $wpf 'UIAutomationClient.dll')) ('/reference:' + (Join-Path $wpf 'UIAutomationTypes.dll')) `
  (Join-Path $hostDir 'WindowTarget.cs') (Join-Path $automationSource 'DesktopWorker.cs')
if ($LASTEXITCODE -ne 0) { throw 'Qiyao desktop automation build failed.' }
Copy-Item -LiteralPath $nodeRuntime -Destination (Join-Path $automation 'node.exe') -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'NODE-LICENSE.txt') -Destination $automation -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'browser.cjs') -Destination $automation -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'project-ui-audit.cjs') -Destination $automation -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'article-reader.cjs') -Destination $automation -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'mcp-local-json.cjs') -Destination $automation -Force
Copy-Item -LiteralPath (Join-Path $automationSource 'project-diagnostics.cjs') -Destination $automation -Force
$sourceParserOutput = Join-Path $automation 'node_modules/@babel/parser'
[IO.Directory]::CreateDirectory((Join-Path $sourceParserOutput 'lib')) | Out-Null
Copy-Item -LiteralPath (Join-Path $sourceParser 'lib/index.js') -Destination (Join-Path $sourceParserOutput 'lib') -Force
Copy-Item -LiteralPath (Join-Path $sourceParser 'LICENSE') -Destination $sourceParserOutput -Force
$jsonParserOutput = Join-Path $automation 'node_modules/jsonc-parser'
[IO.Directory]::CreateDirectory((Join-Path $jsonParserOutput 'lib')) | Out-Null
Copy-Item -LiteralPath (Join-Path $jsonParser 'lib/umd') -Destination (Join-Path $jsonParserOutput 'lib') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $jsonParser 'LICENSE.md') -Destination $jsonParserOutput -Force
$readabilityOutput = Join-Path $automation 'node_modules/@mozilla/readability'
[IO.Directory]::CreateDirectory($readabilityOutput) | Out-Null
foreach ($item in @('Readability.js','LICENSE.md')) {
  Copy-Item -LiteralPath (Join-Path $readabilityPackage $item) -Destination $readabilityOutput -Force
}
Copy-Item -LiteralPath (Join-Path $automationSource 'READABILITY-APACHE-LICENSE.txt') -Destination (Join-Path $readabilityOutput 'LICENSE-Apache-2.0.txt') -Force
foreach ($asset in Get-ChildItem -LiteralPath $browserPackage -File -Recurse) {
  $relative = $asset.FullName.Substring($browserPackage.Length + 1)
  $target = Join-Path (Join-Path $automation 'node_modules/playwright-core') $relative
  [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
  Copy-Item -LiteralPath $asset.FullName -Destination $target -Force
}
foreach ($dll in $hashes.Keys) { Copy-Item -LiteralPath (Join-Path $vendor $dll) -Destination $dest -Force }
$notices = Join-Path $dest 'licenses/WebView2'
[IO.Directory]::CreateDirectory($notices) | Out-Null
foreach ($file in @('LICENSE.txt','NOTICE.txt')) { Copy-Item -LiteralPath (Join-Path $vendor $file) -Destination $notices -Force }
$webOutput = Join-Path $dest 'web'
[IO.Directory]::CreateDirectory($webOutput) | Out-Null
foreach ($asset in Get-ChildItem -LiteralPath $webDir -File -Recurse) {
  $relative = $asset.FullName.Substring($webDir.Length + 1)
  $target = Join-Path $webOutput $relative
  [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
  Copy-Item -LiteralPath $asset.FullName -Destination $target -Force
}
$pdfSource = Join-Path $project 'tools/pdf-reader'
$pdfPackage = Join-Path $pdfSource 'node_modules/pdfjs-dist'
$pdfManifest = Join-Path $pdfPackage 'package.json'
$pdfVersion = (Get-Content -LiteralPath (Join-Path $pdfSource 'package.json') -Raw | ConvertFrom-Json).dependencies.'pdfjs-dist'
$installedPdfVersion = if (Test-Path -LiteralPath $pdfManifest) { (Get-Content -LiteralPath $pdfManifest -Raw | ConvertFrom-Json).version }
if ($installedPdfVersion -ne $pdfVersion) {
  & npm.cmd ci --prefix $pdfSource --ignore-scripts --omit=optional --no-audit --no-fund | Out-Host
  if ($LASTEXITCODE -ne 0) { throw 'The locked PDF.js dependency could not be installed.' }
}
$pdfOutput = Join-Path $webOutput 'vendor/pdfjs'
[IO.Directory]::CreateDirectory($pdfOutput) | Out-Null
Copy-Item -LiteralPath (Join-Path $pdfPackage 'build/pdf.min.mjs') -Destination (Join-Path $pdfOutput 'pdf.js') -Force
Copy-Item -LiteralPath (Join-Path $pdfPackage 'build/pdf.worker.min.mjs') -Destination (Join-Path $pdfOutput 'pdf.worker.js') -Force
foreach ($item in @('LICENSE','cmaps','iccs','standard_fonts','wasm')) {
  Copy-Item -LiteralPath (Join-Path $pdfPackage $item) -Destination $pdfOutput -Recurse -Force
}
$specSource = Join-Path $project 'tools/openspec'
$specModules = Join-Path $specSource 'node_modules'
$specManifest = Join-Path $specModules '@fission-ai/openspec/package.json'
$specLock = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $specSource 'package-lock.json')).Hash
$specStamp = Join-Path $specModules '.qiyao-openspec-lock'
$specInstalled = if (Test-Path -LiteralPath $specManifest) { (Get-Content -LiteralPath $specManifest -Raw | ConvertFrom-Json).version }
$previousSpecLock = if (Test-Path -LiteralPath $specStamp) { Get-Content -LiteralPath $specStamp -Raw }
if ($previousSpecLock -ne $specLock -or $specInstalled -ne '2.0.0') {
  & npm.cmd ci --prefix $specSource --ignore-scripts --omit=dev --no-audit --no-fund | Out-Host
  if ($LASTEXITCODE -ne 0) { throw 'The locked OpenSpec dependencies could not be installed.' }
  [IO.File]::WriteAllText($specStamp,$specLock)
}
$specOutput = Join-Path $automation 'openspec'
[IO.Directory]::CreateDirectory($specOutput) | Out-Null
Copy-Item -LiteralPath (Join-Path $specSource 'worker.cjs') -Destination $specOutput -Force
foreach ($asset in Get-ChildItem -LiteralPath $specModules -File -Recurse -Force) {
  $relative = $asset.FullName.Substring($specModules.Length + 1)
  if ($relative.StartsWith('.') -or $relative.StartsWith('.bin'+[IO.Path]::DirectorySeparatorChar)) { continue }
  $target = Join-Path (Join-Path $specOutput 'node_modules') $relative
  [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
  Copy-Item -LiteralPath $asset.FullName -Destination $target -Force
}
Write-Output $binary
