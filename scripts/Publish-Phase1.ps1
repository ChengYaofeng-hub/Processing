[CmdletBinding()]
param([string]$Destination = 'dist/phase1')

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
if (-not [IO.Path]::IsPathRooted($Destination)) { $Destination = Join-Path $repo $Destination }
$target = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $target) {
    throw "发布目录已存在，请选择新路径 $target"
}
$parent = [IO.Path]::GetDirectoryName($target)
$stage = Join-Path $parent ('.processing-phase1-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null

function Publish-Application($Project, $Runtime, $Folder) {
    $projectFile = Join-Path $repo "src/$Project/$Project.csproj"
    dotnet publish $projectFile -c Release -r $Runtime --self-contained false --disable-build-servers -m:1 -o (Join-Path $stage $Folder)
    if ($LASTEXITCODE -ne 0) { throw "$Project 发布失败，退出码 $LASTEXITCODE" }
}

try {
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0) { throw '找不到 .NET SDK。' }
    Publish-Application 'Processing.App' 'win-x64' 'windows/app'
    Publish-Application 'Processing.Simulator' 'win-x64' 'windows/console'
    Publish-Application 'Processing.Devices.Laser.Worker' 'win-x86' 'windows/laser-worker'

    foreach ($folder in @('linuxcnc-service', 'docs', 'scripts')) {
        [IO.Directory]::CreateDirectory((Join-Path $stage $folder)) | Out-Null
    }
    Get-ChildItem -LiteralPath (Join-Path $repo 'services/linuxcnc-service') -Filter '*.py' -File |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stage 'linuxcnc-service') }
    Copy-Item -LiteralPath (Join-Path $repo 'examples') -Destination (Join-Path $stage 'examples') -Recurse
    Copy-Item -LiteralPath (Join-Path $repo 'docs/phase1') -Destination (Join-Path $stage 'docs/phase1') -Recurse
    Copy-Item -LiteralPath (Join-Path $repo 'docs/phase1/07-release-readme.md') -Destination (Join-Path $stage 'README.md')
    Copy-Item -LiteralPath (Join-Path $repo 'scripts/test_phase1.py') -Destination (Join-Path $stage 'scripts')

    $metadata = [ordered]@{
        phase = 1
        built_at_utc = [DateTimeOffset]::UtcNow.ToString('O')
        dotnet_sdk = "$sdk"
        windows = @{ app = 'win-x64'; console = 'win-x64'; laser_worker = 'win-x86' }
        requires = @('.NET Desktop Runtime 10 x64', '.NET Runtime 10 x86 for laser worker', 'Python 3.10+ for LinuxCNC service and acceptance')
    }
    $metadata | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stage 'release.json') -Encoding utf8
    $hashes = Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
        "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
    }
    $hashes | Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Encoding utf8

    # 暂存目录和目标目录同属目标位置的父目录。发布成功后将目录一次移到目标名。
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -ne $parent -or (Test-Path -LiteralPath $target)) {
        throw "发布目标有变化 $target"
    }
    [IO.Directory]::Move($stage, $target)
    Write-Output "第一阶段发布完成 $target"
}
catch {
    throw "发布失败，暂存目录 $stage。$($_.Exception.Message)"
}
