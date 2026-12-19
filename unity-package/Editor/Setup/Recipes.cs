using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AgenLink.Setup
{
    /// <summary>What an Install or Update button runs, and what it tells people first.</summary>
    internal sealed class Recipe
    {
        /// <summary>Name people see, e.g. "ChatGPT (Codex)".</summary>
        public string Name;

        /// <summary>Who makes it, e.g. "OpenAI".</summary>
        public string Publisher;

        /// <summary>About how much is downloaded, e.g. "202 MB".</summary>
        public string Size;

        /// <summary>The official download page, for when the install fails.</summary>
        public string Page;

        /// <summary>The PowerShell script <see cref="Installer.Start"/> runs. Null when only a command can be shown.</summary>
        public string Script;

        /// <summary>Whether Windows will ask for permission (an administrator prompt).</summary>
        public bool AsksWindows;
    }

    /// <summary>
    /// The scripts that install and update each program. They save each official install script to a file first,
    /// then run it. They use the helpers <see cref="Installer"/> wraps around every script.
    /// </summary>
    internal static class Recipes
    {
        internal const string NodeVersion = "26.15.0";
        private const string NodeSha256X64 = "879421a4c4fc4c77a55c8e12ac1e1dadb3c4d4a52292d89d86a853468ba97f53";
        private const string NodeSha256Arm64 = "bc314197252db356d936f0e3d9c5e6f7fe3440769d1e34360994dae99cbdf32b";

        private const string ClaudeScriptUrl = "https://claude.ai/install.ps1";
        private const string CodexScriptUrl = "https://chatgpt.com/codex/install.ps1";
        private const string AntigravityScriptUrl = "https://antigravity.google/cli/install.ps1";
        private const string GitHubPage = "https://cli.github.com";
        private const string NpmCodexUpdate = "npm install -g @openai/codex@latest";

        /// <summary>The key under HKEY_CURRENT_USER holding the user's PATH. Tests use a throwaway key.</summary>
        internal static string EnvironmentKey = "Environment";

        /// <summary>The name people see for a program.</summary>
        internal static string NameOf(Program p) => Describe(p).Name;

        /// <summary>The recipe that installs <paramref name="p"/>.</summary>
        public static Recipe Install(Program p)
        {
            Recipe r = Describe(p);
            switch (p)
            {
                case Program.Node:
                    bool arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
                    string arch = arm ? "arm64" : "x64";
                    r.Script = NodeScript(
                        "https://nodejs.org/dist/v" + NodeVersion + "/node-v" + NodeVersion + "-win-" + arch + ".zip",
                        arm ? NodeSha256Arm64 : NodeSha256X64, arch);
                    break;
                case Program.Claude:
                    // Claude's installer doesn't put its folder on the PATH, so terminals couldn't find it.
                    string bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
                    r.Script = OfficialScript(ClaudeScriptUrl, "install-claude.ps1") + AddToUserPath(bin);
                    break;
                case Program.Codex:
                    r.Script = "$env:CODEX_NON_INTERACTIVE = '1'\n" + OfficialScript(CodexScriptUrl, "install-codex.ps1");
                    break;
                case Program.Antigravity:
                    r.Script = OfficialScript(AntigravityScriptUrl, "install-antigravity.ps1");
                    break;
                case Program.GitHub:
                    r.Script =
                        "$winget = Get-Command winget.exe -ErrorAction SilentlyContinue | Select-Object -First 1\n" +
                        "if (-not $winget) { throw " + Quote("Windows Package Manager (winget) isn't on this PC, so GitHub can't be installed from here. Download it from " + GitHubPage) + " }\n" +
                        "Invoke-Native $winget.Source @('install', '--id', 'GitHub.cli', '-e', '--scope', 'user', '--silent', " +
                        "'--accept-package-agreements', '--accept-source-agreements', '--disable-interactivity')\n";
                    break;
            }
            return r;
        }

        /// <summary>
        /// The recipe that updates <paramref name="p"/>, installed at <paramref name="exe"/>. Its Script is null when
        /// only a command can be shown: installs from winget, and GitHub. With no exe it installs.
        /// </summary>
        public static Recipe Update(Program p, string exe)
        {
            if (string.IsNullOrEmpty(exe) || p == Program.Node) return Install(p);

            Recipe r = Describe(p);
            if (p == Program.GitHub || IsWinget(exe)) return r;

            switch (p)
            {
                case Program.Claude:
                case Program.Antigravity:
                    r.Script = ClosedFirst(r.Name, "Invoke-Native " + Quote(exe) + " @('update')\n");
                    break;
                case Program.Codex:
                    if (!IsNpm(exe)) return Install(p);
                    r.Script = ClosedFirst(r.Name,
                        "$npm = Get-Command npm.cmd -ErrorAction SilentlyContinue | Select-Object -First 1\n" +
                        "if (-not $npm) { throw " + Quote("npm can't be found, so " + r.Name + " can't be updated from here. Run this in a terminal: " + NpmCodexUpdate) + " }\n" +
                        "Invoke-Native $npm.Source @('install', '-g', '@openai/codex@latest')\n");
                    break;
            }
            return r;
        }

        /// <summary>
        /// The command a person can type in a terminal to update <paramref name="p"/>, installed at
        /// <paramref name="exe"/>. Null for Node.js, which has no such command.
        /// </summary>
        public static string ManualCommand(Program p, string exe)
        {
            bool winget = IsWinget(exe);
            switch (p)
            {
                case Program.Claude:
                    return winget ? "winget upgrade --id Anthropic.ClaudeCode -e" : "claude update";
                case Program.Codex:
                    if (winget) return "winget upgrade --id OpenAI.Codex -e";
                    return IsNpm(exe) ? NpmCodexUpdate : "irm " + CodexScriptUrl + " | iex";
                case Program.Antigravity:
                    return winget ? "winget upgrade --id Google.AntigravityCLI -e" : "agy update";
                case Program.GitHub:
                    return "winget upgrade --id GitHub.cli -e";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Adds <paramref name="folder"/> to the user's PATH in the registry, keeping the value unexpanded and its type
        /// as it was, by the same rule as <see cref="Installer.AddToPath"/>. Then tells Windows, so terminals opened
        /// afterwards see it.
        /// </summary>
        internal static string AddToUserPath(string folder)
        {
            return "$folder = " + Quote(folder) + "\n" +
@"$wanted = $folder.Trim().TrimEnd('\').ToLowerInvariant()
$key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey(" + Quote(EnvironmentKey) + @")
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
        Add-Type -Namespace AgenLinkSetup -Name Win32 -MemberDefinition '[DllImport(""user32.dll"", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);'
        $result = [UIntPtr]::Zero
        [void][AgenLinkSetup.Win32]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
    } catch {
        Write-Log 'Could not tell Windows about the new PATH. If a new terminal can''t find the program, sign out of Windows and back in.'
    }
}
";
        }

        /// <summary>
        /// Does nothing when that Node version is already there. Otherwise downloads Node's zip, checks it against
        /// <paramref name="sha256"/> (a mismatch deletes it and fails), unpacks it beside the target, then renames it to
        /// AgenLink\node\&lt;version&gt;. Other versions are left alone.
        /// </summary>
        internal static string NodeScript(string url, string sha256, string arch)
        {
            string target = Path.Combine(Installer.Root, "node", NodeVersion);
            return "$zip = Join-Path $here 'node.zip'\n" +
                   "$target = " + Quote(target) + "\n" +
                   "$inner = " + Quote("node-v" + NodeVersion + "-win-" + arch) + "\n" +
                   "if (Test-Path -LiteralPath (Join-Path $target 'node.exe')) {\n" +
                   "    Write-Log 'This Node.js version is already installed.'\n" +
                   "    return\n" +
                   "}\n" +
                   "Save-File " + Quote(url) + " $zip\n" +
                   "if ((Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash -ne " + Quote(sha256) + ") {\n" +
@"    Remove-Item -LiteralPath $zip -Force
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
";
        }

        private static Recipe Describe(Program p)
        {
            switch (p)
            {
                case Program.Node:
                    return new Recipe { Name = "Node.js", Publisher = "the Node.js project", Size = "41 MB", Page = "https://nodejs.org/en/download" };
                case Program.Claude:
                    return new Recipe { Name = "Claude", Publisher = "Anthropic", Size = "315 MB", Page = "https://code.claude.com/docs/en/setup" };
                case Program.Codex:
                    return new Recipe { Name = "ChatGPT (Codex)", Publisher = "OpenAI", Size = "202 MB", Page = "https://github.com/openai/codex" };
                case Program.Antigravity:
                    return new Recipe { Name = "Gemini (Antigravity)", Publisher = "Google", Size = "300 MB", Page = "https://antigravity.google/cli" };
                default:
                    return new Recipe { Name = "GitHub", Publisher = "GitHub", Size = "15 MB", Page = GitHubPage };
            }
        }

        /// <summary>Saves an official install script to a file in the run folder, then runs it.</summary>
        private static string OfficialScript(string url, string fileName)
        {
            return "$script = Join-Path $here " + Quote(fileName) + "\n" +
                   "Save-Script " + Quote(url) + " $script\n" +
                   "Invoke-Script $script\n";
        }

        /// <summary>
        /// An update fails when the program's file is in use. Only then, judged by what the run printed, the failure
        /// says what to close.
        /// </summary>
        private static string ClosedFirst(string name, string script)
        {
            return "try {\n" + script + "} catch {\n" +
                   "    $err = $_\n" +
                   "    $said = $err.Exception.Message\n" +
                   "    try { $said = [IO.File]::ReadAllText($log) + ' ' + $said } catch { }\n" +
                   "    if ($said -match " + Quote(InUsePattern) + ") {\n" +
                   "        throw ($err.Exception.Message + ' ' + " + Quote("If " + name + " is open in another window or terminal, close it and try again.") + ")\n" +
                   "    }\n" +
                   "    throw $err\n}\n";
        }

        /// <summary>What Windows, Node and npm print when a file can't be replaced because a program has it open.</summary>
        private const string InUsePattern = "being used by another process|EBUSY|resource busy or locked|ETXTBSY|text file busy";

        private static bool IsWinget(string exe) =>
            exe != null && exe.IndexOf(@"\Microsoft\WinGet\", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsNpm(string exe) =>
            exe != null && exe.IndexOf(@"\node_modules\", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// A PowerShell string literal that reads exactly <paramref name="text"/>. PowerShell also takes the curly
        /// single quotes as quote marks, so those are doubled too.
        /// </summary>
        private static string Quote(string text)
        {
            var b = new System.Text.StringBuilder("'");
            foreach (char c in text)
            {
                b.Append(c);
                if (c == '\'' || c == '‘' || c == '’' || c == '‚' || c == '‛') b.Append(c);
            }
            return b.Append('\'').ToString();
        }
    }
}
