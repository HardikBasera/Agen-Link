using System;
using System.Collections.Generic;
using AgenLink.UserMemory;

/// <summary>
/// Test data: the kind of notes a Unity game developer ends up with after a few projects. The search tests and the
/// golden questions run against these. Lists inside one row are separated by '|'.
/// </summary>
internal static class SearchCorpus
{
    // key, type, title, summary, tags, triggers, scope, body
    private static readonly string[][] Rows =
    {
        // ---- scripting ----
        new[] { "serialize-private", "style", "Expose tunables as [SerializeField] private fields with a Tooltip", "When a script needs values tuned in the Inspector. Public fields are not wanted.", "style/code|inspector|serialization", "SerializeField", "", "The user adjusts feel in the Inspector and dislikes public fields. Example: [SerializeField, Tooltip(\"m/s\")] private float moveSpeed = 6f;" },
        new[] { "no-find", "style", "Wire references in the Inspector, never GameObject.Find or singletons", "When one script needs another object or a manager.", "style/code|architecture|references", "FindObjectOfType|GameObject.Find", "", "Find calls are slow and hide dependencies. Use serialized references or pass them in from a bootstrap object." },
        new[] { "naming", "style", "Private fields use _camelCase, methods and properties PascalCase", "Naming convention for every new C# script.", "style/code|naming", "", "", "Constants are PascalCase. No Hungarian prefixes. Event handlers start with On." },
        new[] { "debug-ambiguous", "mistake", "Qualify UnityEngine.Debug in files that import System.Diagnostics", "CS0104 after adding a using System.Diagnostics line: Debug is an ambiguous reference.", "scripting|errors/compile|namespaces", "CS0104", "", "Two namespaces define Debug. Write UnityEngine.Debug or add using Debug = UnityEngine.Debug. The same goes for Random and Object." },
        new[] { "tmp-asmdef", "mistake", "CS0246 for TMPro means the asmdef lacks the Unity.TextMeshPro reference", "The type or namespace name TMPro could not be found in a folder with its own assembly definition.", "scripting|errors/compile|asmdef|textmeshpro", "CS0246|TMPro", "", "Add Unity.TextMeshPro to the asmdef references. The same pattern holds for InputSystem and UI Toolkit." },
        new[] { "null-unity-object", "mistake", "Do not use ?. or ?? on Unity objects", "MissingReferenceException or code running on a destroyed object after a null-conditional check.", "scripting|null|lifetime", "MissingReferenceException", "", "Unity overrides == so that a destroyed object counts as null; ?. and ?? go around that. Write if (thing != null)." },
        new[] { "nre-awake-order", "mistake", "Get your own references in Awake, touch other objects in Start", "NullReferenceException in OnEnable or Awake because another object is not initialised yet.", "scripting|lifecycle|execution-order", "NullReferenceException", "", "The order of Awake between objects is not fixed. Cache own components in Awake and use other objects from Start on." },
        new[] { "coroutine-inactive", "mistake", "Coroutines stop when their GameObject is deactivated", "A timer or fade never finishes after SetActive(false).", "scripting|coroutines", "", "", "Run the coroutine on an object that stays active, or on a small runner object." },
        new[] { "async-void", "style", "Use coroutines or async Awaitable, never async void", "When writing delayed or sequenced gameplay code.", "style/code|async|coroutines", "", "unity6", "Exceptions in async void are lost. On Unity 6 Awaitable is fine; otherwise coroutines." },
        new[] { "editor-folder", "mistake", "UnityEditor code must live in an Editor folder or inside #if UNITY_EDITOR", "The build fails with CS0234 or CS0246 for the UnityEditor namespace although the Editor compiles fine.", "scripting|build|editor", "CS0234|UnityEditor", "", "Player builds do not include UnityEditor. Move the file to an Editor folder or wrap the code." },
        new[] { "formerly-serialized", "mistake", "Add FormerlySerializedAs before renaming a serialized field", "Inspector values reset to their defaults after a field rename.", "scripting|serialization|refactoring", "FormerlySerializedAs", "", "Unity matches serialized data by field name. Keep the attribute until every scene and prefab has been saved again." },
        new[] { "unity6-velocity", "note", "Unity 6 renamed Rigidbody.velocity to linearVelocity and drag to linearDamping", "CS0618 obsolete warning for velocity or drag on Unity 6.", "physics|api-changes|upgrade", "CS0618|linearVelocity", "unity6", "Use rb.linearVelocity and rb.linearDamping on 6000.x. On 2022.3 the old names are the only ones." },
        new[] { "find-first", "note", "FindObjectOfType is obsolete: use FindFirstObjectByType or FindAnyObjectByType", "CS0618 warning for FindObjectOfType after an upgrade.", "scripting|api-changes|upgrade", "CS0618|FindObjectOfType", "unity6", "FindAnyObjectByType is faster when any instance will do. Serialized references are still preferred." },
        new[] { "scriptable-config", "technique", "Keep tuning data in ScriptableObjects, one asset per enemy or weapon", "When designing data for enemies, weapons, items or levels.", "architecture|data|scriptableobject", "ScriptableObject", "", "Designers edit assets without touching code. Do not write to them at run time in a build." },
        new[] { "events", "style", "Decouple systems with C# events or UnityEvents, not direct calls", "When UI, audio or scoring must react to gameplay.", "architecture|events", "", "", "The player raises OnDied; UI and audio subscribe. Unsubscribe in OnDisable." },
        // ---- physics ----
        new[] { "rb-move", "mistake", "Move a Rigidbody with MovePosition in FixedUpdate, never transform.position", "Player jitters, stutters or passes through thin walls.", "physics|rigidbody|movement", "", "3d", "Writing transform.position skips the physics step and interpolation. Use rb.MovePosition in FixedUpdate and turn Interpolate on." },
        new[] { "ccd", "technique", "Use Continuous collision detection for fast projectiles", "Bullets tunnel through thin colliders at high speed.", "physics|collision|projectiles", "", "", "Set Collision Detection to Continuous Dynamic on the bullet, or raycast between frames." },
        new[] { "compare-tag", "style", "Use CompareTag, not tag == \"Player\"", "When checking tags in trigger or collision callbacks.", "style/code|physics|performance", "CompareTag", "", "The string comparison allocates garbage; CompareTag does not, and it reports unknown tags." },
        new[] { "trigger-2d", "mistake", "2D triggers need OnTriggerEnter2D and a Rigidbody2D on one of the objects", "A 2D trigger never fires.", "physics|2d|triggers", "OnTriggerEnter2D", "2d", "The 3D callback names are silently ignored by 2D physics. One side needs a Rigidbody2D; kinematic is fine." },
        new[] { "coyote", "style", "Platformer jumps use coyote time 0.1 s and a jump buffer of 0.12 s", "When building or tuning a jump for a platformer character.", "game-feel|platformer|jump", "", "", "The user wants forgiving jumps. Also cut the jump short when the button is released." },
        new[] { "char-controller", "technique", "Use a kinematic character controller for the player, not a dynamic Rigidbody", "Choosing how the player character moves and collides.", "physics|character|movement", "CharacterController", "3d", "Dynamic bodies slide on slopes and get pushed around. Move with CharacterController.Move and apply gravity by hand." },
        // ---- input ----
        new[] { "input-system", "style", "Use the Input System package only, never the legacy Input class", "When reading keyboard, gamepad or touch input.", "input|input-system", "InvalidOperationException|Input.GetKey", "", "Legacy Input throws InvalidOperationException when only the new backend is active. Use an Input Actions asset and PlayerInput." },
        new[] { "mobile-controls", "technique", "Mobile controls: on-screen stick and buttons through the Input System", "Adding touch controls for a phone or tablet.", "input|mobile|touch|ui", "OnScreenStick", "mobile", "One Input Actions asset; OnScreenStick and OnScreenButton bound to gamepad paths; keep the UI inside the safe area." },
        // ---- UI ----
        new[] { "tmp-only", "style", "Use TextMeshPro for all text, never the legacy UI Text", "When adding labels, buttons or any text to a Canvas.", "ui|textmeshpro", "", "", "Legacy Text is blurry when scaled. Use TMP_Text in scripts so that UI and world text both work." },
        new[] { "canvas-split", "technique", "Split a UI into several Canvases so a changing label does not rebuild everything", "UI causes frame spikes when a health bar or timer updates every frame.", "ui|performance|canvas", "", "", "A change dirties the whole Canvas. Put dynamic elements on their own Canvas and turn Raycast Target off where it is not needed." },
        new[] { "safe-area", "technique", "Fit mobile UI to Screen.safeArea", "UI hidden behind the notch or rounded corners on phones.", "ui|mobile|layout", "", "mobile", "A small script sets the anchors of a root panel from Screen.safeArea. Test with the Device Simulator." },
        new[] { "uitk-editor", "style", "Editor windows use UI Toolkit; in-game UI stays on uGUI", "Choosing a UI system for a tool window or for the game HUD.", "ui|editor|ui-toolkit", "", "", "The user knows uGUI best for run time. UI Toolkit with UXML and USS for editor tools." },
        // ---- rendering ----
        new[] { "urp-pink", "mistake", "Pink materials after switching to URP: convert them with the Render Pipeline Converter", "Materials turn pink or magenta after installing URP or importing an asset made for the built-in pipeline.", "rendering|urp|materials|shaders", "", "urp", "Built-in shaders do not render in URP. Window, Rendering, Render Pipeline Converter. Custom shaders need a rewrite." },
        new[] { "urp-rendergraph", "note", "URP 17 renderer features must use the Render Graph API", "A custom ScriptableRenderPass shows an obsolete warning or does nothing in Unity 6.", "rendering|urp|render-graph|api-changes", "ScriptableRenderPass|RecordRenderGraph", "urp|unity6", "Execute is the compatibility path. Implement RecordRenderGraph. Compatibility Mode is a temporary switch in the Graphics settings." },
        new[] { "urp-no-standard", "style", "In URP projects use Lit or Simple Lit, never the Standard shader", "Creating a material from code or choosing a shader in a URP project.", "rendering|urp|materials", "", "urp", "Shader.Find(\"Universal Render Pipeline/Lit\"). The Standard shader renders pink." },
        new[] { "srp-batcher", "technique", "Keep shaders SRP Batcher compatible and avoid material property blocks", "Too many draw calls or SetPass calls in URP or HDRP.", "rendering|performance|batching", "MaterialPropertyBlock", "urp|hdrp", "Per-material properties must sit in the UnityPerMaterial CBUFFER. Property blocks break the batcher; use material instances or GPU instancing." },
        new[] { "hdrp-exposure", "mistake", "HDRP scene too dark or white: check the Exposure override in the Volume", "The scene renders black or blown out after adding a light in HDRP.", "rendering|hdrp|lighting|volume", "", "hdrp", "HDRP lights use physical units. Set Exposure to Automatic, or match the light intensity in lux and lumen." },
        new[] { "shadergraph", "style", "Author shaders in Shader Graph unless a feature needs hand-written HLSL", "When a new visual effect or material needs a custom shader.", "rendering|shaders|shader-graph", "", "urp|hdrp", "Graphs survive pipeline upgrades better. Custom Function nodes for the rare HLSL part." },
        new[] { "light-baking", "technique", "Bake lighting for static geometry on mobile, mixed lights with Shadowmask", "Realtime lights and shadows are too slow on phones.", "rendering|lighting|lightmaps|mobile", "", "mobile", "Mark static objects and use light probes for moving ones. Lightmap resolution 10 to 20 texels per unit." },
        // ---- animation ----
        new[] { "animator-hash", "style", "Cache Animator parameter ids with Animator.StringToHash", "Setting Animator parameters from scripts.", "animation|animator|performance", "StringToHash", "", "static readonly int Speed = Animator.StringToHash(\"Speed\"); no string lookup each frame, and typos are caught in one place." },
        new[] { "root-motion", "mistake", "Turn off Apply Root Motion when a script moves the character", "The character slides, drifts or moves twice as fast as intended while animated.", "animation|movement|root-motion", "", "", "Root motion and script movement add up. Choose one of them per character." },
        new[] { "anim-events", "mistake", "Animation events fail silently when the receiver method is missing", "Footstep sounds or hit frames do not fire; the Console says the event has no receiver.", "animation|events|audio", "AnimationEvent", "", "The method must be on a component of the same GameObject as the Animator. Check the spelling and the parameter type." },
        // ---- audio ----
        new[] { "audio-mixer", "technique", "Route all audio through an AudioMixer with Music, SFX and UI groups", "Setting up audio or a volume settings menu.", "audio|mixer|settings", "AudioMixer", "", "Expose the group volumes. Convert the slider value with Mathf.Log10(value) * 20 to get decibels." },
        new[] { "audio-pool", "technique", "Play one-shot sounds from a pool of AudioSources", "Many overlapping sound effects, or sounds cut off when the object is destroyed.", "audio|pooling|sfx", "PlayClipAtPoint", "", "PlayClipAtPoint creates garbage and ignores the mixer. Use pooled sources routed to the SFX group." },
        // ---- builds ----
        new[] { "android-il2cpp", "note", "Android release builds: IL2CPP, ARM64, and a target API level the store accepts", "Google Play rejects the upload, or the build is ARMv7 only.", "build|android|il2cpp", "", "android", "Mono cannot build ARM64. Set the target API level to the highest installed one and ship an app bundle (AAB)." },
        new[] { "android-keystore", "workflow", "Never put the Android keystore or its passwords in the project or in notes", "Setting up Android signing for a release build.", "build|android|signing|security", "", "android", "The user types the keystore details into Player Settings by hand each session. Do not write them to files or to the memory." },
        new[] { "ios-xcode", "note", "iOS builds make an Xcode project: add capabilities there or from a post-process script", "Preparing an iPhone build or adding a capability such as push notifications.", "build|ios|xcode", "", "ios", "Use PostProcessBuild with PBXProject to add capabilities, so that a clean build does not lose them." },
        new[] { "webgl-limits", "note", "WebGL has no threads or raw sockets and needs compressed builds served with the right headers", "A WebGL build fails to load in the browser, or code using System.Threading or sockets does nothing.", "build|webgl|browser", "", "webgl", "Use UnityWebRequest and coroutines. Brotli needs the Content-Encoding header; otherwise enable the decompression fallback." },
        new[] { "webgl-memory", "mistake", "WebGL: out of memory on load means textures and audio are too big", "The browser tab crashes or shows an out of memory error when the WebGL game starts.", "build|webgl|memory|textures", "", "webgl", "Lower the max texture size, use compressed formats, load audio compressed in memory and strip unused assets." },
        new[] { "il2cpp-stripping", "mistake", "IL2CPP strips code only used by reflection: add a link.xml", "MissingMethodException or a type not found only in the built player, not in the Editor.", "build|il2cpp|stripping|reflection", "MissingMethodException|link.xml", "", "Managed stripping removes it. Preserve the assembly or the type in link.xml, or add the Preserve attribute." },
        new[] { "build-addressables", "technique", "Load optional content with Addressables, not the Resources folder", "Build size or load time is too high, or content must be downloaded later.", "build|addressables|assets|memory", "Resources.Load", "", "Resources puts everything into the first load. Release the handles when done." },
        // ---- performance ----
        new[] { "pool-spawn", "technique", "Spawn enemies and bullets from an object pool, never Instantiate in Update", "Frame hitches or garbage collection spikes when many enemies, bullets or effects spawn.", "performance|pooling|spawning", "ObjectPool", "", "Use UnityEngine.Pool.ObjectPool. Reset the state in the get callback and deactivate on release." },
        new[] { "gc-alloc", "mistake", "No allocations in Update: no new lists, LINQ, string concat or GetComponent each frame", "GC Alloc in the Profiler shows garbage every frame and the game stutters.", "performance|garbage|profiler", "", "", "Cache components in Awake, reuse lists, use StringBuilder and the NonAlloc physics queries." },
        new[] { "mobile-budget", "workflow", "Mobile target: 60 fps on a mid-range Android phone, at most 100 draw calls", "Planning or reviewing performance for a mobile game.", "performance|mobile|budget", "", "mobile|android", "No per-frame allocations. Check with the Profiler on the device, not in the Editor." },
        new[] { "profiler-first", "workflow", "Profile on the target device before optimising anything", "When the game feels slow and the cause is unknown.", "performance|profiler|workflow", "", "", "Deep Profile only for short captures. Compare CPU, rendering and GC before changing code." },
        new[] { "texture-compression", "technique", "Use ASTC for mobile textures and cap sizes at 1024 unless it is a hero asset", "Textures use too much memory or the APK is too large.", "performance|textures|mobile|memory", "", "mobile", "Set the overrides per platform in a preset. Mipmaps on for 3D, off for UI sprites." },
        // ---- version control ----
        new[] { "git-ignore", "workflow", "Commit Assets, Packages and ProjectSettings; ignore Library, Temp, Logs and UserSettings", "Setting up git for a new Unity project.", "version-control|git|setup", "", "", "Start from the standard Unity gitignore. Always commit .meta files together with their assets." },
        new[] { "meta-files", "mistake", "A missing or regenerated .meta file breaks every reference to that asset", "Missing script or missing prefab references after pulling or after moving files outside Unity.", "version-control|meta|assets", "", "", "Move and rename assets inside the Editor only. Never delete .meta files to get rid of a conflict." },
        new[] { "scene-merge", "workflow", "One person per scene at a time; split big scenes into additive scenes or prefabs", "Merge conflicts in scene or prefab files when working in a team.", "version-control|scenes|team|prefabs", "", "", "YAML merges of scenes rarely end well. Use prefab variants and additive loading, and set up UnityYAMLMerge." },
        new[] { "small-commits", "workflow", "Commit after each working step with a plain message", "When the AI finishes a change that compiles and was tested.", "version-control|git|workflow|ai", "", "", "Small commits make an AI mistake cheap to undo. Never commit with compile errors." },
        // ---- working with AI ----
        new[] { "plan-first", "workflow", "For a change over three files, show a plan and wait for a yes", "Before a refactor or a feature that touches several scripts.", "ai|workflow|planning", "", "", "The user reverted two large refactors nobody asked for. List the files and the order first." },
        new[] { "new-scene-tests", "workflow", "Try new mechanics in a new scene, never in the open one", "Before an AI builds or tests something experimental in the Editor.", "ai|workflow|scenes|testing", "", "", "An earlier test deleted objects from the user's scene. Make a throwaway scene and confirm names before deleting." },
        new[] { "no-scene-save", "workflow", "Never save the scene without asking", "After an AI edits objects in the open scene.", "ai|workflow|scenes", "", "", "The user reviews changes and saves by hand. Mark the scene dirty and stop there." },
        new[] { "read-console", "workflow", "After every script edit wait for compilation and read the Console", "When an AI edits C# files in a Unity project.", "ai|workflow|compile|console", "", "", "Fix compile errors before the next step. Do not stack edits on a broken build." },
        // ---- building blocks ----
        new[] { "save-json", "technique", "Save system: one JSON file per slot in persistentDataPath, written atomically", "Building save and load for a game.", "save|persistence|json", "persistentDataPath", "", "Plain serializable data classes with a version field. Write to a temp file, then replace. No PlayerPrefs for game state and no BinaryFormatter." },
        new[] { "state-machine", "technique", "Enemy AI as a small state machine: one class per state", "Building enemy behaviour such as patrol, chase and attack.", "ai-gameplay|enemies|state-machine", "", "", "States have Enter, Tick and Exit. Transitions live in the machine, not in the states." },
        new[] { "cinemachine", "style", "Use Cinemachine for every gameplay camera", "Adding a follow camera, camera shake or a cutscene camera.", "camera|cinemachine", "CinemachineCamera", "", "Cinemachine 3 on Unity 6 renames the virtual camera to CinemachineCamera. No hand-written follow scripts." },
        new[] { "navmesh", "technique", "Bake the NavMesh with the NavMeshSurface component, not the old Navigation window", "Enemy agents do not move or report that they are not on a NavMesh.", "navigation|navmesh|enemies", "NavMeshAgent|SetDestination", "", "Add the AI Navigation package. Bake again after level changes; agents must start on the surface." },
        new[] { "time-scale", "mistake", "Pause with Time.timeScale 0 stops coroutines that use WaitForSeconds", "The pause menu animation or a timer freezes while the game is paused.", "scripting|time|pause|ui", "WaitForSecondsRealtime", "", "Use WaitForSecondsRealtime and unscaled time for the UI while paused." },
    };

