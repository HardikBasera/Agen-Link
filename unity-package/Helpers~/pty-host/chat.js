var __getOwnPropNames = Object.getOwnPropertyNames;
var __commonJS = (cb, mod) => function __require() {
  return mod || (0, cb[__getOwnPropNames(cb)[0]])((mod = { exports: {} }).exports, mod), mod.exports;
};

// protocol.js
var require_protocol = __commonJS({
  "protocol.js"(exports2, module2) {
    var T2 = {
      AUTH: 0,
      INPUT: 1,
      RESIZE: 2,
      PING: 3,
      CHAT_CMD: 16,
      CHAT_EVT: 144,
      // chat.js: UTF-8 JSON
      HELLO: 128,
      OUTPUT: 129,
      EXIT: 130,
      PONG: 131
    };
    function encode2(type, payload) {
      payload = payload || Buffer.alloc(0);
      const buf = Buffer.alloc(5 + payload.length);
      buf.writeUInt8(type, 0);
      buf.writeUInt32BE(payload.length, 1);
      if (payload.length > 0) payload.copy(buf, 5);
      return buf;
    }
    var Decoder2 = class {
      constructor() {
        this.buf = Buffer.alloc(0);
      }
      push(chunk) {
        this.buf = Buffer.concat([this.buf, chunk]);
        const frames = [];
        while (this.buf.length >= 5) {
          const len = this.buf.readUInt32BE(1);
          if (this.buf.length < 5 + len) break;
          frames.push({ type: this.buf.readUInt8(0), payload: Buffer.from(this.buf.subarray(5, 5 + len)) });
          this.buf = this.buf.subarray(5 + len);
        }
        return frames;
      }
    };
    module2.exports = { T: T2, encode: encode2, Decoder: Decoder2 };
  }
});

// chat/policy.js
var require_policy = __commonJS({
  "chat/policy.js"(exports2, module2) {
    var crypto = require("node:crypto");
    var fs = require("node:fs");
    var path = require("node:path");
    var SERVER = "agenlink";
    var PREFIX = `mcp__${SERVER}__`;
    var ours = (tool) => tool.startsWith(PREFIX) ? tool.slice(PREFIX.length) : null;
    var GOES_AHEAD = /* @__PURE__ */ new Set([
      // looking
      "agen_ping",
      "agen_get_project_info",
      "agen_read_console",
      "agen_get_compile_errors",
      "agen_get_scene_hierarchy",
      "agen_get_selection",
      "agen_find_assets",
      "agen_graph_build",
      "agen_graph_status",
      "agen_graph_query",
      "agen_graph_systems",
      "agen_graph_name_systems",
      "agen_audit_scene",
      "agen_audit_assets",
      "agen_perf_start",
      "agen_perf_status",
      "agen_perf_report",
      "agen_find_gameobjects",
      "agen_get_gameobject",
      "agen_capture_screenshot",
      "agen_memory_list",
      "agen_memory_search",
      "agen_memory_append",
      // looking into the user's own private memory (agen_remember is judged by what it is asked to do: see plainRemember)
      "agen_recall",
      // what was done in this project with another AI; Unity shows it only what the user has not left out
      "agen_handover",
      // scene edits that Unity can undo, and running the game
      "agen_create_gameobject",
      "agen_modify_gameobject",
      "agen_manage_component",
      "agen_set_component_properties",
      "agen_set_selection",
      "agen_playmode",
      "agen_run_tests",
      "agen_refresh_assets"
    ]);
    var INTERNAL = /* @__PURE__ */ new Set(["TodoWrite", "TaskCreate", "TaskUpdate", "TaskList", "TaskGet", "ToolSearch"]);
    var READERS = /* @__PURE__ */ new Set(["Read", "Glob", "Grep", "LS"]);
    var WRITERS = /* @__PURE__ */ new Set(["Write", "Edit", "MultiEdit", "NotebookEdit"]);
    var MAX_CODE = 2e4;
    var ADDS_OR_RATES = /* @__PURE__ */ new Set(["save", "helped", "wrong"]);
    function plainRemember(input) {
      const action = input.action === void 0 ? "save" : input.action;
      if (!ADDS_OR_RATES.has(action)) return false;
      if (input.force !== void 0 && input.force !== false) return false;
      return action !== "save" || input.id === void 0 || input.id === null || input.id === "";
    }
    var oneLine = (s, max) => String(s == null ? "" : s).replace(/[\p{Cc}\u2028\u2029\s]+/gu, " ").trim().slice(0, max);
    function some(names, all = names.length) {
      const shown = names.slice(0, 3).map((n) => oneLine(n, 40));
      if (all > shown.length) shown.push(`${all - shown.length} more`);
      return shown.length > 1 ? `${shown.slice(0, -1).join(", ")} and ${shown.at(-1)}` : shown[0];
    }
    var NOTE_FIELDS = ["title", "summary", "body", "type", "tags", "triggers", "scope", "links", "source"];
    function describeRemember(input) {
      const id = oneLine(input.id, 40);
      const sent = NOTE_FIELDS.filter((f) => input[f] !== void 0 && input[f] !== null);
      const forced = input.force !== void 0 && input.force !== false;
      const [title, asks] = input.action === "forget" ? ["Remove a note from your memory?", "wants to remove this note from your memory."] : input.action === "update" ? ["Change a note in your memory?", "wants to change this note in your memory."] : forced && (input.action === void 0 || input.action === "save") ? ["Save a similar note to your memory?", "wants to save this note although a similar one is in your memory already."] : ["Change your memory?", "wants to change your memory."];
      return {
        // The key is a fingerprint of the whole request, so "allow for this chat" covers this one change only, and no
        // text of the note is kept in it.
        key: "memory:" + crypto.createHash("sha256").update(JSON.stringify(input)).digest("hex"),
        title,
        // Everything the user approves stands in the detail, which the card always shows. A code of more than one line
        // would wait behind "Show details" (DrawAsk in ChatThread.cs).
        detail: [asks, ...input.action === "forget" ? [id && `[${id}]`, "Takes this note out of use. It stays in the Memory tab's archive."] : [[id && `[${id}]`, oneLine(input.title, 100)].filter(Boolean).join(" "), oneLine(input.summary, 200), sent.length > 0 && `Changes: ${sent.join(", ")}`]].filter(Boolean).join("\n"),
        code: ""
      };
    }
    function real(p) {
      let dir = path.resolve(p);
      const tail = [];
      for (; ; ) {
        try {
          return path.join(fs.realpathSync.native(dir), ...tail);
        } catch (_) {
        }
        const up = path.dirname(dir);
        if (up === dir) return path.resolve(p);
        tail.unshift(path.basename(dir));
        dir = up;
      }
    }
    var CONTROL = /[\p{Cc}\u2028\u2029]/u;
    var plain = (p) => typeof p === "string" && p === p.trim() && !p.startsWith("~") && !CONTROL.test(p);
    var where = (cwd, p) => plain(p) ? path.resolve(cwd, p) : JSON.stringify(p);
    var nameOf = (cwd, p) => path.basename(plain(p) ? path.resolve(cwd, p) : String(p));
    function inside(root, p) {
      if (!plain(p)) return false;
      const rel = path.relative(real(root), real(path.resolve(root, p)));
      return rel === "" || rel !== ".." && !rel.startsWith(".." + path.sep) && !path.isAbsolute(rel);
    }
    var clip = (s) => {
      s = String(s == null ? "" : s);
      return s.length > MAX_CODE ? s.slice(0, MAX_CODE) + "\n\u2026 (shortened)" : s;
    };
    var mark = (s, m) => String(s == null ? "" : s).split("\n").map((l) => m + l).join("\n");
    var relOf = (cwd, p) => path.relative(real(cwd), real(path.resolve(cwd, p))).replace(/\\/g, "/");
    var dotted = (rel) => /(^|\/)\./.test(rel);
    var unique = (list) => [...new Set(list)];
    function describeWrite(tool, input, cwd) {
      const paths = [input.file_path, input.notebook_path].filter((p) => p != null);
      if (!paths.length) paths.push(".");
      const out = paths.filter((p) => !inside(cwd, p));
      const rels = out.length ? [] : unique(paths.map((p) => relOf(cwd, p)));
      const name = nameOf(cwd, paths[0]);
      const folder = rels.length ? path.posix.dirname(rels[0]) : "";
      const exists = !out.length && fs.existsSync(path.resolve(cwd, paths[0]));
      const edits = tool === "MultiEdit" ? input.edits || [] : tool === "Edit" ? [input] : null;
      return {
        // Dot folders (.git, .claude) can change what runs later, so "allow for this chat" never covers them.
        key: !out.length && !rels.some(dotted) ? "files" : "file:" + unique(paths.map((p) => where(cwd, p).toLowerCase())).join("|"),
        title: exists ? `Change ${name}?` : `Create ${name}?`,
        // Every path is named, also the ones inside the project: the request touches them all.
        detail: out.length ? `wants to write outside your project: ${unique(paths.map((p) => where(cwd, p))).join(" and ")}` : rels.length > 1 ? `wants to change ${rels.join(" and ")}.` : exists ? `wants to edit ${rels[0]}.` : `wants to add ${name} to ${folder === "." ? "your project folder" : folder}.`,
        code: clip(edits ? edits.map((e) => mark(e.old_string, "- ") + "\n" + mark(e.new_string, "+ ")).join("\n\n") : input.content != null ? input.content : input.new_source)
      };
    }
    var pathsOf = (input) => (input.changes || []).flatMap((c) => [c.path, c.to]).filter((p) => p != null && p !== "");
    function describePatch(input, cwd) {
      const list = input.changes || [], paths = pathsOf(input);
      if (!paths.length) return { key: "", title: "Change files?", detail: "wants to change files, but didn't say which.", code: "" };
      const out = paths.filter((p) => !inside(cwd, p));
      const rel = (p) => inside(cwd, p) ? relOf(cwd, p) : where(cwd, p);
      const verb = (c) => c.kind === "delete" ? "Delete" : c.kind === "add" ? "Create" : "Change";
      const deletes = list.some((c) => c.kind === "delete"), same = list.every((c) => verb(c) === verb(list[0]));
      return {
        key: !out.length && !deletes && !paths.some((p) => dotted(rel(p))) ? "files" : "file:" + paths.map((p) => where(cwd, p).toLowerCase()).join("|") + (deletes ? ":delete" : ""),
        title: `${same ? verb(list[0]) : "Change"} ${list.length === 1 ? nameOf(cwd, paths[0]) : some(list.map((c) => nameOf(cwd, c.path)))}?`,
        detail: out.length ? `wants to write outside your project: ${unique(out.map((p) => where(cwd, p))).join(" and ")}` : list.length === 1 ? `wants to ${verb(list[0]).toLowerCase()} ${rel(paths[0])}.` : `wants to ${same ? verb(list[0]).toLowerCase() : "change"} ${list.length} files in your project.`,
        code: clip(list.length === 1 ? list[0].diff : list.map((c) => `${verb(c)} ${rel(c.path)}
${c.diff || ""}`).join("\n\n"))
      };
    }
    function describe(tool, input, cwd) {
      const mine = ours(tool);
      const targets = Array.isArray(input.targets) ? input.targets.map(String) : [];
      if (WRITERS.has(tool)) return describeWrite(tool, input, cwd);
      if (tool === "Patch") return describePatch(input, cwd);
      if (READERS.has(tool)) {
        const places = placesOf(input);
        const filters = filtersOf(tool, input);
        return { key: JSON.stringify([tool, places, filters]), title: "Look outside your project?", detail: `wants to look at ${places.map((p) => plain(p) ? p : JSON.stringify(p)).join(" and ") || "another folder"}.`, code: clip(filters.map((f) => typeof f === "string" ? f : JSON.stringify(f)).join("\n")) };
      }
      if (tool === "Bash" || tool === "PowerShell") {
        const what = String(input.description || "").trim(), name = oneLine(what, 80).replace(/[.?!]+$/, "");
        return { key: "cmd:" + input.command, title: name ? `Run a command: ${name}?` : "Run a command?", detail: "wants to run a command on your computer" + (what.length > 80 ? `: ${what}` : "."), code: clip(input.command) };
      }
      if (tool === "WebFetch") {
        let host = "";
        try {
          host = new URL(input.url).host;
        } catch (_) {
        }
        return { key: "web:" + (host || input.url), title: `Open ${host || "a web page"}?`, detail: "wants to read a web page.", code: clip(input.url) };
      }
      if (tool === "WebSearch") return { key: "websearch", title: "Search the web?", detail: "wants to look something up online.", code: clip(input.query) };
      if (mine === "agen_delete_gameobjects") {
        const names = targets.map((t) => t.split("/").pop()).filter((t) => t && !/^-?\d+$/.test(t));
        return { key: mine, title: names.length ? `Delete ${some(names, targets.length)}?` : targets.length === 1 ? "Delete an object?" : `Delete ${targets.length} objects?`, detail: "wants to remove this from your scene.", code: clip(targets.join("\n")) };
      }
      if (mine === "agen_manage_scene") {
        const title = { save: "Save your scene?", create: "Create a new scene?" }[input.action] || (input.path ? `Open ${oneLine(path.posix.basename(String(input.path)), 80)}?` : "Open another scene?");
        return { key: `${mine}:${input.action}:${!!input.force}`, title, detail: input.force ? "wants to do this and throw away unsaved changes." : `wants to ${input.action} a scene.`, code: clip(input.path) };
      }
      if (mine === "agen_manage_asset") {
        const verb = { move: "Move", copy: "Copy", delete: "Delete" }[input.action] || "Replace";
        return { key: `${mine}:${input.action}`, title: `${verb} ${path.posix.basename(String(input.path || "a file"))}?`, detail: "This changes files in your project. Ctrl+Z can't undo it.", code: clip([input.path, input.destination].filter(Boolean).join("\nto ")) };
      }
      if (mine === "agen_remember") return describeRemember(input);
      if (mine === "agen_execute_code") return { key: "code:" + input.code, title: "Run code inside Unity?", detail: "wants to run this code in your Editor.", code: clip(input.code) };
      if (mine === "agen_execute_menu_item") return { key: "menu:" + input.menuPath, title: input.menuPath ? `Use the menu ${oneLine(input.menuPath, 80)}?` : "Use a Unity menu?", detail: "wants to click this menu item.", code: clip(input.menuPath) };
      if (mine === "agen_apply_fixes") {
        return { key: mine, title: "Apply performance fixes?", detail: "Ctrl+Z can undo scene changes, but not changes to textures, sounds or models.", code: clip((input.fixes || []).map((f) => `${f.type}  ${f.target}`).join("\n")) };
      }
      const shown = tool.replace(/^mcp__/, "").replace(/__/g, " / ");
      return { key: "tool:" + tool, title: `Use ${shown}?`, detail: "wants to use a tool that Agen-Link doesn't know.", code: clip(JSON.stringify(input, null, 2)) };
    }
    var MAX_COMBINATIONS = 64;
    var placesOf = (input) => [input.file_path, input.path].filter((p) => p != null);
    var filtersOf = (tool, input) => [tool === "Glob" ? input.pattern : input.glob].flat().filter((f) => f != null);
    function staysInside(filter) {
      if (typeof filter !== "string") return false;
      const f = filter.startsWith("!") ? filter.slice(1) : filter;
      if (/[\[\]():~]/.test(f) || CONTROL.test(f)) return false;
      const parts = [];
      let text = "", options = null;
      for (const ch of f) {
        if (ch === "{") {
          if (options) return false;
          parts.push([text]);
          text = "";
          options = [];
        } else if (ch === "}") {
          if (!options) return false;
          options.push(text);
          parts.push(options);
          text = "";
          options = null;
        } else if (ch === "," && options) {
          options.push(text);
          text = "";
        } else text += ch;
      }
      if (options) return false;
      parts.push([text]);
      let all = [""];
      for (const opts of parts) {
        if (all.length * opts.length > MAX_COMBINATIONS) return false;
        all = all.flatMap((a) => opts.map((o) => a + o));
      }
      return all.every((x) => !/^[\\/]/.test(x) && !x.includes("..") && !x.replace(/\\/g, "").includes(".."));
    }
    function safe(tool, input, cwd) {
      if (INTERNAL.has(tool)) return true;
      if (READERS.has(tool)) {
        const places = placesOf(input);
        return (places.length ? places : ["."]).every((p) => inside(cwd, p)) && filtersOf(tool, input).every(staysInside);
      }
      const mine = ours(tool);
      if (!mine) return false;
      if (GOES_AHEAD.has(mine)) return true;
      if (mine === "agen_remember") return plainRemember(input);
      return mine === "agen_manage_asset" && /^create_(material|prefab)$/.test(input.action || "") && !!input.path && plain(input.path) && inside(path.join(cwd, "Assets"), path.resolve(cwd, input.path)) && !fs.existsSync(path.resolve(cwd, input.path));
    }
    function routine(tool, input, cwd) {
      if (tool === "Patch") return describePatch(input, cwd).key === "files";
      if (tool === "Bash") return input.looksOnly === true;
      return ours(tool) === "agen_delete_gameobjects" || tool === "WebSearch";
    }
    function decide(tool, input, { mode, cwd, allowed, judge }) {
      input = input || {};
      if (mode === "full" || safe(tool, input, cwd)) return { allow: true, key: "", title: "", detail: "", code: "" };
      const d = describe(tool, input, cwd);
      return { allow: !!d.key && allowed.has(d.key) || !!judge && mode === "auto" && routine(tool, input, cwd), ...d };
    }
    module2.exports = { decide, staysInside, ours, inside, SERVER, GOES_AHEAD };
  }
});

