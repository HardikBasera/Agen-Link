$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$here = $PSScriptRoot
$log = Join-Path $here 'log.txt'
# A log line that can't be written, say while a virus scanner holds the file, must not fail the install.
function Write-Log([string]$text) {
    try { Add-Content -LiteralPath $log -Value $text -Encoding UTF8 }
    catch { Start-Sleep -Milliseconds 100; try { Add-Content -LiteralPath $log -Value $text -Encoding UTF8 } catch { } }
}
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

function Save-File([string]$url, [string]$file) {
    Write-Log ('Downloading ' + $url)
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $file
}

# Downloads an install script to a file. A web page in its place, such as a sign-in or error page, is not a script.
function Save-Script([string]$url, [string]$file) {
    Save-File $url $file
    $text = [IO.File]::ReadAllText($file)
    if ($text.TrimStart().StartsWith('<')) { throw ('The address gave a web page, not an install script: ' + $url) }
}

# Runs a program, logs what it prints, and fails when it ends with an error code. Its input is empty and closed:
# otherwise it reads this run's console, which nobody sees, and a question would wait for good.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    $null | & $exe @arguments 2>&1 | ForEach-Object { Write-Log ([string]$_) }
    if ($LASTEXITCODE -ne 0) { throw ('{0} ended with code {1}.' -f [IO.Path]::GetFileName($exe), $LASTEXITCODE) }
}

# Runs a downloaded script in its own PowerShell, so its exit or errors can't end this one early.
function Invoke-Script([string]$file) {
    $quoted = $file -replace '[''‘’‚‛]', '$0$0'
    $command = "`$ProgressPreference = 'SilentlyContinue'; & '" + $quoted + "'; exit `$LASTEXITCODE"
    Invoke-Native (Join-Path $PSHOME 'powershell.exe') @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', $command)
}

$code = 1
try {
    & {
$winget = Get-Command winget.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $winget) { throw 'Windows Package Manager (winget) isn''t on this PC, so GitHub can''t be installed from here. Download it from https://cli.github.com' }
Invoke-Native $winget.Source @('install', '--id', 'GitHub.cli', '-e', '--scope', 'user', '--silent', '--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity')

    } *>&1 | ForEach-Object { Write-Log ([string]$_) }
    $code = 0
} catch {
    Write-Log ('Failed: ' + $_.Exception.Message)
}
Set-Content -LiteralPath (Join-Path $here 'exit.txt') -Value $code -Encoding ASCII
exit $code
