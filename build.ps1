[CmdletBinding()]
param(
    [switch]$Test,
    [string]$DotnetPath = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
$buildCache = Join-Path $repoRoot 'cache/build'
$publishDirectory = Join-Path $repoRoot 'app'
$reportDirectory = Join-Path $repoRoot 'artifacts'
$bundleDirectory = Join-Path $repoRoot 'cache/runtime-bundles'

$buildEnvironment = @{
    DOTNET_CLI_HOME = (Join-Path $buildCache 'dotnet-home')
    NUGET_PACKAGES = (Join-Path $buildCache 'nuget-packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $buildCache 'nuget-http')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $buildCache 'nuget-plugins')
    TEMP = (Join-Path $buildCache 'tmp')
    TMP = (Join-Path $buildCache 'tmp')
    DOTNET_BUNDLE_EXTRACT_BASE_DIR = $bundleDirectory
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    DOTNET_NOLOGO = '1'
}

$previousEnvironment = @{}
try {
    foreach ($name in $buildEnvironment.Keys) {
        $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $buildEnvironment[$name], 'Process')
    }
    foreach ($name in @('DOTNET_CLI_HOME', 'NUGET_PACKAGES', 'NUGET_HTTP_CACHE_PATH', 'NUGET_PLUGINS_CACHE_PATH', 'TEMP', 'DOTNET_BUNDLE_EXTRACT_BASE_DIR')) {
        New-Item -ItemType Directory -Path $buildEnvironment[$name] -Force | Out-Null
    }

    $projectPath = Join-Path $repoRoot 'src/WeChatReplyAssistant.csproj'
    & $DotnetPath publish $projectPath -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o $publishDirectory
    if ($LASTEXITCODE -ne 0) { throw "Publish failed (exit code $LASTEXITCODE)." }

    if ($Test) {
        New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
        $reportPath = Join-Path $reportDirectory ('self-test-' + [Guid]::NewGuid().ToString('N') + '.json')
        $programPath = Join-Path $publishDirectory 'WeChatReplyAssistant.exe'
        $process = Start-Process -FilePath $programPath -WorkingDirectory $repoRoot -ArgumentList @('--self-test', ('"' + $reportPath + '"')) -WindowStyle Hidden -PassThru -Wait
        if (!(Test-Path -LiteralPath $reportPath)) { throw "Self-test did not write a report (exit code $($process.ExitCode))." }
        $results = @(Get-Content -LiteralPath $reportPath -Raw -Encoding utf8 | ConvertFrom-Json)
        $results | Format-Table Name, Passed -AutoSize
        Write-Host "Test report: $reportPath"
        if ($process.ExitCode -ne 0 -or $results.Count -eq 0 -or @($results | Where-Object { !$_.Passed }).Count -gt 0) {
            throw "Self-test failed (exit code $($process.ExitCode))."
        }
    }
}
finally {
    foreach ($name in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process')
    }
}