// chat/labels.js
var require_labels = __commonJS({
  "chat/labels.js"(exports2, module2) {
    var path = require("node:path");
    var { ours } = require_policy();
    var n = (c, one, many) => c === 1 ? one : `${c} ${many}`;
    var fixed = (doing, did) => (c, done) => done ? did : doing;
    var counted = (doing, did, one, many) => (c, done) => `${done ? did : doing} ${n(c, one, many)}`;
    var MINE = {
      agen_ping: fixed("Checking the connection", "Checked the connection"),
      agen_get_project_info: fixed("Looking at your project", "Looked at your project"),
      agen_recall: fixed("Checking your memory", "Checked your memory"),
      agen_handover: fixed("Looking up your earlier work", "Looked up your earlier work"),
      agen_memory_append: fixed("Saving a project note", "Saved a project note"),
      // the other two project-notes tools only look: see GROUPS
      agen_read_console: fixed("Reading the Console", "Read the Console"),
      agen_get_compile_errors: fixed("Checking that it compiles", "Checked that it compiles"),
      agen_refresh_assets: fixed("Loading the changes into Unity", "Loaded the changes into Unity"),
      agen_get_scene_hierarchy: fixed("Looking at your scene", "Looked at your scene"),
      agen_get_selection: fixed("Checking what you have selected", "Checked what you have selected"),
      agen_find_assets: fixed("Searching your project", "Searched your project"),
      agen_find_gameobjects: fixed("Searching your scene", "Searched your scene"),
      agen_get_gameobject: counted("Looking at", "Looked at", "an object", "objects"),
      agen_create_gameobject: counted("Creating", "Created", "an object", "objects"),
      agen_modify_gameobject: counted("Adjusting", "Adjusted", "an object", "objects"),
      agen_delete_gameobjects: fixed("Deleting objects", "Deleted objects"),
      agen_manage_component: counted("Changing", "Changed", "a component", "components"),
      agen_set_component_properties: counted("Changing", "Changed", "some settings", "groups of settings"),
      agen_set_selection: fixed("Selecting objects", "Selected objects"),
      agen_capture_screenshot: fixed("Taking a picture of the view", "Took a picture of the view"),
      agen_run_tests: fixed("Running the tests", "Ran the tests"),
      agen_execute_code: fixed("Running code in Unity", "Ran code in Unity"),
      agen_execute_menu_item: fixed("Using a Unity menu", "Used a Unity menu"),
      agen_apply_fixes: fixed("Applying performance fixes", "Applied performance fixes"),
      agen_audit_scene: fixed("Checking the scene for slow spots", "Checked the scene for slow spots"),
      agen_audit_assets: fixed("Checking your files for slow spots", "Checked your files for slow spots")
    };
    var BY_ACTION = {
      agen_playmode: {
        play: ["Starting the game", "Started the game"],
        stop: ["Stopping the game", "Stopped the game"],
        pause: ["Pausing the game", "Paused the game"],
        unpause: ["Resuming the game", "Resumed the game"],
        other: ["Checking the game", "Checked the game"]
      },
      agen_manage_scene: {
        save: ["Saving the scene", "Saved the scene"],
        open: ["Opening a scene", "Opened a scene"],
        create: ["Creating a scene", "Created a scene"],
        other: ["Working on the scene", "Worked on the scene"]
      },
      agen_manage_asset: {
        create_material: ["Creating", "Created", "a material", "materials"],
        create_prefab: ["Creating", "Created", "a prefab", "prefabs"],
        move: ["Moving", "Moved", "a file", "files"],
        copy: ["Copying", "Copied", "a file", "files"],
        delete: ["Deleting", "Deleted", "a file", "files"],
        other: ["Changing", "Changed", "a file", "files"]
      },
      // The user's private memory. A step that did not work is marked by the server, so "Saved" is never shown for a note that was not kept.
      agen_remember: {
        forget: ["Removing a note from your memory", "Removed a note from your memory"],
        helped: ["Rating a note in your memory", "Rated a note in your memory"],
        wrong: ["Rating a note in your memory", "Rated a note in your memory"],
        other: ["Saving to your memory", "Saved to your memory"]
        // save (also when no action is named) and update
      }
    };
    var GROUPS = [
      ["agen_graph_", "Studying how your project fits together", "Studied how your project fits together"],
      ["agen_perf_", "Measuring performance", "Measured performance"],
      ["agen_memory_", "Checking project notes", "Checked project notes"]
    ];
    function describe(tool, input) {
      input = input || {};
      const mine = ours(tool);
      if (mine && BY_ACTION[mine]) {
        const a = Object.hasOwn(BY_ACTION[mine], input.action) && BY_ACTION[mine][input.action] || BY_ACTION[mine].other;
        return { key: `${mine}:${input.action}`, text: a.length === 2 ? fixed(...a) : counted(...a) };
      }
      if (mine && MINE[mine]) return { key: mine, text: MINE[mine] };
      const group = mine && GROUPS.find((g) => mine.startsWith(g[0]));
      if (group) return { key: group[0], text: fixed(group[1], group[2]) };
      const file = path.win32.basename(String(input.file_path || input.notebook_path || input.path || "a file"));
      switch (tool) {
        case "Read":
          return { key: "Read " + file, text: fixed(`Reading ${file}`, `Read ${file}`) };
        case "Write":
          return { key: "Write " + file, text: fixed(`Writing ${file}`, `Wrote ${file}`) };
        case "Edit":
        case "MultiEdit":
        case "NotebookEdit":
          return { key: "Edit " + file, text: fixed(`Changing ${file}`, `Changed ${file}`) };
        case "Patch": {
          const list = input.changes || [], one = list.length === 1 ? path.win32.basename(String(list[0].path)) : "";
          const all = (kind) => list.length > 0 && list.every((c) => c.kind === kind);
          const [doing, did] = all("add") ? ["Writing", "Wrote"] : all("delete") ? ["Deleting", "Deleted"] : ["Changing", "Changed"];
          return { key: `Patch ${did} ${one || list.length}`, text: fixed(`${doing} ${one || "files"}`, `${did} ${one || list.length + " files"}`) };
        }
        case "Glob":
        case "Grep":
        case "LS":
          return { key: "search", text: fixed("Searching your project", "Searched your project") };
        case "Bash":
        case "PowerShell":
          return { key: "command", text: counted("Running", "Ran", "a command", "commands") };
        case "WebSearch":
          return { key: "web", text: fixed("Searching the web", "Searched the web") };
        case "WebFetch":
          return { key: "page", text: counted("Reading", "Read", "a web page", "web pages") };
        case "TodoWrite":
        case "update_steps":
        case "TaskCreate":
        case "TaskUpdate":
        case "TaskList":
        case "TaskGet":
          return { key: "plan", text: fixed("Planning the steps", "Planned the steps") };
        case "ToolSearch":
          return { key: "tools", text: fixed("Getting its tools ready", "Got its tools ready") };
        case "Task":
        case "Agent":
          return { key: "helper", text: counted("Using", "Used", "a helper", "helpers") };
        case "AskUserQuestion":
          return { key: "question", text: fixed("Asking you a question", "Asked you a question") };
        default: {
          const shown = tool.replace(/^mcp__/, "").replace(/__/g, " / ");
          return { key: tool, text: (c, done) => `${done ? "Used" : "Using"} ${shown}${c > 1 ? ` ${c} times` : ""}` };
        }
      }
    }
    module2.exports = { describe };
  }
});

