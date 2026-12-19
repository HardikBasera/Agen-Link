# Known issues

Bugs and limitations we're aware of and have chosen to defer. If you hit one, you're not seeing
something new — and fixes are welcome (see [CONTRIBUTING.md](CONTRIBUTING.md)).

Last reviewed: 2026-12-16.

## Setup

- **Installing ChatGPT (Codex) rewrites your user PATH.** Entries written with a variable, such as
  `%USERPROFILE%\.cargo\bin`, are stored as plain paths afterwards. OpenAI's installer does this, not Agen-Link; every
  folder stays on the PATH. Seen on a clean Windows machine on 2026-12-19 with Codex 0.179.0.

## Chat

- **ChatGPT and Gemini chats aren't saved in History.** It lists when you chatted, but not what was said.
- **Gemini in Chat runs through Antigravity, but doesn't load your own Antigravity skills, plugins or MCP servers.** It gets a separate settings
  folder so that it asks before changing files and always talks to the project you have open. Use the Terminal for them.
- **PDFs go to ChatGPT as a file to open,** not as pages it can see. Claude and Gemini read them directly.
- **One Agen-Link window at a time.** A second one takes the chat over from the first.
- **Pictures can't be dragged from a web page.** Unity isn't given the file. Copy the picture and paste it instead.
- **Undo covers scene edits only.** Files stay as they are, and undo is off for replies that ran code or a menu
  command, because Unity can't reliably take those back.
- **On Unity 2021 and 2022.1, reply text can't be selected.** Use the Copy button under the reply.

## Terminal

### Antigravity in the Terminal gets Unity tools in only one project at a time

With two Unity projects open, Antigravity (Gemini) in the **Terminal** can use the Unity tools only in the
project whose Terminal session started last. In the other project its Unity requests are refused with a
message, so it never changes the wrong project.

- **Severity:** low.
- **Why:** Antigravity's terminal program reads one settings file for the whole PC, and that file can point
  at only one Unity project. Giving it a settings folder of its own would hide your own Antigravity settings.
- **Workaround:** restart the Terminal session in the project you are working in. Gemini in the **Chat**
  works in both projects, and so do Claude and ChatGPT.

### Maximizing the Agen-Link window drops the terminal session

Deliberately maximizing and then restoring the Agen-Link Editor window — double-clicking the window
tab, or Unity's "Maximize" command — recreates the window, and the embedded terminal loses its
connection to the running CLI session.

- **Severity:** low.
- **Note:** the *accidental* trigger is gone — pressing <kbd>Shift</kbd>+<kbd>Space</kbd> while typing
  no longer maximizes the window, because the Terminal tab now captures the keyboard while focused. So
  this only happens on an intentional maximize.
- **Workaround:** avoid maximizing the window mid-session; if you do, press **⟳ Restart** to start a
  fresh session. The underlying CLI process keeps running, but scrollback from before the maximize is
  not restored to the new view.

### Mouse clicks and drags are not forwarded to the CLI

The terminal forwards the scroll wheel, text selection/copy, paste, and the keyboard (including
<kbd>Shift</kbd>+<kbd>Tab</kbd>), but mouse **clicks and drags** are not yet forwarded to the child
CLI. Full-screen terminal apps that rely on mouse positioning won't receive those events.

- **Severity:** low.
- **Workaround:** use keyboard navigation.

---

Something not listed here? Please open an issue:
<https://github.com/HardikBasera/Agen-Link/issues>.
