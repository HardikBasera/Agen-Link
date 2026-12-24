using System;
using System.Collections.Generic;
using System.Text;

/// <summary>
/// Test data for the secret scrubber. Everything that looks like a key or a token is put together from fragments when
/// the tests run, so the repository itself holds no token-shaped text. Nothing here is a real credential.
/// </summary>
internal static class SecretCorpus
{
    internal sealed class Sample
    {
        public string Label, Text, Secret;
    }

    internal const string Alnum = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    internal const string Hex = "0123456789abcdef";
    internal const string UpperHex = "0123456789ABCDEF";
    internal const string B64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    internal const string Caps = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    internal const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    private static uint _state;

    /// <summary>Starts the generator at a known place, so a test sees the same made-up strings whatever ran before it.</summary>
    internal static void Seed(uint seed) { _state = seed; }

    /// <summary>The same made-up string on every run: a small counter-based generator, not a source of real randomness.</summary>
    internal static string Rz(int length, string alphabet = Alnum)
    {
        var text = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            _state = _state * 1103515245u + 12345u;
            text.Append(alphabet[(int)((_state >> 16) % (uint)alphabet.Length)]);
        }
        return text.ToString();
    }

    private static Sample P(string label, string before, string secret, string after = "")
    {
        return new Sample { Label = label, Text = before + secret + after, Secret = secret };
    }

    private static string Base64(string text)
    {
        return Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    }

    private const string Dashes = "-----";

    /// <summary>The 56 positives of the research report (Appendix A).</summary>
    internal static List<Sample> ResearchPositives()
    {
        _state = 42;
        string botId = Base64("123456789012345678").TrimEnd('=');
        string pem = Dashes + "BEGIN OPENSSH " + "PRIVATE KEY" + Dashes + "\n" + Rz(70, B64) + "\n" + Rz(40, B64) + "\n" + Dashes + "END OPENSSH " + "PRIVATE KEY" + Dashes;
        string p8 = Dashes + "BEGIN " + "PRIVATE KEY" + Dashes + "\n" + Rz(64, B64);
        string jwt = Base64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}").TrimEnd('=') + "." + Base64("{\"sub\":\"1234567890\",\"name\":\"John\"}").TrimEnd('=') + "." + Rz(43);
        return new List<Sample>
        {
            P("private-key openssh", "", pem), P("private-key p8", "", p8, " (truncated .p8)"),
            P("aws-access-key-id", "key id ", "AK" + "IA" + Rz(16, Base32)),
            P("aws secret assignment", "aws_secret_access_key = ", Rz(40, B64)),
            P("github-token", "pushed with ", "gh" + "p_" + Rz(36)), P("github-pat", "", "github" + "_pat_" + Rz(22) + "_" + Rz(59)),
            P("gitlab-token", "", "gl" + "pat-" + Rz(20)), P("anthropic-key", "", "sk-" + "ant-api03-" + Rz(93) + "AA"),
            P("openai-key proj", "", "sk-" + "proj-" + Rz(74) + "T3Blbk" + "FJ" + Rz(74)), P("openai-key legacy", "", "sk-" + Rz(20) + "T3Blbk" + "FJ" + Rz(20)),
            P("sk-generic deepseek", "deepseek ", "sk-" + Rz(32, Hex)), P("sk-generic openrouter", "", "sk-" + "or-v1-" + Rz(64, Hex)), P("sk-generic elevenlabs", "elevenlabs ", "sk" + "_" + Rz(48, Hex)),
            P("google-api-key", "", "AI" + "zaSy" + Rz(33)), P("google-oauth-secret", "", "GOC" + "SPX-" + Rz(28)),
            P("azure-storage-key", "DefaultEndpointsProtocol=https;AccountName=gamesaves;AccountKey=", Rz(86, B64) + "==", ";EndpointSuffix=core.windows.net"),
            P("azure-sas", "https://gamesaves.blob.core.windows.net/builds/a.zip?sv=2024-11-04&se=2027-01-01T00%3A00%3A00Z&sr=b&sp=r&sig=", Rz(43) + "%3D"),
            P("azure-ad-secret", "client secret ", Rz(3) + "8Q~" + Rz(34)),
            P("slack-token", "", "xo" + "xb-123456789012-1234567890123-" + Rz(24)),
            P("slack-webhook", "https://hooks.slack.com/services/", "T" + Rz(10, "ABCDEFGHJK0123456789") + "/B" + Rz(10, "ABCDEFGHJK0123456789") + "/" + Rz(24)),
            P("discord-webhook", "https://discord.com/api/webhooks/123456789012345678/", Rz(68)),
            P("discord-bot-token", "bot token ", botId + "." + Rz(6) + "." + Rz(27)),
            P("stripe-key sk", "", "sk" + "_live_" + Rz(24)), P("stripe-key rk", "", "rk" + "_live_" + Rz(24)), P("twilio-key", "", "S" + "K" + Rz(32, Hex)),
            P("sendgrid-key", "", "S" + "G." + Rz(22) + "." + Rz(43)), P("npm-token", "", "np" + "m_" + Rz(36)), P("pypi-token", "", "pypi-" + "AgEI" + "cHlwaS5vcmc" + "CJ" + Rz(150)),
            P("huggingface-token", "", "h" + "f_" + Rz(34)), P("telegram-bot-token", "", "1234567890:" + "AA" + Rz(33)),
            P("jwt", "", jwt), P("meta-token", "", "OC" + "|1234567890123456|" + Rz(32, Hex)),
            P("url-credentials postgres", "postgres://gameadmin:", Rz(12), "@db.example.com:5432/scores"), P("url-credentials https", "https://builduser:", Rz(16), "@git.example.com/studio/game.git"),
            P("url-credentials mongodb", "mongodb+srv://svc:", Rz(14), "@cluster0.ab1cd.mongodb.net/"),
            P("auth-header bearer", "curl -H \"Authorization: Bearer ", Rz(40), "\""), P("auth-header basic", "Authorization: Basic ", Base64("keyid-1234:secret-98765")),
            P("unity-serial", "UNITY_SERIAL is ", "SC-AB12-" + "CD34-EF56-" + "GH78-JK90"), P("product-key", "Windows key ", "ABCDE-12345-" + "FGHIJ-67890-" + "KLMNO"),
            P("apple-app-password", "notarytool with app-specific password ", "abcd-efgh-ijkl-mnop"),
            P("vendor steam", "STEAM_WEB_API_KEY=", Rz(32, UpperHex)), P("vendor playfab", "PlayFab developer secret key: ", Rz(50, Caps)),
            P("vendor epic", "the Epic EOS client secret is ", Rz(43)), P("vendor ugs", "UGS_CLI_SERVICE_SECRET_KEY: ", Rz(32)),
            P("assignment keystorePass", "PlayerSettings.Android.keystorePass = \"", "Tr0ub4dor&3", "\";"), P("assignment keyaliasPass", "PlayerSettings.Android.keyaliasPass = \"", "hunter2", "\";"),
            P("assignment storePassword", "storePassword=", "correcthorsebattery1"), P("assignment quoted password", "password: \"", "sunshine", "\""),
            P("assignment client_secret json", "\"client_secret\": \"", Rz(24), "\""),
            P("assignment connection string", "Server=tcp:db.example.com;Database=scores;User Id=sa;Password=", "Qw3rty!Zx", ";"), P("assignment butler", "BUTLER_API_KEY=", Rz(40)),
            P("assignment export", "export UNITY_PASSWORD=", "Sup3rS3cret!"), P("assignment api_key", "api_key: ", Rz(32)), P("assignment token", "token = \"", Rz(40), "\""),
            P("entropy no secret word (by design not cut)", "the build used ", Rz(44, B64), " for signing"), P("entropy no secret word 2 (by design not cut)", "value ", Rz(32), " was pasted"),
        };
    }

    /// <summary>The prose secrets of the follow-up check and of the brief: the ones the research rules let through.</summary>
    internal static List<Sample> ProsePositives()
    {
        _state = 7;
        return new List<Sample>
        {
            P("itch password is", "my itch.io password is ", "MoonCat!77"), P("password for ... ->", "Password for the build machine -> ", "Gr33nL1ght$"),
            P("user x pass y", "steam login: user devguy pass ", "Wint3r#Coat"), P("keystore pass", "keystore pass ", "android123"),
            P("credentials pair", "credentials are admin/", "admin123"), P("pw after ssh", "ssh root@203.0.113.5 with pw ", "Tq9!vbnm"),
            P("password: word", "password: ", "swordfish"), P("connection string word", "Server=db.example;User Id=sa;Password=", "swordfish", ";"),
            P("hindi sentence", "mera Steam ka password ", "Summer@123", " hai"), P("spanish word", "contrasena: ", "Verano2026!"),
            P("passphrase of words", "passphrase: ", "correct horse battery staple"), P("quoted in prose", "the password \"", "hunter2", "\" worked on the build box"),
            P("app password groups", "google app password ", "abcd efgh ijkl mnop"), P("2fa secret", "2FA secret ", "JBSW" + "Y3DP" + "EHPK" + "3PXP"),
            P("secret key is hex", "the GameAnalytics secret key is ", Rz(40, Hex)), P("upload token is", "the upload token is ", Rz(24)),
            P("api key then hex", "itch butler api key ", Rz(40, Hex)), P("pin digits", "PIN ", "482913", " for the Play Console account"),
            P("x-api-key header", "curl -H 'X-Api-Key: ", Rz(24), "' https://api.example/v1"), P("set pass", "set STEAM_PASS=", "swordfish"),
            P("keystore password is", "the keystore password is ", "hunter2", ", alias pass is the same"), P("keystore password value", "Android keystore password ", "hunter2!"),
            P("login pair", "Steam partner login buildbot / ", "Tr0ub4dor&3", " for uploads"), P("mail and password", "sign in to Unity with dev@studio.example and ", "Passw0rd!23"),
            P("all-letter password", "password = ", "correcthorsebatterystaple"), P("wifi pw", "the wifi pw is ", "Summer2026!"),
            P("caps vendor secret", "PlayFab title secret (X-SecretKey header) ", Rz(50, Caps)), P("hex after api key", "the web api key ", Rz(32, UpperHex), " goes in the request"),
            P("key in url", "https://partner.steam-api.example/ISteamUser/v1/?key=", Rz(32, UpperHex), "&steamid=1"), P("backup codes", "backup codes ", "4821-9937 7710-2288 5503-1940"),
            P("upload token 32", "the upload token is ", Rz(32)), P("upload_token assignment", "upload_token = ", Rz(32)),
            P("pin short", "the passcode word then PIN ", "4821"), P("steamcmd login", "steamcmd +login builder ", "Wint3r#Coat", " +app_update 480"),
            P("storepass flag", "jarsigner -storepass ", "android123", " -keypass android123 game.apk"), P("keystorePass in a sentence", "set keystorePass to ", "Tr0ub4dor&3"),
        };
    }

    /// <summary>The 70 negatives of the research report (Appendix A).</summary>
    internal static List<string> ResearchNegatives()
    {
        _state = 99;
        string integrity = "integrity sha512-" + Rz(86, B64) + "==";
        return new List<string>
        {
            integrity, "guid: 0f8fad5bd9cb469fa16570867728950e", "m_Script: {fileID: 11500000, guid: 3b2f1e0c9a8d7f6e5d4c3b2a19087f6e, type: 3}",
            "commit 6fc1978a2b3c4d5e6f708192a3b4c5d6e7f80910 fixed it", "short sha 6fc1978", "sha256: e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            "integrity sha512-" + Rz(86, B64) + "==", "Photon AppId 014df517-39d1-4453-b7b3-9930c563627c", "com.unity.render-pipelines.universal@14.0.9",
            "Assets/Scripts/Player/PlayerMovementController.cs", "Library/PackageCache/com.unity.textmeshpro@3.0.6/Scripts/Runtime/TMP_Text.cs",
            "Assets/Art/Characters/Hero/Materials/HeroBodyMaterial_Variant02_LOD1.mat", "_MAIN_LIGHT_SHADOWS_CASCADE _ADDITIONAL_LIGHT_SHADOWS _SCREEN_SPACE_OCCLUSION",
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData", "PlayerSettings.Android.keystorePass must be set before building, never commit it",
            "passIndex = 2", "renderPassEvent = RenderPassEvent.AfterRenderingTransparents", "keyCode: KeyCode.Space", "token count: 200000", "maxTokens = 4096", "tokenBudget: 12000abc",
            "apiKey = Environment.GetEnvironmentVariable(\"STEAM_API_KEY\")", "password: <YOUR_PASSWORD>", "api_key = \"your-api-key-here\"", "token=xxxxxxxxxxxxxxxx",
            "secret: ${{ secrets.UNITY_LICENSE }}", "password = os.environ[\"DB_PASSWORD\"]", "AK" + "IA" + "IOSFODNN7" + "EXAMPLE", "secret: hidden_level_3", "the secret room behind the waterfall needs a key",
            "private key: stored in Windows Credential Manager", "Unity 2022.3.16f1 and 6000.3.25f1, assembly 1.0.0.0", "bridge on 127.0.0.1:6577 and LAN 192.168.1.20",
            "git@github.com:studio/game.git", "lodash@4.17.21 and @types/node", "OnPlayerEnteredTriggerZoneHandlerCallbackDelegate2D", "Texture2DArray_RenderTargetIdentifier_PropertyBlock_V2",
            "sk-toggle-button-container-primary-large-2", "risk-free task-runner disk-usage", "ca-app-pub-3940256099942544~3347511713", "fileID: 6394813245678901234",
            "Hash128 5d41402abc4b2a76b9719d911017c592", "color #FF8800FF", "MyCompanyGameplayFramework.Player.SomeVeryLongMethodNameHereOk1", "jump-dash-wall-grab combo felt best",
            "https://docs.unity3d.com/Manual/class-PlayerSettingsAndroid.html#Publishing", "https://example.com:8080/path?token_type=bearer", "Bearer authentication is required by the endpoint",
            "user prefers passwordless login; password field hidden", "keystore password: ask the owner, it is in the password manager", "pwd: C:/Projects/Game", "use Basic authentication header",
            "AnimatorController m_StateMachine: {fileID: 1107000010000000}", "SG.Tools.Editor.SceneGraphBuilder", "eyeJoint.left.rotation", "UNITY_SERIAL must come from CI secrets",
            "token: the JWT expires after one hour", "steam api key rotated on 2026-12-01", "Steam app id: 480", "unity version: 6000.3.25f1",
            "Shader \"Universal Render Pipeline/Lit\" pass \"ForwardLit\"", "secretKey = GetSecret(\"playfab\")", "mongodb://localhost:27017/game", "http://localhost:6577/health",
            "ssh://git@host.example.com:22/repo.git", "password: ********", "password=changeme", "api_key: REDACTED",
        };
    }

    /// <summary>The 28 game-dev negatives of the follow-up check.</summary>
    internal static readonly string[] GameDevNegatives =
    {
        "a basic ScriptableObjectArchitecture works well for this", "use a basic UniversalRenderPipelineAsset for mobile", "token: DIALOGUE_NPC_BLACKSMITH_GREETING_01",
        "token = Level2BossIntroCutsceneFinished", "secret = SecretArea_Level3_HiddenCave", "secretDoorPrefab = SecretDoor_Variant_Level12",
        "the vault door password = \"Rosebud7\" (in-game puzzle answer)", "cheat code password: IDKFA2 unlocks all weapons", "T_Hero_Body_BaseColor_4K_sRGB_v03_FINAL2",
        "SM_Env_Castle_Wall_Broken_01_LOD2_Collision", "T_Rock_Cliff_Large_02_Normal_4096x4096", "Enemy_Goblin_Archer_Variant_Level12_Boss3", "OnAnimatorIK2BoneConstraintSolverLateUpdateV2",
        "ScriptableRendererFeature2DOutlinePassV2Settings", "fix-player-controller-jump-buffer-Issue142-V2", "asset naming: SF-EXPL-BOMB-BIG1-V002",
        "Unity key bindings: WASD_and_Arrows_Both_Supported1", "Steam key art is LibraryCapsule_600x900_v2.png", "Press the key W to move and Space to jump",
        "The secret to good game feel is coyote time of 0.1s", "password field uses TMP_InputField with contentType = Password", "cancellationToken = destroyCancellationToken",
        "Photon token authentication: AuthenticationValues.AuthType", "apple build scheme is game-demo-test-beta", "localization key: UI_MAINMENU_BUTTON_START_GAME_01",
        "animator token: PlayerRespawnCheckpoint12Reached", "private key: never commit it, keep it in the CI vault", "discord token rotation every 90 days is the rule we follow",
    };

    internal const string LowerAlnum = "abcdefghijklmnopqrstuvwxyz0123456789";
    internal const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>One made-up key for every prefix of the second list of key formats. No secret word stands beside them.</summary>
    internal static List<Sample> PrefixedKeys()
    {
        _state = 314;
        return new List<Sample>
        {
            P("groq", "the job used ", "gs" + "k_" + Rz(52), " yesterday"), P("xai", "the job used ", "xa" + "i-" + Rz(80), " yesterday"),
            P("replicate", "the job used ", "r" + "8_" + Rz(37), " yesterday"), P("supabase", "the job used ", "sb" + "p_" + Rz(40, LowerAlnum), " yesterday"),
            P("sentry", "the job used ", "sntr" + "yu_" + Rz(64, Hex), " yesterday"), P("perplexity", "the job used ", "pp" + "lx-" + Rz(48), " yesterday"),
            P("digitalocean", "the job used ", "do" + "p_v1_" + Rz(64, Hex), " yesterday"), P("shopify at", "the job used ", "shp" + "at_" + Rz(32, Hex), " yesterday"),
            P("shopify ca", "the job used ", "shp" + "ca_" + Rz(32, Hex), " yesterday"), P("shopify pa", "the job used ", "shp" + "pa_" + Rz(32, Hex), " yesterday"),
            P("shopify ss", "the job used ", "shp" + "ss_" + Rz(32, Hex), " yesterday"),
        };
    }

    /// <summary>Names from Unity projects and their tools. None of them is a key, also when it stands after a secret word.</summary>
    internal static readonly string[] Identifiers =
    {
        "DIALOGUE_NPC_BLACKSMITH_GREETING_01", "SecretArea_Level3_HiddenCave", "Level2BossIntroCutsceneFinished", "SecretDoor_Variant_Level12",
        "T_Hero_Body_BaseColor_4K_sRGB_v03_FINAL2", "SM_Env_Castle_Wall_Broken_01_LOD2_Collision", "T_Rock_Cliff_Large_02_Normal_4096x4096",
        "Enemy_Goblin_Archer_Variant_Level12_Boss3", "OnAnimatorIK2BoneConstraintSolverLateUpdateV2", "ScriptableRendererFeature2DOutlinePassV2Settings",
        "fix-player-controller-jump-buffer-Issue142-V2", "WASD_and_Arrows_Both_Supported1", "LibraryCapsule_600x900_v2.png", "UI_MAINMENU_BUTTON_START_GAME_01",
        "PlayerRespawnCheckpoint12Reached", "OnPlayerEnteredTriggerZoneHandlerCallbackDelegate2D", "Texture2DArray_RenderTargetIdentifier_PropertyBlock_V2",
        "sk-toggle-button-container-primary-large-2", "MyCompanyGameplayFramework.Player.SomeVeryLongMethodNameHereOk1", "com.unity.render-pipelines.universal",
        "UniversalAdditionalCameraData", "PlayerMovementController2D", "Assets/Scripts/Player/PlayerMovementController2D.cs", "_MAIN_LIGHT_SHADOWS_CASCADE",
        "_ADDITIONAL_LIGHT_SHADOWS", "correcthorsebatterystaple", "MAINLIGHTSHADOWSCASCADE", "destroyCancellationToken", "GraphicsFormat.R16G16B16A16_SFloat",
        "HeroBodyMaterial_Variant02_LOD1.mat", "UniversalRenderPipelineAsset_Renderer", "AnimatorControllerParameterType", "release-candidate-build-2026-12",
        "Scene_Forest_Night_Variant03_Lighting", "EditorSceneManagerSaveOpenScenes2", "TextMeshProUGUI_HeaderLabel_01", "ParticleSystemForceFieldShape2",
        "NavMeshAgentAvoidancePriority50", "XRInteractionToolkit_StarterAssets3", "InputActionAsset_PlayerControls_v2", "AddressablesContentCatalog2024",
    };

    /// <summary>Ordinary notes that an earlier rule set changed or refused. They must come back unchanged.</summary>
    internal static readonly string[] MustStayReview =
    {
        // Notes that start with a Markdown mark and hold a secret word.
        "* Press the jump key twice for a double jump", "# Shader pass order for the outline effect", "> the token budget is small",
        "## Input: key rebinding with the new Input System", "[ ] rotate the api key next month", "- the secret level opens after the boss",
        // Render passes and other code.
        "m_ScriptablePass = new CustomRenderPass();", "var pass = new DrawObjectsPass(RenderPassEvent.AfterRenderingOpaques);",
        "The outline needs its own pass: OutlinePass runs after opaques.", "Pass: ShadowCaster is needed for shadows.",
        "UsePass \"Legacy Shaders/VertexLit/SHADOWCASTER\"", "renderPass = outlinePass;", "\"pass\": \"ForwardLit\"",
        "passwordField = root.Q<TextField>(\"password\");", "password = input(\"Enter the password: \")", "pwd: /tmp",
        // Sentences about passwords, tokens and keys.
        "Keep the password out of logs.", "The login screen has Username and Password inputs, which is fine for now.",
        "Never share the password. Players complained about the login flow.", "In a terminal, run pwd first to see the folder.",
        "Mask password characters in the input field.", "The player types a password to open the gate.",
        "The password reset link is broken on the test server.", "The password manager is Bitwarden for the whole team.",
        "Ask for the password again after five minutes.", "A password is needed before the vault opens.",
        "The password for the wifi is on the whiteboard.", "The password you typed is wrong.", "The admin password is different on every machine.",
        "Passwords must have at least 12 characters.", "The token is refreshed every hour by the server.", "The key to smooth movement is interpolation.",
        "Store the api key in the CI settings, never in the project.", "the passphrase is long and easy to remember",
        "The password prompt appears when the session expires.", "Do not log the token or the password anywhere.",
        "the password will be rotated next week", "The password should be changed after the demo.", "the keystore password is kept in the team vault",
        // Settings that are not secrets.
        "PASSWORD_MIN_LENGTH=12", "TOKEN_URL=https://example.com/oauth/token", "KEY_JUMP=Space",
        // Package ids, sprite names and paths.
        "Use com.unity.inputsystem@1.7.0 and com.unity.cinemachine@2.9.7 together.", "lodash@4.17.21 and react@18.2.0 are pinned.",
        "Sprites/atlas@2x.png is the high-DPI variant.", "use icon@2x.png for retina screens", "Assets/UI/home/buttons/play.png",
        "Assets/Data/Users/Profiles/save.json", "GET /api/users/42/inventory", "https://example.com/home/products/list",
        // Versions, asset codes, "pin" as a verb.
        "Spine runtime 4.1.23.1 is required.", "upgrade TextMeshPro to 3.2.0.36", "asset naming: SF-EXPL-BOMB-BIG1-V002-LOD1", "Pin 6000 LTS for this project.",
    };

    /// <summary>The brief's own list of texts that must come back unchanged.</summary>
    internal static readonly string[] MustStay =
    {
        "guid: 0f8fad5bd9cb469fa16570867728950e", "commit 6fc1978a2b3c4d5e6f708192a3b4c5d6e7f80910", "com.unity.render-pipelines.universal@17.0.3", "D:/Projects/Game/Assets/Scenes/Main.unity",
        "_MAIN_LIGHT_SHADOWS_CASCADE", "passIndex = 2", "KeyCode.Space", "maxTokens = 4096", "the password field is required", "press any key", "the key is to pool objects",
        "token: DIALOGUE_NPC_BLACKSMITH_GREETING_01", "secret = SecretArea_Level3_HiddenCave", "a basic ScriptableObjectArchitecture setup", "the bearer of the flag wins",
        "T_Rock_Cliff_Large_02_Normal_4096x4096", "Authorization happens on the server", "127.0.0.1:6577", "192.168.1.20", "6000.3.25f1", "2022.3.16f1", "17.0.3", "session token count: 4096",
        "keystore path: Assets/Plugins/Android/release.keystore", "secret level unlocked", "the token economy of the game", "pin the camera to the player", "pass the reference in Awake",
        "The password is wrong when caps lock is on", "Reset the password from the login screen", "a key press opens the pause menu", "use a compass needle shader for the bypass",
        "the keystore pass is stored in the password manager", "10.0.0.5 and 172.16.4.1 are on the LAN, version 2.4.1.12", "C:\\Users\\Public\\Documents\\Unity Projects",
    };
}