// chat/changes.js
var require_changes = __commonJS({
  "chat/changes.js"(exports2, module2) {
    var { ours } = require_policy();
    var parse = (s) => {
      try {
        return JSON.parse(s) || {};
      } catch (_) {
        return {};
      }
    };
    var leaf = (p) => String(p || "").split("/").pop();
    var isId = (t) => /^-?\d+$/.test(String(t));
    function collect(tool, input, resultText) {
      const out = { objects: [], files: [] };
      input = input || {};
      if (["Write", "Edit", "MultiEdit", "NotebookEdit"].includes(tool)) {
        const file = input.file_path || input.notebook_path;
        const isNew = tool === "Write" && !/has been updated/.test(resultText || "");
        if (file) out.files.push({ path: file, verb: isNew ? "Created" : "Changed" });
        return out;
      }
      if (tool === "Patch") {
        for (const c of input.changes || []) out.files.push({ path: c.to || c.path, verb: { add: "Created", delete: "Removed" }[c.kind] || (c.to ? "Moved" : "Changed") });
        return out;
      }
      const mine = ours(tool);
      if (!mine) return out;
      const r = parse(resultText);
      const add = (id, name, verb) => {
        if (name) out.objects.push({ id: typeof id === "number" ? id : 0, name, verb });
      };
      if (mine === "agen_create_gameobject") add(r.instanceID, r.name || input.name, "Added");
      else if (mine === "agen_modify_gameobject") add(r.instanceID, r.name, "Changed");
      else if (mine === "agen_delete_gameobjects") (r.results || []).filter((x) => x.ok).forEach((x) => add(0, leaf(x.path), "Removed"));
      else if (mine === "agen_set_component_properties" || mine === "agen_manage_component") {
        for (const t of Array.isArray(input.targets) ? input.targets : [input.target]) {
          if (t != null) add(isId(t) ? Number(t) : 0, isId(t) ? "#" + t : leaf(t), "Changed");
        }
      } else if (mine === "agen_manage_asset" && r.ok !== false) {
        out.files.push({ path: input.destination || input.path, verb: { delete: "Removed", move: "Moved" }[input.action] || "Created" });
      }
      return out;
    }
    function merge(total, add) {
      for (const o of add.objects) {
        const hit = total.objects.find((x) => o.id && x.id === o.id || (!o.id || !x.id) && x.name === o.name);
        if (!hit) {
          total.objects.push(o);
          continue;
        }
        if (o.verb === "Removed") hit.verb = o.verb;
        if (hit.name.startsWith("#") && !o.name.startsWith("#")) hit.name = o.name;
      }
      for (const f of add.files) {
        const hit = total.files.find((x) => x.path === f.path);
        if (!hit) total.files.push(f);
        else if (f.verb === "Removed") hit.verb = f.verb;
      }
      return total;
    }
    module2.exports = { collect, merge };
  }
});

// chat/account.js
var require_account = __commonJS({
  "chat/account.js"(exports2, module2) {
    var { spawn } = require("node:child_process");
    function run(cli, args, timeoutMs) {
      return new Promise((resolve) => {
        let out = "";
        const p = spawn(cli.exe, [...cli.exeArgs || [], "auth", ...args], { cwd: cli.cwd, windowsHide: true, stdio: ["ignore", "pipe", "ignore"] });
        const timer = setTimeout(() => p.kill(), timeoutMs);
        p.stdout.on("data", (d) => {
          out += d;
        });
        p.on("error", () => {
          clearTimeout(timer);
          resolve({ code: -1, out: "" });
        });
        p.on("close", (code) => {
          clearTimeout(timer);
          resolve({ code, out });
        });
      });
    }
    async function status(cli) {
      const { out } = await run(cli, ["status"], 15e3);
      try {
        const o = JSON.parse(out);
        return { known: true, loggedIn: !!o.loggedIn, email: o.email || "", plan: o.subscriptionType || "", method: o.authMethod || "" };
      } catch (_) {
        return { known: false, loggedIn: false, email: "", plan: "", method: "" };
      }
    }
    var signOut = (cli) => run(cli, ["logout"], 15e3);
    function signIn(cli, { email, console: api }, { onUrl, onDone }) {
      const args = [...cli.exeArgs || [], "auth", "login"];
      if (api) args.push("--console");
      if (email) args.push("--email", email);
      const p = spawn(cli.exe, args, { cwd: cli.cwd, windowsHide: true });
      let out = "", told = false, over = false;
      const finish = (ok) => {
        if (!over) {
          over = true;
          onDone(ok);
        }
      };
      p.stdout.on("data", (d) => {
        out += d;
        const m = !told && /(https:\/\/\S+)\s/.exec(out);
        if (m) {
          told = true;
          onUrl(m[1]);
        }
      });
      p.stderr.resume();
      p.stdin.on("error", () => {
      });
      p.on("error", () => finish(false));
      p.on("close", (code) => finish(code === 0));
      return {
        code: (c) => p.stdin.write(String(c).trim() + "\n"),
        cancel: () => {
          over = true;
          p.kill();
        }
      };
    }
    module2.exports = { status, signIn, signOut };
  }
});

