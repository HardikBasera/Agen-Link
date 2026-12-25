using System.Collections.Generic;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>How text is cut into search words. Every rule has its own row, so a change shows exactly what moved.</summary>
public class TokenizerTests
{
    private static string T(string text)
    {
        return string.Join(" ", Tokenizer.Tokens(text).ToArray());
    }

    // ---- identifiers: the whole name and its parts ------------------------------------------------------------------

    [TestCase("ObjectPool", "objectpool object pool")]
    [TestCase("player_controller", "playercontroller player controller")]
    [TestCase("GetComponent<Rigidbody>()", "getcomponent get component rigidbody")]
    [TestCase("OnTriggerEnter2D", "ontriggerenter2d trigger enter 2d")]
    [TestCase("m_LocalPosition", "mlocalposition local position")]
    [TestCase("XMLHttpRequest", "xmlhttprequest xml http request")]
    [TestCase("Rigidbody.MovePosition", "rigidbody moveposition move position")]
    [TestCase("IL2CPP", "il2cpp il 2cpp")]
    [TestCase("WebGL", "webgl web gl")]
    [TestCase("iOS", "ios os")]
    [TestCase("APIs and GUIDs", "api guid")]
    [TestCase("[SerializeField] private float _moveSpeed;", "serializefield serializ field privat float movespeed move speed")]
    public void Tokens_KeepAnIdentifierWholeAndAlsoItsParts(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    [TestCase("FindObjectOfType", "findobjectoftype findobjectoftyp find object type")]
    [TestCase("UnityEngine.Debug", "unityengine unityengin unity engin debug")]
    [TestCase("Time.timeScale", "time timescale timescal time scale")]
    [TestCase("GetComponents", "getcomponents getcomponent get component")]
    [TestCase("isGrounded", "isgrounded isground ground")]
    [TestCase("WaitForSeconds", "waitforseconds waitforsecond wait second")]
    [TestCase("SpawnedEnemies", "spawnedenemies spawnedenemy spawn enemy")]
    public void Tokens_KeepAnIdentifierAsItIsWritten_AndAddItsFoldedFormWhenThatIsAnotherWord(string text, string expected)
    {
        Assert.AreEqual(expected, T(text), "the name itself is never lost; the folded form is there for the same name typed in small letters");
    }

    [TestCase("timescale", "Time.timeScale")]
    [TestCase("fixedupdate", "void FixedUpdate()")]
    [TestCase("getcomponents", "GetComponents<Collider>()")]
    [TestCase("onenable", "OnEnable")]
    [TestCase("dots", "DOTS")]
    public void Tokens_ANameTypedInSmallLettersStillMeetsTheNameAsCodeWritesIt(string typed, string code)
    {
        CollectionAssert.Contains(Tokenizer.Tokens(code), One(typed), typed + " and " + code);
    }

    // ---- codes and versions stay whole ------------------------------------------------------------------------------

    [TestCase("CS0104", "cs0104")]
    [TestCase("error CS0246:", "error cs0246")]
    [TestCase("2022.3.16f1", "2022.3.16f1 2022")]
    [TestCase("6000.3", "6000.3 6000")]
    [TestCase("com.unity.inputsystem 1.7.0", "com unity inputsystem 1.7.0")]
    [TestCase("C#", "csharp")]
    [TestCase("C# 9 and .NET Standard 2.1", "csharp dotnet standard 2.1")]
    [TestCase("2D and 3D", "2d 3d")]
    [TestCase("2D_Physics", "2d physics")]
    [TestCase("Unity 6 at 60 fps in 2022", "unity unity6 fps 2022")]
    public void Tokens_KeepCodesAndVersionsWhole(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    // ---- compiler and runtime lines ---------------------------------------------------------------------------------

    [Test]
    public void Tokens_FromACompilerLine_KeepTheFileTheCodeAndTheWords()
    {
        Assert.AreEqual("player error cs0246 type namespac name foo not found",
            T("Assets/Scripts/Player.cs(12,34): error CS0246: The type or namespace name 'Foo' could not be found"),
            "the folders, the line and the column are gone");
    }

    [Test]
    public void Tokens_FromAStackTraceLine_DropTheFoldersOfBothKindsOfPath()
    {
        Assert.AreEqual("playerhealth player health onenable onenabl enabl playerhealth player health",
            T("at PlayerHealth.OnEnable () in C:\\Work\\Game\\Assets\\Scripts\\PlayerHealth.cs:27"));
    }

    [TestCase("open Player.cs and Water.shader", "open player water shader")]
    [TestCase("add a link.xml", "add link")]
    [TestCase("the Assets/Editor folder", "asset editor folder")]
    [TestCase("URP/HDRP", "urp hdrp")]
    [TestCase("errors/compile", "error compil")]
    [TestCase("Time.deltaTime/Time.timeScale", "time deltatime deltatim delta time time timescale timescal time scale")]
    public void Tokens_TreatOnlyRealFilePathsAsPaths(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    // ---- stop words and plurals -------------------------------------------------------------------------------------

    [TestCase("the player is on the ground and it was not moving", "player ground not move")]
    [TestCase("the user's shaders don't compile", "user shader compil")]
    [TestCase("SHADER Shader shader", "shader shader shader")]
    [TestCase("it is quite slow", "slow")]
    public void Tokens_DropTheSmallWords(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    [TestCase("shaders", "shader")]
    [TestCase("bodies", "body")]
    [TestCase("Rigidbodies", "rigidbody")]
    [TestCase("meshes boxes classes", "mesh box class")]
    [TestCase("vertices indices children caches", "vertex index child cach")]
    [TestCase("physics", "physics")]
    [TestCase("status axis canvas class", "status axis canvas class")]
    [TestCase("gas bus", "gas bus")]
    [TestCase("settings bounds", "setting bound")]
    [TestCase("mechanics metrics topics", "mechanic metric topic")]
    public void Tokens_FoldPluralsOfPlainWords(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    [Test]
    public void Tokens_SameWordsForANoteAndForAQuestion()
    {
        Assert.AreEqual(T("Colliders on fast bullets"), T("collider on a fast bullet"));
        Assert.AreEqual(T("Patrolling, chasing and attacking enemies"), T("patrol, chase and attack an enemy"));
    }

    // ---- the forms of one word --------------------------------------------------------------------------------------

    /// <summary>The one search word that a plain word turns into.</summary>
    private static string One(string word)
    {
        List<string> tokens = Tokenizer.Tokens(word);
        Assert.AreEqual(1, tokens.Count, word + " gives " + string.Join(" ", tokens.ToArray()));
        return tokens[0];
    }

    [TestCase("spawn spawns spawned spawning spawner spawners")]
    [TestCase("patrol patrols patrolled patrolling")]
    [TestCase("chase chases chased chasing")]
    [TestCase("attack attacks attacked attacking")]
    [TestCase("instantiate instantiates instantiated instantiating Instantiate")]
    [TestCase("jitter jitters jittered jittering")]
    [TestCase("pool pools pooled pooling")]
    [TestCase("strip strips stripped stripping")]
    [TestCase("move moves moved moving")]
    [TestCase("save saves saved saving")]
    [TestCase("bake bakes baked baking")]
    [TestCase("stop stops stopped stopping")]
    [TestCase("plan plans planned planning")]
    [TestCase("debug debugs debugged debugging")]
    [TestCase("refer refers referred referring")]
    [TestCase("apply applies applied applying")]
    [TestCase("copy copies copied copying")]
    [TestCase("destroy destroys destroyed destroying")]
    [TestCase("pass passes passed passing")]
    [TestCase("release releases released releasing")]
    [TestCase("pause pauses paused pausing")]
    [TestCase("cache caches cached caching")]
    [TestCase("compile compiles compiled compiling")]
    [TestCase("enable enables enabled enabling")]
    [TestCase("serialize serializes serialized serializing")]
    [TestCase("update updates updated updating")]
    [TestCase("control controls controlled controlling")]
    [TestCase("install installs installed installing")]
    [TestCase("collide collides collided colliding collider colliders collision collisions")]
    [TestCase("allocate allocates allocated allocating allocation allocations alloc")]
    [TestCase("compile compiler compilers compilation")]
    [TestCase("convert converts converted converter conversion")]
    [TestCase("initialize initialized initialization initialise initialised initialisation init")]
    [TestCase("animate animated animating animation animations anim")]
    [TestCase("configure configured configuration config configs")]
    [TestCase("color colors colored colour colours coloured")]
    [TestCase("behaviour behaviours behavior behaviors")]
    [TestCase("die dies died dying")]
    [TestCase("queue queues queued queuing")]
    [TestCase("cancel cancels canceled cancelled canceling cancelling")]
    [TestCase("qualify qualifies qualified qualifying")]
    public void Tokens_FoldTheFormsOfAWordIntoOne(string forms)
    {
        string[] all = forms.Split(' ');
        string first = One(all[0]);
        foreach (string form in all) Assert.AreEqual(first, One(form), all[0] + " and " + form + " are one word");
    }

    [TestCase("player", "play")]
    [TestCase("stats", "state")]
    [TestCase("stat", "stated")]
    [TestCase("plane", "plan")]
    [TestCase("polling", "pooling")]
    [TestCase("timer", "time")]
    [TestCase("shader", "shade")]
    [TestCase("notes", "not")]
    [TestCase("dir", "direction")]
    [TestCase("dir", "directory")]
    [TestCase("col", "collider")]
    [TestCase("mat", "material")]
    [TestCase("tmp", "temporary")]
    public void Tokens_KeepDifferentWordsApart(string one, string other)
    {
        Assert.AreNotEqual(One(one), One(other));
    }

    [TestCase("rigidbody rb Rigidbody rigidbodies")]
    [TestCase("position pos positions")]
    [TestCase("rotation rot rotate rotating")]
    [TestCase("velocity vel")]
    [TestCase("camera cam cams cameras")]
    [TestCase("texture tex textures")]
    [TestCase("button btn buttons")]
    [TestCase("message msg messages")]
    [TestCase("argument arg args arguments")]
    [TestCase("parameter param params parameters")]
    [TestCase("navigation nav navigate navigating")]
    [TestCase("application app apps")]
    [TestCase("library lib libs libraries")]
    [TestCase("environment env")]
    [TestCase("development dev")]
    [TestCase("information info")]
    [TestCase("temporary temp")]
    [TestCase("performance perf")]
    [TestCase("utility util utils utilities")]
    [TestCase("repository repo repos repositories")]
    public void Tokens_AShortNameIsTheLongWord(string forms)
    {
        string[] all = forms.Split(' ');
        string first = One(all[0]);
        foreach (string form in all) Assert.AreEqual(first, One(form), all[0] + " and " + form + " are one word");
    }

    [TestCase("rb.linearVelocity", "rigidbody")]
    [TestCase("rb2d", "rigidbody")]
    [TestCase("startPos", "position")]
    [TestCase("_MainTex", "texture")]
    [TestCase("NavMeshAgent", "navigation")]
    [TestCase("Application.persistentDataPath", "app")]
    public void Tokens_AShortNameInsideANameOfCodeIsTheLongWordToo(string code, string word)
    {
        CollectionAssert.Contains(Tokenizer.Tokens(code), One(word), code + " is about " + word);
    }

    [TestCase("string strings", "string string")]
    [TestCase("thing something nothing anything", "thing something nothing anything")]
    [TestCase("king ring wing spring", "king ring wing spring")]
    [TestCase("speed need seed", "speed need seed")]
    [TestCase("hundred hundreds", "hundred hundred")]
    [TestCase("setting settings", "setting setting")]
    [TestCase("naming timing scripting coding warning", "naming timing scripting coding warning")]
    [TestCase("used using", "used using")]
    [TestCase("player shader render trigger number layer buffer", "player shader render trigger number layer buffer")]
    [TestCase("embed embedded embedding", "embed embed embed")]
    [TestCase("red bed fed", "red bed fed")]
    [TestCase("class glass boss", "class glass boss")]
    public void Tokens_LeaveAloneWhatOnlyLooksLikeAForm(string text, string expected)
    {
        Assert.AreEqual(expected, T(text));
    }

    [TestCase("zombies zombie")]
    [TestCase("movies movie")]
    [TestCase("lenses lens")]
    [TestCase("cameras camera")]
    [TestCase("areas area")]
    [TestCase("menus menu")]
    [TestCase("heroes hero")]
    [TestCase("ties tie")]
    public void Tokens_FoldAPluralAndItsSingularIntoOne(string forms)
    {
        string[] all = forms.Split(' ');
        Assert.AreEqual(One(all[1]), One(all[0]));
    }

    [TestCase("canvas atlas alias bias chaos", "canvas atlas alias bias chaos")]
    [TestCase("lens", "lens")]
    [TestCase("DOTS", "dots dot")]
    [TestCase("dots", "dot")]
    [TestCase("GLES and FPS on URP", "gles gle fps urp")]
    [TestCase("THE SHADERS", "shaders shader")]
    public void Tokens_KeepAShortFormInCapitalsAsItIsWritten_AndItsFoldedFormToo(string text, string expected)
    {
        Assert.AreEqual(expected, T(text), "a short form such as DOTS is no plural; the folded form is added so that a question in small letters still meets it");
    }

    [TestCase("MonoBehaviour", "monobehaviour")]
    [TestCase("MonoBehaviours", "monobehaviour")]
    [TestCase("MonoBehavior", "monobehaviour")]
    [TestCase("monobehaviours", "monobehaviour")]
    [TestCase("public class EnemySpawner : MonoBehaviour", "public class enemyspawner enemy spawn monobehaviour")]
    public void Tokens_TheNameEveryScriptHasGivesNoParts(string text, string expected)
    {
        Assert.AreEqual(expected, T(text), "mono and behaviour would meet the Mono runtime and the plain word behaviour");
    }

    [TestCase("Unity 6", "unity unity6")]
    [TestCase("Unity 6000.3", "unity unity6 6000.3 6000")]
    [TestCase("unity 2022.3.16f1", "unity unity2022 2022.3.16f1 2022")]
    [TestCase("Unity 2021 LTS", "unity unity2021 2021 lts")]
    [TestCase("Unity 60 times", "unity time")]
    [TestCase("Unity, 6 of them", "unity")]
    public void Tokens_AUnityVersionAfterTheWordUnityIsAlsoOneWord(string text, string expected)
    {
        Assert.AreEqual(expected, T(text), "so that \"Unity 6\" in a text meets the scope word unity6");
    }

    [Test]
    public void Tokens_NothingForNothing()
    {
        Assert.AreEqual(0, Tokenizer.Tokens(null).Count);
        Assert.AreEqual(0, Tokenizer.Tokens("").Count);
        Assert.AreEqual(0, Tokenizer.Tokens("  \t\r\n ... ?! ()").Count);
        Assert.AreEqual(0, Tokenizer.Tokens("the of and to a").Count);
    }

    [Test]
    public void Tokens_OtherAlphabetsAreWordsToo()
    {
        Assert.AreEqual("übergang 日本語", T("Übergang, 日本語!"));
    }

    [Test]
    public void Words_AreThePlainRunsInOrder_ForMatchingATrigger()
    {
        CollectionAssert.AreEqual(new[] { "error", "cs0104", "debug", "is", "an", "ambiguous", "reference" },
            Tokenizer.Words("error CS0104: 'Debug' is an ambiguous reference"));
        CollectionAssert.AreEqual(new string[0], Tokenizer.Words(null));
    }

    [Test]
    public void Words_NameTheTwoLanguagesTheSameWayAsTheSearchWords()
    {
        // "C#" as the plain word "c" would stand in every Windows path, and ".NET" as "net" in System.Net.
        CollectionAssert.AreEqual(new[] { "use", "csharp", "9", "and", "dotnet", "standard", "2", "1" }, Tokenizer.Words("Use C# 9 and .NET Standard 2.1"));
        CollectionAssert.AreEqual(new[] { "in", "c", "work", "foo", "cs", "12" }, Tokenizer.Words("in C:\\Work\\Foo.cs:12"));
        CollectionAssert.AreEqual(new[] { "system", "net", "sockets" }, Tokenizer.Words("System.Net.Sockets"));
        CollectionAssert.AreEqual(new[] { "csharp" }, Tokenizer.Words("c#"));
        CollectionAssert.AreEqual(new[] { "dotnet" }, Tokenizer.Words(".net"));
    }

    // ---- counting ---------------------------------------------------------------------------------------------------

    [Test]
    public void TermCounts_CountsEveryWord()
    {
        Dictionary<string, int> counts = Tokenizer.TermCounts("shader Shaders urp pink shader");
        Assert.AreEqual(3, counts.Count);
        Assert.AreEqual(3, counts["shader"]);
        Assert.AreEqual(1, counts["urp"]);
        Assert.AreEqual(1, counts["pink"]);
    }

    [Test]
    public void TermCounts_OverTheLimit_KeepsTheMostUsed_ThenByAlphabet()
    {
        Dictionary<string, int> counts = Tokenizer.TermCounts("delta delta delta beta beta gamma alpha zeta", 3);
        CollectionAssert.AreEquivalent(new[] { "delta", "beta", "alpha" }, counts.Keys, "gamma and zeta have the same count as alpha and come later in the alphabet");
        Assert.AreEqual(3, counts["delta"]);
        Assert.AreEqual(2, counts["beta"]);
    }

    /// <summary>
    /// A word can be as long as whoever wrote the text wants. A stack overflow cannot be caught and would end the whole
    /// Editor, so no step may go deeper with a longer word. The time must not grow with the square of the length either.
    /// </summary>
    [TestCase("y", "")]
    [TestCase("y", "ing")]
    [TestCase("xy", "ed")]
    [TestCase("y", "e")]
    [TestCase("_y", "s")]
    [TestCase("1.", "2")]
    [TestCase("(1,", "2")]
    [TestCase("a.", "b")]
    [TestCase("a/", "b")]
    [TestCase("1_", "2")]
    [TestCase("aB", "s")]
    public void Tokens_AVeryLongWordIsHarmless(string unit, string ending)
    {
        var word = new System.Text.StringBuilder(200010);
        while (word.Length < 200000) word.Append(unit);
        word.Append(ending);
        string text = word.ToString();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotThrow(() => Tokenizer.Tokens(text));
        Assert.DoesNotThrow(() => Tokenizer.Words(text));
        Assert.Less(clock.ElapsedMilliseconds, 2000);
    }

    [Test]
    public void Tokens_AWordOverSixtyFourLettersIsKeptAsItIs()
    {
        string most = new string('b', 60) + "ings", more = new string('b', 61) + "ings";
        Assert.AreEqual(64, most.Length);
        Assert.AreNotEqual(most, Tokenizer.Tokens(most)[0], "64 letters: the plural goes");
        CollectionAssert.AreEqual(new[] { more }, Tokenizer.Tokens(more), "65 letters: no word of any language");
        CollectionAssert.AreEqual(new[] { new string('y', 65) }, Tokenizer.Tokens(new string('y', 65)));
    }

    [Test]
    public void TermCounts_DefaultLimitIsTwoHundred_AndNothingForNothing()
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < 300; i++) text.Append("word").Append((char)('a' + i % 26)).Append((char)('a' + i / 26)).Append(' ');
        Assert.AreEqual(200, Tokenizer.TermCounts(text.ToString()).Count);
        Assert.AreEqual(0, Tokenizer.TermCounts(null).Count);
        Assert.AreEqual(0, Tokenizer.TermCounts("shader", 0).Count);
    }
}
