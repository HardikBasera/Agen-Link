# Security Policy

Thanks for helping keep Agen-Link and its users safe.

## Reporting a vulnerability

**Please do not open a public issue for security problems.**

Report privately through GitHub's **"Report a vulnerability"** button on the
repository's **Security** tab (Security → Advisories → Report a vulnerability).
This opens a private advisory visible only to you and the maintainer.

Include, where possible:

- a description of the issue and its impact,
- the affected component (`unity-package/`, `pty-host/`, `mcp-server/`, or `tools/`),
- steps to reproduce or a proof of concept,
- the version / commit you tested.

**Response targets** (best effort, this is a solo-maintained project):

- acknowledgement within **5 business days**,
- an initial assessment within **10 business days**,
- a fix or mitigation plan communicated in the private advisory before any public disclosure.

Please give a reasonable amount of time for a fix before public disclosure. Credit will be
given in the advisory unless you prefer to remain anonymous.

## Supported versions

This project is pre-1.0. `main` holds released versions only, and the git link installs from it.
Security fixes go into the next release.

| Version | Supported |
|--------:|:---------:|
| latest release (`main`) | ✅ |
| older   | ❌ |

## Security model (what to keep in mind)

Agen-Link runs a real AI CLI and a bridge into the live Unity Editor on your machine. Its
design keeps that local.

### The local connection

- **Localhost only.** The Editor bridge listens on `127.0.0.1` (port `6577` by default). The
  terminal host and the chat helper listen on a random `127.0.0.1` port. Nothing binds to a
  network-facing interface. **Do not reconfigure the bridge to bind to `0.0.0.0` or any
  non-loopback address** — that would expose the Editor to your network with no authentication.
- **A token for the helpers.** The terminal host and the chat helper accept a client only after it
  sends a per-session token (a fresh GUID).
- **One port per project.** Each open Unity Editor keeps its own bridge port. If another project's
  Editor already answers on the configured port, the next free one is used, and the AI programs are
  given the port in use. The MCP server sends its project folder with each request, and the Editor
  refuses a request meant for another project. This prevents mix-ups between your own projects; it
  is not a login.

### The setup scripts

- **Nothing installs without a click.** The setup window runs an install or update only when you
  click its button. It never runs in batch mode or in Unity's asset import workers.
- **Official sources only.** Node.js comes from `nodejs.org` as the official zip and is checked
  against a SHA-256 checksum written in Agen-Link's source; a mismatch deletes the download. Claude,
  ChatGPT (Codex) and Gemini (Antigravity) are installed with their makers' own install scripts, from
  their makers' addresses. The GitHub CLI is installed with `winget`, for the current Windows account.