    /// <summary>These were saved by an AI on its own and nobody has confirmed them yet.</summary>
    private static readonly string[] Unconfirmed = { "state-machine", "light-baking", "audio-pool" };

    /// <summary>
    /// A second, small memory. Its notes were written by a reviewer who had not seen the rows above, and the questions
    /// asked of it in the golden tests were written apart from the notes. So nothing here was shaped to fit the search:
    /// the notes say "Patrolling, chasing and attacking" where a question says "patrol, chase and attack". Do not edit
    /// these rows to make a question pass; change the search instead.
    /// </summary>
    private static readonly string[][] SecondRows =
    {
        new[] { "two-move", "mistake", "Move the player with Rigidbody.MovePosition in FixedUpdate", "The character jitters or passes through walls when moved by transform.", "physics|movement", "", "", "Setting transform.position skips physics. Use MovePosition and turn on interpolation." },
        new[] { "two-pool", "technique", "Reuse bullets and enemies with an object pool", "Frame drops when many objects are created and destroyed.", "performance|pooling", "ObjectPool", "", "Instantiate and Destroy allocate memory. Take objects from UnityEngine.Pool.ObjectPool and release them back." },
        new[] { "two-input", "style", "Read input only through the Input System package", "Any keyboard, gamepad or touch handling.", "input", "InvalidOperationException", "", "The legacy Input class throws when only the new backend is active. Use an actions asset." },
        new[] { "two-pink", "mistake", "Convert materials after switching to URP", "Everything turns pink after installing the Universal Render Pipeline.", "rendering|urp", "", "", "Built-in shaders do not work in URP. Run the Render Pipeline Converter." },
        new[] { "two-pause", "technique", "Pause the game with Time.timeScale and use unscaled time for menus", "A pause screen whose animations must keep playing.", "ui|pause", "WaitForSecondsRealtime", "", "Coroutines with WaitForSeconds stop at timeScale 0. Use WaitForSecondsRealtime and Time.unscaledDeltaTime." },
        new[] { "two-volume", "technique", "Volume sliders drive exposed AudioMixer parameters", "Options menu with music and effects volume.", "audio|settings", "AudioMixer", "", "Convert the slider value with Log10 times 20 to decibels and call SetFloat." },
        new[] { "two-android", "note", "Android store builds need IL2CPP and ARM64", "Google Play refuses an upload that is 32 bit only.", "build|android", "", "", "Switch the scripting backend to IL2CPP, tick ARM64 and build an app bundle." },
        new[] { "two-save", "technique", "Save games as JSON files in persistentDataPath", "Keeping player progress between sessions.", "save|json", "persistentDataPath", "", "Write to a temporary file first, then replace the old one. Keep a version number in the data." },
        new[] { "two-states", "technique", "Enemy behaviour as a state machine with one class per state", "Patrolling, chasing and attacking enemies.", "ai|enemies", "", "", "Each state has Enter, Tick and Exit. The machine owns the transitions." },
        new[] { "two-cache", "mistake", "Cache components instead of calling GetComponent every frame", "Garbage collection spikes and stutter on phones.", "performance|garbage", "", "", "Allocations in Update trigger the collector. Cache in Awake and reuse lists." },
        new[] { "two-tmp", "mistake", "Add the Unity.TextMeshPro reference to the asmdef", "CS0246: the type or namespace TMPro could not be found.", "scripting|asmdef", "CS0246|TMPro", "", "A folder with its own assembly definition does not see TextMeshPro until it is referenced." },
        new[] { "two-debug", "mistake", "Qualify UnityEngine.Debug when System.Diagnostics is imported", "CS0104: Debug is an ambiguous reference.", "scripting|namespaces", "CS0104", "", "Both namespaces define Debug. Write UnityEngine.Debug." },
        new[] { "two-plan", "workflow", "Show a plan before changing more than three files", "Large refactors or new features across several scripts.", "ai|workflow", "", "", "The user wants to approve the list of files first." },
        new[] { "two-safe", "technique", "Keep mobile UI inside Screen.safeArea", "Buttons hidden under the notch on phones.", "ui|mobile", "", "", "Resize a root panel to the safe area rectangle at start and when the orientation changes." },
        new[] { "two-camera", "style", "Use Cinemachine for gameplay cameras", "Follow cameras, shake and cutscenes.", "camera", "CinemachineCamera", "", "No hand-written follow scripts." },
        new[] { "two-commit", "workflow", "Commit after each working step", "Whenever a change compiles and was tested.", "git|workflow", "", "", "Small commits make mistakes cheap to undo." },
        new[] { "two-start", "mistake", "Start is not called on a disabled component", "Initialisation code never runs.", "scripting|lifecycle", "", "", "Enable the component or move the code to Awake." },
    };

