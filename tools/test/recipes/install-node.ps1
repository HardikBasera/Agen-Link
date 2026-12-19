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
$zip = Join-Path $here 'node.zip'
$target = 'C:\Users\YOU\AppData\Local\AgenLink\node\26.15.0'
$inner = 'node-v26.15.0-win-x64'
if (Test-Path -LiteralPath (Join-Path $target 'node.exe')) {
    Write-Log 'This Node.js version is already installed.'
    return
}
Save-File 'https://nodejs.org/dist/v26.15.0/node-v26.15.0-win-x64.zip' $zip
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash -ne '879421a4c4fc4c77a55c8e12ac1e1dadb3c4d4a52292d89d86a853468ba97f53') {
    Remove-Item -LiteralPath $zip -Force
    throw 'The Node.js download was damaged: its checksum is wrong. It was deleted. Please try again.'
}
$parent = Split-Path -Parent $target
New-Item -ItemType Directory -Force -Path $parent | Out-Null
$unpack = Join-Path $parent ('unpack-' + [Guid]::NewGuid().ToString('N'))
try {
    Write-Log 'Unpacking Node.js'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpack)
    $unpacked = Join-Path $unpack $inner
    if (-not (Test-Path -LiteralPath (Join-Path $unpacked 'node.exe'))) { throw 'The Node.js download did not hold node.exe.' }
    # A folder without node.exe is a broken leftover; a working one returned above.
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
    Move-Item -LiteralPath $unpacked -Destination $target
} finally {
    if (Test-Path -LiteralPath $unpack) { Remove-Item -LiteralPath $unpack -Recurse -Force }
    Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
}
Write-Log 'Node.js is ready.'

    } *>&1 | ForEach-Object { Write-Log ([string]$_) }
    $code = 0
} catch {
    Write-Log ('Failed: ' + $_.Exception.Message)
}
Set-Content -LiteralPath (Join-Path $here 'exit.txt') -Value $code -Encoding ASCII
exit $code
