# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.6.0] - 2026-12-25

### Added
- **Switch the AI and go on working.** When you change from Claude to ChatGPT or Gemini, or back, the new AI is told
  what you were doing: your last request and how far it got, what was changed or undone, what you did not allow, the
  steps left if the AI had made a plan, which scene is open, and whether there are compile errors. It works in the Chat
  and in the Terminal, from one to the other, after a restart of Unity, and when the old AI has reached its limit. Of
  work in the Terminal it passes on your messages, the AI's answers and the files it edited. Agen-Link writes the
  summary itself, without asking an AI. A line above the message box shows what is passed on and lets you leave it out;
  **New chat** starts without it; **Settings** has a switch. The record stays on your PC, encrypted; a chat is deleted
  30 days after its last message.
- **Your chat is kept when you switch.** Go back to the first AI in the same Unity session, and its chat is there again,
  unless you clicked **New chat** in between.
- **A reached limit says so and offers the other AIs**, also for Gemini, whose used-up allowance used to look like a
  normal answer.
- **Your memory.** A private notebook the AI keeps about how you make games: your style, your way of working, and
  mistakes with their fixes. It is shared by all your projects on this PC and by Claude, ChatGPT and Gemini. It lives
  in `%APPDATA%\AgenLink\memory`, outside every project, encrypted and tied to your Windows account. No note is loaded
  when a session starts. Keys, tokens and passwords are filtered out before a note is saved. Windows only.
- **Memory tab.** See, search, edit, pin, approve and delete every note. What an AI saves stays unconfirmed until you
  approve it here; the tab's name shows how many notes wait, for example **Memory (3)**. Deleted notes stay in the
  Trash for 30 days.
  Each project has its own switch (**Use and learn**, **Use only**, **Off**), and Settings has a main switch.
- **Two tools for the AI:** `agen_recall` (search the memory, then read a few notes in full) and `agen_remember` (save
  or correct a note, or report that one helped or was wrong). When a compile error or a Console error matches a trigger
  of a saved note, the AI gets a one-line pointer to that note.
- **Back up, restore and export.** **Back up…** writes the whole memory to one file protected by a passphrase you
  choose. **Restore…** reads it back, on this PC or another one. **Export a readable copy…** writes plain Markdown
  files.

### Fixed
- **A command of the old AI could go on after you switched the AI.** The old AI's running commands are now stopped with it.
- After **Undo scene changes**, files named with `@` and commands with `/` in your next message to Claude work again, and so do
  `/usage` and `/compact` to Gemini. The AI also learns of the undo when your next message couldn't be sent at first.
- If an AI has lost the chat after **Restart** or **Stop**, the chat says so instead of going on as if nothing had happened.
- A chat that comes back is no longer lost when the AI's program fails to start at that moment, and it keeps its title.
- While the History tab read a chat, Claude could not write to it.
- The chat no longer jumps to its beginning when you come back from another tab.

### Changed
- An approval card in the Chat names what it asks about, for example "Delete A.cs, B.cs, C.cs and 2 more?" or "Run a command:
  Delete the old scripts?".
- The `agen_memory_*` tools are now described as project notes, to keep them apart from the new personal memory.
  Their search returns less text per call.

### Security
- Memory commands on the local bridge need a token that is new every time the bridge starts. Other bridge commands are
  unchanged.
- The project-notes tool (`agen_memory_append`) refuses text that holds a password or a key.
- A guard keeps looked-up notes out of commits Agen-Link makes: before **Commit now**, **Initialize repo** and
  **Push**, the GitHub tab checks the files for text from notes the AI looked up, names the file and asks first.
  The project-notes tool refuses such text too.

## [0.5.2] - 2026-12-19

### Fixed
- **Documentation, Changelog and Licenses in Package Manager now open the pages on GitHub.** They used to open the
  downloaded copy of Agen-Link in the file explorer.

### Changed
- README: the install link must keep its `.git` ending, and the version example no longer points at 0.5.0.

## [0.5.1] - 2026-12-19

### Fixed
- **Installed from the git link, Agen-Link could not find its own files.** The setup window and the chat had no styling,
  the setup window said "Agen-Link's helper files are missing", and the GitHub tab could not find its `.gitignore`
  template. From the link the package is the whole repository, so these files sit one folder deeper than in a folder
  install. 0.5.0 could not be used from the link; installs from a folder were not affected.

