#requires -Version 7.0
param(
    [string]$Configuration = (Join-Path $PSScriptRoot '../configuration.json'),
    [string]$Baseline
)
$ErrorActionPreference = 'Stop'
$configFile = Get-Item -LiteralPath $Configuration
$config = Get-Content -LiteralPath $configFile.FullName -Raw | ConvertFrom-Json -AsHashtable
if (!$config.targets.Count) { throw 'No configured executable targets.' }
$previous = @{}
if ($Baseline) {
    $record = Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json -AsHashtable
    if ($record.schemaVersion -ne 1 -or !$record.targets.Count) { throw 'Invalid baseline report.' }
    $previous = $record.targets
}
$targets = [ordered]@{}
foreach ($name in $config.targets.Keys) {
    $path = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($config.targets[$name]), $configFile.DirectoryName)
    $file = Get-Item -LiteralPath $path
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $targets[$name] = [ordered]@{ version = $file.VersionInfo.FileVersion; sha256 = $hash }
}
$changed = @(if ($Baseline) {
    foreach ($name in (@($previous.Keys) + @($targets.Keys) | Sort-Object -Unique)) {
        if (!$previous.Contains($name) -or !$targets.Contains($name) -or $previous[$name].sha256 -ne $targets[$name].sha256) { $name }
    }
})
[ordered]@{ schemaVersion = 1; targets = $targets; changedTargets = $changed } | ConvertTo-Json -Depth 4
if ($changed.Count) { exit 2 }
exit 0
