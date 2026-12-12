param(
    [Parameter(Mandatory = $true)][string]$OfficialPluginOutput,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$Overlay
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$OfficialPluginOutput = (Resolve-Path -LiteralPath $OfficialPluginOutput).Path
$frameworkStage = Join-Path $repository "out\Framework\$Configuration"
[string[]]$arguments = @('build', (Join-Path $repository 'Gkms.sln'), '-c', $Configuration, '--nologo', '-v', 'quiet', "-p:StageRoot=$frameworkStage")
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "Framework build failed: $LASTEXITCODE" }
[string[]]$arguments = @('build', (Join-Path $PSScriptRoot 'Gkms.Tests.csproj'), '-c', $Configuration, '--nologo', '-v', 'quiet', '-p:BuildProjectReferences=false', "-p:OfficialPluginOutput=$OfficialPluginOutput")
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "Integration test build failed: $LASTEXITCODE" }
$work = Join-Path (Join-Path $repository 'out\Integration') ([Guid]::NewGuid().ToString('N'))
$runtime = Join-Path $work 'gakumas-local\re'
[void](New-Item -ItemType Directory -Path $runtime -Force)
foreach ($source in @((Join-Path $frameworkStage 'gakumas-local\re'), (Join-Path $OfficialPluginOutput 'gakumas-local\re'))) {
    foreach ($entry in Get-ChildItem -LiteralPath $source -Force) {
        Copy-Item -LiteralPath $entry.FullName -Destination $runtime -Recurse -Force
    }
}
Copy-Item -LiteralPath (Join-Path $OfficialPluginOutput 'plugin-packages') -Destination (Join-Path $work 'plugin-packages') -Recurse
$tests = Join-Path $PSScriptRoot "bin\$Configuration\net6.0\Gkms.Tests.dll"
$plugins = Join-Path $runtime 'plugins'
[string[]]$arguments = @($tests, $plugins, $work)
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "Integration suite failed: $LASTEXITCODE" }
if ($Overlay) {
    # Rebuild the same project after changing only its manifest. CoreCompile can
    # be up-to-date, but the SDK validation must still reject invalid metadata.
    $probe = Join-Path $work 'probe.plugin.json'
    $example = Join-Path $PSScriptRoot 'Gkms.ExamplePlugin.csproj'
    function Test-ManifestCase([hashtable]$Manifest, [string]$ErrorCode = '') {
        $Manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $probe -Encoding utf8
        [string[]]$build = @('build', $example, '-c', $Configuration, '--no-restore', '--no-dependencies', '--nologo', '-v', 'quiet', "-p:GkmsPluginManifest=$probe")
        $output = & dotnet @build
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne 0) {
            if (!$ErrorCode -or ($output -join ' ') -notmatch $ErrorCode) { throw "Unexpected SDK build error: $output" }
        } elseif ($ErrorCode) { throw "SDK accepted invalid manifest, expected $ErrorCode" }
    }
    Test-ManifestCase @{category='汉化资源'}
    Test-ManifestCase @{category='画面与窗口'; tags=@(); minimumFrameworkVersion='2.0.8'}
    Test-ManifestCase @{category='摄影与镜头'; tags=@('摄影')}
    Test-ManifestCase @{category='游戏辅助'; tags=@('HIF','回忆卡','培育')}
    Test-ManifestCase @{category='开发工具'; tags=@('A','B','C','D','E')}
    Test-ManifestCase @{} 'GKMS001'
    Test-ManifestCase @{category='工具'} 'GKMS001'
    Test-ManifestCase @{category='其他'; tags=@('A') * 6} 'GKMS002'
    Test-ManifestCase @{category='其他'; tags='HIF'} 'GKMS002'
    Test-ManifestCase @{category='其他'; tags=@(' ')} 'GKMS002'
    Test-ManifestCase @{category='其他'; minimumFrameworkVersion='2.0'} 'GKMS004'
    Test-ManifestCase @{category='其他'; tags=@('A') * 5}
    Write-Output 'SDK build PASS: six categories, tag limit, minimum framework and incremental rebuilds.'
    $parameters = @{ Configuration = $Configuration; Tests = $true }
    & (Join-Path $repository 'Bridge\Build-Native.ps1') @parameters
    if (-not $? -or $LASTEXITCODE -ne 0) { throw "Native fixture build failed: $LASTEXITCODE" }
    function Invoke-SpecialistTest([string]$Mode, [string[]]$TestArguments) {
        [string[]]$testCommand = @($tests, $Mode) + $TestArguments
        & dotnet @testCommand
        if ($LASTEXITCODE -ne 0) { throw "$Mode failed: $LASTEXITCODE" }
    }
    Invoke-SpecialistTest '--native' @((Join-Path $PSScriptRoot 'obj\native\NativeFixture.dll'))
    Invoke-SpecialistTest '--window' @($plugins, (Join-Path $work 'window-matrix'))
    Invoke-SpecialistTest '--review-catalog' @($work)
    Invoke-SpecialistTest '--review-diagnostics' @($work, $plugins)
    Invoke-SpecialistTest '--independent-review' @($work, $plugins)
    Invoke-SpecialistTest '--review-window' @($work, (Join-Path $frameworkStage 'version.dll'), $plugins)
    [string[]]$arguments = @($tests, '--overlay', $plugins, $work)
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "Overlay verification failed: $LASTEXITCODE" }
    [string[]]$arguments = @($tests, '--manager-ui', $work)
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "Manager UI verification failed: $LASTEXITCODE" }
}
Write-Output "Integration artifacts: $work"
