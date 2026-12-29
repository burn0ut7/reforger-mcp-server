# Starts a diagnostic server or client that stays out of the user's way: no console window, no error dialogs, and a client
# behind the other windows that does not take the mouse. Prints the process ID and the folder of its logs.
#   scripts/start-game.ps1 server -Profile C:/temp/run1 -GameArguments '-server','worlds/Test.ent','-addons','0123456789ABCDEF'
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('server', 'client')][string]$Kind,
    [Parameter(Mandatory)][string]$Profile,
    [string[]]$GameArguments = @(),
    [string]$Executable
)
$ErrorActionPreference = 'Stop'
if (-not $Executable) {
    $common = Join-Path ${env:ProgramFiles(x86)} 'Steam/steamapps/common'
    $Executable = if ($Kind -eq 'server') { "$common/Arma Reforger Server/ArmaReforgerServerDiag.exe" } else { "$common/Arma Reforger/ArmaReforgerSteamDiag.exe" }
}
# The normal game is protected by anti-cheat and has none of these options.
if ([IO.Path]::GetFileName($Executable) -notin 'ArmaReforgerServerDiag.exe', 'ArmaReforgerSteamDiag.exe') { throw 'Only the diagnostic server and client can be started.' }
if (-not (Test-Path -LiteralPath $Executable)) { throw "Not found: $Executable. Pass -Executable." }
$Profile = [IO.Path]::GetFullPath($Profile)
$quiet = @('-nothrow') + $(if ($Kind -eq 'client') { '-window', '-nofocus', '-forceupdate' })
$all = $GameArguments + @($quiet | Where-Object { $_ -and $GameArguments -notcontains $_ }) + '-profile' + $Profile
$line = ($all | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_.Replace('"', '\"').TrimEnd('\') + '"' } else { $_ } }) -join ' '
$process = Start-Process -FilePath $Executable -ArgumentList $line -WorkingDirectory (Split-Path $Executable) -WindowStyle $(if ($Kind -eq 'server') { 'Hidden' } else { 'Normal' }) -PassThru
[pscustomobject]@{ processId = $process.Id; logs = "$Profile/logs" } | ConvertTo-Json -Compress