    private const string FirstIds = "ntaaaaaa", SecondIds = "nsbbbbbb";

    public static int Count { get { return Rows.Length; } }

    public static IEnumerable<string> Keys
    {
        get { foreach (string[] row in Rows) yield return row[0]; }
    }

    public static IEnumerable<string> SecondKeys
    {
        get { foreach (string[] row in SecondRows) yield return row[0]; }
    }

    /// <summary>The id of the note with this key, in either memory. Ids follow the order of the rows.</summary>
    public static string Id(string key)
    {
        for (int i = 0; i < Rows.Length; i++)
            if (Rows[i][0] == key) return MakeId(i);
        for (int i = 0; i < SecondRows.Length; i++)
            if (SecondRows[i][0] == key) return MakeId(SecondIds, i);
        throw new ArgumentException("No note with the key " + key);
    }

    public static string Key(string id)
    {
        for (int i = 0; i < Rows.Length; i++)
            if (MakeId(i) == id) return Rows[i][0];
        for (int i = 0; i < SecondRows.Length; i++)
            if (MakeId(SecondIds, i) == id) return SecondRows[i][0];
        return id;
    }

    /// <summary>New entries on every call, so nothing one test prepared can help or hurt another.</summary>
    public static List<IndexEntry> Build()
    {
        return Build(Rows, FirstIds, Unconfirmed);
    }

