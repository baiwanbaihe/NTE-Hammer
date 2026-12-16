[CmdletBinding()]
param(
    [string]$Endpoint,
    [string]$Token,
    [string]$Output = 'dist\即刻落槌.exe',
    [switch]$Test,
    [switch]$RenderPreview,
    [switch]$NoAdminManifest
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$base = $PSScriptRoot
$build = Join-Path $base 'build'
$null = [IO.Directory]::CreateDirectory($build)
if (![IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $base $Output }
$Output = [IO.Path]::GetFullPath($Output)
if ([IO.Path]::GetExtension($Output) -ne '.exe') { throw 'Output 必须为 .exe' }
$null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Output))

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (!(Test-Path -LiteralPath $csc)) { throw '未找到 .NET Framework 4.x csc.exe' }

function Find-VcVars64 {
    foreach ($edition in 'Enterprise','Professional','Community','BuildTools') {
        $p = "C:\Program Files\Microsoft Visual Studio\2022\$edition\VC\Auxiliary\Build\vcvars64.bat"
        if (Test-Path -LiteralPath $p) { return $p }
    }
    throw '未找到 Visual Studio 2022 x64 C++ 编译环境 (vcvars64.bat)'
}

function Invoke-IsolatedRun([string]$SourceExe, [string]$Mode) {
    $dir = Join-Path $build ([Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($dir)
    $exe = Join-Path $dir '即刻落槌.exe'
    $runtime = Join-Path $dir 'runtime'
    Copy-Item -LiteralPath $SourceExe -Destination $exe
    $passed = $false
    try {
        $processArgs = "$Mode --data-dir " + ('"{0}"' -f $runtime)
        $p = Start-Process -FilePath $exe -WorkingDirectory $dir -ArgumentList $processArgs -WindowStyle Hidden -PassThru
        if (!$p.WaitForExit(120000)) { $p.Kill(); throw "$Mode 超时，检查 $runtime" }
        $log = Join-Path $runtime 'logs\self-test.txt'
        if ($p.ExitCode -ne 0) {
            foreach ($report in @($log,(Join-Path $runtime 'logs\startup-error.txt'))) {
                if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 -Tail 12 | Write-Host }
            }
            throw "$Mode 失败，检查 $runtime"
        }
        if ($Mode -eq '--self-test') {
            Copy-Item -LiteralPath $log -Destination (Join-Path $build 'self-test.txt') -Force
            Copy-Item -LiteralPath (Join-Path $runtime 'tests\output\telemetry-batches.jsonl') -Destination (Join-Path $build 'telemetry-batches.jsonl') -Force
            Get-Content -LiteralPath $log -Encoding UTF8 -Tail 1 | Write-Host
        } else {
            foreach ($name in 'interface.png','interface_running.png','interface_stopped.png','interface_settings.png','interface_settings_screenshots.png') {
                Copy-Item -LiteralPath (Join-Path $runtime "tests\output\$name") -Destination (Join-Path $build $name) -Force
            }
            Write-Host "预览图位于 $build"
        }
        $passed = $true
    } finally {
        if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe -Force }
        $resolved = (Resolve-Path -LiteralPath $dir).ProviderPath
        if ($passed -and [IO.Path]::GetDirectoryName($resolved) -eq $build -and
            [IO.Path]::GetFileName($resolved) -match '^[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}

$workId = [Guid]::NewGuid().ToString('N')
$workDir = Join-Path $build ("native_" + $workId)
$encAssetsDir = Join-Path $workDir 'enc'
$obfDir = Join-Path $workDir 'obf'
$vaultHeader = Join-Path $workDir 'generated_vault.h'
$nativeDll = Join-Path $workDir 'hammer_core.dll'
$nativeObj = Join-Path $workDir 'hammer_core.obj'
$nativeLib = Join-Path $workDir 'hammer_core.lib'
$coreBin = Join-Path $workDir 'core.bin'
$testExe = Join-Path $workDir 'HammerTest.exe'

$null = [IO.Directory]::CreateDirectory($workDir)
try {
    # 1. Pack stripped binary model + secrets + encrypted vision assets into ChaCha20 vault
    $packArgs = @('-B', (Join-Path $base 'native-core\pack_model.py'),
        '--data-dir', (Join-Path $base 'data'),
        '--out-header', $vaultHeader,
        '--out-assets', $encAssetsDir)
    if ($PSBoundParameters.ContainsKey('Endpoint')) { $packArgs += @('--endpoint', $Endpoint) }
    if ($PSBoundParameters.ContainsKey('Token')) { $packArgs += @('--token', $Token) }
    & python @packArgs
    if ($LASTEXITCODE -ne 0) { throw "原生资源打包失败 ($LASTEXITCODE)" }

    # 2. Compile stripped native x64 C++ core DLL (statically linked CRT /MT, zero redistributable)
    $vcVars = Find-VcVars64
    $cppSrc = Join-Path $base 'native-core\hammer_core.cpp'
    $clCmd = "`"$vcVars`" >nul && cl /nologo /utf-8 /O2 /Oi /Ot /GL /MT /EHsc /DNDEBUG `"/I$workDir`" /LD `"$cppSrc`" `"/Fo:$nativeObj`" /link /LTCG /OPT:REF /OPT:ICF /DEBUG:NONE `"/OUT:$nativeDll`" `"/IMPLIB:$nativeLib`""
    cmd /c $clCmd
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $nativeDll)) { throw "原生 C++ 核心编译失败 ($LASTEXITCODE)" }

    # GZip-compress native x64 DLL for single-file embedding
    $dllBytes = [IO.File]::ReadAllBytes($nativeDll)
    $fs = [IO.File]::Create($coreBin)
    try {
        $gz = [IO.Compression.GZipStream]::new($fs, [IO.Compression.CompressionLevel]::Optimal)
        try { $gz.Write($dllBytes, 0, $dllBytes.Length) } finally { $gz.Dispose() }
    } finally { $fs.Dispose() }

    # 3. Shared compiler args & encrypted resource embeds
    $assetAliases = @('activity-entry','bid-input','digits','finance-glyphs','glyphs','patterns','tails')
    $sharedArgs = @('/nologo','/noconfig','/codepage:65001','/target:winexe','/platform:x64','/unsafe','/optimize+','/debug-')
    foreach ($assembly in 'System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions') {
        $sharedArgs += "/reference:$assembly.dll"
    }
    $sharedArgs += "/resource:$coreBin,Hammer.Assets.core.bin"
    for ($i = 0; $i -lt $assetAliases.Count; $i++) {
        $encFile = Join-Path $encAssetsDir ($assetAliases[$i] + '.enc')
        $sharedArgs += "/resource:$encFile,Hammer.Assets.a$i.enc"
    }
    $icon = Join-Path $base 'assets\app.ico'
    if (Test-Path -LiteralPath $icon -PathType Leaf) {
        $sharedArgs += "/win32icon:$icon", "/resource:$icon,Hammer.Assets.app.ico"
    }

    # 4. Obfuscate C# public shell (excludes SelfTests & legacy C# BidModelV2 solver)
    $publicFiles = @(Get-ChildItem -LiteralPath (Join-Path $base 'src') -Filter '*.cs' -File |
        Where-Object { $_.BaseName -notin 'SelfTests','BidModelReview','Diagnostics','InputDiagnostics','WindowDiagnostics' } |
        Sort-Object Name |
        ForEach-Object { $_.FullName })
    & python -B (Join-Path $base 'native-core\obfuscate_cs.py') --src-dir (Join-Path $base 'src') --out-dir $obfDir --files @publicFiles
    if ($LASTEXITCODE -ne 0) { throw "C# 外壳混淆失败 ($LASTEXITCODE)" }

    $obfSources = @(Get-ChildItem -LiteralPath $obfDir -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
    $manifest = Join-Path $base 'assets\app.manifest'
    $useManifest = (!$NoAdminManifest) -and (Test-Path -LiteralPath $manifest -PathType Leaf)

    $pubArgs = @($sharedArgs) + @('/define:NATIVE_CORE;PUBLIC_RELEASE', "/out:$Output")
    if ($useManifest) { $pubArgs += "/win32manifest:$manifest" }
    $pubArgs += $obfSources
    & $csc @pubArgs
    if ($LASTEXITCODE -ne 0) { throw "公开发布版 csc 编译失败 ($LASTEXITCODE)" }
    Write-Host "已生成加固单文件版 $Output"

    # 5. Optional headless verification against identical native x64 core & encrypted assets
    if ($Test -or $RenderPreview) {
        $testSources = @(Get-ChildItem -LiteralPath (Join-Path $base 'src') -Filter '*.cs' -File |
            Where-Object { $_.BaseName -notin 'BidModelReview','Diagnostics','InputDiagnostics','WindowDiagnostics' } |
            Sort-Object Name |
            ForEach-Object { $_.FullName })
        $testArgs = @($sharedArgs) + @('/define:NATIVE_CORE', "/out:$testExe") + $testSources
        & $csc @testArgs
        if ($LASTEXITCODE -ne 0) { throw "测试副本 csc 编译失败 ($LASTEXITCODE)" }
        if ($Test) { Invoke-IsolatedRun $testExe '--self-test' }
        if ($RenderPreview) { Invoke-IsolatedRun $testExe '--render-preview' }
    }
} finally {
    if (Test-Path -LiteralPath $workDir) {
        try { Remove-Item -LiteralPath $workDir -Recurse -Force } catch { }
    }
}
