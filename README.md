# Agen-Link

> Run a real AI coding CLI **inside the Unity Editor** — **Claude Code**, **Antigravity** (formerly Google Gemini), or **Codex** — wired to a **live MCP bridge** so the AI can see and act on your open Editor.

[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/HardikBasera/Agen-Link)](https://github.com/HardikBasera/Agen-Link/releases)
![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![Unity 2021.3+](https://img.shields.io/badge/Unity-2021.3%2B-black)

## About

**Agen-Link** embeds a real terminal — running the **Claude Code**, **Antigravity** (`agy`; formerly Google Gemini), or **Codex** CLI — directly in a Unity Editor window, and connects it to a **live MCP bridge**. Through that bridge the AI can read and act on your open Editor: Console logs, compile errors, the scene hierarchy, assets, a project knowledge graph, and a one-click scene-optimization auditor. You can also browse your past AI sessions, map your project as a graph, and back the whole project up to GitHub — all without leaving Unity. The AI can also keep a private, encrypted [memory](#your-memory) of how you make games, shared by all your projects on this PC.

Most MCP setups have an **external** chat app drive Unity. Agen-Link **inverts that**: *Unity hosts the CLI*, and the MCP server is the AI's window back into the live Editor.

> **It's your real CLI — you keep everything.** Agen-Link launches the *actual* Claude Code, Antigravity, or Codex CLI, not a stripped-down copy. Your login / subscription, skills, plugins, slash-commands, and config all work exactly as they do in a normal terminal — so you lose no features and your workflow doesn't change. Agen-Link only **adds** the live Unity connection on top. If you already use the CLI outside Unity, you use it the same way here.

> **Switch the AI and go on working.** Change from Claude to ChatGPT or Gemini, for example when one reaches its limit, and the new one knows what you were doing. It happens by itself and uses no credits of the old AI. See [Switching AI](#switching-ai).

`Window ▸ Agen-Link` opens a seven-tab panel. Chat and Terminal share the first tab; choose between them in **Settings ▸ View**.

- **Chat** — a simple message box for Claude, ChatGPT or Gemini, with approvals in plain English, pictures and documents by paste or drop, and one-click undo. New installs start here.
- **Terminal** — the embedded AI CLI (Claude, Antigravity — formerly Google Gemini — or Codex). The session **survives script recompiles** (it reconnects and replays).
- **Analysis** — one-click scene + asset optimization audit, play-mode performance profiling, and safe, Undo-able auto-fixes.
- **History** — a read-only browser of your past AI conversations for this project, grouped by date.
- **Memory** — a private notebook the AI keeps about how you make games: your style, your way of working, and mistakes with their fixes. See [Your memory](#your-memory).
- **Neuron** — a live, Assets-only knowledge graph of your scripts / prefabs / scenes, auto-grouped into named "systems".
- **GitHub** — whole-project backup with a browser sign-in (no passwords typed into Unity).
- **Settings** — choose the CLI, font size, bridge port, and tool paths.

> **Platform:** Windows 10 (version 1903 or newer) or Windows 11. **Unity:** 2021.3+ (tested on 2022.3 LTS and Unity 6). Unity 2021.3 and Unity 6.7 have not been tested yet; Unity 6.7 may block packages from outside sources by default.

## Install

You need **Unity** and **Git**. Agen-Link sets up everything else from inside Unity, and only when you click.

1. **Have Git installed.** Unity needs it to add a package from a link. Get it from [git-scm.com](https://git-scm.com/download/win), then close and reopen Unity Hub and Unity.
2. **Add Agen-Link.** In your project, open **Window ▸ Package Manager**, click **+ ▸ Add package from git URL…**, paste this link and click **Add**:

   ```
   https://github.com/HardikBasera/Agen-Link.git
   ```

   Keep the `.git` at the end. Without it, Unity does not treat the address as a package link.

3. **Follow the setup window.** It opens by itself the first time and lists what is still missing, each with an **Install** button. Then click **Start chatting**.

That's all. Repeat step 2 in each project where you want Agen-Link. The setup itself happens once per PC and is shared by all your projects.

<p align="center">
  <img src="docs/images/open-window.png" alt="Opening Agen-Link from Unity's Window menu" width="640">
</p>

### The setup window

It opens by itself once per PC, after a new install. You can open it any time from **Window ▸ Agen-Link Setup**. If something required is missing, the Chat and Terminal tabs show the same list.

| Item | What it is | Needed? |
|------|------------|---------|
| **Agen-Link helpers** | Two small programs that ship inside the package. They are copied for you; nothing is downloaded. | yes |
| **Node.js** | Runs the helpers. Only offered if you don't already have Node.js 20 or newer. | yes |
| **An AI** | **Claude**, **ChatGPT (Codex)** or **Gemini (Antigravity)**. One is enough. | yes, pick one |
| **GitHub CLI** | Only for the GitHub backup tab. | no |

Programs you already have are found and used, including ones you installed after Unity started. You sign in to your AI in the chat or the terminal, the first time you use it.

### What Agen-Link downloads, and where it goes

Nothing is downloaded until you click **Install**. Each button tells you who makes the program, about how big it is, and whether Windows will ask for permission.

| Program | Downloaded from | Goes to | About |
|---------|-----------------|---------|-------|
| **Node.js** | nodejs.org, the official zip. Agen-Link checks it against a checksum written in its code. | `%LOCALAPPDATA%\AgenLink\node\<version>\`, used only by Agen-Link | 41 MB |
| **Claude** | Anthropic's install script | where Anthropic's script puts it. Agen-Link then adds `%USERPROFILE%\.local\bin` to your PATH, because the script doesn't. | 315 MB |
| **ChatGPT (Codex)** | OpenAI's install script | where OpenAI's script puts it | 202 MB |
| **Gemini (Antigravity)** | Google's install script | where Google's script puts it | 300 MB |
| **GitHub CLI** | winget (Windows Package Manager), for your Windows account only | where winget puts it | 15 MB |

- Install scripts are saved to a file first and then run, in a separate PowerShell window you don't see, so a script recompile in Unity can't stop them. Each run keeps its script and a log in `%LOCALAPPDATA%\AgenLink\setup\<program>\`. The **Details** button shows the log. If an install fails, the window links to the program's official download page.
- The AIs and the GitHub CLI work in any terminal afterwards, not just in Unity. The Node.js copy is only for Agen-Link.
- The helpers run from `%LOCALAPPDATA%\AgenLink\helpers\`, one folder per version, so Unity can update the package while they run.

### Version checks

Once a day, in the background, Agen-Link reads public version files: from Anthropic (Claude), the npm registry and OpenAI's GitHub (ChatGPT), Google (Gemini), and this repository (Agen-Link). **Nothing about you or your project is sent.** If you are offline, nothing happens.

- **Your AI is out of date:** a small **Update available** label appears by its name. If it is clearly behind, the chat shows a card with **Update** and **Not now**.
- **A new Agen-Link:** Agen-Link's page in Package Manager says so, and a label in the Agen-Link window takes you there. Click Unity's **Update** button. Agen-Link never updates itself.

## Updating Agen-Link

Open **Window ▸ Package Manager**, select **Agen-Link** and click **Update**. An open terminal keeps running until you restart it; the Terminal tab says "Restart to finish updating". The chat restarts its helper by itself when no reply is running, and keeps your conversation.

- A link that ends in a version, such as `…/Agen-Link.git#v0.6.0`, stays on that version. To get the newest, add the plain link again.
- Installed from a folder? Agen-Link's page in Package Manager shows the link to switch to.
- On 0.5.0 from the link? Update: that version could not find its own files there, so its setup window had no styling and said the helper files were missing.

## Moving from the zip download

Before 0.5, Agen-Link came as a zip with `install\setup.cmd` and **Add package from disk**. That is no longer needed.

1. In each project, open **Window ▸ Package Manager**, click **+ ▸ Add package from git URL…** and paste `https://github.com/HardikBasera/Agen-Link.git`. Unity replaces the folder entry with the link. If Agen-Link is still listed as coming from a folder, select it, click **Remove**, and add the link again.
2. Follow the setup window if it opens. Your AI programs and sign-ins stay as they are.
3. Once no project uses the old folder, close Unity and delete the folder.

<details>
<summary>Prefer to install from a folder?</summary>

That still works, for example to try changes to Agen-Link itself. Clone the repository and use **Window ▸ Package Manager ▸ + ▸ Add package from disk…** with `unity-package/package.json`. Don't move the folder afterwards. You don't need to build anything: the helpers are already in `unity-package/Helpers~`.
</details>

## The tabs

### Chat — talk to Claude, ChatGPT or Gemini without learning a terminal

<p align="center"><img src="docs/images/chat.png" alt="The Agen-Link chat inside Unity" width="460"></p>

Describe what you want, press **Enter**, and watch it happen in your scene. Chat runs the same CLIs as the Terminal tab, with the same logins and the same `agen_*` Unity tools: **Claude** (Claude Code), **ChatGPT** (Codex) and **Gemini** (Antigravity). Pick one at the top of the model menu. When you change it, the new AI [is told what you were doing](#switching-ai). Each has its own colours, so you can see at a glance who you're talking to.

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
- **Recompiles don't interrupt it.** A reply carries on while Unity reloads scripts or enters play mode. Closing Unity ends the chat; with your next message the AI [gets a summary of it](#switching-ai). Past conversations with Claude stay in the History tab. For ChatGPT and Gemini it lists when you chatted, not what was said.

### Terminal — Claude, Antigravity (formerly Google Gemini), or Codex, inside Unity

The real CLI, in an Editor window, with the Unity bridge wired in. Sessions survive script recompiles (domain reloads) — they reconnect and replay automatically. Switch between Claude, Antigravity (formerly Google Gemini), and Codex in **Settings**: the next one [is told what you were doing](#switching-ai), and all three share the same project notes and [your memory](#your-memory).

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

Switch the first tab between Chat and Terminal, open the setup window, turn the personal memory and the summary for the next AI on or off, choose the Terminal's CLI (Claude / Antigravity — formerly Google Gemini — / Codex) and its font size, and see the bridge status. The bridge listens on **`127.0.0.1`** only.

<p align="center">
  <img src="docs/images/settings.png" alt="The Settings tab with the choice between Chat and Terminal, the setup window, the switches for the personal memory and for telling the next AI what you were doing, and the Terminal's CLI" width="640">
</p>

## Switching AI

Change the AI whenever you like: in the Chat, in the Terminal, or from one to the other. The new AI is told what you were doing: your last request and how far it got, what was changed or undone, what you did not allow, the steps left if the AI had made a plan, which scene is open, and whether there are compile errors.

<p align="center"><img src="docs/images/switching-ai.png" alt="After a switch from Claude, Gemini is asked where we were and answers with what Claude had made" width="560"></p>

- **It happens by itself.** A line above the message box says so. **See it** shows the text. **Start without it** keeps it away, and then the AI can't look it up either.
- **It works when the old AI can't.** Agen-Link puts the summary together itself, without asking an AI. So it also works when the old one has reached its limit or is signed out.
- **Your chats stay apart.** Go back to the first AI, and its chat is there again, until you click **New chat** or close Unity. It is told only what you did in the meantime.
- **After a restart of Unity** the AI gets the summary with your first message in the Chat, also when it is the same AI.
- **In the Terminal** the new AI looks the summary up itself when it answers you for the first time. Gemini may ask you first. The button there is **Restart without it**, and **See it** appears once the AI has read the summary. A Terminal that is still open isn't told what you did in the Chat meanwhile: write "look up what I did before" there.
- **Of work in the Terminal** less is passed on: your messages, the AI's answers and the files it edited. Objects in the scene, what you did not allow and steps that failed are not.
- **New chat means new,** for every AI. No AI is told what you did before it, and the chats kept with the other AIs are closed too.

What you should know:

- **It goes to the company of the new AI:** Anthropic (Claude), OpenAI (ChatGPT) or Google (Gemini). The summary is about one page. The AI can look up more of your earlier chat if it needs to.
- **Passwords and keys that Agen-Link recognises are taken out.** Names, addresses and card numbers are not. Pictures and documents are only named, so add them again if the new AI needs them.
- **It is kept on this PC only,** encrypted, in `%LOCALAPPDATA%\AgenLink\handover`, never in your project. It holds your messages, the AI's answers, the names of what was changed, what you did not allow, the steps left of the AI's plan, and steps that failed in your files or in Unity. It holds no pictures, file contents or commands, and not what a command printed. A chat is deleted 30 days after its last message, the next time you use Agen-Link. If you remove Agen-Link, this folder stays: delete it yourself, or use the switch below first. What was said in the Terminal is read from the AI program's own history on your PC.
- **You can switch it off** in **Settings ▸ Tell the next AI what you were doing**. That also deletes what was kept, for all projects.

## Your memory

A private notebook that the AI keeps about how **you** make games: your style, your way of working, and mistakes with their fixes. It belongs to you, not to one project, so every project on this PC that uses Agen-Link shares it. Claude, ChatGPT and Gemini use the same one. It is for game development only.

It is not the project notes (`AGENTS.md` and the `agen_memory_*` tools). Those live inside one project and describe that project.

### How it is used

- **The AI looks things up before a new kind of task,** and again when an error repeats. It searches with `agen_recall` and gets a few short cards back. It reads a note in full only when it asks for that note. When only one note matches, it gets that note in full right away.
- **The AI saves a lesson when you correct it,** or when you state a lasting preference, with `agen_remember`. Each note is one small fact: a style rule, a way of working, a mistake with its fix, a technique, or a plain note.
- **No note is loaded at the start.** Pinned rules are told when the AI first looks at the project or at your memory, and an error can bring a one-line pointer. All a session carries from the start is two short tool descriptions and a few sentences of instructions. With the memory off, not even those.
- **A known error brings its note back.** When a compile error or a Console error matches a trigger of a saved note, for example an error code, the AI gets a one-line pointer to that note. Every type of note can do this; of two that match equally well, a mistake comes first. A note you have not approved does it only in the project where it was saved.
- **Only you approve a note.** Every note an AI saves starts as **unconfirmed**. The AI can still find it, ranked a little lower than an approved note, and marked as unconfirmed. It becomes an approved note when you press **Approve** or edit it yourself. The tab's name shows how many notes wait for you, for example **Memory (3)**. An AI can correct or put away an unconfirmed note. It cannot change, archive or delete a note you approved.
- **Your style comes along.** With the first lookup of a session the AI also gets your standing rules, one line each, with their text: up to five pinned notes, then up to five of your approved style and workflow notes. All of this takes at most 1,600 characters, about 400 tokens.
- **A correction counts in the next session of the same project.** You do not have to approve it first: below your rules the AI is told up to three style and workflow notes that were saved in this project and wait for your approval, marked as not approved yet, within the same 1,600 characters. In your other projects the AI finds such a note only when it searches, and if it changes the note there, the note waits for your approval in every project. Once you approve it, it counts everywhere.
- Agen-Link makes no AI calls of its own for the memory. All the thinking is done by the AI session you already have open.

### The Memory tab

Everything in the memory is yours to see and change.

<p align="center"><img src="docs/images/memory.png" alt="The Memory tab with a style note an AI saved, waiting for approval" width="640"></p>

- **See and search.** The notes the AI would find come first, then every other note whose title, summary or tags hold what you typed. Filter by **To review**, **Style**, **Workflow**, **Mistakes**, **Techniques**, **Notes**, **Archived** or **Trash**.
- **Edit** a note, or write one of your own.
- **Pin** up to five approved notes. A pinned note is told to the AI once per session, with its text, the first time it looks at the project or at your memory. Pin only what should always apply. The bottom of the tab says what your pinned notes cost.
- **Approve** makes an unconfirmed note count like one of your own, in every project. **Archive** puts a note aside without deleting it.
- **Delete** moves a note to the Trash, where it stays for 30 days. The last five earlier versions of a note are kept, and you can restore one.
- **Back up…** writes the whole memory to one file, protected by a passphrase you choose. **Restore…** reads such a file back, on this PC or on another one. Without the passphrase the backup cannot be opened. A backup made by this memory keeps your approvals and pins. For any other file you say whether it is your own; if not, its notes come in as unconfirmed and replace nothing.
- **Export a readable copy…** writes your notes as Markdown files that any text editor can open. That copy is plain text, not encrypted, and Agen-Link refuses to put it inside a Unity project or a git repository.

### Switching it on and off

- **For one project**, at the bottom of the Memory tab: **Use and learn** (the default: the AI looks notes up and saves new ones), **Use only** (the AI looks notes up and saves nothing) or **Off** (the AI gets no memory tools in this project).
- **For everything**, the main memory switch in **Settings**.

Switching off works at once: a running AI gets no more notes. After switching on, start a new AI session, because an AI learns about its tools when a session starts.

### What stays private

- **Stored in your Windows profile**, in `%APPDATA%\AgenLink\memory`, outside every project. Removing Agen-Link and adding it again keeps it.
- **Encrypted.** Opened in a text editor, the files show nothing readable. A file that was changed, renamed or swapped by hand is refused and set aside.
- **Tied to your Windows account.** Another Windows account on the same PC cannot open it, and neither can someone who copies the folder to another PC.
- **Never written into a project.** No note text goes into project files, `AGENTS.md`, the project notes or a log. The AI is told not to copy notes into files, the project-notes tool refuses text that an AI looked up from the memory since Unity was opened, and the GitHub tab checks for such text before **Commit now**, **Initialize repo** and **Push**.
- **Secrets are filtered out before saving.** Keys, tokens and passwords are cut out of a note. A private key or a pasted credentials file is refused. Your user folder path and PC name are rewritten.

### What it cannot do

- **Keep a looked-up note from the AI's provider.** A note the AI looked up is part of that conversation. It is sent to that AI's provider (Anthropic, OpenAI or Google), and it stays in that AI's own history files on your PC, in plain text.
- **Stop other tools from copying it.** Add-ons you installed that record AI sessions can copy a looked-up note into their own files.
- **Stop a program that runs as you.** Any program running under your Windows account can read the memory, and the AIs are such programs. The encryption stops reading and editing by hand, other Windows accounts and copied folders. It does not stop malware.
- **Stop an AI from writing a note into a file with its own file tools.** It is told not to, and Agen-Link's own commit buttons check, but a commit the AI makes by itself is not checked.
- **Recognise every secret.** A password written as an ordinary word, with nothing around it that hints at a password, gets through. The Memory tab shows every saved note, so you can check.
- **Survive a Windows reinstall or a new PC without a backup.** After a Windows reinstall or reset, on a new PC, or under another Windows account, the memory cannot be opened. Make a backup first, keep the file outside your Windows user folder, and restore it afterwards.
- **Run outside Windows.**

## How it works

Three processes keep the AI session alive across Unity's domain reloads (recompiles):

- A tiny **TCP bridge** (`127.0.0.1`, port 6577 by default) runs inside the Editor and executes every request on the
  main thread. Each open project gets its own port: if another project's Editor already has 6577, the next
  free port is used, and a request meant for another project is refused. The **Node MCP server** connects to it and exposes editor tools to the CLI:
  - **Read** — `agen_get_project_info`, `agen_read_console`, `agen_get_compile_errors`,
    `agen_get_scene_hierarchy`, `agen_find_gameobjects`, `agen_get_gameobject`, `agen_get_selection`,
    `agen_find_assets`.
  - **Edit** — create / modify / delete / find GameObjects, add-remove components and set their
    serialized properties, save/open/create scenes, move/create assets, prefabs and materials, run
    menu items, control play mode, set the selection, and capture Game/Scene-view screenshots.
  - **Run** — `agen_refresh_assets`, `agen_run_tests`, and (off by default) `agen_execute_code`.
  - Plus the scene-analysis tools (`agen_audit_scene`, `agen_audit_assets`, `agen_perf_*`,
    `agen_apply_fixes`), the Neuron graph tools (`agen_graph_*`), and the shared project-notes tools
    (`agen_memory_*`).
  - **Your memory** — `agen_recall` and `agen_remember`. See [Your memory](#your-memory).
  - **Switching AI** — `agen_handover`. See [Switching AI](#switching-ai).
- The **Terminal** launches the CLI through a detached **pty-host** (Node + Windows ConPTY) that the
  Editor talks to over a localhost socket. It authenticates with a per-session token, replays a ring
  buffer on reconnect, and watches the parent Editor PID — so the session survives recompiles and is
  torn down when Unity exits.
- All three CLIs share one **local project memory** (an `AGENTS.md` plus the `agen_memory_*` tools), so you
  don't have to re-explain the project when you switch between them. These project notes live inside the
  project. [Your memory](#your-memory) is separate: private, encrypted, and outside every project.

## Scope & safety

- The Terminal runs the **real** AI CLI with your own configuration — it has whatever access your
  normal CLI does. The Unity bridge only **adds** live-editor awareness; it doesn't restrict the CLI.
- Your safety nets are **git** (the GitHub tab) and Unity's own Undo. Scene auto-fixes are Undo-able
  and never auto-saved; asset-import fixes reimport immediately (and are flagged as permanent).
- The bridge listens only on **localhost** (`127.0.0.1`) and is skipped in Asset Import Worker processes.

## Security

Agen-Link runs on your machine and is designed to stay local:

- **Localhost only.** The Editor bridge (`127.0.0.1`, port 6577 by default) and the terminal host (an ephemeral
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
- **Nothing installs without a click.** The setup window downloads a program only when you click
  **Install**, from its maker (see [What Agen-Link downloads](#what-agen-link-downloads-and-where-it-goes)).
  The daily version checks send nothing about you or your project.
- **Don't log secrets.** The bridge can read the Unity Console — keep API keys/tokens out of it,
  in git-ignored config loaded at runtime.
- **Your memory is private, within limits.** It is encrypted, tied to your Windows account and kept
  outside every project. A note the AI looked up still goes to that AI's provider. See
  [What stays private](#what-stays-private) and [What it cannot do](#what-it-cannot-do).

Found a vulnerability? Please report it privately — see [SECURITY.md](SECURITY.md). Don't open a
public issue for security problems.

## Troubleshooting

- **Unity says it can't find `git`** when you add the link → install Git from [git-scm.com](https://git-scm.com/download/win), then close and reopen Unity Hub and Unity.
- **"Node.js 20 or newer isn't installed yet"** → open **Window ▸ Agen-Link Setup** and click **Install** next to Node.js.
- **"Agen-Link's helper files are missing"** → in Package Manager, remove Agen-Link and add the link again.
- **An install failed** → click **Details** in the setup window to read the log, or use the official download page it links to.
- **An AI is installed but not found** → set its path in **Settings**. Agen-Link already looks in the usual install folders and in the PATH Windows saved, so restarting Unity is rarely needed.
- **The GitHub CLI is installed but not found** → install it from **Window ▸ Agen-Link Setup**, or add the folder that holds `gh.exe` to your Windows PATH. Agen-Link looks in the usual install folders and in that PATH. There is no setting for it.
- **"Could not bind port 6577"** → click **Restart bridge** in **Settings**. If it keeps failing, choose another port there, click **Restart bridge** again, then restart the Terminal or the chat so the AI uses the new port.

## Layout

```
package.json     what Unity reads when you add the git link (the package itself is unity-package/)
unity-package/   Unity package (Editor C#): bridge, window, setup, Terminal, Analysis, History, GitHub, Neuron graph
                 Helpers~/ holds the two Node helpers, built and ready to run
pty-host/        Node terminal host (Windows ConPTY) for the embedded Terminal, and the Chat helper
mcp-server/      Node / TypeScript MCP server (src/ → build/)
tools/           builds the ready-to-run helpers in unity-package/Helpers~ and checks the package layout
```

## Contributing

Contributions are welcome! Please read **[CONTRIBUTING.md](CONTRIBUTING.md)** for the fork →
pull-request workflow, the local dev setup, and the project conventions (notably: rebuild and
commit `mcp-server/build/` and `unity-package/Helpers~`, and no `package.json` install scripts). By participating you agree to
the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

Licensed under the **[Apache License 2.0](LICENSE)**. Copyright © 2026 Hardik Basera. See
[NOTICE](NOTICE) for third-party attributions.
