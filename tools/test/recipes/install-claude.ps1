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
$script = Join-Path $here 'install-claude.ps1'
Save-Script 'https://claude.ai/install.ps1' $script
Invoke-Script $script
$folder = 'C:\Users\YOU\.local\bin'
$wanted = $folder.Trim().TrimEnd('\').ToLowerInvariant()
$key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
$changed = $false
try {
    $current = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    $kind = [Microsoft.Win32.RegistryValueKind]::ExpandString
    if ($key.GetValueNames() -contains 'Path') { $kind = $key.GetValueKind('Path') }
    $present = $false
    foreach ($entry in $current.Split(';')) {
        foreach ($form in @($entry, [Environment]::ExpandEnvironmentVariables($entry))) {
            if ($form.Trim().TrimEnd('\').ToLowerInvariant() -eq $wanted) { $present = $true }
        }
    }
    if ($present) {
        Write-Log 'The folder is already on your PATH.'
    } else {
        if ($current.Length -eq 0) { $new = $folder } elseif ($current.EndsWith(';')) { $new = $current + $folder } else { $new = $current + ';' + $folder }
        $key.SetValue('Path', $new, $kind)
        $changed = $true
        Write-Log 'Added the folder to your PATH.'
    }
} finally {
    $key.Close()
}
if ($changed) {
    try {
        Add-Type -Namespace AgenLinkSetup -Name Win32 -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);'
        $result = [UIntPtr]::Zero
        [void][AgenLinkSetup.Win32]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
    } catch {
        Write-Log 'Could not tell Windows about the new PATH. If a new terminal can''t find the program, sign out of Windows and back in.'
    }
}

    } *>&1 | ForEach-Object { Write-Log ([string]$_) }
    $code = 0
} catch {
    Write-Log ('Failed: ' + $_.Exception.Message)
}
Set-Content -LiteralPath (Join-Path $here 'exit.txt') -Value $code -Encoding ASCII
exit $code