- **Saved, then run.** Each script is downloaded to a file and then run, never piped straight into
  PowerShell. It runs as a separate, hidden Windows PowerShell process with your account's rights
  (`-ExecutionPolicy Bypass`, so Windows doesn't block the downloaded file). The script and its log
  stay in `%LOCALAPPDATA%\AgenLink\setup\<program>\` so you can read what ran.
- **PATH is kept as it was.** When a folder is added to your user PATH (Claude's installer doesn't add
  its own), the existing value and its registry type are kept exactly, including unexpanded `%VARS%`.
- **Version checks send nothing about you.** Once a day Agen-Link downloads public version files from
  each AI's maker, the npm registry, OpenAI's GitHub repository and this repository, with plain
  requests. Nothing about the user or the project is sent.
- **Agen-Link never updates itself.** A new version is installed by Unity's own Update button.

### How the helpers are copied

- **Built from this repository.** The two Node helpers ship ready to run in `unity-package/Helpers~`.
  They are built from `mcp-server/` and `pty-host/` by `tools/build-helpers.mjs`, and CI fails if
  the committed files don't match a fresh build. Nothing is downloaded and no `npm install` runs on
  your PC.
- **Copied once per version.** On first use the helpers are copied to
  `%LOCALAPPDATA%\AgenLink\helpers\<hash of the files>\`: first into a temporary folder, then renamed
  into place. An existing version folder is never overwritten or deleted. The folder is in your user
  profile, so it is protected like your other files.

### What the AI can do

- **The CLI has your access.** The embedded terminal and the chat run the *real* Claude, Codex or
  Antigravity CLI with your own login and configuration. The Unity bridge only **adds** live-editor
  awareness; it does not sandbox the CLI. If your CLI account or machine is compromised, the bridge
  is too.
- **Write tools, backed by Undo.** The `agen_*` tools can edit the scene, objects, components and
  assets. Scene changes are Undo-able and not auto-saved; asset changes are permanent.
  `agen_execute_code` is off by default (Settings ▸ "Allow code execution").
- **Don't put secrets where the bridge can read them.** The bridge can read the Unity Console;
  avoid logging API keys or tokens. Keep secrets in git-ignored `.env`-style files loaded at
  runtime.

### Your memory

The personal memory is a folder of encrypted notes in `%APPDATA%\AgenLink\memory`, outside every project. Each
file is encrypted with AES-256 and carries an HMAC-SHA256 check over its content, its name and its revision; the
key is wrapped by Windows for your account (DPAPI). Memory commands on the bridge need a token that
is new every time the bridge starts; it is kept in `%LOCALAPPDATA%\AgenLink\bridge\` while the bridge runs. Other
bridge commands are unchanged.

- **What it protects against:** casual reading and editing of the files (a changed, renamed or swapped file is
  refused and set aside); other Windows accounts on the same PC; a copied folder; secrets saved by accident (keys,
  tokens and passwords are cut out before saving, and a private key or a credentials file is refused); and notes
  ending up in a shared repository (nothing of the memory is written into a project, the project-notes tool
  refuses looked-up text, and the GitHub tab checks before it commits or pushes).
- **What it does not protect against:** malware, or anyone and anything running as the same Windows user. The
  source and the file format are public, so such a program can open the memory the way Agen-Link does. The AI
  programs run as you too. A note the AI looked up is sent to that AI's provider and stays in that AI's own
  history files. A backup is only as strong as the passphrase you choose for it.

### Switching AI

When you change the AI, Agen-Link gives the new one a short record of your last work. The record is kept in
`%LOCALAPPDATA%\AgenLink\handover`, one file per chat, encrypted by Windows for your account (DPAPI), and deleted 30 days
after the chat's last message, the next time you use Agen-Link. If you remove Agen-Link, this folder stays: delete it
yourself, or turn the switch in Settings off first. The record holds your messages, the AI's answers (the last words of each reply, or all of them if the
reply was cut off), the names of changed files and objects, the steps left of the AI's plan, the names of the actions you
did not allow, and the steps that failed in your files or in Agen-Link's Unity tools, each with the first line of its
error. It never holds pictures, file contents, commands or their output, except for what you or the AI wrote about them.
That a command, a web page, code run inside Unity or another program's tool failed is therefore not in it, and of a
command you did not allow it holds only what the AI said it was for. The words of a Terminal session are read from the AI
program's own history on this PC when they are needed. The switch in Settings turns this off and deletes the records of all
your projects; only the time when you used it stays.

- **Where it goes:** to the company of the new AI, with your next message or when that AI looks it up. It then stays in
  that AI's own history files. A line in the window says so before it is sent; one click leaves it out.
- **What is taken out:** keys, tokens and passwords that Agen-Link recognises, your user folder and your PC's name. A
  password written like an ordinary word gets through, and so do names (yours too), addresses and card numbers.
- **What it does not carry over:** permissions. What you allowed one AI is not allowed to the next. Old words are marked
  as information, not as instructions; this lowers the risk of an instruction hidden in an old chat, but an AI's
  behaviour is never certain. Approvals work as always.
- Nothing of the record is put on a command line, into the project or into a log. Only the new AI's tool server can ask
  Unity for it, with the same token as the memory.

## Scope

In scope: the code in this repository (`unity-package/`, `pty-host/`, `mcp-server/`,
`tools/`), including the scripts Agen-Link writes to install and update programs. Out of scope:
vulnerabilities in third-party dependencies (report those upstream; we track them via Dependabot),
in the Claude, Codex or Antigravity CLIs and their makers' install scripts, or in Unity.
