[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppPackage)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $AppPackage).Path
if ($PSVersionTable.PSEdition -eq 'Core') {
    # The desktop assembly uses .NET Framework types that cannot load in the .NET Core runtime.
    $windowsPowerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    & $windowsPowerShell -NoProfile -ExecutionPolicy RemoteSigned -File $PSCommandPath -AppPackage $package
    exit $LASTEXITCODE
}
$runtime = [IO.Path]::Combine($package, 'automation')
$exe = Get-ChildItem -LiteralPath $package -File -Filter '*.exe' | Select-Object -First 1
$assembly = [Reflection.Assembly]::LoadFrom($exe.FullName)
$auditor = $assembly.GetType('Qiyao.ProjectUiAudit', $true)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$endpoint = $auditor.GetMethod('Endpoint', $flags)
$run = $auditor.GetMethod('Run', $flags)
$version = $auditor.GetMethod('Version', $flags)
$readFixtures = $auditor.GetMethod('ReadFixtures', $flags)
$allow = [Func[string,bool]]{ param($path) $true }
$fixtures = [Collections.Generic.Dictionary[string,object]]::new()
$steps = [Collections.Generic.Dictionary[string,object][]]@()
$stop = [Threading.CancellationToken]::None
$testParent = [IO.Path]::GetTempPath()
$project = [IO.Directory]::CreateDirectory((Join-Path $testParent ('qy-ui-host-' + [Guid]::NewGuid().ToString('N')))).FullName
$testData = [IO.Directory]::CreateDirectory((Join-Path $testParent ('qy-ui-evidence-' + [Guid]::NewGuid().ToString('N')))).FullName
function RequireFailure($operation, $message) {
    $failed = $false
    try { & $operation } catch {
        if ($_.Exception.GetBaseException() -isnot [IO.IOException]) { throw }
        $failed = $true
    }
    if (!$failed) { throw $message }
}
try {
    RequireFailure { $endpoint.Invoke($null, @('http://192.168.1.2:4040/')) } 'Accepted another host.'
    RequireFailure { $endpoint.Invoke($null, @('http://127.0.0.1:80/')) } 'Accepted a system port.'
    $loop = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $loop.Start()
    $port = $loop.LocalEndpoint.Port
    $url = $endpoint.Invoke($null, @("http://localhost:$port/"))
    if ($url.Host -ne '127.0.0.1') { throw 'The approved origin was not normalized.' }
    $node = Join-Path $runtime 'node.exe'
    $command = "& '" + $node.Replace("'","''") + "' server.cjs $port"
    try {
        RequireFailure { $run.Invoke($null, @($runtime,$project,$command,$url,$steps,$testData,$stop,$fixtures)) } 'Accepted a foreign listener.'
    } finally { $loop.Stop() }

    $server = @'
require('node:http').createServer((req,res)=>{
  res.setHeader('content-type','text/html; charset=utf-8');
  res.end(`<meta name="viewport" content="width=device-width,initial-scale=1"><button id="tiny" style="width:36px;height:32px">Test</button>
  <input type="file" id="photo" style="width:250px;height:48px"><output id="details"></output>
  <style>@keyframes arrived{from{opacity:.5}to{opacity:1}}@media(prefers-reduced-motion:no-preference){.loaded{animation:arrived .3s}}</style>
  <script>photo.onchange=async()=>{const f=photo.files[0];details.textContent=f.name+' '+await f.text();details.className='loaded'}</script>`);
}).listen(Number(process.argv[2]),'127.0.0.1');
'@
    [IO.File]::WriteAllText((Join-Path $project 'server.cjs'), $server)
    $file = [Collections.Generic.Dictionary[string,object]]::new()
    $file['action']='selectFile'; $file['selector']='#photo'; $file['value']='sample.txt'
    $assertion = [Collections.Generic.Dictionary[string,object]]::new()
    $assertion['action']='assertText'; $assertion['selector']='#details'; $assertion['value']='sample.txt azure sample'
    $motion = [Collections.Generic.Dictionary[string,object]]::new()
    $motion['action']='assertMotion'; $motion['selector']='#details'
    $steps = [Collections.Generic.Dictionary[string,object][]]@($file,$assertion,$motion)
    [IO.File]::WriteAllText((Join-Path $project 'sample.txt'), 'azure sample')
    foreach ($invalid in @('../somewhere.txt','C:/sample.txt','.git/config.json','config.json','tokens/sample.csv','settings/appsettings.json','sample.ps1')) {
        $file['value']=$invalid
        RequireFailure { $readFixtures.Invoke($null,@($project,$steps,$allow)) } "Accepted disallowed test path $invalid."
    }
    $file['value']='sample.txt'
    RequireFailure { $readFixtures.Invoke($null,@($project,$steps,[Func[string,bool]]{param($path) $false})) } 'Ignored current project read permission.'
    [IO.File]::WriteAllBytes((Join-Path $project 'large.txt'),[byte[]]::new(262145))
    $file['value']='large.txt'
    RequireFailure { $readFixtures.Invoke($null,@($project,$steps,$allow)) } 'Accepted oversized test file.'
    [IO.File]::WriteAllText((Join-Path $project 'private.csv'), 'client_secret,category')
    $file['value']='private.csv'
    RequireFailure { $readFixtures.Invoke($null,@($project,$steps,$allow)) } 'Accepted a credential field.'
    Remove-Item -LiteralPath (Join-Path $project 'large.txt'),(Join-Path $project 'private.csv')
    $linked=Join-Path $project 'linked.txt'
    New-Item -ItemType HardLink -Path $linked -Target (Join-Path $project 'sample.txt') | Out-Null
    $file['value']='linked.txt'
    RequireFailure { $readFixtures.Invoke($null,@($project,$steps,$allow)) } 'Accepted a hard-linked file.'
    Remove-Item -LiteralPath $linked
    $outside=Join-Path $testData 'outside.txt'
    [IO.File]::WriteAllText($outside,'outside dummy')
    $junction=Join-Path $project 'linked-dir'
    New-Item -ItemType Junction -Path $junction -Target $testData | Out-Null
    try {
        $file['value']='linked-dir/outside.txt'
        RequireFailure { $readFixtures.Invoke($null,@($project,$steps,$allow)) } 'Accepted a directory link outside the checkout.'
    } finally { [IO.Directory]::Delete($junction) }
    Remove-Item -LiteralPath $outside
    $file['value']='sample.txt'
    $fixtures=$readFixtures.Invoke($null,@($project,$steps,$allow))
    git -C $project init -q -b main
    if ($LASTEXITCODE) { throw 'Git init failed.' }
    $before = $version.Invoke($null, @($project,$stop))
    [IO.File]::AppendAllText((Join-Path $project 'server.cjs'), [Environment]::NewLine)
    $after = $version.Invoke($null, @($project,$stop))
    if (!$before -or $before -eq $after) { throw 'Updated untracked source reused its old version.' }
    $result = $run.Invoke($null, @($runtime,$project,$command,$url,$steps,$testData,$stop,$fixtures))
    if (!$result['passed'] -or $result['runs'].Count -ne 4) { throw 'The real browser did not verify four views.' }
    $hints=$result['recommendations']
    if ($hints.Count -ne 1 -or $hints[0]['selector'] -ne '#tiny' -or $hints[0]['layoutWidth'] -ne 36 -or $hints[0]['layoutHeight'] -ne 32 -or $hints[0]['method'] -ne 'hit-test') { throw ("Mobile touch evidence did not survive the native worker transport: " + (ConvertTo-Json -InputObject $hints -Compress)) }
    foreach ($view in $result['runs']) {
        if (!(Test-Path -LiteralPath (Join-Path $testData $view['screenshot']) -PathType Leaf)) { throw 'Screenshot missing.' }
        if ($view['steps'][0]['value'] -ne 'sample.txt' -or !$view['steps'][1]['changedFromInitial']) { throw 'File operation or its result did not survive native transport.' }
    }
    if ($after -ne $version.Invoke($null, @($project,$stop))) { throw 'Read-only verification changed the source version.' }
    $released = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$port)
    try { $released.Start() } finally { $released.Stop() }
    'PASS: authorized origin, foreign listener rejection, checkout fingerprint, four screenshots, server tree cleanup'

    # An approved UI receipt can follow an identical candidate tree, including the Git metadata change of a merge.
    # Advancing the target to other source must not present the earlier screenshots as evidence for that candidate.
    $defaults = $assembly.GetType('Qiyao.GitDefaults',$true)
    $defaults.GetMethod('Configure',$flags).Invoke($null,@($testData,$testData))
    $coding = $assembly.GetType('Qiyao.CodingTaskGit',$true)
    $start = $coding.GetMethod('Start',$flags)
    $review = $coding.GetMethod('ReviewDelivery',$flags)
    $integrate = $coding.GetMethod('Integrate',$flags)
    git -C $project config user.name 'Audit Test'
    git -C $project config user.email 'audit@example.invalid'
    git -C $project add server.cjs sample.txt
    git -C $project commit -qm initial
    if ($LASTEXITCODE) { throw 'Fixture commit failed.' }
    foreach ($changeTarget in @($false,$true)) {
        $checkout = $start.Invoke($null,@($project,$null,$stop))
        [IO.File]::WriteAllText((Join-Path $checkout 'page.html'),"<h1>$changeTarget</h1>")
        if ($changeTarget) {
            [IO.File]::WriteAllText((Join-Path $project 'external.css'),'body { color: green }')
            git -C $project add external.css
            git -C $project commit -qm 'Concurrent UI update'
            if ($LASTEXITCODE) { throw 'Target advance failed.' }
        }
        $approved = $review.Invoke($null,@($checkout,$stop))
        $approved.GetType().GetField('UiAudited',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($approved,$true)
        $arguments = @($checkout,'exit 0',$stop,$approved,$null,$null)
        if ($changeTarget) {
            $priorHead = git -C $project rev-parse HEAD
            RequireFailure { $integrate.Invoke($null,$arguments) } 'A different candidate inherited the UI audit.'
            if ($priorHead -ne (git -C $project rev-parse HEAD)) { throw 'Rejected candidate was published.' }
        } else {
            $commit = $integrate.Invoke($null,$arguments)
            if ($commit -ne (git -C $project rev-parse HEAD)) { throw 'Matching UI candidate did not publish.' }
        }
    }
    'PASS: exact candidate carries its audit; changed target cannot publish with stale evidence'
} finally {
    foreach ($path in @($project,$testData)) {
        $actual = (Resolve-Path -LiteralPath $path).Path
        if ([IO.Path]::GetDirectoryName($actual) -eq $testParent.TrimEnd('\') -and $actual -eq $path) {
            Remove-Item -LiteralPath $actual -Recurse -Force
        }
    }
}