// chat/attachments.js
var require_attachments = __commonJS({
  "chat/attachments.js"(exports2, module2) {
    var fs = require("node:fs");
    var path = require("node:path");
    var { inside } = require_policy();
    var MAX_COUNT = 10;
    var MAX_BYTES = 20 * 1024 * 1024;
    var MAX_IMAGE = 3.75 * 1024 * 1024;
    var MAX_PDF_TOTAL = 20 * 1024 * 1024;
    var MEDIA = { ".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".gif": "image/gif", ".webp": "image/webp" };
    function toContent(text, list, { cwd, pdf = true }) {
      list = list || [];
      if (list.length > MAX_COUNT) throw new Error(`You can add up to ${MAX_COUNT} attachments to a message.`);
      const blocks = [], notes = [];
      let pdfTotal = 0;
      for (const a of list) {
        if (a.kind === "unity") {
          notes.push(`Unity object: ${a.text || a.name}`);
          continue;
        }
        if (a.kind === "note") {
          notes.push(`${a.name}:
${a.text}`);
          continue;
        }
        if (!a.path || !inside(cwd, a.path)) throw new Error(`${a.name} couldn't be attached because it's outside your project.`);
        const full = path.resolve(cwd, a.path);
        let size;
        try {
          size = fs.statSync(full).size;
        } catch (_) {
          throw new Error(`${a.name} is no longer there. Remove it and add it again.`);
        }
        if (size > MAX_BYTES) throw new Error(`${a.name} is too big. Each attachment can be up to 20 MB.`);
        const rel = path.relative(cwd, full).replace(/\\/g, "/");
        const media = MEDIA[path.extname(full).toLowerCase()];
        if (a.kind === "image" && media && size <= MAX_IMAGE) {
          blocks.push({ type: "image", source: { type: "base64", media_type: media, data: fs.readFileSync(full).toString("base64") } });
          notes.push(`Picture "${a.name}" (also at ${rel})`);
        } else if (a.kind === "pdf" && pdf && pdfTotal + size <= MAX_PDF_TOTAL) {
          pdfTotal += size;
          blocks.push({ type: "document", source: { type: "base64", media_type: "application/pdf", data: fs.readFileSync(full).toString("base64") }, title: a.name });
        } else notes.push(`File "${a.name}" at ${rel}`);
      }
      const extra = notes.length ? `

[Attached by the user]
${notes.map((x) => "- " + x).join("\n")}` : "";
      blocks.push({ type: "text", text: (text || "Please look at what I attached.") + extra });
      return blocks;
    }
    module2.exports = { toContent, MAX_COUNT, MAX_BYTES };
  }
});

// chat/session.js
var require_session = __commonJS({
  "chat/session.js"(exports2, module2) {
    var crypto = require("node:crypto");
    var fs = require("node:fs");
    var path = require("node:path");
    var { spawn, spawnSync } = require("node:child_process");
    var { StringDecoder } = require("node:string_decoder");
    var { decide } = require_policy();
    var labels = require_labels();
    var changes = require_changes();
    var account = require_account();
    var { toContent } = require_attachments();
    var STOP_TIMEOUT = 6e3;
    var REPLY_TIMEOUT = 6e4;
    var MAX_RESTORE = 20 * 1024 * 1024;
    var HOLDS = "2.1.110";
    var LIMIT = /(usage|session|weekly|daily|hour|monthly|rate|spend(ing)?|credit) limit|hit your .{0,30}limit|credit balance|out of (extra |free )?(usage|credits)|quota|exhausted your capacity|resource_exhausted|\b429\b/i;
    var NO = "The user did not allow this. Do not try another way around it; ask them what they would like instead.";
    function friendly(text, ai = "Claude", hint = "") {
      text = String(text || "").trim();
      if (text.startsWith("{")) try {
        const o = JSON.parse(text);
        text = String((o.error || {}).message || o.message || text);
      } catch (_) {
      }
      const why = hint || (/not logged in|\/login|authenticat|unauthorized|oauth token|\b401\b/i.test(text) ? "signin" : /ENOTFOUND|ECONNREFUSED|ETIMEDOUT|fetch failed|unable to connect|connection (error|dropped|refused|reset)|ECONNRESET|network (issue|error)|error sending request/i.test(text) ? "offline" : LIMIT.test(text) ? "limit" : "");
      if (why === "signin") return { why, signedOut: true, text: "You need to sign in again." };
      if (why === "offline") return { why, text: ai + " can't be reached. Check your internet connection, then try again." };
      return { why, text: text || "Something went wrong. Try sending that again." };
    }
    var iso = (seconds) => seconds * 1e3 > Date.now() ? new Date(seconds * 1e3).toISOString() : "";
    var number = (version) => (/(\d+)\.(\d+)\.(\d+)/.exec(version || "") || []).slice(1).reduce((n, part) => n * 1e4 + Number(part), 0);
    function firstLine(text) {
      const line = String(text || "").replace(/<\/?tool_use_error>/g, "").split("\n").map((l) => l.trim()).find(Boolean) || "";
      if (/^(the user did not allow|user rejected|user denied|permission check failed)/i.test(line)) return "";
      return line.length > 200 ? line.slice(0, 201).replace(/\S*$/, "").trim() : line;
    }
    var left = (steps, key) => (Array.isArray(steps) ? steps : []).filter((s) => s && s.status !== "completed" && s[key]).map((s) => String(s[key]));
    var titleOf = (m) => (m.text || ((m.attachments || [])[0] || {}).name || "New chat").slice(0, 80);
    function killTree(child) {
      if (process.platform === "win32" && child.pid) spawnSync("taskkill", ["/PID", String(child.pid), "/T", "/F"], { windowsHide: true, stdio: "ignore", timeout: 5e3 });
      child.kill();
    }
    var ChatSession2 = class {
      /** @param cfg {exe, exeArgs, args, cwd, model, effort, mode}  @param emit (event) => void */
      constructor(cfg, emit) {
        this.cfg = cfg;
        this.out = emit;
        this.ai = cfg.name || "Claude";
        this.items = [];
        this.allowed = /* @__PURE__ */ new Set();
        this.nextId = 1;
        this.session = {
          cli: cfg.cli || "claude",
          name: this.ai,
          phase: "starting",
          error: "",
          title: "",
          account: { email: "", plan: "", method: "" },
          models: [],
          model: cfg.model || "default",
          effort: cfg.effort || "",
          mode: cfg.mode === "auto" ? "auto" : "ask",
          login: null,
          unity: "",
          conversation: ""
        };
        this.resetRun();
      }
      /** The CLI's id for this conversation. Unity keeps it, so a new helper can continue the same conversation. */
      get sid() {
        return this.session.conversation || null;
      }
      set sid(id) {
        if ((id || "") !== this.session.conversation) this.set({ conversation: id || "" });
      }
      resetRun() {
        clearTimeout(this.stopTimer);
        for (const done of (this.ctl || /* @__PURE__ */ new Map()).values()) done({ subtype: "error" });
        this.child = null;
        this.ctl = /* @__PURE__ */ new Map();
        this.open = /* @__PURE__ */ new Map();
        this.tools = /* @__PURE__ */ new Map();
        this.turn = null;
        this.live = null;
        this.stopping = false;
        this.held = null;
        this.resets = 0;
      }
      /**
       * After an Agen-Link update Unity hands over the items the old helper showed, in a file that is read once and deleted.
       * Called before anyone connects, so the first snapshot already holds them. Without them the chat goes on, with a note.
       */
      restore(file) {
        this.unseen = !!this.cfg.resume;
        if (!file) return;
        let items = null;
        try {
          if (fs.statSync(file).size <= MAX_RESTORE) items = JSON.parse(fs.readFileSync(file, "utf8"));
        } catch (_) {
        }
        try {
          fs.rmSync(file, { force: true });
          fs.rmdirSync(path.dirname(file));
        } catch (_) {
        }
        if (!Array.isArray(items) || !items.every((i) => i && typeof i === "object" && typeof i.id === "string")) {
          this.put({ kind: "turn", status: "note", message: "Agen-Link was updated, but the earlier messages couldn't be shown again. The conversation goes on." });
          return;
        }
        for (const i of items) {
          if ((i.kind === "ask" || i.kind === "question") && i.status === "open") i.status = "closed";
          if (i.kind === "step" && i.status === "run") {
            i.running = 0;
            i.failed = i.count;
            i.status = "fail";
          }
          const n = /^i(\d+)$/.exec(i.id);
          if (n) this.nextId = Math.max(this.nextId, Number(n[1]) + 1);
        }
        this.items = items;
        this.unseen = false;
        const first = items.find((i) => i.kind === "user");
        if (first) this.session.title = titleOf(first);
      }
      // ---- telling Unity ----
      snapshot() {
        return { t: "snapshot", session: this.session, items: this.items, ...this.lost ? { lost: true } : {} };
      }
      /**
       * Every start without the AI's own conversation comes here: it is gone (deleted, or cleaned up), or never began, because the program
       * was ended first. Unity is told once, so that it counts what follows as a new one.
       */
      lose() {
        const message = `${this.ai} lost this chat and starts without the earlier messages.`;
        const since = this.items.slice(this.items.findLastIndex((i) => i.message === message) + 1);
        if (!this.unseen && !since.some((i) => i.kind === "user")) return;
        this.unseen = false;
        this.put({ kind: "turn", status: "note", message });
        this.lost = true;
        if (this.out(this.snapshot()) !== false) this.lost = false;
      }
      set(patch) {
        this.flush();
        Object.assign(this.session, patch);
        this.out({ t: "session", session: this.session });
      }
      put(item) {
        this.flush();
        if (!item.id) {
          item.id = "i" + this.nextId++;
          this.items.push(item);
        }
        this.out({ t: "item", item });
        return item;
      }
      delta(text) {
        this.live.text += text;
        this.pending = (this.pending || "") + text;
        if (!this.timer) this.timer = setTimeout(() => this.flush(), 40);
      }
      flush() {
        clearTimeout(this.timer);
        this.timer = null;
        if (this.pending && this.live) this.out({ t: "delta", id: this.live.id, text: this.pending });
        this.pending = "";
      }
      // ---- the CLI process ----
      async start(resume) {
        const run = this.run = {};
        this.set({ phase: "starting", error: "", login: null });
        if (resume) this.sid = resume;
        const who = await account.status(this.cfg);
        if (this.run !== run) return;
        this.set({ account: { email: who.email, plan: who.plan, method: who.method } });
        if (who.known && !who.loggedIn) return this.set({ phase: "signedOut" });
        const s = this.session;
        const args = [
          ...this.cfg.exeArgs || [],
          "-p",
          "--input-format",
          "stream-json",
          "--output-format",
          "stream-json",
          "--verbose",
          "--include-partial-messages",
          "--permission-prompt-tool",
          "stdio",
          ...this.cfg.args || []
        ];
        if (s.model && s.model !== "default") args.push("--model", s.model);
        if (s.effort) args.push("--effort", s.effort);
        if (resume) args.push("--resume", resume);
        else this.lose();
        const child = this.spawnCli(args);
        this.resuming = !!resume;
        const init = await this.control({ subtype: "initialize" });
        if (this.child !== child) return;
        this.resuming = false;
        if (init.subtype === "error") return this.noAnswer();
        this.version = (init.response || {}).claude_code_version || "";
        if (!this.version) this.askVersion();
        const models = ((init.response || {}).models || []).filter((m) => !m.overflow).map((m) => ({ id: m.value, label: m.displayName, description: m.description || "", efforts: m.supportedEffortLevels || [] }));
        if (models.length) this.set({ models });
        await this.applyMode();
        if (this.child === child) this.set({ phase: "ready" });
      }
      /** Older versions don't name themselves. Until the answer is in, a hidden text goes the plain way (see tell). */
      askVersion() {
        const child = this.child, asked = spawn(this.cfg.exe, [...this.cfg.exeArgs || [], "--version"], { cwd: this.cfg.cwd, windowsHide: true });
        let answer = "";
        asked.stdout.on("data", (d) => {
          answer += d;
        });
        asked.on("error", () => {
        });
        asked.on("close", () => {
          if (this.child === child) this.version = answer;
        });
      }
      noAnswer() {
        this.kill();
        this.set({ phase: "error", error: `${this.ai} didn't answer. Restart to try again.` });
      }
      /** Starts the CLI and feeds each JSON line it prints to onMessage. */
      spawnCli(args) {
        this.resetRun();
        const child = this.child = spawn(this.cfg.exe, args, { cwd: this.cfg.cwd, windowsHide: true });
        const dec = new StringDecoder("utf8");
        let buf = "", err = "";
        child.stdin.on("error", () => {
        });
        child.stderr.on("data", (d) => {
          err = (err + d).slice(-2e3);
        });
        child.stdout.on("data", (d) => {
          buf += dec.write(d);
          for (let i; (i = buf.indexOf("\n")) >= 0; ) {
            const line = buf.slice(0, i);
            buf = buf.slice(i + 1);
            let m;
            try {
              m = JSON.parse(line);
            } catch (_) {
              continue;
            }
            if (this.child !== child || !m || typeof m !== "object") continue;
            try {
              this.onMessage(m);
            } catch (_) {
              this.refuse(m);
            }
          }
        });
        const gone = (why) => {
          if (this.child !== child) return;
          if (this.resuming && /no conversation found/i.test(err)) {
            this.child = null;
            this.resetRun();
            this.sid = null;
            this.start();
            return;
          }
          const f = friendly(why || (this.quietErrors ? "" : err), this.ai), stopped = this.stopping;
          this.child = null;
          this.closeAsks();
          this.endTurn(stopped ? "stopped" : "error", f.signedOut ? f.text : stopped ? "Stopped." : `${this.ai} stopped before it finished.`, stopped ? "stopped" : f.signedOut ? "signin" : "");
          this.resetRun();
          this.set(f.signedOut ? { phase: "signedOut" } : { phase: "error", error: why ? `${this.ai} couldn't be started. Check its path in Settings.` : `${this.ai} stopped unexpectedly. Restart to carry on from here.` });
        };
        child.on("error", (e) => gone(e.message));
        child.on("close", () => gone(""));
        return child;
      }
      refuse(m) {
        if (m.type === "control_request") this.write({ type: "control_response", response: { subtype: "success", request_id: m.request_id, response: { behavior: "deny", message: "Agen-Link could not read this request." } } });
      }
      kill() {
        const c = this.child;
        this.run = null;
        this.closeAsks();
        this.child = null;
        if (c) {
          try {
            c.stdin.end();
          } catch (_) {
          }
          killTree(c);
        }
        clearTimeout(this.stopTimer);
      }
      write(o) {
        if (this.child) this.child.stdin.write(JSON.stringify(o) + "\n");
      }
      control(request) {
        return new Promise((resolve) => {
          const id = "c" + this.nextId++;
          const timer = setTimeout(() => {
            this.ctl.delete(id);
            resolve({ subtype: "error" });
          }, REPLY_TIMEOUT);
          this.ctl.set(id, (r) => {
            clearTimeout(timer);
            resolve(r);
          });
          this.write({ type: "control_request", request_id: id, request });
        });
      }
      async applyMode() {
        const wanted = this.session.mode;
        this.control({ subtype: "apply_flag_settings", settings: { permissions: { ask: wanted === "ask" ? ["Bash", "PowerShell"] : [] } } });
        const r = await this.control({ subtype: "set_permission_mode", mode: wanted === "auto" ? "auto" : "default" });
        if (r.subtype === "error" && wanted === "auto" && this.session.mode === "auto") {
          this.set({ mode: "ask" });
          await this.applyMode();
        }
      }
      // ---- messages from the CLI ----
      onMessage(m) {
        if (m.type === "control_response") {
          const r = m.response || {}, done = this.ctl.get(r.request_id);
          this.ctl.delete(r.request_id);
          if (done) done(r);
        } else if (m.type === "control_request") this.onRequest(m);
        else if (m.type === "control_cancel_request") this.closeAsks(m.request_id);
        else if (m.type === "system" && m.subtype === "init") {
          this.sid = m.session_id;
          const us = (m.mcp_servers || []).find((x) => x.name === "agenlink");
          const unity = !us || us.status === "failed" ? "missing" : "ok";
          if (unity !== this.session.unity) this.set({ unity });
        } else if (m.type === "rate_limit_event") {
          const r = m.rate_limit_info || {};
          this.resets = r.status === "rejected" ? r.resetsAt : 0;
        } else if (m.parent_tool_use_id) {
        } else if (m.type === "stream_event") {
          this.held = null;
          this.onStream(m.event || {});
        } else if (m.type === "assistant") {
          this.held = null;
          const { content } = m.message || {};
          if (m.is_api_error_message && this.turn) this.turn.unshown = (Array.isArray(content) ? content : []).map((x) => x.text || "").join("\n");
          else this.onAssistant(content);
        } else if (m.type === "user") this.onResults((m.message || {}).content);
        else if (m.type === "result") this.onResult(m);
      }
      onStream(e) {
        if (e.type === "content_block_start" && e.content_block && e.content_block.type === "text") this.live = this.put({ kind: "text", text: "" });
        else if (e.type === "content_block_delta" && e.delta && e.delta.type === "text_delta" && this.live) this.delta(e.delta.text);
      }
      onAssistant(content) {
        for (const c of Array.isArray(content) ? content : []) {
          if (c.type === "text") {
            if (this.live) {
              this.flush();
              const it = this.live;
              this.live = null;
              if (it.text !== c.text) {
                it.text = c.text;
                this.put(it);
              }
            } else this.put({ kind: "text", text: c.text });
          } else if (c.type === "tool_use") this.beginStep(c);
        }
      }
      beginStep(c) {
        this.flush();
        this.live = null;
        const d = labels.describe(c.name, c.input);
        let step = this.items[this.items.length - 1];
        if (!step || step.kind !== "step" || step.key !== d.key) step = { kind: "step", key: d.key, tool: c.name, count: 0, running: 0, failed: 0 };
        step.count++;
        step.running++;
        this.tools.set(c.id, { tool: c.name, input: c.input, step, text: d.text });
        this.showStep(step, d.text);
      }
      showStep(step, text) {
        step.status = step.running > 0 ? "run" : step.failed === step.count ? "fail" : "ok";
        step.label = text(step.count, step.status !== "run");
        if (step.status === "ok") delete step.why;
        this.put(step);
      }
      onResults(content) {
        for (const c of Array.isArray(content) ? content : []) {
          if (c.type === "tool_result") this.finishStep(c.tool_use_id, c.is_error, typeof c.content === "string" ? c.content : (c.content || []).filter((x) => x.type === "text").map((x) => x.text).join("\n"));
        }
      }
      finishStep(id, failed, text) {
        const t = this.tools.get(id);
        if (!t) return;
        this.tools.delete(id);
        t.step.running--;
        if (failed) {
          t.step.failed++;
          t.step.why = firstLine(text) || void 0;
        } else if (this.turn) {
          changes.merge(this.turn.changes, changes.collect(t.tool, t.input, text));
          if (t.tool === "TodoWrite") this.turn.open = left((t.input || {}).todos, "content");
        }
        this.showStep(t.step, t.text);
      }
      onResult(m) {
        if (this.resuming) return void 0;
        if (this.held && m.num_turns === 0 && !m.is_error && (m.user_message_uuid ? m.user_message_uuid === this.held : !m.result)) {
          this.held = null;
          if (this.stopping) this.interrupt();
          return void 0;
        }
        if (this.stopping) return this.finishStop();
        if (!m.is_error) {
          if (this.turn && this.turn.unshown) this.put({ kind: "text", text: this.turn.unshown });
          this.endTurn("ok", "");
          return this.set({ phase: "ready" });
        }
        const limited = m.api_error === "usage_limit_reached" || m.api_error_status === 429;
        return this.failTurn(m.result || (m.errors || []).join("\n"), limited ? "limit" : "", limited ? iso(this.resets) : "");
      }
      failTurn(text, hint, until) {
        const f = friendly(text, this.ai, hint);
        this.endTurn("error", f.text, f.why, until);
        this.set({ phase: f.signedOut ? "signedOut" : "ready" });
      }
      /** @param why 'limit', 'signin', 'offline' or 'stopped'  @param until when a limit ends (ISO) */
      endTurn(status, message, why, until) {
        const t = this.turn;
        if (!t) return;
        this.turn = null;
        this.flush();
        this.live = null;
        for (const x of this.tools.values()) if (x.step.running) {
          x.step.running = 0;
          x.step.failed = status === "ok" ? x.step.failed : x.step.count;
          this.showStep(x.step, x.text);
        }
        this.tools.clear();
        if (t.changes.objects.length || t.changes.files.length) this.put({ kind: "changes", turn: t.user, ...t.changes });
        this.put({ kind: "turn", turn: t.user, status, seconds: Math.max(1, Math.round((Date.now() - t.at) / 1e3)), message, ...why ? { why } : {}, ...until ? { until } : {}, ...t.open.length ? { open: t.open } : {} });
      }
      // ---- approvals and questions ----
      onRequest(m) {
        const q = m.request || {};
        if (q.subtype !== "can_use_tool") return this.write({ type: "control_response", response: { subtype: "error", request_id: m.request_id, error: "Not supported by Agen-Link" } });
        const yes = (input) => this.write({ type: "control_response", response: { subtype: "success", request_id: m.request_id, response: { behavior: "allow", updatedInput: input } } });
        const no = (message) => this.write({ type: "control_response", response: { subtype: "success", request_id: m.request_id, response: { behavior: "deny", message } } });
        this.askFor(q.tool_name, q.input || {}, yes, no, m.request_id);
      }
      /** Goes ahead, or shows a card and waits. yes(input) and no(message) answer the CLI. */
      askFor(tool, input, yes, no, request) {
        let item, key = "";
        if (tool === "AskUserQuestion") item = { kind: "question", questions: input.questions || [], status: "open" };
        else {
          const d = decide(tool, input, { mode: this.session.mode, cwd: this.cfg.cwd, allowed: this.allowed, judge: this.judge });
          if (d.allow) return yes(input);
          key = d.key;
          item = { kind: "ask", title: d.title, detail: d.detail, code: d.code, status: "open" };
          if (!/^(Write|Edit|MultiEdit|NotebookEdit|Patch)$/.test(tool)) item.act = crypto.createHash("sha256").update(d.key + "\n" + d.code).digest("hex").slice(0, 16);
        }
        this.put(item);
        this.open.set(item.id, { item, yes, no, key, input, request });
        this.set({ phase: "waiting" });
      }
      settle(id, status, act) {
        const a = this.open.get(id);
        if (!a) return;
        this.open.delete(id);
        a.item.status = status;
        this.put(a.item);
        act(a);
        if (!this.open.size && this.turn && !this.stopping) this.set({ phase: "working" });
      }
      /** Not 'denied': that is only a click on No, and the next AI is told what the user refused. */
      closeAsks(request) {
        for (const [id, a] of [...this.open]) if (!request || a.request === request) this.settle(id, "closed", (x) => {
          if (!request) x.no(NO);
        });
      }
      // ---- commands from Unity ----
      async handle(c) {
        switch (c.t) {
          case "send":
            return this.send(c);
          case "stop":
            return this.stop();
          case "answer":
            return this.settle(c.id, c.allow ? "allowed" : "denied", (a) => {
              if (!c.allow) return a.no(NO);
              a.yes(a.input);
              if (!c.forChat) return;
              this.allowed.add(a.key);
              for (const [id, b] of [...this.open]) if (b.key === a.key && b.key) this.settle(id, "allowed", (x) => x.yes(x.input));
            });
          case "reply":
            return this.settle(c.id, "allowed", (a) => {
              a.item.answers = c.answers;
              this.put(a.item);
              a.yes({ ...a.input, answers: c.answers });
            });
          case "setModel":
            this.set({ model: c.model });
            return this.pushModel(c.model);
          case "setEffort":
            this.set({ effort: c.effort });
            return this.pushEffort(c.effort);
          case "setMode":
            if (!["ask", "auto", "full"].includes(c.mode)) return void 0;
            this.set({ mode: c.mode });
            if (c.mode === "full") {
              for (const [id, a] of [...this.open]) if (a.item.kind === "ask") this.settle(id, "allowed", (x) => x.yes(x.input));
            }
            return this.child ? this.applyMode() : void 0;
          // Nothing may start the program while it is paused for an update.
          case "newChat":
            return this.session.phase === "paused" ? this.refusePaused() : this.fresh("new");
          case "pause":
            return this.pause();
          case "restart":
            this.closeAsks();
            this.endTurn("error", "Restarted before this reply finished.");
            this.kill();
            return this.start(this.sid);
          case "signIn":
            return this.session.phase === "paused" ? this.refusePaused() : this.signIn(c);
          case "signInCode":
            return this.session.phase === "paused" ? this.refusePaused() : void (this.login && this.login.code(c.code));
          case "cancelSignIn":
            if (this.login) this.login.cancel();
            this.login = null;
            return this.set({ login: null, phase: this.child && this.signedIn !== false ? "ready" : "signedOut" });
          case "signOut":
            return this.signOut();
          default:
            return void 0;
        }
      }
      async send(c) {
        this.news = [this.news, c.news].filter(Boolean).join("\n");
        if (this.session.phase === "paused") return this.out({ t: "rejected", text: c.text, attachments: c.attachments || [], message: `${this.ai} is paused for an update. Send your message again when it's back.` });
        if (this.session.phase !== "ready") return this.out({ t: "rejected", text: c.text, attachments: c.attachments || [], message: `${this.ai} isn't ready yet.` });
        let content;
        try {
          content = toContent(c.text, c.attachments, { cwd: this.cfg.cwd, pdf: this.readsPdf });
        } catch (e) {
          return this.out({ t: "rejected", text: c.text, attachments: c.attachments || [], message: e.message });
        }
        const user = this.put({ kind: "user", text: c.text || "", attachments: (c.attachments || []).map(({ name, kind, path: path2 }) => ({ name, kind, path: path2 })) });
        const turn = this.turn = { user: user.id, at: Date.now(), changes: { objects: [], files: [] }, open: [] };
        this.set({ phase: "working", error: "", title: this.session.title || titleOf(c) });
        const hand = c.handover && String(c.handover.text || "").trim() ? c.handover : null;
        const hidden = [this.news && `[From Agen-Link] ${this.news}`, hand && hand.text].filter(Boolean).join("\n\n");
        if (hidden) {
          const way = await this.tell(content, hidden);
          if (this.turn !== turn) return void 0;
          if (way) this.news = "";
          else if (this.news) this.put(Object.assign(user, { untold: true }));
          if (way && hand) this.put({ kind: "handover", from: String(hand.from || ""), text: hand.text, way });
        }
        return this.deliver(content);
      }
      /**
       * Gives the AI a text that is not the user's words, without breaking their @file and /command. Claude keeps such a message for its
       * next request and does not answer it. @returns how it went, for the item Unity keeps; empty when it can't go with this message
       */
      async tell(content, text) {
        if (number(this.version) < number(HOLDS)) return this.behind(content, text);
        this.held = crypto.randomUUID();
        this.write({ type: "user", uuid: this.held, isSynthetic: true, shouldQuery: false, client_composed: true, parent_tool_use_id: null, message: { role: "user", content: [{ type: "text", text }] } });
        return "held";
      }
      /** The plain way, for a program that has no better one: a block of its own after the user's words. */
      behind(content, text) {
        content.push({ type: "text", text });
        return "behind";
      }
      deliver(content) {
        this.write({ type: "user", message: { role: "user", content } });
      }
      pushModel(model) {
        this.control({ subtype: "set_model", model });
      }
      pushEffort(effortLevel) {
        this.control({ subtype: "apply_flag_settings", settings: { effortLevel } });
      }
      interrupt() {
        this.control({ subtype: "interrupt" });
      }
      stop() {
        if (!this.turn || this.stopping) return;
        this.stopping = true;
        this.closeAsks();
        this.interrupt();
        this.stopTimer = setTimeout(() => {
          this.kill();
          this.finishStop(true);
          this.start(this.sid);
        }, this.cfg.stopTimeout || STOP_TIMEOUT);
      }
      finishStop(restarting) {
        clearTimeout(this.stopTimer);
        this.stopping = false;
        this.endTurn("stopped", "Stopped. Anything already added to your scene is still there.", "stopped");
        if (!restarting) this.set({ phase: "ready" });
      }
      /** Ends the program, for example while it is updated, but keeps the conversation and everything on screen. Restart continues it. */
      pause() {
        this.closeAsks();
        this.endTurn("stopped", "Paused before this reply finished.");
        if (this.login) {
          if (typeof this.login.cancel === "function") this.login.cancel();
          this.login = null;
        }
        this.kill();
        this.set({ phase: "paused", error: "", login: null });
      }
      refusePaused() {
        this.set({ error: `${this.ai} is paused for an update. Try again when it's back.` });
      }
      /** @param why 'new' for New chat, 'account' when the account changes: Unity keeps the two apart */
      clear(why = "new") {
        clearTimeout(this.stopTimer);
        this.kill();
        this.resetRun();
        this.items = [];
        this.unseen = false;
        this.news = "";
        this.allowed.clear();
        this.sid = null;
        this.session.title = "";
        this.out({ t: "clear", why });
      }
      fresh(why) {
        this.clear(why);
        return this.start();
      }
      signIn(c) {
        if (this.turn || this.session.phase === "starting") return;
        if (this.login) this.login.cancel();
        this.set({ phase: "signingIn", error: "", login: { url: "" } });
        this.login = account.signIn(this.cfg, c, {
          onUrl: (url) => this.set({ login: { url } }),
          onDone: (ok) => {
            this.login = null;
            if (ok) return this.fresh("account");
            return this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.child ? "ready" : "signedOut" });
          }
        });
      }
      async signOut() {
        if (this.turn) {
          this.closeAsks();
          this.endTurn("stopped", "Stopped.");
        }
        this.clear("account");
        this.set({ phase: "starting", error: "" });
        await account.signOut(this.cfg);
        const who = await account.status(this.cfg);
        if (who.loggedIn) return this.set({ phase: "signedOut", account: who, error: "This PC is still signed in with an API key or another setting, which signing out can't remove." });
        return this.set({ phase: "signedOut", account: { email: "", plan: "", method: "" } });
      }
    };
    ChatSession2.prototype.readsPdf = true;
    module2.exports = { ChatSession: ChatSession2, friendly, iso, left };
  }
});

