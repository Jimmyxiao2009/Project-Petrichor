[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Remove-Item Env:Version -ErrorAction SilentlyContinue
$repo = Split-Path $PSScriptRoot -Parent
$artifact = Join-Path $repo 'artifacts\mega-integration'
New-Item -ItemType Directory -Force -Path $artifact | Out-Null

$msbuild = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild)) { $msbuild = 'C:\BT2017\MSBuild\15.0\Bin\MSBuild.exe' }
if (-not (Test-Path -LiteralPath $msbuild)) { throw 'MSBuild was not found.' }

$results = @()
$coreLog = Join-Path $artifact 'core-tests.log'
& dotnet run --project (Join-Path $repo 'tests\Petrichor.Core.Tests') *> $coreLog
$coreCode = $LASTEXITCODE
$results += [pscustomobject]@{ target = 'core-tests'; configuration = 'Debug'; platform = 'AnyCPU'; exitCode = $coreCode; log = $coreLog }

foreach ($target in @(
    @{ Name = 'x86-debug'; Configuration = 'Debug'; Platform = 'x86' },
    @{ Name = 'arm-release'; Configuration = 'Release'; Platform = 'ARM' }
)) {
    $log = Join-Path $artifact ("build-" + $target.Name + ".log")
    & $msbuild (Join-Path $repo 'src\Petrichor.App\Petrichor.App.csproj') `
        -p:Configuration=$($target.Configuration) `
        -p:Platform=$($target.Platform) `
        -p:AppxPackage=false `
        -v:minimal -nologo *> $log
    $code = $LASTEXITCODE
    $results += [pscustomobject]@{
        target = 'app-build'
        configuration = $target.Configuration
        platform = $target.Platform
        exitCode = $code
        log = $log
    }
}

$summary = [ordered]@{
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    passed = @($results | Where-Object { $_.exitCode -ne 0 }).Count -eq 0
    results = $results
    note = 'Live Mega OAuth/server calls and physical Windows 10 Mobile background playback remain NOT VERIFIED.'
}
$summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $artifact 'verification.json') -Encoding UTF8
$summary | ConvertTo-Json -Depth 5
if (-not $summary.passed) { exit 1 }
exit 0
