# Known issues

Bugs and limitations we're aware of and have chosen to defer. If you hit one, you're not seeing
something new — and fixes are welcome (see [CONTRIBUTING.md](CONTRIBUTING.md)).

Last reviewed: 2026-12-25.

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

## Memory

- **Windows only.** On other systems the Memory tab says that the memory needs Windows.
- **Tied to your Windows account.** After a Windows reinstall, "Reset this PC" (also with "Keep my files"), on a new
  PC or under another Windows account, the memory cannot be opened. Use **Back up…** in the Memory tab before you
  reinstall Windows, keep the file outside your Windows user folder, and use **Restore…** afterwards. Without a
  backup the notes are lost.
- **A note the AI looked up leaves the encrypted folder.** It is sent to that AI's provider and stays in that AI's own
  history files on your PC, in plain text. Other tools you installed that record AI sessions can copy it.
- **An AI can still copy a note into a file with its own file tools.** It is told not to, and the GitHub
  tab's **Commit now**, **Initialize repo** and **Push** check for it. A commit the AI makes by itself is not checked.
- **Gemini in the Terminal view may use the memory less often.** Claude and ChatGPT in the Terminal, and all three in
  the Chat, get a few sentences about it with their start instructions. Gemini in the Terminal gets them only from the
  tool server, and it has not been checked that it reads them there. With two projects open it also has the limit
  described under Terminal below.
- **After switching the memory on, start a new AI session.** This goes for the main switch in Settings and for the
  project's switch in the Memory tab. Switching off works at once: a running AI is refused, although its tool list still
  names the two tools until the session is restarted.
- **The readable export has not been checked in every Markdown app.** It is laid out for Obsidian. Other apps may
  show the links between notes or the lines at the top of each file as plain text.
- **The AI tools find the right Unity Editor by a token file and the Editor's process number.** If the Editor crashed,
  Windows gave its number to another of your programs, and a program of another Windows account took the port at that
  moment, memory requests could reach that program until you open the project again. That makes a new token.
- **A password written as an ordinary word can get through.** The filter finds keys, tokens and passwords by their
  shape and by the words around them. Check a saved note in the Memory tab and delete it if needed.

## Switching AI

- **In the Terminal the new AI has to look the summary up itself.** It is told to do that before its first answer. Claude and
  Gemini did so in all of our tests (10 starts each). Gemini may ask you first. If an AI doesn't do it, write "look up what I did before".
- **A Terminal that is still open isn't told what you did in the Chat meanwhile.** An AI in the Terminal is told when it
  starts. Write "look up what I did before" there.
- **The same AI started again in the Terminal isn't told anything,** because a restart there usually means a fresh start.
  In the Chat it is told.
- **When your message to Gemini is only `/usage` or `/compact`,** the summary waits and goes with the message after it.
- **An AI that you start yourself in the project's folder counts too,** while Agen-Link's Terminal runs the same AI: both write
  into the same history.
- **Not passed on:** pictures, documents, code blocks, what a command printed, that a command, a web page, code run inside
  Unity or another program's tool failed, and files that were changed by a command and not by the AI's own editing.
- **From the Terminal only your messages, the AI's answers and the files it edited are passed on.** Objects changed in the
  scene, what you did not allow, what you undid and steps that failed are not.
- **A program that the old AI left running in the background can go on after the switch,** when the command that started it had
  already ended. A game server is an example. Close it yourself.
- **Some Terminal work can't be read.** Then the new AI is told only when the other one worked here. This happens with
  packed old ChatGPT files, when the AI was started in a sub-folder or through a linked folder, and with Claude when
  the project's path is very long.
- **After weeks of long Terminal sessions the summary may hold only the newest ones.** Agen-Link reads finished sessions for
  about half a second at most, so that Unity doesn't stand still. The longer record that the AI can look up has all of them.
- **"Delete the record" deletes Agen-Link's copy.** What an AI already got stays in that AI's own history.

## History

- **Claude's chats are missing for projects whose path has letters such as `ë` or `漢`,** and when Claude's settings folder
  was moved with `CLAUDE_CONFIG_DIR`. They are still in Claude's own history.
- **Some of Claude's own notes show up as your words,** for example the summary it writes when a chat gets long.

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