// chat/rpc.js
var require_rpc = __commonJS({
  "chat/rpc.js"(exports2, module2) {
    var { spawn } = require("node:child_process");
    var { ChatSession: ChatSession2 } = require_session();
    var TIMEOUT = 6e4;
    var LOGIN_TIMEOUT = 10 * 6e4;
    var CLIENT = { name: "agen-link", title: "Agen-Link", version: "1" };
    var RpcSession = class extends ChatSession2 {
      /** Resolves to the result, or to {error} - never rejects. */
      request(method, params, timeout = TIMEOUT) {
        return new Promise((resolve) => {
          const id = this.nextId++;
          const timer = timeout ? setTimeout(() => {
            this.ctl.delete(id);
            resolve({ error: { message: `${this.ai} didn't answer.` } });
          }, timeout) : null;
          if (timer && timer.unref) timer.unref();
          this.ctl.set(id, (r) => {
            clearTimeout(timer);
            resolve(r.error || r.subtype === "error" ? { error: r.error || { message: "" } } : r.result || {});
          });
          this.write({ jsonrpc: "2.0", id, method, params });
        });
      }
      notify(method, params) {
        this.write({ jsonrpc: "2.0", method, params });
      }
      reply(id, result) {
        this.write({ jsonrpc: "2.0", id, result });
      }
      refuse(m) {
        if (m.method && m.id !== void 0) this.write({ jsonrpc: "2.0", id: m.id, error: { code: -32601, message: "Not supported by Agen-Link" } });
      }
      onMessage(m) {
        if (!m.method) {
          const done = this.ctl.get(m.id);
          this.ctl.delete(m.id);
          if (done) done(m);
        } else if (m.id !== void 0) this.onAsked(m.method, m.params || {}, m);
        else this.onNote(m.method, m.params || {});
      }
      // ---- streamed text ----
      stream(id, text) {
        if (!text) return;
        if (!this.live || this.liveId !== id) {
          this.flush();
          this.live = this.put({ kind: "text", text: "" });
          this.liveId = id;
        }
        this.delta(text);
      }
      // ---- the helper makes the decisions, so a change of mode needs nothing from the CLI ----
      async applyMode() {
      }
      pushModel() {
      }
      pushEffort() {
      }
      openBrowser(url) {
        if (!/^https:\/\//.test(url) || process.env.AGEN_LINK_NO_BROWSER) return;
        const [exe, args] = process.platform === "win32" ? ["rundll32.exe", ["url.dll,FileProtocolHandler", url]] : [process.platform === "darwin" ? "open" : "xdg-open", [url]];
        spawn(exe, args, { windowsHide: true, stdio: "ignore" }).on("error", () => {
        });
      }
    };
    RpcSession.prototype.judge = true;
    RpcSession.prototype.quietErrors = true;
    module2.exports = { RpcSession, CLIENT, LOGIN_TIMEOUT };
  }
});

// chat/codex.js
var require_codex = __commonJS({
  "chat/codex.js"(exports2, module2) {
    var { RpcSession, CLIENT } = require_rpc();
    var { iso, left } = require_session();
    var { SERVER } = require_policy();
    function unwrap(command) {
      const m = /^"[^"]*\\(?:pwsh|powershell)\.exe" -Command (?:'([^']*)'|"((?:[^"\\]|\\[^])*)"|([^\s'"\\]+))$/i.exec(String(command || ""));
      if (!m) return String(command || "");
      return m[2] !== void 0 ? m[2].replace(/\\([^])/g, "$1") : m[1] !== void 0 ? m[1] : m[3];
    }
    var effortsOf = (m) => (m.supportedReasoningEfforts || []).map((e) => e.reasoningEffort).filter((e) => e !== "persistent");
    var looksOnly = (actions) => Array.isArray(actions) && actions.length > 0 && actions.every((a) => ["read", "listFiles", "search"].includes(a.type));
    function kindOf(info) {
      if (typeof info === "string") return /limit|budget/i.test(info) ? "limit" : info === "unauthorized" ? "signin" : "";
      if (!info || typeof info !== "object") return "";
      const [name] = Object.keys(info), { httpStatusCode: status } = info[name] || {};
      return status === 401 ? "signin" : status === 429 ? "limit" : !status && /ConnectionFailed$/.test(name) ? "offline" : "";
    }
    var patch = (changes) => ({ changes: (changes || []).map((c) => ({ path: c.path, to: (c.kind || {}).move_path || void 0, kind: (c.kind || {}).type, diff: c.diff })) });
    var CodexSession2 = class _CodexSession extends RpcSession {
      resetRun() {
        super.resetRun();
        this.begun = /* @__PURE__ */ new Map();
        this.turnId = null;
        this.limits = {};
      }
      async start(resume) {
        const run = this.run = {};
        this.set({ phase: "starting", error: "", login: null });
        if (resume) this.sid = resume;
        const child = this.spawnCli([...this.cfg.exeArgs || [], "app-server", ...this.cfg.args || [], "-c", `mcp_servers.${SERVER}.default_tools_approval_mode="prompt"`]);
        const stale = () => this.run !== run || this.child !== child;
        const hello = await this.request("initialize", { clientInfo: CLIENT, capabilities: null });
        if (stale()) return;
        if (hello.error) return this.noAnswer();
        this.notify("initialized");
        if (!await this.readAccount() || stale()) {
          if (!stale()) this.set({ phase: "signedOut" });
          return;
        }
        const list = await this.request("model/list", {});
        if (stale()) return;
        this.defaults = {};
        const models = (list.data || []).filter((m) => !m.hidden).map((m) => {
          this.defaults[m.model] = m.defaultReasoningEffort;
          return { id: m.model, label: m.displayName, description: m.description || "", efforts: effortsOf(m) };
        });
        const s = this.session;
        const model = models.some((m) => m.id === s.model) ? s.model : null;
        const params = { cwd: this.cfg.cwd, model, ...this.cfg.prompt ? { developerInstructions: this.cfg.prompt } : {}, ...this.safety(true) };
        let thread = resume ? await this.request("thread/resume", { threadId: resume, ...params }) : { error: true };
        if (stale()) return;
        const anew = thread.error;
        if (anew) thread = await this.request("thread/start", params);
        if (stale()) return;
        if (thread.error) {
          this.kill();
          return this.set({ phase: "error", error: thread.error.message || `${this.ai} couldn't start a chat.` });
        }
        this.sid = thread.thread.id;
        if (anew) this.lose();
        const usable = !models.length || models.some((m) => m.id === thread.model);
        const picked = usable ? thread.model : ((list.data || []).find((m) => m.isDefault) || { model: models[0].id }).model;
        const wanted = !models.length ? "" : s.model && s.model !== "default" && !model ? s.model : usable ? "" : thread.model;
        const used = (models.find((m) => m.id === picked) || {}).label || picked;
        this.note = wanted ? `${wanted} isn't available to you right now, so this chat is using ${used} instead.` : "";
        this.set({ models, model: picked, effort: this.fitEffort(models, picked, s.effort || thread.reasoningEffort) });
        this.set({ phase: "ready" });
      }
      /** Said once, and only after a reply: Unity's undo and History both rely on what comes before that. */
      endTurn(status, message, why, until) {
        const talking = !!this.turn;
        super.endTurn(status, message, why, until);
        if (!talking || !this.note || this.said) return;
        this.said = true;
        this.put({ kind: "turn", status: "note", message: this.note });
      }
      fitEffort(models, id, effort) {
        const m = models.find((x) => x.id === id);
        return !m || m.efforts.includes(effort) ? effort || "" : this.defaults[id] || "";
      }
      safety(starting) {
        const full = this.session.mode === "full";
        if (starting) return { approvalPolicy: "untrusted", approvalsReviewer: "user", sandbox: full ? "danger-full-access" : "workspace-write" };
        return {
          approvalPolicy: "untrusted",
          approvalsReviewer: "user",
          sandboxPolicy: full ? { type: "dangerFullAccess" } : { type: "workspaceWrite", writableRoots: [], networkAccess: true, excludeTmpdirEnvVar: false, excludeSlashTmp: false }
        };
      }
      pushModel(id) {
        this.set({ effort: this.fitEffort(this.session.models, id, this.session.effort) });
      }
      // ---- account ----
      async readAccount() {
        const r = await this.request("account/read", { refreshToken: false });
        if (r.error) return true;
        const a = r.account;
        this.signedIn = !!a || !r.requiresOpenaiAuth;
        this.set({ account: { email: a && a.email || "", plan: a && a.planType || "", method: a && a.type || "" } });
        return this.signedIn;
      }
      async signIn() {
        if (this.turn || this.session.phase === "starting") return void 0;
        if (!this.child) {
          await this.start(this.sid);
          if (!this.child) return void 0;
        }
        if (this.login) this.login.cancel();
        this.set({ phase: "signingIn", error: "", login: { url: "" } });
        const login = this.login = { id: null, early: [], cancel: () => {
          if (login.id) this.request("account/login/cancel", { loginId: login.id });
        }, code: () => {
        } };
        const r = await this.request("account/login/start", { type: "chatgpt" });
        if (this.login !== login) {
          login.id = r.loginId;
          login.cancel();
          return void 0;
        }
        if (r.error || !r.authUrl) return this.signInFailed();
        login.id = r.loginId;
        this.set({ login: { url: r.authUrl } });
        for (const p of login.early) this.onNote("account/login/completed", p);
        if (this.login === login) this.openBrowser(r.authUrl);
        return void 0;
      }
      signInFailed() {
        this.login = null;
        this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.signedIn ? "ready" : "signedOut" });
      }
      async signOut() {
        const r = this.child ? await this.request("account/logout") : { error: true };
        if (r.error) return this.set({ error: "Signing out didn't work. Please try again." });
        if (this.turn) {
          this.closeAsks();
          this.endTurn("stopped", "Stopped.");
        }
        this.clear("account");
        return this.start();
      }
      // ---- talking ----
      /** Added to the conversation like a message of the user, but outside the turn: it is not in the list's title and survives a compaction. */
      async tell(content, text) {
        const r = await this.request("thread/inject_items", { threadId: this.sid, items: [{ type: "message", role: "user", content: [{ type: "input_text", text }] }] });
        return r.error ? this.behind(content, text) : "inject";
      }
      async deliver(content) {
        const input = content.map((c) => c.type === "image" ? { type: "image", url: `data:${c.source.media_type};base64,${c.source.data}` } : { type: "text", text: c.text, text_elements: [] });
        const turn = this.turn, s = this.session;
        const r = await this.request("turn/start", { threadId: this.sid, input, model: s.model, effort: s.effort || null, ...this.safety() });
        if (this.turn !== turn) return;
        if (r.error) {
          if (this.stopping) this.finishStop();
          else this.failTurn(r.error.message);
          return;
        }
        this.turnId = (r.turn || {}).id;
        if (this.stopping) this.interrupt();
      }
      interrupt() {
        if (this.turnId) this.request("turn/interrupt", { threadId: this.sid, turnId: this.turnId });
      }
      onNote(method, p) {
        if (method === "account/login/completed") {
          if (!this.login) return void 0;
          if (!this.login.id) {
            this.login.early.push(p);
            return void 0;
          }
          if (p.loginId && p.loginId !== this.login.id) return void 0;
          if (!p.success) return this.signInFailed();
          this.login = null;
          return this.fresh("account");
        }
        if (method === "account/rateLimits/updated") {
          this.limits = p.rateLimits || {};
          return void 0;
        }
        if (method === "mcpServer/startupStatus/updated") {
          if (p.name === SERVER && p.status !== "starting") this.set({ unity: p.status === "ready" ? "ok" : "missing" });
          return void 0;
        }
        if (p.threadId !== this.sid || !this.turn) return void 0;
        if (method === "item/agentMessage/delta") return this.stream(p.itemId, p.delta);
        if (method === "turn/plan/updated") {
          this.turn.open = left(p.plan, "step");
          return void 0;
        }
        if (method === "item/started") return this.onStarted(p.item);
        if (method === "item/completed") return this.onFinished(p.item);
        if (method === "turn/completed") return this.onTurnEnd(p.turn || {});
        return void 0;
      }
      /** @returns {[string, object]|null} the tool name and input the shared rules understand */
      static read(item) {
        switch (item.type) {
          case "commandExecution":
            return ["Bash", { command: unwrap(item.command), looksOnly: looksOnly(item.commandActions) }];
          case "fileChange":
            return ["Patch", patch(item.changes)];
          case "mcpToolCall":
            return [`mcp__${item.server}__${item.tool}`, item.arguments || {}];
          case "webSearch":
            return ["WebSearch", { query: item.query }];
          default:
            return null;
        }
      }
      onStarted(item) {
        const call = _CodexSession.read(item);
        if (!call || this.begun.has(item.id)) return;
        this.begun.set(item.id, call);
        this.beginStep({ id: item.id, name: call[0], input: call[1] });
      }
      onFinished(item) {
        if (item.type === "agentMessage") {
          if (this.live && this.liveId === item.id) {
            this.flush();
            const it = this.live;
            this.live = null;
            if (it.text !== item.text) {
              it.text = item.text;
              this.put(it);
            }
          } else if (item.text) this.put({ kind: "text", text: item.text });
          return;
        }
        this.onStarted(item);
        const text = ((item.result || {}).content || []).filter((x) => x.type === "text").map((x) => x.text).join("\n");
        const failed = ["failed", "declined"].includes(item.status) || !!item.error;
        this.finishStep(item.id, failed, failed ? (item.error || {}).message || text || item.aggregatedOutput : text);
      }
      onTurnEnd(turn) {
        if (this.turnId && turn.id !== this.turnId) return void 0;
        this.turnId = null;
        this.begun.clear();
        if (this.stopping) return this.finishStop();
        this.closeAsks();
        if (turn.status === "failed") {
          const e = turn.error || {}, kind = kindOf(e.codexErrorInfo), full = [this.limits.primary, this.limits.secondary].filter((w) => w && w.usedPercent >= 100);
          return this.failTurn(e.message, kind, kind === "limit" ? iso(Math.max(0, ...full.map((w) => w.resetsAt || 0))) : "");
        }
        this.endTurn("ok", "");
        return this.set({ phase: "ready" });
      }
      // ---- approvals ----
      onAsked(method, p, m) {
        const decision = (d) => () => this.reply(m.id, { decision: d });
        if (method === "item/commandExecution/requestApproval") {
          return this.askFor("Bash", { command: unwrap(p.command), looksOnly: p.kind === "command" && looksOnly(p.commandActions), description: p.reason || "" }, decision("accept"), decision("decline"), m.id);
        }
        if (method === "item/fileChange/requestApproval") {
          const known = this.begun.get(p.itemId);
          const input = known && known[0] === "Patch" ? known[1] : { changes: [] };
          return this.askFor("Patch", p.grantRoot ? { changes: [...input.changes, { path: p.grantRoot, kind: "update", diff: "" }] } : input, decision("accept"), decision("decline"), m.id);
        }
        if (method === "mcpServer/elicitation/request") {
          const tool = /run tool "([^"]+)"/.exec(p.message || ""), meta = p._meta || {};
          if (meta.codex_approval_kind !== "mcp_tool_call" || !tool) return this.reply(m.id, { action: "decline", content: null, _meta: null });
          return this.askFor(`mcp__${p.serverName}__${tool[1]}`, meta.tool_params || {}, () => this.reply(m.id, { action: "accept", content: {}, _meta: null }), () => this.reply(m.id, { action: "decline", content: null, _meta: null }), m.id);
        }
        if (method === "item/tool/requestUserInput") {
          const asked = p.questions || [];
          const questions = asked.map((q) => ({ header: q.header, question: q.question, options: q.options || [], multiSelect: false }));
          const answers = (given) => Object.fromEntries(asked.map((q) => [q.id, { answers: [].concat((given || {})[q.question] || []).map(String) }]));
          return this.askFor("AskUserQuestion", { questions }, (input) => this.reply(m.id, { answers: answers(input.answers) }), () => this.reply(m.id, { answers: answers({}) }), m.id);
        }
        return this.refuse(m);
      }
    };
    module2.exports = { CodexSession: CodexSession2, unwrap };
  }
});

// chat/antigravity.js
var require_antigravity = __commonJS({
  "chat/antigravity.js"(exports2, module2) {
    var fs = require("node:fs");
    var path = require("node:path");
    var { RpcSession, CLIENT, LOGIN_TIMEOUT } = require_rpc();
    var { left } = require_session();
    var { SERVER, inside } = require_policy();
    var RULES = { enableTelemetry: false, permissions: { allow: [], ask: ["write_file(*)", "command(*)", "mcp(*)"], deny: [] } };
    var AUTH_NEEDED = -32e3;
    var END = "[End of the handover]";
    var strings = (v, out = []) => {
      if (typeof v === "string") out.push(v);
      else if (v && typeof v === "object") Object.values(v).forEach((x) => strings(x, out));
      return out;
    };
    var same = (a, b) => {
      const n = (s) => local(s).replace(/\\/g, "/").replace(/\/+$/, "").toLowerCase();
      return n(a) === n(b);
    };
    var local = (p) => String(p || "").replace(/^\/(?=[A-Za-z]:[\\/])/, "");
    var lines = (s, m) => s ? s.split("\n").map((l) => m + l).join("\n") : "";
    function read(call) {
      const a = call.rawInput || call.args || {};
      const diffs = (call.content || []).filter((c) => c.type === "diff");
      const sent = (call.locations || []).map((l) => local(l && l.path));
      const at = sent.filter(Boolean);
      const place = sent.length > 0 && at.length === sent.length && new Set(at).size === 1 ? at[0] : null;
      switch (call.name) {
        case "run_command":
          return ["Bash", { command: a.CommandLine, description: a.toolSummary }];
        case "call_mcp_tool":
          return [`mcp__${a.ServerName}__${a.ToolName}`, a.Arguments || {}];
        case "search_web":
          return ["WebSearch", { query: a.query || a.Query || "" }];
        case "read_url_content":
          return ["WebFetch", { url: a.Url || a.url || "" }];
        default:
      }
      if (call.kind === "edit" || diffs.length) {
        const changes = diffs.length ? diffs.map((d) => ({ path: local(d.path), kind: d.oldText == null ? "add" : "update", diff: d.oldText == null ? d.newText || "" : [lines(d.oldText, "- "), lines(d.newText, "+ ")].filter(Boolean).join("\n") })) : (at.length ? at : [a.Path].filter(Boolean)).map((p) => ({ path: p, kind: fs.existsSync(p) ? "update" : "add", diff: a.Content || "" }));
        return ["Patch", { changes }];
      }
      if (call.kind === "read" && place) return ["Read", { file_path: place }];
      if (call.kind === "search" && place) {
        const all = strings(a);
        if (all.length) return ["Grep", { path: place, glob: all.filter((s) => !same(s, place)) }];
      }
      return [String(call.name || call.title || "a tool"), a];
    }
    var AntigravitySession2 = class extends RpcSession {
      async start(resume) {
        const run = this.run = {};
        this.set({ phase: "starting", error: "", login: null });
        if (resume) this.sid = resume;
        const dir = path.join(this.cfg.home, "antigravity-cli");
        try {
          fs.mkdirSync(dir, { recursive: true });
          fs.writeFileSync(path.join(dir, "settings.json"), JSON.stringify(RULES, null, 2));
        } catch (e) {
          return this.set({ phase: "error", error: `Agen-Link couldn't write its Antigravity settings: ${e.message}` });
        }
        const child = this.spawnCli([...this.cfg.exeArgs || [], "acp", "--gemini-dir", this.cfg.home]);
        const stale = () => this.run !== run || this.child !== child;
        const hello = await this.request("initialize", { protocolVersion: 1, clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false }, clientInfo: CLIENT });
        if (stale()) return void 0;
        if (hello.error) return this.noAnswer();
        this.embeds = !!((hello.agentCapabilities || {}).promptCapabilities || {}).embeddedContext;
        const mcp = this.cfg.mcp, where = { cwd: this.cfg.cwd, ...this.cfg.prompt ? { _meta: { antigravity: { systemPrompt: { append: this.cfg.prompt } } } } : {}, mcpServers: mcp ? [{ name: SERVER, command: mcp.command, args: mcp.args, env: Object.entries(mcp.env || {}).map(([name, value]) => ({ name, value })) }] : [] };
        let s = resume ? await this.request("session/resume", { sessionId: resume, ...where }) : { error: true };
        if (stale()) return void 0;
        if (resume && s.error) s = await this.request("session/resume", { sessionId: resume, ...where });
        if (stale()) return void 0;
        const resumed = !s.error;
        if (s.error) s = await this.request("session/new", where);
        if (stale()) return void 0;
        if (s.error) {
          this.signedIn = false;
          if (s.error.code === AUTH_NEEDED || /authenticat|sign.?in|log.?in/i.test(s.error.message)) return this.set({ phase: "signedOut" });
          this.kill();
          return this.set({ phase: "error", error: s.error.message || `${this.ai} couldn't start a chat.` });
        }
        this.signedIn = true;
        this.sid = resumed ? resume : s.sessionId;
        if (!resumed) this.lose();
        const tier = (((s._meta || {}).antigravity || {}).tier || {}).name || this.session.account.plan;
        this.set({ account: { email: "", plan: tier || "", method: "google" }, unity: mcp ? this.session.unity : "missing" });
        const { model, effort } = this.session;
        this.readOptions(s.configOptions);
        if (model !== this.session.model && this.session.models.some((m) => m.id === model)) await this.option("model", model);
        if (effort && effort !== this.session.effort) await this.option("thought_level", effort);
        if (!stale()) this.set({ phase: "ready" });
        return void 0;
      }
      // ---- model and effort ----
      readOptions(options) {
        const find = (id) => (options || []).find((o) => o.id === id);
        const model = find("model"), level = find("thought_level");
        if (!model) return;
        const efforts = level ? level.options.map((o) => o.value) : [];
        this.set({ models: model.options.map((o) => ({ id: o.value, label: o.name, description: o.description || "", efforts })), model: model.currentValue, effort: level ? level.currentValue : "" });
      }
      async option(configId, value) {
        const r = await this.request("session/set_config_option", { sessionId: this.sid, configId, value });
        if (!r.error) this.readOptions(r.configOptions);
      }
      pushModel(id) {
        return this.option("model", id);
      }
      pushEffort(id) {
        return this.option("thought_level", id);
      }
      // ---- account ----
      async signIn() {
        if (this.turn || this.session.phase === "starting") return void 0;
        if (!this.child) {
          await this.start(this.sid);
          if (!this.child) return void 0;
        }
        this.set({ phase: "signingIn", error: "", login: { url: "" } });
        const login = this.login = { cancel: () => {
        }, code: () => {
        } };
        const r = await this.request("authenticate", { methodId: "oauth-personal" }, LOGIN_TIMEOUT);
        if (this.login !== login) return void 0;
        this.login = null;
        if (!r.error) return this.fresh("account");
        return this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.signedIn ? "ready" : "signedOut" });
      }
      async signOut() {
        const r = this.child ? await this.request("logout", {}) : { error: true };
        if (r.error) return this.set({ error: "Signing out didn't work. Please try again." });
        if (this.turn) {
          this.closeAsks();
          this.endTurn("stopped", "Stopped.");
        }
        this.clear("account");
        return this.start();
      }
      // ---- talking ----
      /** A document in the message. agy keeps it in the user's message, so the mark at its end is what a reader cuts it out by. */
      async tell(content, text) {
        if (/^\s*\/(usage|compact)\s*$/i.test(content.find((c) => c.type === "text").text)) return "";
        if (!this.embeds) return this.behind(content, text);
        content.push({ type: "told", text: text.endsWith("\n" + END) ? text : `${text}
${END}` });
        return "resource";
      }
      async deliver(content) {
        this.warning = null;
        const prompt = content.map((c) => {
          if (c.type === "image") return { type: "image", mimeType: c.source.media_type, data: c.source.data };
          if (c.type === "document") return { type: "resource", resource: { uri: "attachment:///" + encodeURIComponent(c.title), mimeType: c.source.media_type, blob: c.source.data } };
          if (c.type === "told") return { type: "resource", resource: { uri: "agen-link://handover", mimeType: "text/markdown", text: c.text } };
          return { type: "text", text: c.text };
        });
        const turn = this.turn;
        const r = await this.request("session/prompt", { sessionId: this.sid, prompt }, 0);
        if (this.turn !== turn) return void 0;
        if (this.stopping) return this.finishStop();
        this.closeAsks();
        if (r.error) return this.failTurn(r.error.message);
        if (this.warning) {
          const said = this.warning.text.replace(/^\s*⚠\s*/, "").trim();
          this.warning = null;
          return this.failTurn((/Message: (.+?), Status:/.exec(said) || [])[1] || said);
        }
        const cut = { max_tokens: "The reply was too long and was cut off. Ask it to carry on.", max_turn_requests: "It stopped after a lot of steps. Ask it to carry on.", refusal: `${this.ai} can't help with that.` }[r.stopReason];
        this.endTurn(cut ? "error" : "ok", cut || "");
        return this.set({ phase: "ready" });
      }
      interrupt() {
        this.notify("session/cancel", { sessionId: this.sid });
      }
      onNote(method, p) {
        const u = p.update || {};
        if (method !== "session/update" || p.sessionId !== this.sid || this.session.phase === "starting") return;
        if (u.sessionUpdate === "config_option_update") this.readOptions(u.configOptions);
        else if (!this.turn) {
        } else if (u.sessionUpdate === "agent_message_chunk" && u.content && u.content.type === "text") {
          const id = u.messageId || "reply", { text } = u.content;
          this.showWarning();
          if (id !== this.liveId && /^\n⚠ [^]+\n$/.test(text)) this.warning = { id, text };
          else this.stream(id, text);
        } else if (u.sessionUpdate === "usage_update") this.showWarning();
        else if (u.sessionUpdate === "plan") this.turn.open = left(u.entries, "content");
        else if (u.sessionUpdate === "tool_call" || u.sessionUpdate === "tool_call_update") this.onTool(u);
      }
      /** It was Gemini's own words after all. */
      showWarning() {
        const w = this.warning;
        this.warning = null;
        if (w) this.stream(w.id, w.text);
      }
      onTool(u) {
        this.showWarning();
        if (!this.tools.has(u.toolCallId)) {
          if (u.status === "completed" || u.status === "failed") {
            if (u.sessionUpdate === "tool_call_update") return;
          }
          let [name, input] = read(u);
          if (name === "Read" && inside(this.cfg.home, input.file_path)) [name, input] = ["ToolSearch", {}];
          this.beginStep({ id: u.toolCallId, name, input });
        }
        if (u.status !== "completed" && u.status !== "failed") return;
        const out = u.rawOutput, text = typeof out === "string" ? out : (u.content || []).map((c) => (c.content || {}).text || "").join("\n");
        if (u.status === "completed" && this.tools.get(u.toolCallId).tool.startsWith(`mcp__${SERVER}__`) && this.session.unity !== "ok") this.set({ unity: "ok" });
        this.finishStep(u.toolCallId, u.status === "failed", text);
      }
      // ---- approvals ----
      onAsked(method, p, m) {
        if (method !== "session/request_permission") return this.refuse(m);
        const options = p.options || [], once = (kind) => options.find((o) => o.kind === kind);
        const answer = (o) => this.reply(m.id, { outcome: o ? { outcome: "selected", optionId: o.optionId } : { outcome: "cancelled" } });
        const [name, input] = read(p.toolCall || {});
        return this.askFor(name, input, () => answer(once("allow_once")), () => answer(once("reject_once")), m.id);
      }
    };
    module2.exports = { AntigravitySession: AntigravitySession2, read };
  }
});

