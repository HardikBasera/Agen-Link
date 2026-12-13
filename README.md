# Agen-Link

> Run a real AI coding CLI **inside the Unity Editor** — **Claude Code**, **Antigravity** (formerly Google Gemini), or **Codex** — wired to a **live MCP bridge** so the AI can see and act on your open Editor.

[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/HardikBasera/Agen-Link)](https://github.com/HardikBasera/Agen-Link/releases)
![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![Unity 2021.3+](https://img.shields.io/badge/Unity-2021.3%2B-black)

## About

**Agen-Link** embeds a real terminal — running the **Claude Code**, **Antigravity** (`agy`; formerly Google Gemini), or **Codex** CLI — directly in a Unity Editor window, and connects it to a **live MCP bridge**. Through that bridge the AI can read and act on your open Editor: Console logs, compile errors, the scene hierarchy, assets, a project knowledge graph, and a one-click scene-optimization auditor. You can also browse your past AI sessions, map your project as a graph, and back the whole project up to GitHub — all without leaving Unity.

Most MCP setups have an **external** chat app drive Unity. Agen-Link **inverts that**: *Unity hosts the CLI*, and the MCP server is the AI's window back into the live Editor.

> **It's your real CLI — you keep everything.** Agen-Link launches the *actual* Claude Code, Antigravity, or Codex CLI, not a stripped-down copy. Your login / subscription, skills, plugins, slash-commands, and config all work exactly as they do in a normal terminal — so you lose no features and your workflow doesn't change. Agen-Link only **adds** the live Unity connection on top. If you already use the CLI outside Unity, you use it the same way here.

`Window ▸ Agen-Link` opens a six-tab panel. Chat and Terminal share the first tab; choose between them in **Settings ▸ View**.

- **Chat** — a simple message box for Claude, ChatGPT or Gemini, with approvals in plain English, pictures and documents by paste or drop, and one-click undo. New installs start here.
- **Terminal** — the embedded AI CLI (Claude, Antigravity — formerly Google Gemini — or Codex). The session **survives script recompiles** (it reconnects and replays).
- **Analysis** — one-click scene + asset optimization audit, play-mode performance profiling, and safe, Undo-able auto-fixes.
- **History** — a read-only browser of your past AI conversations for this project, grouped by date.
- **Neuron** — a live, Assets-only knowledge graph of your scripts / prefabs / scenes, auto-grouped into named "systems".
- **GitHub** — whole-project backup with a browser sign-in (no passwords typed into Unity).
- **Settings** — choose the CLI, font size, bridge port, and tool paths.

> **Platform:** Windows 10/11. **Unity:** 2021.3+ (tested on 2022.3 LTS and Unity 6).

## Requirements

**Install these yourself first** (one time per PC):

| Tool | How to install | Why |
|------|----------------|-----|
| **Unity 2021.3+** | [unity.com/download](https://unity.com/download) (via Unity Hub) | the editor Agen-Link plugs into |
| **Node.js 20+** | [nodejs.org](https://nodejs.org) | runs the MCP server and the terminal host |
| **An AI CLI** (at least one) | see below | the Terminal tab needs Claude, Antigravity (formerly Google Gemini), and/or Codex |

**AI CLI — install at least one of these:**

- **Claude Code** — in any terminal:
  ```powershell
  npm install -g @anthropic-ai/claude-code
  ```
  Then run `claude` once and log in.

- **Antigravity (`agy`, formerly Google Gemini)** — install the Antigravity CLI from
  [antigravity.google/docs/cli-install](https://antigravity.google/docs/cli-install), then run `agy`
  once to sign in.

- **Optional — [Codex CLI](https://developers.openai.com/codex/cli)** (`npm i -g @openai/codex`, or
  the Windows installer) if you want to drive Unity with Codex instead of Claude or Antigravity.
  Sign in with `codex` once before using it in the Terminal tab.

**You do _not_ need to pre-install these — `setup.cmd` (next section) handles them for you:**

- **GitHub CLI (`gh`)** — installed automatically (used only by the GitHub backup tab).
- **`node-pty`** (the native terminal engine) and the **MCP server build** — downloaded / built automatically.

## Install

Setup has two parts: **one-time** steps you do once per PC, and **per-project** steps you repeat in every Unity project where you want Agen-Link.

### Part A — one time per PC

1. **Install the requirements above** — Unity, Node 20+, and at least one AI CLI (Claude, Antigravity — formerly Google Gemini — and/or Codex).

2. **Download Agen-Link** — clone the repo, or click the green **`Code ▸ Download ZIP`** button above and extract it to a permanent location. (Don't move or rename the folder after setup — the helpers are found by their location.)

3. **Run the setup** — open the `install` folder and **double-click `setup.cmd`**. A console window opens, does its work, and **stays open at the end** so you can read the result.

   <details>
   <summary><b>What does <code>setup.cmd</code> actually do?</b> (nothing hidden — click to expand)</summary>

   `setup.cmd` is a tiny launcher that runs `install/lib/setup.ps1`. That script:

   1. **Builds the MCP server** — `npm install` then `npm run build` in `mcp-server/`.
   2. **Installs the terminal host** — `npm install` in `pty-host/` (this fetches the native **`node-pty`**).
   3. **Installs the GitHub CLI (`gh`)** via `winget`, *if* it isn't already installed (for the GitHub tab).
   4. **Checks** whether the optional **Antigravity** (formerly Google Gemini) CLI is present (it doesn't install it).

   It only **builds and installs the local helpers** — it never edits your Unity projects and binds nothing to the network. It uses `-ExecutionPolicy Bypass` because Windows blocks scripts downloaded from the internet; that's also why you should run `setup.cmd` and **not** double-click `lib\setup.ps1` directly (that would fail and close instantly).
   </details>

   <details>
   <summary>Prefer to run those steps <b>manually</b> instead of <code>setup.cmd</code>?</summary>

   Open a terminal in the Agen-Link folder and run:

   ```powershell
   # 1) Build the MCP server
   cd mcp-server
   npm install
   npm run build
   cd ..

   # 2) Install the terminal host (downloads native node-pty)
   cd pty-host
   npm install
   cd ..

   # 3) Install the GitHub CLI — optional, only for the GitHub backup tab
   winget install --id GitHub.cli -e --source winget
   ```

   That's exactly what `setup.cmd` runs. (The Antigravity CLI — formerly Google Gemini — if you want it, is installed separately; see **Requirements**.)
   </details>

### Part B — in every Unity project

4. **Add the package** — in your Unity project, open `Window ▸ Package Manager ▸ + ▸ Add package from disk…` and pick:

   ```
   …\Agen-Link\unity-package\package.json
   ```

   > **Why not `Add package from git URL`?** It will not work, and this is by design — see
   > [Known issues ▸ Installation](KNOWN_ISSUES.md#installation). Agen-Link ships three components:
   > the Unity package plus two Node helpers (`mcp-server/`, `pty-host/`) that the Editor code
   > resolves as **siblings** of the package folder. A git-URL install copies only `unity-package/`
   > into `Library/PackageCache/`, where those siblings do not exist, so the Terminal and the MCP
   > bridge both fail to start. The helpers also need a per-machine `npm install` (native
   > `node-pty`), which cannot live in the package cache. **Install from disk.**

5. **Open the window** — `Window ▸ Agen-Link`. The Unity Console should log `[Agen-Link] Listening on 127.0.0.1:6577`.

   <p align="center">
     <img src="docs/images/open-window.png" alt="Opening Agen-Link from Unity's Window menu" width="640">
   </p>

6. **Start a session** — go to the **Terminal** tab and press **Start session**. Pick your CLI (Claude, Antigravity — formerly Google Gemini — or Codex) in the **Settings** tab if needed, then type a prompt. That's it — the AI now sees your live Editor.

> **Tip:** the native `node-pty` and the MCP server build are machine-specific (and git-ignored), so run `install\setup.cmd` once on each new PC. Step 4 (add the package) is repeated per Unity project.

## The tabs

### Chat — talk to Claude, ChatGPT or Gemini without learning a terminal

<p align="center"><img src="docs/images/chat.png" alt="The Agen-Link chat inside Unity" width="460"></p>

Describe what you want, press **Enter**, and watch it happen in your scene. Chat runs the same CLIs as the Terminal tab, with the same logins and the same `agen_*` Unity tools: **Claude** (Claude Code), **ChatGPT** (Codex) and **Gemini** (Antigravity). Pick one at the top of the model menu; switching starts a new chat. Each has its own colours, so you can see at a glance who you're talking to.

- **Approvals.** Pick how often the AI checks with you. The choices mean the same for all three:
  | Choice | What it does |
  |---|---|
  | **Ask for approval** (default) | Looking at things and scene edits that Unity can undo go ahead. Everything else asks first: files, commands, deleting objects, saving or opening scenes, menu items, running code and the internet. |
  | **Approve for me** | Only asks when an action looks risky. Claude Code judges that itself. For ChatGPT and Gemini, ordinary edits inside your project and anything Unity can undo go ahead, and the rest asks, including commands (ChatGPT's commands that only read or search don't). |
  | **Full access** | Never asks. Turns itself off when Unity restarts. |

  Tools you have already allowed in Claude Code's or Codex's own settings stay allowed. Gemini runs through Antigravity with settings of its own in the chat (`%LOCALAPPDATA%\AgenLink\antigravity`), so its rules, skills and plugins from the terminal don't apply there.
- **Pictures and documents.** Paste them, drop them on the chat, or use **+**. Objects and assets can be dragged in from Unity too. Up to 10 per message, 20 MB each. Files from outside the project are copied to `AgenLink~/attachments/` (deleted after 30 days) and the original is never touched. A picture can't be dragged straight out of a web page; copy and paste it.
- **What changed.** Each reply ends with the objects and files it touched. Click one to find it. **Undo scene changes** takes back the latest reply's scene edits as one step (Ctrl+Y restores them). It switches itself off if anything else has been changed since, so your own work isn't taken back with it, and for replies that ran code or a menu command. Files are not undone.
- **Model and effort**, and **account** (switch or sign out) have their own menus. Signing out also signs that AI out in the Terminal; for ChatGPT, in the Codex app too.
- **Recompiles don't interrupt it.** A reply carries on while Unity reloads scripts or enters play mode. Closing Unity ends the chat; past conversations with Claude stay in the History tab. For ChatGPT and Gemini it lists when you chatted, not what was said.

### Terminal — Claude, Antigravity (formerly Google Gemini), or Codex, inside Unity

The real CLI, in an Editor window, with the Unity bridge wired in. Sessions survive script recompiles (domain reloads) — they reconnect and replay automatically. Switch between Claude, Antigravity (formerly Google Gemini), and Codex in **Settings**; all three share the same project memory.

<div align="center">
<table>
<tr>
  <td align="center"><b>Claude Code</b></td>
  <td align="center"><b>Antigravity <sub>(formerly Google Gemini)</sub></b></td>
</tr>
<tr>
  <td valign="top"><img src="docs/images/terminal-claude.png" alt="The Terminal tab running Claude Code inside Unity" width="430"></td>
  <td valign="top"><img src="docs/images/terminal-antigravity.png" alt="The Terminal tab running Antigravity (formerly Google Gemini) inside Unity" width="430"></td>
</tr>
</table>
</div>

Agen-Link registers its Unity bridge with Codex as command-line config overrides at launch, so your
`~/.codex/config.toml` is never modified. The `agen_*` tools are set to auto-approve; Codex's own
sandbox and approval settings are left exactly as you configured them.

### Analysis — one-click scene & asset optimization

Audit the open scene and your assets for optimization issues (per-renderer polycounts, realtime lights, batching, LODs, textures, audio, render-pipeline settings…), profile play-mode performance, and apply **whitelisted, Undo-able** fixes in bulk.

<p align="center">
  <img src="docs/images/analysis.png" alt="The Analysis tab listing scene optimization findings with an Apply fixes button" width="480">
</p>

### Neuron — a live knowledge graph of your project

An Assets-only graph of your scripts, prefabs, and scenes and how they wire together — auto-grouped into named "systems" so the AI (and you) can reason about the project's structure.

<p align="center">
  <img src="docs/images/neuron.png" alt="The Neuron tab showing a knowledge graph of scripts, prefabs and scenes" width="560">
</p>

### GitHub — whole-project backup

Sign in through your browser (no passwords typed into Unity), link or create a repo, and commit/push the whole project as a backup.

<p align="center">
  <img src="docs/images/github.png" alt="The GitHub tab for linking a repository and backing up the project" width="560">
</p>

### Settings — view, CLI, font, and the localhost bridge

Switch the first tab between Chat and Terminal, choose the CLI (Claude / Antigravity — formerly Google Gemini — / Codex), set the terminal font size, and see the bridge status. The bridge listens on **`127.0.0.1`** only.

<p align="center">
  <img src="docs/images/settings.png" alt="The Settings tab showing the CLI picker and the localhost bridge on 127.0.0.1:6577" width="640">
</p>

## How it works

Three processes keep the AI session alive across Unity's domain reloads (recompiles):

- A tiny **TCP bridge** (`127.0.0.1:6577`) runs inside the Editor and executes every request on the
  main thread. The **Node MCP server** connects to it and exposes editor tools to the CLI:
  - **Read** — `agen_get_project_info`, `agen_read_console`, `agen_get_compile_errors`,
    `agen_get_scene_hierarchy`, `agen_find_gameobjects`, `agen_get_gameobject`, `agen_get_selection`,
    `agen_find_assets`.
  - **Edit** — create / modify / delete / find GameObjects, add-remove components and set their
    serialized properties, save/open/create scenes, move/create assets, prefabs and materials, run
    menu items, control play mode, set the selection, and capture Game/Scene-view screenshots.
  - **Run** — `agen_refresh_assets`, `agen_run_tests`, and (off by default) `agen_execute_code`.
  - Plus the scene-analysis tools (`agen_audit_scene`, `agen_audit_assets`, `agen_perf_*`,
    `agen_apply_fixes`), the Neuron graph tools (`agen_graph_*`), and shared project-memory tools
    (`agen_memory_*`).
- The **Terminal** launches the CLI through a detached **pty-host** (Node + Windows ConPTY) that the
  Editor talks to over a localhost socket. It authenticates with a per-session token, replays a ring
  buffer on reconnect, and watches the parent Editor PID — so the session survives recompiles and is
  torn down when Unity exits.
- Both CLIs share one **local project memory** (an `AGENTS.md` plus the `agen_memory_*` tools), so you
  don't have to re-explain the project when you switch between them.

## Scope & safety

- The Terminal runs the **real** AI CLI with your own configuration — it has whatever access your
  normal CLI does. The Unity bridge only **adds** live-editor awareness; it doesn't restrict the CLI.
- Your safety nets are **git** (the GitHub tab) and Unity's own Undo. Scene auto-fixes are Undo-able
  and never auto-saved; asset-import fixes reimport immediately (and are flagged as permanent).
- The bridge listens only on **localhost** (`127.0.0.1`) and is skipped in Asset Import Worker processes.

## Security

Agen-Link runs on your machine and is designed to stay local:

- **Localhost only.** The Editor bridge (`127.0.0.1:6577`) and the terminal host (an ephemeral
  `127.0.0.1` port) never bind to a network-facing interface. **Don't reconfigure the bridge to
  `0.0.0.0`** — that would expose the live Editor to your network without authentication.
- **The CLI keeps your access.** The terminal runs the *real* Claude / Antigravity (formerly Google Gemini) / Codex CLI with your
  own login; the bridge only **adds** live-editor awareness, it doesn't sandbox the CLI. If your
  CLI account or machine is compromised, so is the bridge.
- **Write tools, backed by Undo.** The `agen_*` tools can edit the scene, objects, components and
  assets. Every scene edit is Undo-able and **never auto-saved** (you review, then save); asset and
  prefab/material operations are permanent (deletes go to the OS trash). `agen_execute_code` (compile
  & run arbitrary C# in the Editor) is **disabled by default** — enable it per-session in
  Settings ▸ "Allow code execution" only when you need it.
- **Don't log secrets.** The bridge can read the Unity Console — keep API keys/tokens out of it,
  in git-ignored config loaded at runtime.

Found a vulnerability? Please report it privately — see [SECURITY.md](SECURITY.md). Don't open a
public issue for security problems.

## Troubleshooting

- **"Failed to start on port 6577"** → another Editor may hold the port; change it in **Settings ▸ Bridge server**.
- **Terminal: "pty-host is not built"** → run `install/setup.cmd` (installs `node-pty`), then restart Unity.
- **"MCP server not found"** → run `install/setup.cmd` (or `npm run build` in `mcp-server/`); set the path in Settings.
- **GitHub: `gh` not found** → run `install/setup.cmd`, then restart Unity so it picks up the new PATH.

## Layout

```
unity-package/   Unity package (Editor C#): bridge, window, Terminal, Analysis, History, GitHub, Neuron graph
pty-host/        Node terminal host (Windows ConPTY) for the embedded Terminal, and the Chat helper
mcp-server/      Node / TypeScript MCP server (src/ → build/)
install/         setup.cmd (double-click) + lib/setup.ps1 (the build script it runs)
```

## Contributing

Contributions are welcome! Please read **[CONTRIBUTING.md](CONTRIBUTING.md)** for the fork →
pull-request workflow, the local dev setup, and the project conventions (notably: rebuild and
commit `mcp-server/build/`, and no `package.json` install scripts). By participating you agree to
the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

Licensed under the **[Apache License 2.0](LICENSE)**. Copyright © 2026 Hardik Basera. See
[NOTICE](NOTICE) for third-party attributions.