## [0.5.0] - 2026-12-19

Tested on Unity 2022.3.16f1 and 6000.3.25f1. Unity 2021.3, 6000.0 and 6.7 were not run.

### Added
- **Install from one link.** Paste `https://github.com/HardikBasera/Agen-Link.git` into **Package Manager ▸ + ▸ Add
  package from git URL**. No zip, no `setup.cmd`, no `npm install`. The two Node helpers now ship ready to run in
  `unity-package/Helpers~` and are copied once per PC to `%LOCALAPPDATA%\AgenLink\helpers\`, so a running terminal
  never locks the package and Unity can update it. Installs from a folder keep working.
- **Setup window** (**Window ▸ Agen-Link Setup**). It opens once per PC and installs what is missing with one click
  each: Node.js, Claude, ChatGPT (Codex), Gemini (Antigravity) and the GitHub CLI, from their makers, shared by all
  projects. Node.js is a private copy for Agen-Link, checked against a fixed checksum; no administrator rights needed.
- **Version notices.** Once a day Agen-Link checks the makers' public version files; nothing about you or your project
  is sent. An AI program that is out of date gets an **Update available** label, and a card with **Update** when
  it is clearly behind. A new Agen-Link is announced on its page in Package Manager, and Unity's **Update** button
  installs it.
- AI programs installed after Unity started are found without restarting Unity.

### Changed
- Each open project now has its own bridge port. If another project's Editor holds the port in Settings, the next free
  one is used, and AI programs are given the port in use. The Editor refuses a request meant for another project.
- Every AI config gets the full path to a Node.js 20 or newer, so Node.js no longer has to be on the PATH.
- After an Agen-Link update, the chat moves to the new helper by itself and keeps the conversation; an open terminal
  shows "Restart to finish updating".
- `main` now holds released versions only, because the git link installs from it. New work goes to one branch per
  coming version (`next/…`).

### Removed
- The `install/` folder (`setup.cmd` and `setup.ps1`). See "Moving from the zip download" in the README.
- The MCP server path setting. A value stored by an older version is ignored.

### Fixed
- Starting the terminal could freeze Unity when the helper never answered. The wait is now limited, and a failure
  shows the helper's own error text. Windows 10 older than version 1903 gets a plain message instead.
- With two projects open, one project's AI could reach the other project's Editor.
- An Antigravity settings file that couldn't be read was overwritten, losing the other MCP servers in it. It is now
  left alone and the problem is named.
- The bridge no longer starts when Unity runs in batch mode.
- An old Node.js found first no longer hides a newer one.

### Security
- The terminal’s secret is no longer passed on to the AI program and the commands it runs.
- A program that merely connects to the terminal port no longer disconnects the real terminal; only a correct sign-in replaces it.
- Gemini (Antigravity) now asks before a search or read that does not name exactly one place.

## [0.4.5] - 2026-12-13

### Added
- **Chat view.** A beginner-friendly alternative to the Terminal, for Claude, ChatGPT (Codex) and Gemini (Antigravity), each with its own colours: streamed replies, approval cards in
  plain English, model and effort, account switching, a "What changed" card, and attachments by paste, drop or menu
  (pictures, PDFs, Word documents, other files, Unity objects). New installs start in Chat; existing users keep the
  Terminal and can switch in **Settings ▸ View**. The conversation lives in a small local helper
  (`pty-host/chat.js`, 127.0.0.1 with a token, no new dependencies), so script recompiles and play mode don't
  interrupt a reply.
  When Codex is too old to offer the newest models, or a chosen model isn't available and another is used instead,
  the chat says so.
- **Undo scene changes** for the latest reply in Chat, as a single step in Unity's own history.

### Fixed
- `agen_manage_scene` `create` and `save` failed when the target folder didn't exist, and `create` had already closed
  the open scene by then. The folder is now created, and a bad path is refused before anything is closed.
- Ctrl+Z after running the package's own EditMode tests could bring test objects back into the open scene.

### Security
- Dependency updates clearing all 27 open advisories in `mcp-server` (1 critical, 6 high, 14 medium,
  6 low). Direct: **`@modelcontextprotocol/sdk`** 1.30.0 → 1.32.2 and **`zod`** 4.5.4 → 4.6.7, with
  both manifest floors raised so a fresh install cannot resolve a vulnerable version. Transitive:
  **proxy-addr** 2.0.7 → 2.0.8 (critical), **body-parser** 2.3.0 → 2.4.0, **cross-spawn** 7.0.6 → 7.1.2,
  **hono** 4.13.3 → 4.13.23, **@hono/node-server** 2.1.1 → 2.1.11, **ip-address** 10.5.0 → 10.7.6 and
  **fast-uri** 3.1.7 → 3.1.9. `npm audit` reports 0 vulnerabilities.
  Actual exposure was low: the MCP server talks to the CLI over **stdio only** and imports nothing but
  `McpServer`, `StdioServerTransport` and `zod`, so the HTTP transports, Express/Hono stack, bearer-auth
  and client-side code these advisories concern are never loaded. The `zod` memory-exhaustion fix is the
  one on a reachable path, and its input comes from the user's own local CLI.

## [0.4.0] - 2026-09-07

### Added
- **Codex CLI support.** The Terminal tab can now launch OpenAI's Codex alongside Claude and
  Antigravity, with the same `agen_*` Unity bridge, shared `AGENTS.md` project memory, and History
  tab entries. Codex receives the bridge as `-c` config overrides at launch, so `~/.codex/config.toml`
  is never modified; only the `agen_*` tools are auto-approved, and Codex's own sandbox and approval
  settings are untouched.

### Changed
- CLI support is now driven by a provider registry (`Editor/Cli/`) rather than a hardcoded
  Claude-or-Antigravity branch, so the Settings picker, path overrides, and History badges/filters all
  derive from one list.
- **The Unity Package Manager description no longer describes Agen-Link as a Claude-only MCP tool.** It
  named a single CLI and listed only the read-only bridge, so the package page understated both the
  supported agents and everything the bridge has been able to do since v0.2.0. It now names all three
  CLIs and says the AI both reads and drives the Editor, and the package keywords were widened to
  match. `INSTALL.txt` and `CONTRIBUTING.md` lost their remaining
  Claude-only phrasing for the same reason — installing any one of the three CLIs is enough, which the
  prerequisites did not say. `CONTRIBUTING.md` also still claimed a Node 18 floor, which v0.3.0 raised
  to 20.

### Fixed
- **`npm test` in `pty-host/` failed on Node 24.** The script ran `node --test test/`, and Node 24 no
  longer expands a bare directory argument — positional arguments are treated as file/glob patterns, so
  it tried to load `test/` as a module and died with `MODULE_NOT_FOUND` before running anything. Since
  `README.md` and `INSTALL.txt` promise "Node 20+", any contributor on a current Node hit it. The script
  is now `node --test`, whose default discovery finds both files on Node 20 and Node 24 alike.
  CI could not have caught this: it pins Node 20, which is also the only version the fix was previously
  provable on. A second, non-required `pty-host tests (Node 24)` job now guards the other end of the
  supported range. It is deliberately a separate job rather than a matrix, because `pty-host tests` is a
  required status check and a matrix would rename it, leaving the required check permanently unreported.

### Security
- Dependency updates clearing all open advisories in `mcp-server`: **fast-uri** 3.1.5 → 3.1.7 (three
  high-severity advisories, fixed in 3.1.6) and **qs** 6.15.2 → 6.16.0 (one moderate). Both are
  transitive. `zod` also moved 4.4.3 → 4.5.4, which is routine rather than a security fix. `npm audit`
  reports 0 vulnerabilities.

## [0.3.2] - 2026-08-24

### Changed
- **`agen_set_component_properties` now sets many objects in one call and reports what it wrote.** Setting
  three transforms on a live scene took **ten** bridge calls: one find, three lookups, three sets, three
  read-backs — and each call is a separate round trip, so the tool surface, not the work, set the pace.
  Three causes, all removed. The tool takes `targets: [..]` instead of one `target` per call. Its reply now
  carries `values`, the post-write value of everything that applied, read back from a fresh
  `SerializedObject` — so it reflects what Unity actually stored (a normalized quaternion, a clamped range),
  which is precisely what a caller would otherwise re-read to learn. And a batch collapses into a **single
  Undo group**, so one call is one Ctrl+Z. The same edit is now two calls instead of ten.
- **`agen_get_gameobject` is no longer advertised as mandatory before every write.** Its description told
  callers to read an object first to discover field names, and `agen_set_component_properties` repeated the
  instruction — so a `Transform` edit paid a discovery read for names that are never in doubt. Both now say
  to look it up only when a component's fields are genuinely unknown (typically a project MonoBehaviour),
  and that confirming a write needs no read at all.
  **Tool descriptions changed — restart the terminal session** or the CLI keeps the old text and will keep
  calling one object at a time.
- **A failed port bind is no longer reported as an error until it actually persists.** The listener rebinds
  on every domain reload, and a rebind that loses the race with the socket from the previous domain
  recovers by itself within seconds. Reporting that as `LogError` painted a self-healing condition as a
  dead bridge — red Console entries that sent us hunting a failure that had already fixed itself. The first
  failures now log a warning that says what they usually mean; only a bind that is still failing after 60s
  escalates to an error, because at that point the port really is taken and tool calls cannot reach the
  Editor. A successful bind that follows failures now logs how long it took to recover, since Unity never
  clears the Console across a domain reload and the earlier entries otherwise sit there looking unresolved.

### Fixed
- **"Could not bind port" no longer strands the bridge until Unity is restarted.** Windows creates socket
  handles **inheritable** by default, so every process the Editor spawned after the bridge bound received a
  duplicate of the listening socket — the pty-host, the CLI it starts, and the MCP server that one starts.
  A duplicate keeps the port bound no matter what the Editor does with its own copy, so `Stop()` closed the
  listener, reported success, and the port stayed `LISTENING` under Unity's PID with nothing able to accept
  on it. Every rebind after the next domain reload then failed forever, and only restarting the Editor
  cleared it — because that kills the terminal's process tree and its inherited copies along with it. This
  is the real cause behind the long-running "the bridge works at first, then stops" reports, and behind the
  earlier conclusion that the port was reserved by Windows: an unrelated process genuinely could not bind
  it either, because Unity's own descendants were holding it. `HANDLE_FLAG_INHERIT` is now cleared on the
  listener as soon as it binds, and on every accepted socket — those share the listener's local port, so an
  inherited copy of one pins the port just as effectively.
- **The accept thread could pin the listening socket open.** It waited in a blocking `AcceptTcpClient`, and
  on Unity's Mono runtime closing a socket does not wake a thread already parked there; `SafeSocketHandle`
  is reference counted, so the real `closesocket()` was deferred until that call returned, which it never
  did. `Stop()`'s one-second join then timed out in silence. The loop now polls with a timeout instead, so
  it exits within one poll interval and the close actually takes effect. `Poll` returns the moment a
  connection is pending, so accept latency is unchanged, and a join that still times out now warns rather
  than being swallowed. Also fixes a latent `NullReferenceException`: the loop read the `_listener` field
  that `Stop()` sets to null.
- **A failed bind leaked a socket handle on every retry.** The `catch` dropped the listener without closing
  it, and setting `ExclusiveAddressUse` just above had already forced the underlying `Socket` into
  existence — so each attempt abandoned a live handle to the GC, on the one path that runs precisely when
  things are already going wrong and that the health watchdog re-runs every three seconds.
- **The escalated bind error asserted a cause it never checked.** It claimed "another Editor most likely
  holds the port", which was wrong on the very case that produced it — a single Editor, holding the port
  itself — and sent us looking for a second Unity that did not exist. It now says how to tell the cases
  apart with `netstat` and what each one means.
- **EditMode test fixtures could be stranded in the user's open scene.** `OpsTests` builds its fixtures with
  `new GameObject()` in whatever scene is open and cleans them up in `[TearDown]` — which only runs if the
  test finishes. A domain reload mid-run, or an aborted run, discards the tracking list and leaves the
  objects behind in real work, with the scene marked dirty; two stray `OpsComp` objects were found that way
  in a live project. A `[SetUp]` sweep now removes leftovers before each test rather than trusting the
  previous run's exit, which also removes a real source of flakiness (the find-by-name and
  ambiguous-sibling tests both count objects that a stray would change). It matches exact fixture names,
  not an `Ops` prefix, so a user object that merely starts with those letters is never touched.
- **Anything appended after a logged exception message was silently dropped.** A Windows socket exception
  arrives as a 256-character buffer padded with NULs (only ~92 of them are real text), and Unity logs
  through a native `char*` that stops at the first NUL — so the sentence explaining what to do about a bind
  failure never reached the Console, and `Trim()` could not help because NUL is not whitespace. Control
  characters are now replaced before the message is composed.
- **A play-mode game capture failed outright.** `agen_capture_screenshot` used
  `ScreenCapture.CaptureScreenshotAsTexture`, which only produces a valid texture at the END of a frame,
  while the bridge dispatches mid-frame from `EditorApplication.update` — so every capture taken in play
  mode died with "Passed in texture is invalid (null)". It now uses `ScreenCapture.CaptureScreenshot` and
  completes the request from a later editor tick, once the PNG is actually on disk. That path is the only
  one that includes screen-space-overlay UI, so rendering a camera instead is not a substitute.
- **Every empty GameObject created through the bridge came back mis-named.** `agen_create_gameobject`
  named the object before uniquifying it, so `GameObjectUtility.GetUniqueNameForSibling` counted the object
  as one of its own siblings and always returned `Name (1)`. Names are now uniquified against siblings
  excluding the object itself. The same self-collision applied to renaming through `agen_modify_gameobject`.
- **A `copyFrom` duplicate kept the name of its source**, leaving two siblings sharing one hierarchy path,
  so path-based targeting silently resolved to whichever happened to come first. Copies are uniquified too.

## [0.3.1] - 2026-08-23

### Fixed
- **`agen_playmode` play/stop and `agen_refresh_assets` no longer destroy the reply they are sending.**
  Each triggers a domain reload, which closes the listener and every client socket — including the one the
  response still had to travel over — so a call that had actually worked was reported to the caller as a
  failure. They now answer first and perform the reload a few frames later. The returned `isPlaying` /
  `isCompiling` are therefore the pre-change values and are documented as such; the tool descriptions tell
  the caller to poll for the new state.
## [0.3.0] - 2026-08-23

### Added
- **`agen_ping`** — a health probe answered on the bridge socket thread without touching Unity, so it
  replies even while the Editor is busy. It reports whether the editor loop is ticking, so a timeout can
  be attributed to the right half instead of guessed at.

### Fixed
- **The bridge could bind a second socket over its own orphaned listener, wedging every request.** The
  listener set `SO_REUSEADDR`, which on Windows permits binding over an *actively listening* socket
  (unlike Unix, where it only covers `TIME_WAIT`) — and which socket then receives connections is
  undefined. If an accept thread outlived a domain reload it kept the port, the next `Start` silently bound
  a second socket and logged "Listening" as normal, and the kernel handed connections to the orphan, where
  stale code answered nothing. The port looked healthy, connects succeeded, every request including
  `agen_ping` timed out, and `CLOSE_WAIT` accumulated. Entering play mode (two reloads back to back) made
  it most likely. The listener now uses `ExclusiveAddressUse`, so a collision is a loud bind failure that
  the new health check retries, instead of a silent wedge.
- **The accept thread can no longer outlive its domain.** `Stop` now closes the underlying socket as well
  as the listener and joins the thread before returning.
- **The bridge self-heals.** A health check on the editor tick asserts, every few seconds, that the listener
  is bound and its accept thread alive, and rebuilds it otherwise — a backstop for failure modes not yet
  identified, rather than another one-shot hook per bug.
- **A stalled Unity main thread no longer leaks a thread and a socket per request.** The bridge waited on
  the main thread with an unbounded `GetResult()`, so any stall (asset import, shader compile, modal
  dialog) blocked the socket thread forever; the connection was never disposed, sat in `CLOSE_WAIT`, and
  every retry leaked another. The wait is now bounded and returns a diagnostic that distinguishes "this
  command is slow" from "Unity's main thread is not ticking".
- **The MCP bridge could silently stop listening after a domain reload.** The listener was restarted
  only from `EditorApplication.delayCall`, which needs an editor tick to fire — and an unfocused
  editor does not tick. A recompile that landed while Unity was in the background left the bridge dead
  until the next reload that happened to occur with the editor focused, with nothing logged and the
  earlier "Listening on ..." line still sitting in the Console. The listener now also restarts from
  `AssemblyReloadEvents.afterAssemblyReload`, which fires as part of the reload itself.

### Documentation
- **Documented that `Add package from git URL` is not supported** and why: the Unity package lives
  in `unity-package/` (no root `package.json`), and the Editor resolves the `mcp-server`/`pty-host`
  helpers as siblings of the package folder, which a git-URL install into `Library/PackageCache`
  cannot provide. Added a Known-issues entry plus README/INSTALL notes; `Add package from disk`
  remains the supported path.

### Changed
- **Minimum supported Node.js is now 20** (was 18). `@modelcontextprotocol/sdk` 1.30 resolves
  `@hono/node-server` to 2.x, which declares `engines: node >=20`. CI has only ever tested on
  Node 20, so 18 was never actually verified.

## [0.2.1] - 2026-07-06

### Fixed
- **Terminal keyboard handling.** <kbd>Ctrl</kbd>+<kbd>Backspace</kbd> deletes a word;
  <kbd>Alt</kbd>+<kbd>Backspace</kbd> and modifier-encoded arrows / Home / End / Delete / PageUp-Down
  (<kbd>Ctrl</kbd>+<kbd>←</kbd>/<kbd>→</kbd> word-jump, etc.) now reach the CLI.
- **Terminal keystrokes no longer trigger Unity editor shortcuts.** Typing in the terminal used to
  fire Scene-view shortcuts (frame-selected, gizmo keys) and maximize the window
  (<kbd>Shift</kbd>+<kbd>Space</kbd>). The Terminal tab now captures the keyboard while focused.
- **`agen_set_component_properties` / `agen_manage_component` / `agen_get_gameobject` on `Transform`
  (and any other short type name that collides across loaded assemblies).** Resolving the bare name
  `Transform` no longer fails with `type 'Transform' is ambiguous` when RadeonRays / log4net types are
  loaded — short names now resolve to the canonical `UnityEngine` type.

### Docs
- Added `KNOWN_ISSUES.md` listing deferred bugs and limitations (e.g. a deliberate window
  maximize/restore drops the terminal session; mouse clicks/drags aren't forwarded to the CLI).

## [0.2.0] - 2026-07-06

### Added
- **Editor-control tools** so the CLI drives Unity through first-class tools instead of writing and
  compiling throwaway editor scripts, and checks the Editor instead of asking the user:
  - GameObjects — `agen_create_gameobject` (empty/primitive/prefab/copy), `agen_modify_gameobject`
    (rename/reparent/active/tag/layer/static/transform), `agen_delete_gameobjects`,
    `agen_find_gameobjects` (name/path/component/tag), `agen_get_gameobject` (full serialized
    component data).
  - Components — `agen_manage_component` (add/remove) and `agen_set_component_properties`, a
    SerializedProperty-first setter (Inspector-accurate, Undo-able) with a reflection fallback,
    handling Vector/Color/Quaternion/enum/object-reference/array/nested-struct values.
  - Scenes — `agen_manage_scene` (save/open/create; dirty-guarded, play-mode aware).
  - Assets — `agen_manage_asset` (GUID-safe move/copy/delete, create prefab from a scene object,
    create material).
  - Editor — `agen_execute_menu_item`, `agen_playmode`, `agen_set_selection`.
  - `agen_capture_screenshot` — Game/Scene view to a PNG the CLI reads back.
  - `agen_run_tests` — Test Runner (EditMode/PlayMode) via start → poll → report.
  - `agen_execute_code` — compile & run a C# snippet in the Editor (OFF by default; enable in
    Settings ▸ "Allow code execution").
- Scene-reads now return **instanceIDs** for unambiguous targeting: `agen_get_scene_hierarchy`
  gains instanceID + path per node, and `agen_get_project_info` gains a loaded-scenes list.
- A strong tool-use system prompt (`--append-system-prompt`, capability-sniffed) plus rewritten
  `AGENTS.md` hard rules that steer the CLI to use tools over scripts/questions.

### Changed
- Tool descriptions rewritten to cross-route and to prefer querying the Editor over asking the user.
- The bridge client retries transient connect failures during domain-reload rebinds, so a tool
  call landing mid-reload rides it out instead of erroring.

### Fixed
- A missing/unbuilt MCP server no longer starts the CLI silently without tools: the Terminal tab
  shows a loud banner and the console logs an error (both the Claude and Antigravity launch paths).

## [0.1.1] - 2026-06-26

### Added
- `install/setup.cmd` — a double-clickable launcher for the one-time setup. It runs the build
  script with `-ExecutionPolicy Bypass` (so the Windows "downloaded from the internet" script
  block can't stop it) and keeps the window open so the result is readable.

### Changed
- Moved the setup engine to `install/lib/setup.ps1` so the `install/` folder shows only the
  double-clickable `setup.cmd` — clearer which file to run.
- Removed the redundant `Window/Agen-Link/Rebuild Neuron Graph` menu item; rebuilding the Neuron
  graph lives on the Neuron tab's **⟳ Rebuild** button (which also respects the folder filter and
  guards against concurrent rebuilds).
- Overhauled the **README** for the public landing page (About / Requirements / Install, with
  in-Editor screenshots and side-by-side Claude / Antigravity terminals) and clarified **INSTALL.txt**.

### Fixed
- Setup no longer fails silently when launched by double-clicking / "Run with PowerShell" on a
  freshly downloaded `setup.ps1`: the script now reports errors clearly and pauses instead of
  closing the window instantly. `*.cmd`/`*.bat` are forced to CRLF via `.gitattributes` so the
  source ZIP runs correctly.

## [0.1.0] - 2026-06-24

Initial public release.

### Added
- **Embedded terminal** running the real **Claude Code** or Google **Antigravity** (`agy`) CLI
  inside a Unity Editor window. Sessions survive script recompiles (domain reloads) via a
  detached Windows ConPTY host with per-session token auth and ring-buffer replay.
- **Live MCP bridge** (`127.0.0.1`) exposing the open Editor to the CLI: project info, Console
  logs, compile errors, asset refresh, scene hierarchy, selection, and asset search
  (`agen_get_project_info`, `agen_read_console`, `agen_get_compile_errors`, `agen_refresh_assets`,
  `agen_get_scene_hierarchy`, `agen_get_selection`, `agen_find_assets`).
- **Analysis tab** — one-click scene + asset optimization audit, play-mode performance
  profiling, and whitelisted, Undo-able auto-fixes (`agen_audit_scene`, `agen_audit_assets`,
  `agen_perf_*`, `agen_apply_fixes`).
- **History tab** — read-only browser of past AI conversations for the project, grouped by date.
- **Neuron tab** — a live, Assets-only knowledge graph of scripts/prefabs/scenes, auto-grouped
  into named systems (`agen_graph_*`).
- **GitHub tab** — whole-project backup with browser sign-in.
- **Shared project memory** across both CLIs (`AGENTS.md` + `agen_memory_*`).
- One-time `install/` build script and full `INSTALL.txt` / `README.md` docs.

### Security
- All listeners bind to localhost only; terminal host uses per-session token authentication.

[Unreleased]: https://github.com/HardikBasera/Agen-Link/compare/v0.6.0...HEAD
[0.6.0]: https://github.com/HardikBasera/Agen-Link/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/HardikBasera/Agen-Link/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/HardikBasera/Agen-Link/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/HardikBasera/Agen-Link/compare/v0.4.5...v0.5.0
[0.4.5]: https://github.com/HardikBasera/Agen-Link/compare/v0.4.0...v0.4.5
[0.4.0]: https://github.com/HardikBasera/Agen-Link/compare/v0.3.2...v0.4.0
[0.3.2]: https://github.com/HardikBasera/Agen-Link/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/HardikBasera/Agen-Link/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/HardikBasera/Agen-Link/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/HardikBasera/Agen-Link/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/HardikBasera/Agen-Link/compare/v0.1.1...v0.2.0
[0.1.1]: https://github.com/HardikBasera/Agen-Link/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/HardikBasera/Agen-Link/releases/tag/v0.1.0