// chat.js
var net = require("node:net");
var { encode, Decoder, T } = require_protocol();
var { ChatSession } = require_session();
var { CodexSession } = require_codex();
var { AntigravitySession } = require_antigravity();
var TOKEN = process.env.UBCHAT_TOKEN || "";
var CONFIG = JSON.parse(process.env.UBCHAT_CONFIG || "{}");
var PARENT_PID = Number(process.env.UBCHAT_PARENT_PID || 0);
delete process.env.UBCHAT_TOKEN;
var client = null;
var write = (sock, event) => {
  try {
    sock.write(encode(T.CHAT_EVT, Buffer.from(JSON.stringify(event))));
  } catch (_) {
  }
};
var Session = { codex: CodexSession, antigravity: AntigravitySession }[CONFIG.cli] || ChatSession;
var session = new Session(CONFIG, (event) => {
  if (client) write(client, event);
  return !!client;
});
session.restore(CONFIG.restore);
var server = net.createServer((sock) => {
  const dec = new Decoder();
  let authed = false;
  sock.on("data", (chunk) => {
    for (const f of dec.push(chunk)) {
      if (!authed) {
        if (f.type !== T.AUTH || !TOKEN || f.payload.toString() !== TOKEN) {
          sock.destroy();
          return;
        }
        authed = true;
        if (client) client.destroy();
        client = sock;
        session.flush();
        write(sock, session.snapshot());
        session.lost = false;
      } else if (f.type === T.CHAT_CMD) {
        let command;
        try {
          command = JSON.parse(f.payload.toString());
        } catch (_) {
          continue;
        }
        Promise.resolve(session.handle(command)).catch((e) => session.set({ error: String(e.message || e) }));
      }
    }
  });
  sock.on("close", () => {
    if (client === sock) client = null;
  });
  sock.on("error", () => {
  });
});
var quit = () => {
  session.kill();
  if (session.login) session.login.cancel();
  process.exit(0);
};
server.listen(0, "127.0.0.1", () => {
  process.stdout.write(`UBCHAT_PORT=${server.address().port}
`);
  session.start(CONFIG.resume || void 0);
});
if (PARENT_PID) setInterval(() => {
  try {
    process.kill(PARENT_PID, 0);
  } catch (_) {
    quit();
  }
}, 3e3);