    /// <summary>The second memory: see <see cref="SecondRows"/>. Every note in it is confirmed.</summary>
    public static List<IndexEntry> BuildSecond()
    {
        return Build(SecondRows, SecondIds, new string[0]);
    }

    private static List<IndexEntry> Build(string[][] rows, string ids, string[] unconfirmed)
    {
        var entries = new List<IndexEntry>(rows.Length);
        var when = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < rows.Length; i++)
        {
            string[] row = rows[i];
            entries.Add(new IndexEntry
            {
                Id = MakeId(ids, i),
                Type = row[1],
                Title = row[2],
                Summary = row[3],
                Tags = Split(row[4]),
                Triggers = Split(row[5]),
                Scope = Split(row[6]),
                Status = Array.IndexOf(unconfirmed, row[0]) >= 0 ? NoteStatus.Candidate : NoteStatus.Active,
                Source = Array.IndexOf(unconfirmed, row[0]) >= 0 ? NoteSource.Agent : NoteSource.User,
                Created = when,
                Updated = when,
                Rev = 1,
                BodyTerms = Tokenizer.TermCounts(row[7]),
            });
        }
        return entries;
    }

    public static List<string> Split(string list)
    {
        var items = new List<string>();
        foreach (string item in (list ?? "").Split('|'))
            if (item.Trim().Length > 0) items.Add(item.Trim());
        return items;
    }

    public static string MakeId(int number)
    {
        return MakeId(FirstIds, number);
    }

    private static string MakeId(string start, int number)
    {
        const string alphabet = Note.IdAlphabet;
        return start + alphabet[number / alphabet.Length % alphabet.Length] + alphabet[number % alphabet.Length];
    }
}
