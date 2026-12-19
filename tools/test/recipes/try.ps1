# Runs one exported install script the way Agen-Link's installer does, on a clean machine (see
# .github/workflows/installers.yml). Not for a PC you use: it really installs the program.
#   try.ps1 <node|claude|codex|antigravity|github>
param([Parameter(Mandatory = $true)][string]$Program)
$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot ("install-$Program.ps1")
$folder = Join-Path $env:RUNNER_TEMP ("agenlink\$Program")
New-Item -ItemType Directory -Force $folder | Out-Null

# The exported files name the home folder C:\Users\YOU; nothing else is changed.
$text = [IO.File]::ReadAllText($source).Replace('C:\Users\YOU', $env:USERPROFILE)
$run = Join-Path $folder 'run.ps1'
[IO.File]::WriteAllText($run, $text, (New-Object Text.UTF8Encoding $true))

$exe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$started = Get-Date
$process = Start-Process -FilePath $exe -WorkingDirectory $folder -NoNewWindow -Wait -PassThru `
    -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $run + '"'))
"install-$Program.ps1 ended with code $($process.ExitCode) after $([int]((Get-Date) - $started).TotalSeconds) s"

"----- log.txt -----"
$log = Join-Path $folder 'log.txt'
if (Test-Path $log) { Get-Content $log } else { "(no log was written)" }
"-------------------"

# The user PATH as it is stored, after this program: the last step of the workflow says which install changed what.
$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment')
$path = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
$kind = if ($key.GetValueNames() -contains 'Path') { $key.GetValueKind('Path').ToString() } else { 'none' }
[IO.File]::WriteAllText((Join-Path $env:RUNNER_TEMP "agenlink\path-after-$Program.txt"), $path)
"User PATH after $Program ($kind): $path"

$exit = Join-Path $folder 'exit.txt'
if (-not (Test-Path $exit)) { throw "install-$Program.ps1 wrote no exit.txt" }
$code = (Get-Content $exit -Raw).Trim()
if ($code -ne '0') { throw "install-$Program.ps1 failed (exit.txt says $code)" }
