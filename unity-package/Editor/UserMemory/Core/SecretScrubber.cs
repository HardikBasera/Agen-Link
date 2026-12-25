using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>One rule that found something, and how often. Never holds the value that was found.</summary>
    internal sealed class ScrubFinding
    {
        public string Rule;
        public int Count;
    }

    /// <summary>What the scrubber made of a text. When <see cref="Refuse"/> is set, <see cref="Text"/> is empty.</summary>
    internal sealed class ScrubResult
    {
        public string Text = "";
        public List<ScrubFinding> Findings = new List<ScrubFinding>();
        public bool Refuse;
        public string RefuseReason;
        /// <summary>True when the cleaned text differs from what came in.</summary>
        public bool Changed { get; internal set; }
    }

    /// <summary>
    /// Keeps keys, passwords and personal data out of the memory. Every text that is about to be written goes through
    /// <see cref="Scrub"/>: a secret is cut out and the rest of the sentence stays; a text that is mostly secrets is refused.
    ///
    /// Two kinds of secret word keep it strict without false alarms. After a password word (password, pwd, passphrase ...)
    /// ANY value is cut, unless it clearly is not one ("the password field is required"). After a token word (token,
    /// secret, key ...) only a value that looks machine-made is cut, so game identifiers stay.
    ///
    /// A text that was cleaned once comes back unchanged the second time: the marks left behind ("[removed: password]")
    /// are hidden from every rule, and a text is cleaned until nothing more is found.
    ///
    /// Limits: a password written as an ordinary word with no hint around it cannot be recognised by rules, and neither
    /// can a secret that is encoded or split over lines. A value that has the shape of a variable is kept as one: $SUMMER in
    /// capitals, or ${MyPassword99}, whose name says password. Pure .NET, no Unity API, safe on any thread.
    /// </summary>
    internal static class SecretScrubber
    {
        /// <summary>The number of this rule set. Stored in each note, so older notes can be checked again later.</summary>
        public const int Version = 2;
        public const int MaxLength = 20000;
        public const int MaxSecrets = 3;

        internal const string CouldNotCheck = "The text could not be checked for secrets, so it was not saved.";
        private const string TooLong = "This text is longer than 20,000 characters, so it was not saved.";
        private const string HoldsPrivateKey = "This text holds a private key, so it was not saved. Say where the key is kept, not the key itself.";
        private const string HoldsCredentialsFile = "This text looks like a credentials file, so it was not saved. Say where the file is kept instead.";
        private const string HoldsSettingsDump = "This text looks like a list of settings with secrets in it, so it was not saved.";
        private const string TooManySecrets = "This text holds 3 or more secrets, so it was not saved. The memory keeps lessons, not passwords or keys.";
        private const string MostlySecret = "More than 30% of this text is a secret, so it was not saved.";
        private const string SecretInFieldName = "This note has a field whose name holds a secret or personal data, so it was not saved.";

        // Seams: tests put their own values here and restore them.
        internal static Func<string> UserName = () => Environment.UserName;
        internal static Func<string> MachineName = () => Environment.MachineName;
        internal static Func<string> HomePath = () => string.IsNullOrEmpty(_home) ? _home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : _home;
        // Kept: asking Windows for it takes longer than all the rules for a short text, and a note can hold thousands of texts.
        private static string _home;

        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

        /// <summary>Stands in for every character of a mark this class left behind, so no rule reads it as a name or a value.</summary>
        private const char Hidden = '\u0001';
        private const string MarkStart = "[removed: ";
        private static readonly char[] DigitChars = { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' };

        private static Regex Rx(string pattern, bool ignoreCase = false)
        {
            return new Regex(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), Timeout);
        }

        private sealed class Cut
        {
            public int Start, Length;
            public string Rule, With;
            /// <summary>False for personal data: an e-mail, an address or a rewritten path is not a secret.</summary>
            public bool Secret = true;
        }

        private sealed class Pass
        {
            public string Text = "";
            public readonly List<Cut> Cuts = new List<Cut>();
            public string Refuse, RefuseRule;
            public int RemovedChars, Secrets, Last;
        }

        /// <summary>A token format with a fixed shape. The regex only runs when one of the markers is in the text.</summary>
        private sealed class Format
        {
            public string Rule, Kind;
            public string[] Markers;
            public Regex Regex;
            public Func<Match, bool> Check;
        }

        private static Format F(string rule, string kind, string pattern, string[] markers, Func<Match, bool> check = null, bool ignoreCase = false)
        {
            return new Format { Rule = rule, Kind = kind, Regex = Rx(pattern, ignoreCase), Markers = markers, Check = check };
        }

        private const string W = "[A-Za-z0-9]";
        private const string U = @"[A-Za-z0-9_\-]";
        private const string G4 = "-[A-Z0-9]{4}";
        private const string G5 = "-[A-Z0-9]{5}";
        // A web token starts its own run of characters: looking for a start inside a run would take quadratic time.
        private const string Jwt = @"(?<![A-Za-z0-9_\-])eyJ" + U + @"{10,2000}\.eyJ" + U + "{10,4000}";

        // Order matters: where two rules match the same characters, the earlier one wins.
        private static readonly Format[] Formats =
        {
            F("aws-key", "key", @"\b(?:A3T[A-Z0-9]|AKIA|ASIA|ABIA|ACCA)[A-Z2-7]{16}\b", new[] { "A3T", "AKIA", "ASIA", "ABIA", "ACCA" },
                m => !m.Value.EndsWith("EXAMPLE", StringComparison.Ordinal)),
            F("github-token", "token", @"\b(?:gh[pousr]_" + W + @"{36,255}|github_pat_[A-Za-z0-9_]{36,255})", new[] { "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_" }),
            F("gitlab-token", "token", @"\bgl(?:pat|dt|rt|ptt|ft|cbt|imt|agent|oas|ffct|soat)-[A-Za-z0-9_\-=.]{20,320}", new[] { "glpat-", "gldt-", "glrt-", "glptt-", "glft-", "glcbt-", "glimt-", "glagent-", "gloas-", "glffct-", "glsoat-" }),
            F("anthropic-key", "key", @"\bsk-ant-[a-z]{2,10}[0-9]{2}-" + U + "{80,200}", new[] { "sk-ant-" }),
            F("openai-key", "key", @"\bsk-(?:proj|svcacct|service|admin)-" + U + @"{40,250}|\bsk-" + W + "{20}T3Blbk" + "FJ" + W + "{20}", new[] { "sk-" }),
            F("stripe-key", "key", @"\b(?:sk|rk)_(?:live|test|prod)_" + W + @"{10,247}\b|\bwhsec_" + W + @"{24,200}\b", new[] { "_live_", "_test_", "_prod_", "whsec_" }),
            F("api-key", "key", @"(?<![A-Za-z0-9_\-])sk[-_]" + U + "{32,200}", new[] { "sk-", "sk_" }, m => Digits(m.Value) >= 4),
            F("google-api-key", "key", @"\bAIza" + U + @"{35}(?![A-Za-z0-9_\-])", new[] { "AIza" }),
            F("google-oauth", "token", @"\bGOCSPX-" + U + @"{28}(?![A-Za-z0-9_\-])|\bya29\." + U + "{30,400}", new[] { "GOCSPX-", "ya29." }),
            F("azure-key", "key", @"\b(?:Account|Access|Storage|SharedAccess)Key\s{0,3}=\s{0,3}(?<s>[A-Za-z0-9+/]{43,88}={0,2})", new[] { "key" }, null, true),
            F("azure-sas", "key", @"[?&]sig=(?<s>[A-Za-z0-9%+/=]{20,200})", new[] { "sig=" }),
            F("azure-secret", "key", @"(?<![A-Za-z0-9_~.\-])[A-Za-z0-9_~.]{3}[0-9]Q~[A-Za-z0-9_~.\-]{31,34}(?![A-Za-z0-9_~.\-])", new[] { "Q~" }),
            F("slack-token", "token", @"\bxox[abeoprs]-[A-Za-z0-9\-]{10,250}|\bxapp-[0-9]-[A-Z0-9]{1,20}-[0-9]{1,20}-[a-z0-9]{1,100}", new[] { "xox", "xapp-" }),
            F("slack-webhook", "token", @"hooks\.slack\.com/(?:services|workflows|triggers)/(?<s>[A-Za-z0-9+/]{43,56})", new[] { "hooks.slack.com" }),
            F("discord-webhook", "token", @"discord(?:app)?\.com/api/webhooks/[0-9]{17,20}/(?<s>" + U + "{60,72})", new[] { "/api/webhooks/" }),
            F("discord-token", "token", @"(?<![A-Za-z0-9_\-.])[MNO]" + U + @"{23,27}\." + U + @"{6}\." + U + @"{27,38}(?![A-Za-z0-9_\-])", new[] { "." }, m => IsDiscordToken(m.Value)),
            F("twilio-key", "key", @"\bSK[0-9a-fA-F]{32}\b", new[] { "SK" }),
            F("sendgrid-key", "key", @"\bSG\." + U + @"{20,24}\." + U + @"{39,50}(?![A-Za-z0-9_\-])", new[] { "SG." }),
            F("npm-token", "token", @"\bnpm_" + W + @"{36}\b", new[] { "npm_" }),
            F("pypi-token", "token", @"\bpypi-AgEI" + "cHlwaS5vcmc" + U + "{50,1000}", new[] { "pypi-" }),
            F("huggingface-token", "token", @"\b(?:hf_|api_org_)" + W + @"{34}\b", new[] { "hf_", "api_org_" }),
            F("telegram-token", "token", @"(?<![A-Za-z0-9])[0-9]{8,10}:A" + U + @"{34}(?![A-Za-z0-9_\-])", new[] { ":A" }),
            F("jwt", "token", Jwt + @"\." + U + "{10,1000}|" + Jwt, new[] { ".eyJ" }),
            F("meta-token", "token", @"\bOC\|[0-9]{10,20}\|[0-9a-f]{32}\b|\bEAA" + W + "{100,400}", new[] { "OC|", "EAA" }),
            F("api-key", "key", @"\b(?:gsk_" + W + "{52}|xai-[A-Za-z0-9_]{80}|r8_" + U + "{37}|sbp_[a-z0-9]{40}|sntryu_[a-f0-9]{64}|pplx-" + W + @"{48}|dop_v1_[a-f0-9]{64}|shp(?:at|ca|pa|ss)_[a-fA-F0-9]{32})(?![A-Za-z0-9_\-])",
                new[] { "gsk_", "xai-", "r8_", "sbp_", "sntryu_", "pplx-", "dop_v1_", "shpat_", "shpca_", "shppa_", "shpss_" }),
            F("auth-header", "token", @"\b(?<w>bearer|basic)\s{1,3}(?<s>[A-Za-z0-9_\-.~+/]{20,2000}={0,2})", new[] { "bearer", "basic" }, IsAuthValue, true),
            F("license-key", "key", @"\b[A-Z][A-Z0-9]" + G4 + G4 + G4 + G4 + G4 + @"\b|\b[A-Z0-9]{5}" + G5 + G5 + G5 + G5 + @"\b", new[] { "-" }, m => Digits(m.Value) >= 2),
            F("steam-login", "password", @"\+login\s{1,3}\S{1,64}\s{1,3}""(?<s>[^""\r\n]{1,128})""", new[] { "+login" }, m => !IsPlaceholder(m.Groups["s"].Value)),
            F("steam-login", "password", @"\+login\s{1,3}\S{1,64}\s{1,3}(?<s>[^\s""+]\S{0,127})", new[] { "+login" }, m => !IsPlaceholder(m.Groups["s"].Value)),
        };

        private static readonly Regex PrivateKeyBlock = Rx(@"-{2,5}BEGIN[ A-Z0-9_\-]{0,100}PRIVATE KEY|PuTTY-User-Key-File-");
        private static readonly Regex CredentialsFile = Rx(@"""private_key(?:_id)?""\s{0,5}:|""type""\s{0,5}:\s{0,5}""service_account""|""client_secret""\s{0,5}:\s{0,5}""(?<s>[^""\r\n]{8,300})""");
        private static readonly Regex SasVersion = Rx(@"\bsv=[0-9]{4}-[0-9]{2}-[0-9]{2}");
        private static readonly Regex IpV4 = Rx(@"(?<![0-9A-Za-z.])(?<a>[0-9]{1,3})\.(?<b>[0-9]{1,3})\.[0-9]{1,3}\.[0-9]{1,3}(?![0-9A-Za-z]|\.[0-9])");
        // A user folder: after a drive letter in any letter case; "/Users/" and "/home/" only where a path starts.
        private const string PathStart = @"(?<![^\s""'`=(,:;\[<>])";
        private const string FolderName = @"(?<n>[^\\/\s:*?""<>|]{0,63}[^\\/\s:*?""<>|.,)])(?=[\\/]|[.,)]?(?:\s|$))";
        private static readonly Regex UserFolder = Rx(@"(?:(?<![A-Za-z0-9])[A-Za-z]:[\\/]{1,2}[Uu][Ss][Ee][Rr][Ss][\\/]{1,2}|" + PathStart + @"(?:/mnt)?(?:/[a-z])?/Users/|" + PathStart + "/home/)" + FolderName);

        private static HashSet<string> Words(string list)
        {
            return new HashSet<string>(list.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        }

        private static readonly HashSet<string> PasswordWords = Words("password passwd pwd pw passphrase passcode pass storepass keypass keystorepass keyaliaspass storepassword keypassword contrasena contraseña passwort senha");
        private static readonly HashSet<string> TokenWords = Words("token secret key apikey secretkey accesskey credential credentials creds auth authorization");
        private static readonly string[] PasswordEnds = { "password", "passwd", "passphrase", "passcode" };
        private static readonly string[] TokenEnds = { "token", "secret", "apikey" };
        // "pass" is a password word only beside one of these: a render pass and a shader pass are not passwords.
        private static readonly HashSet<string> PassContext = Words("keystore alias keyalias store key login account admin root db database ssh ftp smtp wifi steam user username itch mail email sudo mysql postgres proxy basic");
        private static readonly HashSet<string> PairWords = Words("login logins credentials creds");
        private static readonly HashSet<string> Operators = Words("= : := => -> == - \u2013 \u2014");
        private static readonly HashSet<string> Copulas = Words("is was are were");
        private static readonly HashSet<string> Adverbs = Words("now still currently definitely actually just simply really basically obviously indeed then");
        // Words that may stand between a password word and its "is": "the password for the box is X", "the password we use is X".
        private static readonly HashSet<string> LeadIns = Words("for of to on in at with from we you i they he she that which should will must would shall can could might may has needs ought");
        // Small words that show that the words after "password:" are a sentence, not a passphrase.
        private static readonly HashSet<string> StopWords = Words(
            "the a an is are was were be been to for of in on at by with from and or not no it its that this these those when if then must should can could will would has have had do does did " +
            "as into after before your my our their his her you we they i me us them he she so but which what where who how why may might here there also never always only again still yet " +
            "just very too now see ask use out off over under about until since per each every any all some than once");
        private static readonly HashSet<string> GameWords = Words("in-game ingame puzzle cheat riddle");
        private static readonly HashSet<string> GameNouns = Words("code codes door level room chest");
        // All that a bracket after a value may hold to say that the value is game content: "(in-game puzzle answer)".
        private static readonly HashSet<string> GameNotes = Words("in-game ingame puzzle cheat riddle code codes door level room chest answer answers solution clue hint password game only the a of for");
        private static readonly HashSet<string> LoginNames = Words("user username login uid");
        private static readonly HashSet<string> CredentialWords = Words("keystore login account ssh db database wifi admin root server build steam itch email mail user username ftp smtp api upload console release signing router vpn cloud aws azure google apple github gitlab jenkins sudo mysql postgres redis store staging nas box office studio backend");
        private static readonly HashSet<string> HashWords = Words("guid uuid sha md5 hash checksum commit rev revision integrity fileid digest etag crc");
        private static readonly HashSet<string> SafeFolders = Words("public default shared all <user>");
        private static readonly HashSet<string> PinNouns = Words("code number no num nr");
        private static readonly HashSet<string> PinContext = Words("code number door card lock sim bank atm phone safe account unlock screen parental garage alarm the my your our his her their this");
        // A part after a secret word in a setting's name that says the setting is not the secret itself: PASSWORD_MIN_LENGTH.
        private static readonly HashSet<string> SuffixStop = Words(
            "count length len size limit budget type kind name names id ids path dir folder url uri file filename field fields index idx policy strength rule rules hash hashed salt " +
            "prompt box screen manager min max required enabled disabled visible hidden expiry expires expiration ttl timeout age days hours minutes seconds retries attempts reset " +
            "changed updated created at date time format pattern regex mask hint label title placeholder input column header prefix suffix algo algorithm alg endpoint issuer audience " +
            "scope scopes source provider vault location env var variable lookup binding bindings code codes down up press pressed frame frames word words map set pair mode method scheme");
        private static readonly HashSet<string> PlaceholderWords = Words(
            "example sample dummy fake your my the a api key token secret password pass pwd here value placeholder changeme change me it redacted removed hidden test testing todo tbd " +
            "foo bar baz insert enter replace with real actual goes none null nil undefined true false string xxx xxxx yyy zzz");
        private static readonly HashSet<string> Abbreviations = Words(
            "lod fbx rgb rgba srgb npc hud gui ugui xml json yaml html css png jpg jpeg tga psd wav ogg fps cfg tmp btn src dst ctrl cmd msg str ptr obj ref sdk api url uri uid guid hdrp urp " +
            "srp hdr ldr pbr vfx sfx bgm sql tcp udp http https ssh ftp dns cpu gpu ram ssd usb ios lts dev prod wasd xyz env dots ecs fsm tmpro " +
            "pbkdf hmac msvc cpp arm apk aab ipa dll exe pdb mcp pty npm ui id io db os pc vr ar xr");
        private static readonly HashSet<string> KnownRoots = Words("/tmp /etc /usr /var /home /opt /mnt /dev /bin /root");
        // A dotted name points at a value when one of its parts is such a word or a secret word: config.Password, vault.kdbx.
        private static readonly HashSet<string> LookupWords = Words(
            "config configuration cfg conf settings setting options opts env environ environment process os sys system secrets vault creds props properties args argv params " +
            "request req response form data model state store ctx context self this app application user account input field text value values prefs editor player instance " +
            "current manager service client session builder build project json yaml yml xml ini toml plist txt md cs asset keystore jks p12 pfx pem kdbx get read load fetch");
        // Before a bracket these say "this is a call" too: GenerateRandom(), Encrypt(password), getpass("Password: ").
        private static readonly HashSet<string> CallWords = Words("generate create make random encrypt decrypt encode decode hash trim to ask prompt getpass find query convert");
        // A relative path starts in one of these, or it ends in the name of a file.
        private static readonly HashSet<string> FirstFolders = Words(
            "assets packages library projectsettings usersettings streamingassets resources plugins editor scripts scenes prefabs materials textures sprites audio animations ui builds build " +
            "logs temp src bin obj docs tools keys certs secrets vault config android ios home users");
        // Keys of a data description: {"type": "string", "minLength": 8} says what a password looks like, not what it is.
        private static readonly HashSet<string> SchemaKeys = Words("type minlength maxlength format pattern title description required nullable writeonly readonly");
        private static readonly Regex SchemaType = Rx(@"""type""\s{0,3}:\s{0,3}""(?:string|text|number|integer|boolean|object|array)""");
        private static readonly Regex SchemaKey = Rx(@"""(?<k>[^""\\]{0,40})""\s{0,3}:");
        // Name and value as two fields, on one line or on the next: {"name":"DB_PASSWORD","value":"X"}, <add key="dbPassword" value="X" />.
        private static readonly Regex NameThenValue = Rx(
            @"(?<![A-Za-z0-9_])(?:name|key)[""'\\]{0,4}\s{0,3}[=:]\s{0,3}[""'\\]{0,4}(?<n>[A-Za-z][A-Za-z0-9_.\-]{1,63})[""'\\]{0,4}[\s,;]{1,20}[""'\\]{0,4}value[""'\\]{0,4}[ \t]{0,3}[=:][ \t]{0,3}" +
            @"(?:\\{0,3}""(?<v>[^""\r\n]{1,300})""|'(?<v>[^'\r\n]{1,300})'|(?<u>[^\s""',;<>\\][^\s""',;<>]{2,300}))", true);
        private static readonly HashSet<string> FileEndings = Words("png jpg jpeg gif tga psd bmp tif tiff exr hdr svg webp ico mat prefab asset unity meta cs js ts json txt md fbx obj wav mp3 ogg mp4 anim controller shader");
        private static readonly HashSet<string> VersionWords = Words("version versions runtime assembly package packages sdk plugin release upgrade upgraded update updated downgrade bump bumped installed firmware driver");
        private static readonly HashSet<string> NetworkWords = Words("server servers host hosts ip address addresses port ports connect connects connection ssh ping dns vpn firewall gateway router proxy remote endpoint subnet whitelist allowlist");
        private static readonly string[] LicenceWords = { "serial", "licen", "activat", "product", "key", "regist" };
        // A PC with one of these names is not rewritten: the word is far more often the ordinary word.
        private static readonly HashSet<string> CommonNames = Words(
            "unity atlas steam game games build builds main home work desktop laptop server studio editor player android windows linux apple test tests debug release admin user local default " +
            "public office gaming master alpha beta gamma delta omega titan nexus vertex pixel shader mesh node root core base data demo");
        // Words that stand where a value would stand but clearly are not one.
        private static readonly HashSet<string> NotSecret = Words(
            "required wrong incorrect invalid empty missing optional protected hashed encrypted reset needed stored field fields prompt box screen manager policy " +
            "strength length hash rules rule the a an is are was were be been to for of in on at by with from and or not no it its that this these those when if then " +
            "must should can could will would has have had do does did as into after before hidden visible input inputs entry dialog change changed changes expired expires " +
            "check checks validation protection authentication login logins less set unset here there same also never always only again works worked failed fails ask " +
            "see use used uses type types text value values column hint label form page generator recovery mismatch attempt attempts enter entered typed too so but " +
            "which what where who how why may might need needs goes went lives stays comes came gets got rotation rotated rotates manually automatically correctly " +
            "per each every any all some one two both either neither your my our their his her you we they i me us them he she above below once twice something anything nothing " +
            "different long short weak strong secure safe simple complex unique new old important secret private public known unknown available correct fine good bad okay ok gone lost " +
            "kept held shown sent given taken written found made left put read seen done shared saved unchanged blank ready fixed broken easy hard hardcoded case-sensitive sensitive " +
            "case enough temporary valid common right true false mandatory random generated stale outdated current identical fake real great terrible weird odd similar " +
            "out off over under about around inside outside between through during until since still yet just very quite more most other another such own next last first " +
            "characters character chars digits letters symbols word words name names file files folder key keys token tokens code codes link links mail email account accounts " +
            "new null default await this self typeof nameof return var const static " +
            "sha sha1 sha256 sha512 md5 pbkdf2 argon2 argon2id bcrypt scrypt base64 utf8 utf-8 oauth oauth2 2fa mfa sso aes aes256 aes-256 rsa hmac");

        // Of these, the ones that say how a password is treated: "the password is hidden behind asterisks" is a sentence.
        private static readonly HashSet<string> StateWords = Words("visible hidden shown kept held sent given taken written set checked validated verified masked compared");

        // How usual each pair of letters is inside English words and API names, as a digit: 5 is "as often as by chance",
        // each step up or down doubles or halves it. Row = first letter, column = second letter. Measured once from Unity's
        // API documentation. A run of letters whose pairs are mostly unusual was not typed as a word.
        private static readonly string[] Pairs =
        {
            "16770360604878060878554361", "61006000540620500342500020", "70507007506610820647600030", "52148020720400510552420030", "73785652400778464987264740",
            "50005500700500600523400230", "52007045600424320542500010", "60017000600120600435300040", "65766560001769851578260405", "10004000000001400000200000",
            "31006010400002000040100010", "74358200701700730055531060", "75018010600252660040500000", "70677481703424630178540030", "55662440523769560866766330",
            "70037015500720750756500020", "00000000000000000000500000", "82559440704465731567543060", "50618406704433560278603050", "70509307900430730775603060",
            "55545330500667150766000200", "60007100600000400000000000", "50004005500004410340001000", "20304000400020040005000010", "22204010300313440053002000",
            "30005000200010200000000001",
        };

        // ---- public API -----------------------------------------------------------------------------------------------

        /// <summary>Cleans one text. Never throws: when anything goes wrong inside, the text is refused.</summary>
        public static ScrubResult Scrub(string text)
        {
            text = text ?? "";
            try
            {
                Pass pass = Run(text);
                if (pass.Refuse == null) ApplyLimits(pass, text.Length);
                return ToResult(new[] { pass }, pass.Refuse, pass.RefuseRule, pass.Text, pass.Text != text);
            }
            catch (Exception)
            {
                // A regex that ran out of time, or a mistake in this class: never store what was not checked.
                return Refused(CouldNotCheck);
            }
        }

        /// <summary>
        /// Cleans words of an old conversation: cuts out what looks secret and keeps the rest, however much that is. Unlike
        /// <see cref="Scrub"/> it never refuses a text and looks for more (code blocks, codes without a word about them, password
        /// words of other languages). Of a text over <see cref="MaxLength"/> the start and the last lines stay. Never throws.
        /// </summary>
        public static string CleanWords(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            try
            {
                text = WithoutLongLines(WithoutBlocks(WithoutKeys(NoteRules.WithoutHidden(text, true))));
                return MayBeAPassword(text.Trim()) ? OneWordLeftOut : text.Length > MaxLength ? StartAndEnd(text) : Run(text, true).Text;
            }
            catch (Exception)
            {
                return NotChecked;
            }
        }

        /// <summary>
        /// Cleans every text field of a note in place and sets <see cref="Note.Scrub"/>. A tag, trigger or scope item with a
        /// finding is dropped, not rewritten; a link that is not the id of a note is dropped; text in fields of a newer
        /// version is cleaned too. The limits count for the note as a whole. A refused note is left as it was.
        /// </summary>
        public static ScrubResult ScrubNote(Note note)
        {
            if (note == null) return new ScrubResult();
            try
            {
                var passes = new List<Pass>();
                Pass title = Run(note.Title ?? ""), summary = Run(note.Summary ?? ""), body = Run(note.Body ?? "");
                passes.Add(title); passes.Add(summary); passes.Add(body);
                int length = (note.Title ?? "").Length + (note.Summary ?? "").Length + (note.Body ?? "").Length;
                bool dropped = false;
                List<string> tags = Items(note.Tags, passes, ref length, ref dropped);
                List<string> triggers = Items(note.Triggers, passes, ref length, ref dropped);
                List<string> scope = Items(note.Scope, passes, ref length, ref dropped);
                List<string> sessions = Items(note.ConfirmSessions, passes, ref length, ref dropped);
                string[] origin = { note.OriginProject ?? "", note.OriginLabel ?? "", note.OriginAi ?? "", note.OriginUnity ?? "" };
                for (int i = 0; i < origin.Length; i++)
                {
                    Pass p = Run(origin[i]);
                    passes.Add(p);
                    length += origin[i].Length;
                    if (p.Text != origin[i]) dropped = true;
                    origin[i] = p.Text;
                }
                var links = new List<string>();
                foreach (string link in note.Links ?? new List<string>())
                    if (Note.IsValidId(link)) links.Add(link);
                    else dropped = true;

                // Text in fields this version does not know is still text that would be stored, and so are their names.
                var later = new List<KeyValuePair<JValue, Pass>>();
                var badNames = new List<JProperty>();
                if (note.Extra != null)
                {
                    // Too much is refused before it is read: nothing else limits these fields.
                    if (length + ExtraLength(note.Extra) > MaxLength) return ToResult(passes, TooLong, null, "", false);
                    var names = new Dictionary<JProperty, Name>();
                    foreach (JToken token in note.Extra.Descendants())
                    {
                        var property = token as JProperty;
                        if (property != null)
                        {
                            Pass name = Run(property.Name);
                            passes.Add(name);
                            length += property.Name.Length;
                            names[property] = FieldName(property.Name);
                            if (name.Refuse == null && name.Text == property.Name) continue;
                            // The store gives a note every field of its old version that the new one lacks. A field taken out
                            // here would come back with its name, so such a note is refused as a whole.
                            if (property.Parent == note.Extra) return ToResult(passes, name.Refuse ?? SecretInFieldName, name.RefuseRule, "", false);
                            badNames.Add(property);
                            continue;
                        }
                        var value = token as JValue;
                        if (value == null || (value.Type != JTokenType.String && value.Type != JTokenType.Integer && value.Type != JTokenType.Float)) continue;
                        string was = Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? "";
                        Pass p = NamedValue(value, was, names);
                        passes.Add(p);
                        length += was.Length;
                        if (p.Refuse != null || p.Text != was) later.Add(new KeyValuePair<JValue, Pass>(value, p));
                    }
                }

                var whole = new Pass();
                foreach (Pass p in passes)
                {
                    if (whole.Refuse == null && p.Refuse != null) { whole.Refuse = p.Refuse; whole.RefuseRule = p.RefuseRule; }
                    whole.Secrets += p.Secrets;
                    whole.RemovedChars += p.RemovedChars;
                }
                if (whole.Refuse == null && length > MaxLength) whole.Refuse = TooLong;
                if (whole.Refuse == null) ApplyLimits(whole, length);
                if (whole.Refuse != null) return ToResult(passes, whole.Refuse, whole.RefuseRule, "", false);

                bool changed = dropped || later.Count > 0 || badNames.Count > 0 || title.Text != (note.Title ?? "") || summary.Text != (note.Summary ?? "") || body.Text != (note.Body ?? "");
                note.Title = title.Text;
                note.Summary = summary.Text;
                note.Body = body.Text;
                note.Tags = tags;
                note.Triggers = triggers;
                note.Scope = scope;
                if (note.Links != null) note.Links = links;
                if (note.ConfirmSessions != null) note.ConfirmSessions = sessions;
                note.OriginProject = origin[0];
                note.OriginLabel = origin[1];
                note.OriginAi = origin[2];
                note.OriginUnity = origin[3];
                foreach (KeyValuePair<JValue, Pass> pair in later) pair.Key.Value = pair.Value.Text;
                // A field whose name holds a secret goes as a whole.
                foreach (JProperty property in badNames) property.Remove();
                note.Scrub = Version;
                return ToResult(passes, null, null, body.Text, changed);
            }
            catch (Exception)
            {
                return Refused(CouldNotCheck);
            }
        }

        /// <summary>
        /// Drops every tag and scope word that holds a secret or personal data. It has to run BEFORE
        /// <see cref="NoteRules.Normalize"/>: that writes these words in small letters and takes the colons, slashes and
        /// at signs out, and then no rule here knows a user folder, an address or a password in them. What was dropped
        /// is in the findings; hand the result to <see cref="Joined"/> so that the user hears of it.
        /// </summary>
        internal static ScrubResult DropBadWords(Note note)
        {
            if (note == null) return new ScrubResult();
            try
            {
                var passes = new List<Pass>();
                int length = 0;
                bool dropped = false;
                foreach (string word in note.Tags ?? new List<string>()) length += (word ?? "").Length;
                foreach (string word in note.Scope ?? new List<string>()) length += (word ?? "").Length;
                if (length > MaxLength) return Refused(TooLong);
                List<string> tags = Items(note.Tags, passes, ref length, ref dropped);
                List<string> scope = Items(note.Scope, passes, ref length, ref dropped);
                foreach (Pass p in passes)
                    if (p.Refuse != null) return ToResult(passes, p.Refuse, p.RefuseRule, "", false);
                if (note.Tags != null) note.Tags = tags;
                if (note.Scope != null) note.Scope = scope;
                return ToResult(passes, null, null, "", dropped);
            }
            catch (Exception)
            {
                return Refused(CouldNotCheck);
            }
        }

        /// <summary>The result of <see cref="ScrubNote"/> with the findings of <see cref="DropBadWords"/> added.</summary>
        internal static ScrubResult Joined(ScrubResult words, ScrubResult note)
        {
            if (words == null || note == null || words.Findings.Count == 0 || note.Refuse) return note;
            foreach (ScrubFinding found in words.Findings)
                for (int i = 0; i < found.Count; i++) Count(note.Findings, found.Rule);
            note.Changed = true;
            return note;
        }

        /// <summary>One sentence for the AI and the user: rule names and counts only, never a value. Empty when nothing was changed.</summary>
        public static string Describe(ScrubResult result)
        {
            if (result == null) return "";
            if (result.Refuse) return string.IsNullOrEmpty(result.RefuseReason) ? CouldNotCheck : result.RefuseReason;
            var removed = new List<string>();
            var shortened = new List<string>();
            int removedCount = 0, shortenedCount = 0;
            foreach (ScrubFinding f in result.Findings ?? new List<ScrubFinding>())
            {
                string name = f.Count > 1 ? f.Rule + " x" + f.Count : f.Rule;
                if (IsRewrite(f.Rule)) { shortened.Add(name); shortenedCount += f.Count; }
                else { removed.Add(name); removedCount += f.Count; }
            }
            if (removedCount == 0 && shortenedCount == 0) return "";
            var text = new StringBuilder("Saved with ");
            if (removedCount > 0) text.Append(removedCount).Append(removedCount == 1 ? " part removed (" : " parts removed (").Append(string.Join(", ", removed.ToArray())).Append(")");
            if (removedCount > 0 && shortenedCount > 0) text.Append(" and ");
            if (shortenedCount > 0) text.Append(shortenedCount).Append(shortenedCount == 1 ? " part shortened (" : " parts shortened (").Append(string.Join(", ", shortened.ToArray())).Append(")");
            return text.Append('.').ToString();
        }

        private static bool IsRewrite(string rule)
        {
            return rule == "home-path" || rule == "user-name" || rule == "machine-name";
        }

        // ---- one text ---------------------------------------------------------------------------------------------------

        /// <summary>
        /// Cleans a value in a field of a newer version. The names above it count too: the value of "password", and every
        /// value inside "passwords", is a password. A number is looked at only under such a name.
        /// </summary>
        private static Pass NamedValue(JValue value, string was, Dictionary<JProperty, Name> names)
        {
            Pass pass = value.Type == JTokenType.String ? Run(was) : new Pass { Text = was };
            if (pass.Refuse != null || pass.Text.Length == 0) return pass;
            // The name decides about the value as it came in, whatever another rule found inside it.
            string clean = NoteRules.WithoutHidden(was, true), text = Hide(clean);
            var toks = new List<Tok> { new Tok { Start = 0, End = text.Length } };
            Name name;
            for (JToken up = value.Parent; up != null; up = up.Parent)
            {
                var property = up as JProperty;
                if (property == null || !names.TryGetValue(property, out name) || name.Kind == Kind.None) continue;
                if (ByName(clean, text, toks, name, pass)) return pass;
            }
            // {"name":"DB_PASSWORD","value":"X"}: the field beside this one holds the name.
            var own = value.Parent as JProperty;
            var fields = own == null || !string.Equals(own.Name, "value", StringComparison.OrdinalIgnoreCase) ? null : own.Parent as JObject;
            if (fields != null)
                foreach (string label in new[] { "name", "key" })
                {
                    var said = fields.GetValue(label, StringComparison.OrdinalIgnoreCase) as JValue;
                    if (said == null || said.Type != JTokenType.String) continue;
                    name = FieldName((string)said.Value);
                    if (name.Kind != Kind.None && ByName(clean, text, toks, name, pass)) return pass;
                }
            return pass;
        }

        /// <summary>Cuts a field's value when its name says that it is a secret. The cut takes the place of all other findings in it.</summary>
        private static bool ByName(string clean, string text, List<Tok> toks, Name name, Pass pass)
        {
            var found = new List<Cut>();
            if (!Judge(text, toks, -1, 0, 0, text.Length, true, name, Mode.Assigned, true, true, found)) return false;
            // After a token word only the machine-made part counts. When the other rules found more than that, theirs stays.
            if (name.Kind == Kind.Token && pass.Cuts.Count > 0) return false;
            Cut cut = found[0];
            pass.Cuts.Clear();
            pass.Cuts.Add(cut);
            pass.Secrets = 1;
            pass.RemovedChars = cut.Length;
            pass.Text = clean.Substring(0, cut.Start) + cut.With + clean.Substring(cut.Start + cut.Length);
            return true;
        }

        /// <summary>What the name of a field says. Every character that is no letter or digit only divides words: "Password (wifi)".</summary>
        private static Name FieldName(string raw)
        {
            var words = new StringBuilder(raw.Length);
            foreach (char c in raw)
                if (char.IsLetterOrDigit(c)) words.Append(c);
                else if (words.Length > 0 && words[words.Length - 1] != '_') words.Append('_');
            return Classify(words.ToString().TrimEnd('_'), true);
        }

        /// <summary>About how many characters the unknown fields take when they are written down.</summary>
        private static int ExtraLength(JObject extra)
        {
            int length = 0;
            foreach (JToken token in extra.Descendants())
            {
                var property = token as JProperty;
                var value = token as JValue;
                length += 3;
                if (property != null) length += property.Name.Length;
                else if (value != null && value.Value is string) length += ((string)value.Value).Length;
                if (length > MaxLength) break;
            }
            return length;
        }

        private static List<string> Items(List<string> items, List<Pass> passes, ref int length, ref bool dropped)
        {
            var kept = new List<string>();
            foreach (string item in items ?? new List<string>())
            {
                Pass p = Run(item ?? "");
                passes.Add(p);
                length += (item ?? "").Length;
                if (p.Refuse == null && p.Cuts.Count == 0) kept.Add(p.Text);
                if (p.Refuse != null || p.Text != (item ?? "")) dropped = true;
            }
            return kept;
        }

        private static ScrubResult Refused(string reason)
        {
            return new ScrubResult { Refuse = true, RefuseReason = reason };
        }

        private static ScrubResult ToResult(IEnumerable<Pass> passes, string refuse, string refuseRule, string text, bool changed)
        {
            var result = new ScrubResult { Text = refuse == null ? text : "", Refuse = refuse != null, RefuseReason = refuse, Changed = refuse == null && changed };
            if (refuseRule != null) Count(result.Findings, refuseRule);
            foreach (Pass p in passes)
                foreach (Cut c in p.Cuts) Count(result.Findings, c.Rule);
            return result;
        }

        private static void Count(List<ScrubFinding> findings, string rule)
        {
            foreach (ScrubFinding f in findings)
                if (f.Rule == rule) { f.Count++; return; }
            findings.Add(new ScrubFinding { Rule = rule, Count = 1 });
        }

        /// <summary>Only secrets count here: an e-mail address or a rewritten path is personal data, not a secret.</summary>
        private static void ApplyLimits(Pass pass, int length)
        {
            if (pass.Secrets >= MaxSecrets) pass.Refuse = TooManySecrets;
            else if (length > 0 && pass.RemovedChars * 10 > length * 3) pass.Refuse = MostlySecret;
        }

        /// <summary>
        /// Cleans a text until nothing more is found. One round is nearly always enough; the next rounds make sure that
        /// cleaning the result again changes nothing (a cut can bring two words together that were apart before).
        /// </summary>
        /// <param name="settings">The text is a part of one that holds a list of settings.</param>
        private static Pass Run(string text, bool words = false, bool settings = false)
        {
            // What nobody sees could split a secret in two, and one of the control characters marks hidden places in this class.
            Pass pass = Once(NoteRules.WithoutHidden(text, true), words, settings);
            for (int round = 0; pass.Refuse == null && pass.Last > 0; round++)
            {
                if (round == 5) throw new InvalidOperationException("The text did not settle.");
                Pass again = Once(pass.Text, words, settings);
                pass.Text = again.Text;
                pass.Cuts.AddRange(again.Cuts);
                pass.Secrets += again.Secrets;
                pass.RemovedChars += again.RemovedChars;
                pass.Refuse = again.Refuse;
                pass.RefuseRule = again.RefuseRule;
                pass.Last = again.Cuts.Count;
            }
            return pass;
        }

        /// <summary>Finds everything in one text and cuts it out. Sets Refuse for a text that must not be stored at all.</summary>
        /// <param name="words">Words of an old conversation: more rules, and nothing is refused.</param>
        /// <param name="listed">Its settings belong to a list, however few they are.</param>
        private static Pass Once(string original, bool words, bool listed)
        {
            var pass = new Pass { Text = original };
            if (original.Length < 3) return pass;   // no rule finds anything that short
            if (original.Length > MaxLength && !words) { pass.Refuse = TooLong; return pass; }
            if (!words && PrivateKeyBlock.IsMatch(original)) { pass.Refuse = HoldsPrivateKey; pass.RefuseRule = "private-key"; return pass; }
            if (!words && original.IndexOf('"') >= 0)
            {
                Match file = CredentialsFile.Match(original);
                if (file.Success && !(file.Groups["s"].Success && IsPlaceholder(file.Groups["s"].Value))) { pass.Refuse = HoldsCredentialsFile; pass.RefuseRule = "credentials-file"; return pass; }
            }

            // Every rule reads this copy, in which the marks of an earlier cleaning are hidden. The places are the same.
            string text = Hide(original);
            var found = new List<Cut>();
            List<int[]> settings = SettingsLines(text, words);
            if (words && (listed || settings.Count >= 3))
                foreach (int[] line in settings)
                {
                    int from = line[4] + 1, to = line[1];
                    Kind kind = SecretSetting(text, line, ref from, ref to);
                    if (kind != Kind.None) found.Add(Removed(from, to - from, "settings-dump", kind == Kind.Password ? "password" : "token"));   // first, so that the whole value goes
                }
            FindFormats(text, found);
            FindInLines(text, found, words);
            FindNameThenValue(text, found);
            FindPersonal(text, found);
            if (words) FindInWords(text, found);

            // A cut never ends inside an old mark, and what holds nothing but an old mark is not cut again.
            for (int k = found.Count - 1; k >= 0; k--)
            {
                Cut c = found[k];
                bool real = false;
                for (int i = c.Start; i < c.Start + c.Length; i++) if (text[i] != Hidden) { real = true; break; }
                if (!real || c.Length <= 0) { found.RemoveAt(k); continue; }
                int end = c.Start + c.Length;
                while (c.Start > 0 && text[c.Start] == Hidden && text[c.Start - 1] == Hidden) c.Start--;
                while (end < text.Length && text[end - 1] == Hidden && text[end] == Hidden) end++;
                c.Length = end - c.Start;
            }

            // The first rule that claimed a stretch of text keeps it. A text with hundreds of hits is refused anyway;
            // there the hits are taken in reading order, which keeps the work small.
            bool many = found.Count > 400;
            if (many) found.Sort((x, y) => x.Start.CompareTo(y.Start));
            int lastEnd = 0;
            foreach (Cut c in found)
            {
                if (!many) break;
                if (c.Start >= lastEnd) { pass.Cuts.Add(c); lastEnd = c.Start + c.Length; }
            }
            if (many) found.Clear();
            foreach (Cut c in found)
            {
                bool free = true;
                foreach (Cut taken in pass.Cuts)
                    if (c.Start < taken.Start + taken.Length && taken.Start < c.Start + c.Length) { free = false; break; }
                if (free) pass.Cuts.Add(c);
            }

            bool dump = false;
            if (!words && settings.Count >= 3)
                foreach (int[] line in settings)
                {
                    if (dump) break;
                    // A setting with a secret name and a real value, or any setting in which a secret was found.
                    int from = line[4] + 1, to = line[1];
                    if (SecretSetting(text, line, ref from, ref to) != Kind.None) dump = true;
                    foreach (Cut c in pass.Cuts)
                        if (c.Secret && c.Start >= line[0] && c.Start < line[1]) dump = true;
                }

            pass.Last = pass.Cuts.Count;
            if (pass.Cuts.Count > 0)
            {
                pass.Cuts.Sort((x, y) => x.Start.CompareTo(y.Start));
                var cleaned = new StringBuilder(original.Length);
                int at = 0;
                foreach (Cut c in pass.Cuts)
                {
                    cleaned.Append(original, at, c.Start - at).Append(c.With);
                    at = c.Start + c.Length;
                    if (!c.Secret) continue;
                    pass.Secrets++;
                    pass.RemovedChars += c.Length;
                }
                cleaned.Append(original, at, original.Length - at);
                pass.Text = cleaned.ToString();
            }
            if (words) return pass;
            if (dump) { pass.Refuse = HoldsSettingsDump; pass.RefuseRule = "settings-dump"; }
            // A mark can be longer than what it replaced. A text that would not pass a second check is not stored.
            else if (pass.Text.Length > MaxLength) pass.Refuse = TooLong;
            return pass;
        }

        /// <summary>A copy in which every "[removed: kind]" is hidden. The text itself is not changed.</summary>
        private static string Hide(string text)
        {
            int at = text.IndexOf(MarkStart, StringComparison.Ordinal);
            if (at < 0) return text;
            char[] copy = text.ToCharArray();
            for (; at >= 0; at = text.IndexOf(MarkStart, at + 1, StringComparison.Ordinal))
            {
                int end = at + MarkStart.Length;
                while (end < text.Length && end - at < 32 && ((text[end] >= 'a' && text[end] <= 'z') || text[end] == '-')) end++;
                if (end >= text.Length || text[end] != ']' || end == at + MarkStart.Length) continue;
                for (int i = at; i <= end; i++) copy[i] = Hidden;
            }
            return new string(copy);
        }

        private static Cut Removed(int start, int length, string rule, string kind)
        {
            return new Cut { Start = start, Length = length, Rule = rule, With = "[removed: " + kind + "]" };
        }

        /// <summary>Lines of the shape NAME=value (as in an environment file): line start, line end, name start, name end, place of the "=".</summary>
        /// <param name="words">In a chat also as a list, quoted or marked as code, and a name in capitals with spaces around the "=" (in small letters that is a line of code).</param>
        private static List<int[]> SettingsLines(string text, bool words)
        {
            var lines = new List<int[]>();
            int start = 0;
            while (start < text.Length)
            {
                int end = text.IndexOf('\n', start);
                if (end < 0) end = text.Length;
                int i = start;
                while (i < end && (char.IsWhiteSpace(text[i]) || (words && "-*>`".IndexOf(text[i]) >= 0))) i++;
                foreach (string prefix in new[] { "export ", "set ", "$env:" })
                    if (string.Compare(text, i, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0) { i += prefix.Length; break; }
                int name = i;
                while (i < end && (IsAsciiLetterOrDigit(text[i]) || text[i] == '_')) i++;
                int sign = i;
                string caps = words ? text.Substring(name, i - name) : "";
                if (words && caps == caps.ToUpperInvariant()) while (sign < end && text[sign] == ' ') sign++;
                if (i > name && sign < end - 1 && text[sign] == '=' && !char.IsDigit(text[name])) lines.Add(new[] { start, end, name, i, sign });
                start = end + 1;
            }
            return lines;
        }

        /// <summary>What a setting holds when its name is one of a password or a token and it has a real value. The two places are moved to that value.</summary>
        private static Kind SecretSetting(string text, int[] line, ref int start, ref int end)
        {
            Kind kind = Classify(text.Substring(line[2], line[3] - line[2]), true).Kind;
            return (kind == Kind.Password || kind == Kind.Token) && IsSettingValue(text, ref start, ref end) ? kind : Kind.None;
        }

        /// <summary>True when what stands after "NAME=" could be a secret: not empty, not a number, a switch, a path or a link.</summary>
        private static bool IsSettingValue(string text, ref int start, ref int end)
        {
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            if (end - start >= 2 && (text[start] == '"' || text[start] == '\'') && text[end - 1] == text[start]) { start++; end--; }
            if (end - start < 3) return false;
            string value = text.Substring(start, end - start);
            if (value.IndexOf(Hidden) >= 0 || value.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            bool number = true;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && ".,-+ ".IndexOf(c) < 0) number = false;
            if (number || NotSecret.Contains(value) || value == "yes" || value == "on" || value == "off" || NamesAPassword(value)) return false;
            return !IsPlaceholder(text, start, end, end) && !IsIndirect(text, start, end, end);
        }

        // ---- words of an old conversation ----------------------------------------------------------------------------

        private const string CodeLeftOut = "(code left out)", LineLeftOut = "(a very long line left out)", RestLeftOut = "(the rest of a very long text left out)", MiddleLeftOut = "(the middle of a very long text left out)";
        private const int EndKept = 2000, Reach = 2000;   // no rule looks further than the second for what belongs together
        private const string OneWordLeftOut = "(one word left out, it could be a password)";
        private const string NotChecked = "(left out, it could not be checked for passwords)";

        private static readonly Regex CredentialsValue = Rx(@"""(?:private_key(?:_id)?|client_secret)""\s{0,5}:\s{0,5}""(?<s>[^""\r\n]{8,4000})""");
        // Password words of other languages, and usual typing mistakes in the English one, then a value with a digit or a symbol.
        private static readonly Regex ForeignPassword = Rx(
            @"(?:(?<!\p{L})(?:passwort|kennwort|contrase(?:n|\u00f1)a|clave|mot de passe|mdp|senha|parola|has(?:l|\u0142)o|wachtwoord|(?:s|\u015f)ifre|l(?:o|\u00f6)senord|\u043f\u0430\u0440\u043e\u043b\u044c|" +
            @"pasword|paswword|passwrd|passwod|passord|pssword|pasowrd|passowrd|passworf|passwprd)|\u5bc6\u7801|\u5bc6\u78bc|\u53e3\u4ee4|\u30d1\u30b9\u30ef\u30fc\u30c9|\ube44\ubc00\ubc88\ud638)" +
            @"\s{0,3}(?:(?:is|ist|es|est|\u00e9|jest|=|:|\uff1a|->|\u662f|\u306f|\u3067\u3059|\ub294|\uc740)\s{0,3})?[""'`]?(?<v>[^\s""'`\u0001\u3000-\u303f\uff01-\uff0f]{5,64})", true);

        private static readonly Regex PrivateKeyEnd = Rx(@"-{2,5}END[ A-Z0-9_\-]{0,100}PRIVATE KEY"), PuttyKeyEnd = Rx("Private-MAC:");

        /// <summary>Cuts out private keys as a whole, also over many lines; without an end mark up to the end of the text.</summary>
        private static string WithoutKeys(string text)
        {
            if (text.IndexOf("PRIVATE KEY", StringComparison.Ordinal) < 0 && text.IndexOf("PuTTY-User-Key-File-", StringComparison.Ordinal) < 0) return text;
            var clean = new StringBuilder(text.Length);
            int from = 0;
            for (Match m = PrivateKeyBlock.Match(text); m.Success; m = PrivateKeyBlock.Match(text, from))
            {
                Match last = (m.Value[0] == '-' ? PrivateKeyEnd : PuttyKeyEnd).Match(text, m.Index + m.Length);
                int end = last.Success ? text.IndexOf('\n', last.Index) : -1;
                if (end < 0) end = text.Length;
                clean.Append(text, from, m.Index - from).Append("[removed: key]");
                from = end;
            }
            return clean.Append(text, from, text.Length - from).ToString();
        }

        /// <summary>Code blocks go: the project's files hold the code, and settings with passwords stand in them.</summary>
        private static string WithoutBlocks(string text)
        {
            const string fence = "```";
            var clean = new StringBuilder(text.Length);
            int from = 0;
            for (int at = text.IndexOf(fence, StringComparison.Ordinal); at >= 0; at = from < text.Length ? text.IndexOf(fence, from, StringComparison.Ordinal) : -1)
            {
                int end = text.IndexOf(fence, at + fence.Length, StringComparison.Ordinal);
                clean.Append(text, from, at - from).Append(CodeLeftOut);
                from = end < 0 ? text.Length : end + fence.Length;
            }
            return clean.Append(text, from, text.Length - from).ToString();
        }

        /// <summary>
        /// The start and the end of a very long text: under a long log stands the question. Each is cleaned together with what lies beyond the cut and
        /// shortened only then, because a cut before that could part a value from its label.
        /// </summary>
        private static string StartAndEnd(string text)
        {
            text = text.TrimEnd();
            if (text.Length <= MaxLength) return Run(text, true).Text;
            bool settings = SettingsLines(text, true).Count >= 3;   // they are known by their number, and a part can't show that
            string start = Run(text.Substring(0, MaxLength), true, settings).Text, end = Run(text.Substring(text.Length - EndKept - Reach), true, settings).Text;
            int most = Math.Max(0, Math.Min(MaxLength, start.Length) - Reach), least = Math.Min(end.Length, Math.Max(Reach, end.Length - EndKept));
            int to = start.LastIndexOf('\n', most), from = end.IndexOf('\n', least);
            if (to < 0) to = start.LastIndexOf(' ', most);   // one very long line
            if (from < 0) from = end.IndexOf(' ', least);
            start = start.Substring(0, to + 1);
            return start + (start.EndsWith(" ", StringComparison.Ordinal) ? "\n" : "") + (from < 0 ? RestLeftOut : MiddleLeftOut + "\n" + end.Substring(from + 1));
        }

        /// <summary>A line that is too long itself goes as a whole.</summary>
        private static string WithoutLongLines(string text)
        {
            if (text.Length <= MaxLength) return text;
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++) if (lines[i].Length > MaxLength) lines[i] = LineLeftOut;
            return string.Join("\n", lines);
        }

        /// <summary>A message of one word with a digit in it, as people answer when they are asked for a key. A link or a file's name is none.</summary>
        private static bool MayBeAPassword(string word)
        {
            if (word.Length < 4 || word.Length > 200 || Digits(word) == 0 || IsPath(word) || word.IndexOf("://", StringComparison.Ordinal) > 0) return false;
            // Japanese, Chinese and Thai write whole sentences without a space.
            foreach (char c in word) if (char.IsWhiteSpace(c) || c == '[' || (((c >= '\u0e00' && c < '\u1000') || c >= '\u2e80') && char.IsLetter(c))) return false;
            int dot = word.LastIndexOf('.');
            return dot < 1 || !FileEndings.Contains(word.Substring(dot + 1));
        }

        /// <summary>What <see cref="Scrub"/> does not look for: values in a credentials file, long codes without a word about them, foreign password words.</summary>
        private static void FindInWords(string text, List<Cut> found)
        {
            if (text.IndexOf('"') >= 0)
                for (Match m = CredentialsValue.Match(text); m.Success; m = m.NextMatch())
                    if (!IsPlaceholder(m.Groups["s"].Value)) found.Add(Removed(m.Groups["s"].Index, m.Groups["s"].Length, "secret", "key"));

            for (int i = 0; i < text.Length; i++)
            {
                if (!IsChunkChar(text[i])) continue;
                int s = i;
                while (i < text.Length && IsChunkChar(text[i])) i++;
                int e = i;
                while (e > s && (text[e - 1] == '.' || text[e - 1] == '/')) e--;
                if (e - s < 20) continue;
                // A path and a web address: each part between slashes on its own.
                bool parts = (s > 0 && text[s - 1] == ':' && text[s] == '/') || IsPath(text.Substring(s, e - s));
                for (int a = s; a < e;)
                {
                    int b = parts ? text.IndexOf('/', a, e - a) : e;
                    if (b < 0) b = e;
                    if (b - a >= 20 && IsLongCode(text.Substring(a, b - a)) && !NamesAHash(WordBefore(text, a))) found.Add(Removed(a, b - a, "secret", "key"));
                    a = b + 1;
                }
            }

            for (Match m = ForeignPassword.Match(text); m.Success; m = m.NextMatch())
            {
                Group v = m.Groups["v"];
                string value = v.Value.TrimEnd('.', ',', ';', ')', ']');
                if (value.Length < 5 || IsPlain(value) || IsPlaceholder(value) || IsPath(value)) continue;
                found.Add(Removed(v.Index, value.Length, "password", "password"));
            }
        }

        /// <summary>Letters and digits in turns, as a program writes keys. Names with numbers ("Level01Room02") read as words and stay.</summary>
        private static bool IsLongCode(string v)
        {
            if (Digits(v) < 4) return false;
            int turns = 0;
            for (int i = 1; i < v.Length; i++)
                if (IsAsciiLetterOrDigit(v[i]) && IsAsciiLetterOrDigit(v[i - 1]) && char.IsDigit(v[i]) != char.IsDigit(v[i - 1])) turns++;
            return turns >= 4 && MachineMade(v.TrimEnd('='));
        }

        /// <summary>newGUID = "5d41...", .../commit/5d41..., .../blob/5d41...: the id of an asset or of a version.</summary>
        private static bool NamesAHash(string word) =>
            IsHashWord(word) || word == "blob" || word == "tree" || word.EndsWith("guid", StringComparison.Ordinal) || word.EndsWith("hash", StringComparison.Ordinal);

        /// <summary>The word that stands before a place on the same line: "guid" in "guid: 5d41...".</summary>
        private static string WordBefore(string text, int at)
        {
            int end = at;
            while (end > 0 && text[end - 1] != '\n' && !IsAsciiLetterOrDigit(text[end - 1])) end--;
            int start = end;
            while (start > 0 && IsAsciiLetterOrDigit(text[start - 1])) start--;
            return text.Substring(start, end - start).ToLowerInvariant();
        }

        // ---- known formats ----------------------------------------------------------------------------------------------

        private static void FindFormats(string text, List<Cut> found)
        {
            if (text.IndexOf('@') >= 0) FindUrlPasswords(text, found);
            bool sas = text.IndexOf("sig=", StringComparison.Ordinal) >= 0 && SasVersion.IsMatch(text);
            foreach (Format f in Formats)
            {
                if (f.Rule == "azure-sas" && !sas) continue;
                bool marked = false;
                foreach (string marker in f.Markers)
                    if (text.IndexOf(marker, f.Regex.Options.HasFlag(RegexOptions.IgnoreCase) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) >= 0) { marked = true; break; }
                if (!marked) continue;
                for (Match m = f.Regex.Match(text); m.Success; m = m.NextMatch())
                {
                    if (f.Check != null && !f.Check(m)) continue;
                    // The shape of a licence key is also the shape of an asset code: it needs a word that says what it is.
                    if (f.Rule == "license-key" && !LineHas(text, m.Index, LicenceWords)) continue;
                    Group s = m.Groups["s"];
                    found.Add(s.Success ? Removed(s.Index, s.Length, f.Rule, f.Kind) : Removed(m.Index, m.Length, f.Rule, f.Kind));
                }
            }
        }

        /// <summary>True when the line around <paramref name="at"/> holds one of the words (in any letter case, also inside a name).</summary>
        private static bool LineHas(string text, int at, IEnumerable<string> words)
        {
            string line = Around(text, at, 0);
            foreach (string word in words)
                if (line.IndexOf(word, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>The line around a place, in lower case. At most 160 characters to each side, so a very long line costs no more.</summary>
        private static string Around(string text, int at, int length)
        {
            int from = Math.Max(0, at - 160), to = Math.Min(text.Length, at + length + 160);
            int before = text.LastIndexOf('\n', at, at - from + 1), after = text.IndexOf('\n', at, to - at);
            int start = before < 0 ? from : before + 1;
            return text.Substring(start, (after < 0 ? to : after) - start).ToLowerInvariant();
        }

        private static int Digits(string s)
        {
            int n = 0;
            foreach (char c in s) if (c >= '0' && c <= '9') n++;
            return n;
        }

        /// <summary>The first part of a Discord bot token is the bot's numeric id in base64. Names like A.B.C are not.</summary>
        private static bool IsDiscordToken(string value)
        {
            string decoded = FromBase64(value.Substring(0, value.IndexOf('.')).Replace('-', '+').Replace('_', '/'));
            if (decoded == null || decoded.Length < 17 || decoded.Length > 20) return false;
            foreach (char c in decoded) if (c < '0' || c > '9') return false;
            return true;
        }

        private static string FromBase64(string s)
        {
            try
            {
                s = s.TrimEnd('=');
                while (s.Length % 4 != 0) s += "=";
                byte[] bytes = Convert.FromBase64String(s);
                var text = new char[bytes.Length];
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (bytes[i] < 32 || bytes[i] > 126) return null;
                    text[i] = (char)bytes[i];
                }
                return new string(text);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>"Bearer abc123..." and "Basic dXNlcjpwYXNz" are headers; "a basic ScriptableObjectArchitecture" is a sentence.</summary>
        private static bool IsAuthValue(Match m)
        {
            string value = m.Groups["s"].Value;
            if (string.Equals(m.Groups["w"].Value, "basic", StringComparison.OrdinalIgnoreCase))
            {
                string decoded = FromBase64(value);
                return decoded != null && decoded.IndexOf(':') > 0;
            }
            return MachineMade(value.TrimEnd('='));
        }

        /// <summary>
        /// Passwords in web addresses: scheme://user:Kq9/m?Zp7@host. The user part runs to the first colon and may be an e-mail
        /// address or empty; the password runs to the last "@" before a host, whatever it holds. When the path holds an "@"
        /// too, more than the password is cut. Written by hand and not as a regex, so that thousands of address starts in one
        /// run cost next to nothing.
        /// </summary>
        private static void FindUrlPasswords(string text, List<Cut> found)
        {
            const string ends = "'\"<>";
            for (int i = 0; i < text.Length;)
            {
                int start = i, last = -1;
                for (; i < text.Length && !char.IsWhiteSpace(text[i]) && ends.IndexOf(text[i]) < 0; i++)
                    if (text[i] == '@' && i + 1 < text.Length && (IsAsciiLetterOrDigit(text[i + 1]) || "[_${%".IndexOf(text[i + 1]) >= 0)) last = i;
                i++;
                if (last < 0) continue;
                for (int at = text.IndexOf("://", start, last - start, StringComparison.Ordinal); at >= 0; at = text.IndexOf("://", at + 1, last - at - 1, StringComparison.Ordinal))
                {
                    if (at == start || !IsAsciiLetterOrDigit(text[at - 1])) continue;
                    int colon = at + 3;
                    while (colon < last && colon - at <= 67 && text[colon] != '/' && text[colon] != ':') colon++;
                    if (colon >= last - 1 || text[colon] != ':') continue;
                    if (IsPort(text, at + 3, colon, last)) continue;
                    // ssh://git@host:org/repo@tag: git's own way to write a repository.
                    if (string.CompareOrdinal(text, at + 3, "git@", 0, 4) == 0 && text.IndexOf('/', colon, last - colon) >= 0) continue;
                    // A stand-in is judged as a whole: "password/Kq9" is none.
                    if (IsPlaceholder(text.Substring(colon + 1, last - colon - 1))) continue;
                    found.Add(Removed(colon + 1, last - colon - 1, "url-password", "password"));
                    break;
                }
            }
        }

        /// <summary>
        /// True when a port and not a password stands after the colon of an address, and the "@" belongs to what follows it:
        /// http://localhost:3000/@me, http://localhost:PORT/@me, http://localhost:4873/react@18.2.0, http://localhost:3000?mail=a@b.example.
        /// </summary>
        private static bool IsPort(string text, int user, int colon, int last)
        {
            int end = colon + 1;
            while (end < last && end - colon <= 32 && "/?#".IndexOf(text[end]) < 0) end++;
            if (end >= last || end == colon + 1 || "/?#".IndexOf(text[end]) < 0) return false;
            string port = text.Substring(colon + 1, end - colon - 1);
            bool number = port.Length <= 5 && Digits(port) == port.Length, pathSign = text[last - 1] == '/';
            if (!number)
            {
                List<string> parts = Components(port.Trim('$', '{', '}', '%'));
                return pathSign && parts.Count > 0 && parts[parts.Count - 1] == "port";
            }
            // "bot:12345/x9@host" and "first.last:12345/x9@host" are logins. A package with its version on a server is none.
            string host = text.Substring(user, colon - user);
            return text[end] != '/' || pathSign || host == "localhost" || (host.IndexOf('@') < 0 && host.IndexOf('.') > 0 && char.IsDigit(text[last + 1]));
        }

        /// <summary>A secret's name and its value as two fields: {"name":"DB_PASSWORD","value":"X"}, or two lines of a YAML file.</summary>
        private static void FindNameThenValue(string text, List<Cut> found)
        {
            if (text.IndexOf("value", StringComparison.OrdinalIgnoreCase) < 0) return;
            for (Match m = NameThenValue.Match(text); m.Success; m = m.NextMatch())
            {
                Name name = Classify(m.Groups["n"].Value, true);
                if (name.Kind == Kind.None) continue;
                Group v = m.Groups["v"].Success ? m.Groups["v"] : m.Groups["u"];
                int start = v.Index, end = v.Index + v.Length;
                while (end > start && text[end - 1] == '\\') end--;
                Judge(text, new List<Tok> { new Tok { Start = start, End = end } }, -1, 0, start, end, m.Groups["v"].Success, name, Mode.Assigned, true, true, found);
            }
        }

        // ---- secret words and what follows them -------------------------------------------------------------------------

        private struct Tok
        {
            public int Start, End;
        }

        private enum Kind { None, Pin, Password, Token }

        /// <summary>How a value was reached: right after the word, after "to", after "is", or after "=" or ":".</summary>
        private enum Mode { Direct, To, Copula, Assigned }

        private sealed class Name
        {
            public Kind Kind;
            public string Word = "";
            /// <summary>"pass" on its own: a verb far more often than a password.</summary>
            public bool BarePass;
            /// <summary>Written as PIN, in capitals.</summary>
            public bool Caps;
        }

        private static readonly Name NoName = new Name();

        /// <param name="words">In a chat an empty line stands between "Passwords:" and its list: there only lines with words count.</param>
        private static void FindInLines(string text, List<Cut> found, bool words)
        {
            var lines = new List<List<Tok>>();
            int i = 0;
            while (i <= text.Length)
            {
                int end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                var toks = new List<Tok>();
                int p = i;
                while (p < end)
                {
                    while (p < end && char.IsWhiteSpace(text[p])) p++;
                    int s = p;
                    while (p < end && !char.IsWhiteSpace(text[p])) p++;
                    if (p > s) toks.Add(new Tok { Start = s, End = p });
                }
                if (toks.Count > 0 || !words) lines.Add(toks);
                i = end + 1;
            }
            for (int li = 0; li < lines.Count; li++)
                if (lines[li].Count > 0) ScanLine(text, lines, li, found);

            // "Passwords:" on a line of its own, then a list of "- wifi: hunter2". The value of each item is a password.
            for (int li = 0; li + 1 < lines.Count; li++)
            {
                List<Tok> head = lines[li];
                if (head.Count == 0 || head.Count > 3) continue;
                Tok last = head[head.Count - 1];
                if (text[last.End - 1] != ':' && !(last.End - last.Start > 3 && text[last.End - 3] == ':')) continue;   // "Passwords:" or "**Passwords:**"
                Name label = Classify(Bare(text, last.Start, last.End), true);
                if (label.Kind != Kind.Password || label.BarePass) continue;
                int l = li + 1;
                for (; l < lines.Count; l++)
                {
                    List<Tok> item = lines[l];
                    int first = item.Count > 0 && IsBullet(text, item[0]) ? 1 : 0;
                    if (item.Count != first + 2) break;
                    char mark = text[item[first].End - 1];
                    if (mark != ':' && mark != '=') break;
                    Tok value = item[first + 1];
                    if (!IsHidden(text, value)) Judge(text, item, -1, first + 1, value.Start, ValueEnd(text, value.Start, value.End), false, label, Mode.Assigned, false, false, found);
                }
                // The list has been read. An item that looks like a label too ("a: pw:") would only read the same lines again.
                li = l - 1;
            }
        }

        private static void ScanLine(string text, List<List<Tok>> lines, int li, List<Cut> found)
        {
            List<Tok> toks = lines[li];
            bool secretWord = false, loginLine = false, credentialLine = false;
            foreach (Tok t in toks)
            {
                string w = Word(text, t);
                if (w == "user" || w == "login" || w == "username") loginLine = true;
                if (CredentialWords.Contains(w)) credentialLine = true;
                // "user=admin;pass=x": the login name stands inside the token.
                int after = t.Start;
                for (int op = OperatorIn(text, t, t.Start + 1); op >= 0 && !loginLine; op = OperatorIn(text, t, op + 1))
                {
                    if (LoginNames.Contains(NameBefore(text, after, op).ToLowerInvariant())) loginLine = true;
                    after = op + 1;
                }
            }

            for (int n = 0; n < toks.Count; n++)
            {
                Tok t = toks[n];
                if (IsHidden(text, t)) continue;

                // "name=value", "name:value", "?key=value" and several of them inside one token.
                bool pair = false;
                int from = t.Start;
                for (int op = OperatorIn(text, t, from + 1); op >= 0; op = OperatorIn(text, t, Math.Max(op, from - 1) + 1))
                {
                    Name name = Classify(NameBefore(text, from, op), true);
                    if (name.Kind == Kind.None) continue;
                    pair = true;
                    int valueStart = op + 1;
                    while (valueStart < t.End && "=>:".IndexOf(text[valueStart]) >= 0) valueStart++;
                    int rest = valueStart;
                    while (rest < t.End && (text[rest] == '*' || text[rest] == '`' || text[rest] == '_')) rest++;
                    if (rest >= t.End)
                    {
                        // "password:" or "**Password:**": the value stands in a later token.
                        secretWord |= ValueAfter(text, lines, li, n, name, true, loginLine, credentialLine, found);
                        break;
                    }
                    secretWord |= name.Kind != Kind.Pin;
                    from = ValueInside(text, toks, n, valueStart, name, loginLine, credentialLine, found);
                }
                if (pair) continue;

                // <password>hunter2</password>: the value runs to the closing tag on this line.
                // One token can hold several: <user>sa</user><password>hunter2</password>.
                bool tagged = false;
                int lineEnd = toks[toks.Count - 1].End;
                for (int p = text.IndexOf('<', t.Start, t.End - t.Start); p >= 0 && p < t.End;)
                {
                    int tagEnd = text.IndexOf('>', p, t.End - p);
                    if (tagEnd < 0 || tagEnd + 1 >= t.End) break;
                    int open = text.LastIndexOf('<', tagEnd, tagEnd - p + 1);
                    p = tagEnd + 1;
                    if (open < 0 || !char.IsLetter(text[open + 1])) continue;
                    Name tag = Classify(text.Substring(open + 1, tagEnd - open - 1), true);
                    if (tag.Kind == Kind.None) continue;
                    int close = text.IndexOf("</", tagEnd + 1, lineEnd - tagEnd - 1, StringComparison.Ordinal);
                    if (close < 0) break;
                    if (close == tagEnd + 1) continue;
                    secretWord |= tag.Kind != Kind.Pin;
                    tagged = true;
                    Judge(text, toks, n, n, tagEnd + 1, close, true, tag, Mode.Assigned, loginLine, credentialLine, found);
                    p = close;
                }
                if (tagged) continue;

                int at = text.IndexOf('@', t.Start, t.End - t.Start);
                if (at > t.Start) MailThenPassword(text, toks, n, at, found);
                string word = Word(text, t);
                if (PairWords.Contains(word)) LoginPair(text, toks, n, found);
                if (IsCodeWord(text, toks, n)) { BackupCodes(text, lines, li, n + 1, found); secretWord = true; continue; }

                // The token as a word in a sentence: "the keystore password is X", "-storepass X".
                int ws = t.Start, we = t.End;
                while (ws < we && !IsNameChar(text[ws])) ws++;
                while (we > ws && !IsNameChar(text[we - 1])) we--;
                bool clean = we > ws;
                for (int k = ws; k < we; k++) if (!IsNameChar(text[k])) clean = false;
                if (!clean) continue;
                Name said = Classify(text.Substring(ws, we - ws), false);
                if (said.Kind == Kind.None) continue;
                secretWord |= said.Kind != Kind.Pin;
                // A sentence that ends at the word names no value: "Never share the password. Players ..."
                if (EndsClause(text, t)) continue;
                bool flag = text[t.Start] == '-' && t.End - t.Start > 2;
                secretWord |= ValueAfter(text, lines, li, n, said, flag, loginLine, credentialLine, found);
            }

            if (!secretWord) return;
            // A random-looking string anywhere in a line that talks about a secret.
            for (int n = 0; n < toks.Count; n++)
            {
                Tok t = toks[n];
                int i = t.Start;
                while (i < t.End)
                {
                    while (i < t.End && !IsChunkChar(text[i])) i++;
                    int s = i;
                    while (i < t.End && IsChunkChar(text[i])) i++;
                    int e = i;
                    // Base64 may end in "=": that is part of the value, not the "=" of an assignment.
                    int padded = e;
                    while (padded < t.End && padded - e < 2 && text[padded] == '=') padded++;
                    if (padded < t.End && IsChunkChar(text[padded])) padded = e;
                    while (e > s && text[e - 1] == '.') { e--; padded = e; }
                    if (e - s < 16) continue;
                    if (AfterHashWord(text, toks, n, s, e)) continue;
                    if (s > t.Start && text[s - 1] == ':' && text[s] == '/')
                    {
                        // A web address: each part between slashes on its own.
                        for (int a = s; a < e;)
                        {
                            int b = text.IndexOf('/', a, e - a);
                            if (b < 0) b = e;
                            if (b - a >= 16 && MachineMade(text.Substring(a, b - a))) found.Add(Removed(a, b - a, "secret", "key"));
                            a = b + 1;
                        }
                        continue;
                    }
                    if (MachineMade(text.Substring(s, e - s))) found.Add(Removed(s, padded - s, "secret", "key"));
                }
            }
        }

        /// <summary>The name that stands before the "=" or ":" at <paramref name="op"/>, without the marks between them.</summary>
        private static string NameBefore(string text, int from, int op)
        {
            int end = op;
            while (end > from && (IsWrap(text[end - 1]) || text[end - 1] == '\\')) end--;
            int start = end;
            while (start > from && IsNameChar(text[start - 1])) start--;
            return text.Substring(start, end - start);
        }

        /// <summary>
        /// A value that starts inside the token of its name: password=X, "storePassword":"X". Returns where to read on. The
        /// value of a name like "auth" that was kept may hold pairs of its own, so it is read again: {"auth":{"password":"X"}}.
        /// </summary>
        private static int ValueInside(string text, List<Tok> toks, int n, int start, Name name, bool loginLine, bool credentialLine, List<Cut> found)
        {
            Tok t = toks[n];
            int lineEnd = toks[toks.Count - 1].End, end = t.End, resume;
            bool isObject = text[start] == '{' || text[start] == '[';
            if (isObject && name.Kind != Kind.Password) return start + 1;
            int quote = OpeningQuote(text, start, t.End);
            bool quoted = quote >= 0;
            int objectEnd = isObject ? ObjectEnd(text, start, lineEnd) : -1;
            if (objectEnd >= 0 && IsSchema(text, start, objectEnd)) return start + 1;
            if (quoted)
            {
                int close = QuoteEnd(text, quote, lineEnd, quote - start);
                start = quote + 1;
                end = close >= 0 ? close : ValueEnd(text, start, t.End);
                resume = close >= 0 ? Math.Min(close + 1, t.End) : t.End;
            }
            else if (objectEnd >= 0)
            {
                end = objectEnd;
                resume = Math.Min(end, t.End);
            }
            else
            {
                // The next pair in the same token ends this value: a=1;b=2, ?a=1&b=2. Elsewhere ";" "," and "&" belong to it.
                for (int i = start; i < t.End; i++)
                    if (";,&".IndexOf(text[i]) >= 0 && StartsPair(text, i + 1, t.End)) { end = i; break; }
                resume = end;
                bool whole = end == t.End;
                end = ValueEnd(text, start, end);
                if (whole) end = Extend(text, toks, n, start, end, name, true, true);
            }
            bool cut = Judge(text, toks, n, n, start, end, quoted, name, Mode.Assigned, loginLine, credentialLine, found);
            return cut || name.Kind == Kind.Password ? resume : start;
        }

        /// <summary>The quote a value starts with, or -1. Backslashes may stand before it: \"X\" is JSON inside a string.</summary>
        private static int OpeningQuote(string text, int start, int end)
        {
            int i = start;
            while (i < end && text[i] == '\\') i++;
            return i < end && IsQuote(text[i]) ? i : -1;
        }

        /// <summary>
        /// Where the value ends whose opening quote stands at <paramref name="open"/> with that many backslashes before it, or
        /// -1. The closing quote has as many. One with more belongs to the value: hun\"ter2, or hun\\\"ter2 inside \"...\".
        /// </summary>
        private static int QuoteEnd(string text, int open, int lineEnd, int slashes)
        {
            int run = 0;
            for (int i = open + 1; i < lineEnd; i++)
            {
                if (text[i] == '\\') { run++; continue; }
                // Each level of escaping writes one backslash of the value as 2, 4, 8 of them; the rest belongs to the quote.
                if (text[i] == text[open] && (run <= slashes || run % (2 * (slashes + 1)) == slashes)) return i - Math.Min(run, slashes);
                run = 0;
            }
            // "C:\" ends in a backslash that is no escape.
            return slashes > 0 ? -1 : text.IndexOf(text[open], open + 1, lineEnd - open - 1);
        }

        /// <summary>True for an object that describes data: {"type": "string", "minLength": 8}. It holds no other field.</summary>
        private static bool IsSchema(string text, int start, int end)
        {
            string v = text.Substring(start, end - start);
            if (v[0] != '{' || v.IndexOf('\\') >= 0 || !SchemaType.IsMatch(v)) return false;
            int keys = 0, colons = 0;
            foreach (char c in v) if (c == ':') colons++;
            for (Match m = SchemaKey.Match(v); m.Success; m = m.NextMatch(), keys++)
                if (!SchemaKeys.Contains(m.Groups["k"].Value)) return false;
            return keys == colons;
        }

        /// <summary>Where the object or list that starts at <paramref name="open"/> ends (after its bracket), or -1 when it is none.</summary>
        private static int ObjectEnd(string text, int open, int lineEnd)
        {
            int limit = Math.Min(lineEnd, open + 2000), depth = 0;
            for (int i = open; i < limit; i++)
            {
                char c = text[i];
                if (c == '"')
                {
                    int slashes = 0;
                    while (i - slashes > open && text[i - slashes - 1] == '\\') slashes++;
                    int close = QuoteEnd(text, i, limit, slashes);
                    if (close < 0) return -1;
                    i = text.IndexOf('"', close);
                }
                else if (c == '{' || c == '[') depth++;
                else if ((c == '}' || c == ']') && --depth == 0)
                    return i + 1 >= lineEnd || char.IsWhiteSpace(text[i + 1]) || ",;}])\"'\\".IndexOf(text[i + 1]) >= 0 ? i + 1 : -1;
            }
            return -1;
        }

        /// <summary>
        /// Finds the value that belongs to a secret word in the tokens after it, and cuts it when it is one. Returns true
        /// when the word was used as the name of a secret, so the line counts as one that talks about a secret.
        /// </summary>
        private static bool ValueAfter(string text, List<List<Tok>> lines, int li, int n, Name name, bool assigned, bool loginLine, bool credentialLine, List<Cut> found)
        {
            List<Tok> toks = lines[li];
            bool counts = name.Kind != Kind.Pin;
            int next = n + 1;
            bool copula = false, to = false;
            // "PIN code 4821", "pin number: 4821".
            while (name.Kind == Kind.Pin && next < toks.Count && PinNouns.Contains(Word(text, toks[next])))
            {
                if (text[toks[next].End - 1] == ':') assigned = true;
                next++;
            }
            for (int skipped = 0; next < toks.Count && skipped < 4; skipped++, next++)
            {
                string raw = text.Substring(toks[next].Start, toks[next].End - toks[next].Start);
                string low = raw.TrimEnd(':', '=').ToLowerInvariant();
                if (raw == "|") continue;   // the border of a table cell says nothing: "| password | hunter2 |"
                if (Operators.Contains(raw)) assigned = true;
                else if (Copulas.Contains(low)) { copula = true; assigned |= low.Length < raw.Length; }
                else if (!copula || !Adverbs.Contains(low)) break;
            }
            if (!assigned && !copula && next < toks.Count && LeadIns.Contains(Word(text, toks[next])) && !EndsClause(text, toks[next]))
            {
                // "the password for the build box is X", "the password we use is X", "the password should be X".
                int value = -1;
                for (int a = next; a < toks.Count && a <= next + 7 && value < 0; a++)
                {
                    string raw = text.Substring(toks[a].Start, toks[a].End - toks[a].Start);
                    string low = raw.TrimEnd(':', '=').ToLowerInvariant();
                    if (Operators.Contains(raw) || (a > next && raw.Length > 1 && raw[raw.Length - 1] == ':')) { assigned = true; value = a + 1; }
                    else if (Copulas.Contains(low) || low == "be") { copula = true; value = a + 1; }
                    else if (EndsClause(text, toks[a])) break;
                }
                if (value >= 0)
                {
                    next = value;
                    while (copula && next < toks.Count && Adverbs.Contains(Word(text, toks[next]))) next++;
                }
                else if (Word(text, toks[next]) == "to") { next++; to = true; }   // "set keystorePass to X"
                else return counts;
            }
            if (next >= toks.Count)
            {
                // A label that ends its line: the value may stand alone on the next line.
                if (!assigned || li + 1 >= lines.Count) return counts;
                List<Tok> below = lines[li + 1];
                int first = below.Count > 1 && IsBullet(text, below[0]) ? 1 : 0;
                if (below.Count != first + 1) return counts;
                toks = below;
                next = first;
            }
            Tok v = toks[next];
            if (IsHidden(text, v)) return counts;

            int start = v.Start, end, lineEnd = toks[toks.Count - 1].End;
            int quote = OpeningQuote(text, start, v.End);
            bool quoted = quote >= 0;
            if (quoted)
            {
                int close = QuoteEnd(text, quote, lineEnd, quote - start);
                start = quote + 1;
                end = close >= 0 ? close : ValueEnd(text, start, v.End);
            }
            else if (assigned && name.Kind == Kind.Password && (text[start] == '{' || text[start] == '[') && (end = ObjectEnd(text, start, lineEnd)) >= 0)
            {
                if (IsSchema(text, start, end)) return counts;
            }
            else end = Extend(text, toks, next, start, ValueEnd(text, start, v.End), name, assigned, assigned || copula);
            Mode mode = assigned ? Mode.Assigned : copula ? Mode.Copula : to ? Mode.To : Mode.Direct;
            bool cut = Judge(text, toks, toks == lines[li] ? n : -1, next, start, end, quoted, name, mode, loginLine, credentialLine, found);
            return counts || cut;
        }

        /// <summary>
        /// A value of several words: a passphrase, an app password in four groups, a password of plain words.
        /// <paramref name="told"/> says that "=", ":" or "is" stands before the value.
        /// </summary>
        private static int Extend(string text, List<Tok> toks, int valueTok, int start, int end, Name name, bool assigned, bool told)
        {
            if (name.Kind != Kind.Password) return end;
            int lineEnd = toks[toks.Count - 1].End;
            if (name.Word == "passphrase" && assigned) return PhraseEnd(text, start, lineEnd);
            if (IsFourLetters(text, start, end)) return AppPasswordEnd(text, toks, valueTok, end);
            if (!told || end != ValueEnd(text, start, toks[valueTok].End)) return end;
            // "password: correct horse battery staple": three or more plain words that end the line and do not read as a
            // sentence. No small word like "the" or "in" among them, and after the first no word like "required".
            int count = 0, last = end;
            for (int k = valueTok; k < toks.Count; k++)
            {
                int s = k == valueTok ? start : toks[k].Start, e = ValueEnd(text, s, toks[k].End);
                if (e - s < 2 || e - s > 12) return end;
                for (int i = s; i < e; i++) if (text[i] < 'a' || text[i] > 'z') return end;
                string word = text.Substring(s, e - s);
                if (StopWords.Contains(word) || (count > 0 && NotSecret.Contains(word))) return end;
                // "is hashed using salt", "is hidden behind asterisks": the first word says how the password is treated.
                if (count == 0 && !assigned && (StateWords.Contains(word) || (word.EndsWith("ed", StringComparison.Ordinal) && NotSecret.Contains(word)))) return end;
                count++;
                last = e;
            }
            return count >= 3 ? last : end;
        }

        /// <summary>Decides whether what stands at a value's place is a secret, and cuts it. Returns true when it was cut.</summary>
        private static bool Judge(string text, List<Tok> toks, int n, int valueTok, int start, int end, bool quoted, Name name, Mode mode, bool loginLine, bool credentialLine, List<Cut> found)
        {
            if (end <= start) return false;
            int lineEnd = toks[toks.Count - 1].End;
            string value = text.Substring(start, end - start);
            if (value.IndexOf(Hidden) >= 0) return false;

            if (name.Kind == Kind.Pin)
            {
                if (value.Length < 4 || value.Length > 8 || Digits(value) != value.Length) return false;
                // "Pin 6000 LTS" pins a version. A PIN is written in capitals, or has "is", ":" or a word like "card" beside it.
                bool near = name.Caps || mode == Mode.Assigned || mode == Mode.Copula;
                for (int k = Math.Max(0, n - 3); !near && n >= 0 && k < n; k++) near = PinContext.Contains(Word(text, toks[k]));
                if (!near || (valueTok + 1 < toks.Count && Word(text, toks[valueTok + 1]) == "lts")) return false;
                found.Add(Removed(start, value.Length, "pin", "password"));
                return true;
            }

            if (name.Kind == Kind.Token)
            {
                // Only a value that a program made: a name, a word or a number after "token" or "key" stays.
                int s = start, e = end;
                while (s < e && !IsChunkChar(text[s])) s++;
                while (e > s && !IsChunkChar(text[e - 1]) && text[e - 1] != '=') e--;
                while (e > s && text[e - 1] == '.') e--;
                if (e <= s || !MachineMade(text.Substring(s, e - s).TrimEnd('='))) return false;
                bool key = name.Word.EndsWith("key", StringComparison.Ordinal);
                found.Add(Removed(s, e - s, key ? "api-key" : name.Word.EndsWith("token", StringComparison.Ordinal) ? "token" : "secret", key ? "key" : "token"));
                return true;
            }

            // A password word: any value, unless it clearly is not one.
            if (IsPlaceholder(text, start, end, lineEnd)) return false;
            if (!quoted)
            {
                // Markdown around the value: **hunter2** and `hunter2`.
                int trimmed = end;
                while (trimmed > start + 1 && (text[trimmed - 1] == '`' || (text[trimmed - 1] == '*' && text[trimmed - 2] == '*'))) trimmed--;
                if (trimmed < end && text[trimmed - 1] == '*') trimmed--;
                if (trimmed < end) { end = trimmed; while (start < end - 1 && (text[start] == '*' || text[start] == '`')) start++; }
                value = text.Substring(start, end - start);
                string low = value.ToLowerInvariant();
                if (NotSecret.Contains(low) || IsIndirect(text, start, end, lineEnd)) return false;
                if (mode == Mode.Assigned && NamesAPassword(value)) return false;
                // "the password is saved", "is missing", "is clearly": a state, not a value.
                if (mode != Mode.Assigned && value.Length >= 5 && IsLowerLetters(value) && (low.EndsWith("ed", StringComparison.Ordinal) || low.EndsWith("ing", StringComparison.Ordinal) || low.EndsWith("ly", StringComparison.Ordinal))) return false;
            }
            if (value.Length < 3) return false;
            bool plain = IsPlain(value);
            bool groups = IsGroups(value);
            if (name.BarePass)
            {
                // "pass" alone: only beside a login or a keystore, and a plain word only after "=" or ":".
                bool context = loginLine || (n > 0 && PassContext.Contains(Word(text, toks[n - 1])));
                if (!context || (plain && mode != Mode.Assigned)) return false;
            }
            if (mode == Mode.Direct || mode == Mode.To)
            {
                // No "is" and no "=": "Keep the password out of logs" names no value. A value has a digit or a symbol.
                if (name.Word == "pwd") return false;
                if (plain && !quoted && !groups) return false;
            }
            // An in-game password is game content: only when a game word stands right beside it and nothing speaks of a real
            // login. "the puzzle password", "the cheat code password", or "(in-game answer)" right after the value.
            if (!credentialLine && n >= 0)
            {
                int beside = n - 1;
                if (beside > 0 && GameNouns.Contains(Word(text, toks[beside])) && text[toks[beside].End - 1] != ':') beside--;
                // "puzzle: password X" - the colon ends the part about the game.
                if (beside >= 0 && GameWords.Contains(Word(text, toks[beside])) && !EndsClause(text, toks[beside]) && text[toks[beside].End - 1] != ':') return false;
                if (IsGameNote(text, toks, valueTok + 1)) return false;
            }

            found.Add(Removed(start, end - start, "password", "password"));
            // "passwords: X and Y": one more value after "and", when it is no plain word.
            if (!quoted && valueTok + 2 < toks.Count && end >= ValueEnd(text, start, toks[valueTok].End))
            {
                string link = Word(text, toks[valueTok + 1]);
                Tok more = toks[valueTok + 2];
                int moreEnd = ValueEnd(text, more.Start, more.End);
                if ((link == "and" || link == "or") && moreEnd - more.Start >= 6 && !IsHidden(text, more) && !IsPlain(text.Substring(more.Start, moreEnd - more.Start))
                    && !IsPlaceholder(text, more.Start, moreEnd, lineEnd) && !IsIndirect(text, more.Start, moreEnd, lineEnd))
                    found.Add(Removed(more.Start, moreEnd - more.Start, "password", "password"));
            }
            return true;
        }

        /// <summary>"(in-game puzzle answer)": a bracket that starts at this token and holds nothing but words about the game.</summary>
        private static bool IsGameNote(string text, List<Tok> toks, int at)
        {
            if (at >= toks.Count || text[toks[at].Start] != '(') return false;
            bool game = false;
            for (int k = at; k < toks.Count && k < at + 8; k++)
            {
                string word = Word(text, toks[k]);
                if (!GameNotes.Contains(word) && Digits(word) != word.Length) return false;
                game |= GameWords.Contains(word);
                if (text.IndexOf(')', toks[k].Start, toks[k].End - toks[k].Start) >= 0) return game;
            }
            return false;
        }

        /// <summary>
        /// A value that is itself only the name of a password: newPassword, userPassword, @password. In code that is a
        /// variable. Letters only and written the way variables are, so SummerPassword and newPassword7 are none.
        /// </summary>
        private static bool NamesAPassword(string value)
        {
            value = value.TrimEnd(')');
            bool parameter = value.Length > 1 && value[0] == '@';
            if (parameter) value = value.Substring(1);
            foreach (char c in value) if (!IsAsciiLetter(c)) return false;
            if (value.Length == 0 || !IsLower(value[0])) return false;
            List<string> parts = Components(value);
            return (parameter || parts.Count >= 2) && PasswordWords.Contains(parts[parts.Count - 1]);
        }

        /// <summary>What a name says: storePassword and DB_PASSWORD_PROD are passwords, API_KEY_1 is a key, passIndex is nothing.</summary>
        private static Name Classify(string raw, bool assigned)
        {
            List<string> parts = Components(raw);
            while (parts.Count > 1 && Digits(parts[parts.Count - 1]) == parts[parts.Count - 1].Length) parts.RemoveAt(parts.Count - 1);
            if (parts.Count == 0) return NoName;
            string last = Singular(parts[parts.Count - 1].TrimEnd(DigitChars));
            Kind kind = WordKind(last);
            if (kind != Kind.None)
            {
                // "Unity pass: ShadowCaster" is a render pass; UNITY_PASS is the password of an account.
                if (last == "pass" && parts.Count > 1 && !PassContext.Contains(parts[parts.Count - 2]) && parts[parts.Count - 2] != "unity") return NoName;
                return new Name { Kind = kind, Word = last, BarePass = last == "pass" && parts.Count == 1, Caps = raw.IndexOf("PIN", StringComparison.Ordinal) >= 0 };
            }
            // DB_PASSWORD_PROD, STEAM_API_KEY_PARTNER: the secret word is not the last part. Only for names written with
            // "_" in capitals, or with "_" or "-" before "=" or ":"; never for passIndex or tokenBudget.
            bool env = raw.IndexOf('_') >= 0 && raw.ToUpperInvariant() == raw;
            bool snake = assigned && (raw.IndexOf('_') >= 0 || raw.IndexOf('-') > 0);
            if (!env && !snake) return NoName;
            for (int i = parts.Count - 2; i >= 0 && i >= parts.Count - 4; i--)
            {
                if (SuffixStop.Contains(parts[i + 1])) return NoName;
                string w = Singular(parts[i]);
                if (w == "pass" || w == "pin" || w == "pw" || w == "auth" || w == "authorization") continue;
                kind = WordKind(w);
                if (kind == Kind.None) continue;
                // KEY_JUMP and KEY_FIRE are key bindings.
                if (w == "key" && i == 0) return NoName;
                return new Name { Kind = kind, Word = w };
            }
            return NoName;
        }

        private static Kind WordKind(string w)
        {
            if (w == "pin") return Kind.Pin;
            if (PasswordWords.Contains(w)) return Kind.Password;
            if (TokenWords.Contains(w)) return Kind.Token;
            if (w.Length >= 5 && w.EndsWith("pwd", StringComparison.Ordinal)) return Kind.Password;
            if (w.Length <= 6) return Kind.None;
            // adminpassword, dbpasswd, accesstoken, clientsecret: written as one word.
            foreach (string end in PasswordEnds) if (w.EndsWith(end, StringComparison.Ordinal)) return Kind.Password;
            foreach (string end in TokenEnds) if (w.EndsWith(end, StringComparison.Ordinal)) return Kind.Token;
            return Kind.None;
        }

        private static string Singular(string w)
        {
            if (w.Length < 4 || w[w.Length - 1] != 's' || PasswordWords.Contains(w) || TokenWords.Contains(w)) return w;
            string one = w.Substring(0, w.Length - 1);
            return WordKind(one) != Kind.None ? one : w;
        }

        /// <summary>The position of "=" or ":" that follows a name inside one token, or -1.</summary>
        private static int OperatorIn(string text, Tok t, int from)
        {
            for (int i = Math.Max(from, t.Start + 1); i < t.End; i++)
            {
                char c = text[i];
                if (c != '=' && c != ':') continue;
                // "https://" and "C:/" are not assignments.
                if (c == ':' && i + 1 < t.End && (text[i + 1] == '/' || (text[i + 1] == '\\' && OpeningQuote(text, i + 1, t.End) < 0))) continue;
                char before = text[i - 1];
                if (IsNameChar(before) || IsWrap(before)) return i;
            }
            return -1;
        }

        /// <summary>True when a name and "=" or ":" start at <paramref name="at"/>: the start of the next pair in a token.</summary>
        private static bool StartsPair(string text, int at, int end)
        {
            int i = at;
            while (i < end && "\"'\\{".IndexOf(text[i]) >= 0) i++;
            int name = i;
            while (i < end && (IsAsciiLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '.' || text[i] == ' ')) i++;
            if (i == name) return false;
            while (i < end && (text[i] == '"' || text[i] == '\'' || text[i] == '\\')) i++;
            return i < end && (text[i] == '=' || text[i] == ':');
        }

        /// <summary>Where a value ends inside its token: without the comma or full stop of the sentence and one closing bracket or quote.</summary>
        private static int ValueEnd(string text, int start, int end)
        {
            while (end > start && ",;.".IndexOf(text[end - 1]) >= 0) end--;
            if (end > start)
            {
                int kind = ")]}\"'`".IndexOf(text[end - 1]);
                if (kind >= 0 && text.IndexOf("([{\"'`"[kind], start, end - 1 - start) < 0) end--;
            }
            while (end > start && ",;.".IndexOf(text[end - 1]) >= 0) end--;
            return end;
        }

        private static bool IsQuote(char c)
        {
            return c == '"' || c == '\'' || c == '`';
        }

        /// <summary>Marks that may stand between a name and its "=" or ":": a closing quote, a bracket, Markdown bold or code.</summary>
        private static bool IsWrap(char c)
        {
            return c == '"' || c == '\'' || c == '`' || c == ']' || c == '*' || c == ')';
        }

        private static bool IsNameChar(char c)
        {
            return IsAsciiLetterOrDigit(c) || c == '_' || c == '.' || c == '-' || c > 127 && char.IsLetter(c);
        }

        private static bool IsChunkChar(char c)
        {
            return IsAsciiLetterOrDigit(c) || c == '+' || c == '/' || c == '_' || c == '-' || c == '.' || c == '~';
        }

        private static bool IsAsciiLetterOrDigit(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        private static bool IsLetters(string s)
        {
            foreach (char c in s) if (!char.IsLetter(c)) return false;
            return s.Length > 0;
        }

        private static bool IsLowerLetters(string s)
        {
            foreach (char c in s) if (c < 'a' || c > 'z') return false;
            return s.Length > 0;
        }

        /// <summary>A plain word: no digit and none of the symbols that passwords are made with.</summary>
        private static bool IsPlain(string s)
        {
            foreach (char c in s) if ((c >= '0' && c <= '9') || "!@#$%^&*+=?~".IndexOf(c) >= 0) return false;
            return true;
        }

        private static bool IsHidden(string text, Tok t)
        {
            return text.IndexOf(Hidden, t.Start, t.End - t.Start) >= 0;
        }

        /// <summary>True when the token ends a sentence or a part of one.</summary>
        private static bool EndsClause(string text, Tok t)
        {
            return ".!?;,".IndexOf(text[t.End - 1]) >= 0;
        }

        private static bool IsBullet(string text, Tok t)
        {
            int length = t.End - t.Start;
            char c = text[t.Start], last = text[t.End - 1];
            if (length == 1) return c == '-' || c == '*' || c == '+' || c == '\u2022';
            return length <= 3 && (last == '.' || last == ')') && Digits(text.Substring(t.Start, length - 1)) == length - 1;
        }

        /// <summary>A token without the punctuation around it.</summary>
        private static string Bare(string text, int start, int end)
        {
            while (end > start && !char.IsLetterOrDigit(text[end - 1]) && text[end - 1] != '>') end--;
            while (start < end && !char.IsLetterOrDigit(text[start]) && text[start] != '<') start++;
            return text.Substring(start, end - start);
        }

        /// <summary>A token as a lower-case word, for the word lists.</summary>
        private static string Word(string text, Tok t)
        {
            return Bare(text, t.Start, t.End).ToLowerInvariant();
        }

        /// <summary>storePassword -> store, password. STEAM_WEB_API_KEY -> steam, web, api, key. Lower case.</summary>
        private static List<string> Components(string name)
        {
            var parts = new List<string>();
            int start = 0;
            for (int i = 0; i <= name.Length; i++)
            {
                bool cut = i == name.Length || name[i] == '_' || name[i] == '.' || name[i] == '-';
                if (!cut && i > start && char.IsUpper(name[i]) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])))) cut = true;
                if (!cut) continue;
                if (i > start) parts.Add(name.Substring(start, i - start).ToLowerInvariant());
                start = i < name.Length && char.IsUpper(name[i]) ? i : i + 1;
            }
            return parts;
        }

        private static bool IsPlaceholder(string v)
        {
            return IsPlaceholder(v, 0, v.Length, v.Length);
        }

        /// <summary>
        /// A stand-in for a value: &lt;your password&gt;, ${DB_PASSWORD}, %NAME%, ********, changeme. Only a whole shape counts:
        /// a real password may start with "$" or "{" too.
        /// </summary>
        private static bool IsPlaceholder(string text, int start, int end, int lineEnd)
        {
            if (end <= start) return true;
            string v = text.Substring(start, end - start);
            if (v == "~" || v == "n/a" || v == "N/A") return true;
            char first = v[0];
            int open = first == '$' && v.Length > 1 && (v[1] == '{' || v[1] == '(') ? start + 1 : "<[{".IndexOf(first) >= 0 ? start : -1;
            if (open >= 0)
            {
                // The bracket must close on this line, and the value must end there.
                int close = Closer(text, open, lineEnd);
                if (close < 0 || !(close + 1 >= lineEnd || close + 1 == end || char.IsWhiteSpace(text[close + 1]) || ".,;)\"'<".IndexOf(text[close + 1]) >= 0)) return false;
                if (first == '{' && IsFormatItem(text, open + 1, close)) return true;
                // A single word in braces must be a name: {password}, {userInput}. Not {Sommerregen}.
                if (first == '{')
                {
                    string word = text.Substring(open + 1, close - open - 1);
                    bool letters = word.Length >= 3;
                    foreach (char c in word) letters &= IsAsciiLetter(c);
                    if (letters) return IsPlaceholder(word) || IsLookup(word) || SuffixStop.Contains(word) || LoginNames.Contains(word);
                }
                // Inside stand words, a name or the number of a place: <your password>, ${DB_PASSWORD_2}, {0}.
                // Digits among letters, or a symbol, make it a real password that was written in brackets.
                int digits = 0, others = 0;
                for (int i = open + 1; i < close; i++)
                {
                    // An object or a list with values in it is no stand-in.
                    if (first != '$' && (text[i] == '"' || (text[i] == ':' && others > 0))) return false;
                    if (text[i] >= '0' && text[i] <= '9') digits++;
                    else if ("!@#%^&*+=?~".IndexOf(text[i]) >= 0) return false;
                    else others++;
                }
                if (digits == 0) return true;
                if (others == 0) return digits <= 2;
                // Inside "$" a name with digits must say that it names a secret. $(cat pw2.txt) is a command.
                return first == '$' && ((text[open] == '(' && text.IndexOf(' ', open, close - open) > 0) || Classify(text.Substring(open + 1, close - open - 1), true).Kind != Kind.None);
            }
            if (first == '$' || first == '%')
            {
                // $DB_PASSWORD, $env:DB_PASSWORD, $dbPassword, %DB_PASSWORD%.
                string name = first == '%' ? (v.Length > 2 && v[v.Length - 1] == '%' ? v.Substring(1, v.Length - 2) : "") : v.Substring(1);
                if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) name = name.Substring(4);
                if (name.Length == 0 || char.IsDigit(name[0])) return false;
                bool capitals = true, digits = false;
                foreach (char c in name)
                {
                    if (c >= '0' && c <= '9') digits = true;
                    if (!IsAsciiLetterOrDigit(c) && c != '_') return false;
                    if (c >= 'a' && c <= 'z') capitals = false;
                }
                // $HOME and %APPDATA% are names. Any other must say that it names a secret: $DB_PASSWORD_2, %DbPassword%.
                return (!digits && capitals) || Classify(name, false).Kind != Kind.None;
            }
            bool same = true, filler = true;
            foreach (char c in v)
            {
                if (c != v[0] || char.IsDigit(c)) same = false;
                if ("xX*.-_".IndexOf(c) < 0) filler = false;
            }
            if (same && v.Length >= 3 || filler) return true;
            // your-api-key-here, changeme, REDACTED: every part is a word that stands in for a value.
            List<string> parts = Components(v);
            if (parts.Count == 0) return false;
            foreach (char c in v) if (!IsAsciiLetterOrDigit(c) && c != '_' && c != '-' && c != '.') return false;
            foreach (string part in parts) if (!PlaceholderWords.Contains(part)) return false;
            return true;
        }

        /// <summary>What stands in {0:D4} or {1:0.00}: a place, a colon and a number format.</summary>
        private static bool IsFormatItem(string text, int start, int end)
        {
            int i = start;
            while (i < end && char.IsDigit(text[i])) i++;
            if (i == start || i - start > 2 || i + 1 >= end || text[i] != ':' || end - i > 9) return false;
            i++;
            if (IsAsciiLetter(text[i])) return end - i <= 3 && Digits(text.Substring(i + 1, end - i - 1)) == end - i - 1;
            for (; i < end; i++) if ("0#.,".IndexOf(text[i]) < 0) return false;
            return true;
        }

        /// <summary>The place of the bracket that closes the one at <paramref name="open"/>, or -1.</summary>
        private static int Closer(string text, int open, int lineEnd)
        {
            char o = text[open], c = o == '(' ? ')' : o == '[' ? ']' : o == '{' ? '}' : '>';
            int depth = 0;
            // A stand-in or a call is short. The limit also keeps a line of thousands of open brackets cheap.
            lineEnd = Math.Min(lineEnd, open + 200);
            for (int i = open; i < lineEnd; i++)
            {
                if (text[i] == o) depth++;
                else if (text[i] == c && --depth == 0) return i;
            }
            return -1;
        }

        /// <summary>
        /// Something that points at a value and is not one: a call, a lookup, a dotted name or a path. Only whole shapes
        /// count, because a real password may hold "(", "[" or "/" too.
        /// </summary>
        private static bool IsIndirect(string text, int start, int end, int lineEnd)
        {
            string v = text.Substring(start, end - start);
            if (IsPath(v)) return true;
            int i = start, dots = 0, letters = 0;
            bool digits = false;
            while (i < end && (IsAsciiLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '.'))
            {
                if (text[i] == '.') { if (i == start || text[i - 1] == '.') return false; dots++; letters = 0; }
                else if (char.IsDigit(text[i])) digits = true;
                else letters++;
                i++;
            }
            if (i == start || digits || char.IsDigit(text[start]) || text[i - 1] == '.') return false;
            // config.Password, process.env.DB_PASSWORD
            if (i == end) return dots >= 1 && (IsLookup(v) || v == "string.Empty" || v == "String.Empty");
            if (text[i] != '(' && text[i] != '[') return false;
            // GetSecret("db"), os.environ["DB_PASSWORD"], input("..."), Encrypt(password): the name of a call or a lookup, a
            // bracket that closes, and nothing after it.
            if (letters < 3 || i + 1 >= lineEnd) return false;
            string call = text.Substring(start, i - start);
            bool known = IsLookup(call);
            foreach (string part in Components(call)) known |= CallWords.Contains(part);
            if (!known) return false;
            int close = Closer(text, i, lineEnd);
            return close >= 0 && HoldsNames(text, i + 1, close) && (close + 1 >= lineEnd || char.IsWhiteSpace(text[close + 1]) || ";,.)".IndexOf(text[close + 1]) >= 0);
        }

        /// <summary>True when a bracket holds nothing, quoted texts and names, as a call does. A digit or a symbol makes it a password.</summary>
        private static bool HoldsNames(string text, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (c == '"' || c == '\'')
                {
                    i = text.IndexOf(c, i + 1, end - i - 1);
                    if (i < 0) return false;
                }
                else if (!char.IsLetter(c) && "_., ()[]".IndexOf(c) < 0 && !(c == '$' && i + 1 < end && char.IsLetter(text[i + 1]))) return false;
            }
            return true;
        }

        /// <summary>A dotted name in which one part says that it points at a value: config.Password, vault.kdbx. Not Summer.Rain.</summary>
        private static bool IsLookup(string v)
        {
            foreach (string part in Components(v))
                if (LookupWords.Contains(part) || WordKind(Singular(part)) != Kind.None) return true;
            return false;
        }

        /// <summary>
        /// The name of a folder or file: words and numbers. A digit may follow a word (Unity2022) or stand in a short
        /// lower-case part (x64, v2). Kq9 and mZp7 are parts of a password.
        /// </summary>
        private static bool IsPathPart(string v, int start, int end)
        {
            for (int i = start; i < end;)
            {
                if (!IsAsciiLetterOrDigit(v[i])) { i++; continue; }
                int s = i, digits = 0, letters = 0, lead = 0;
                bool upper = false, tail = false, mixed = false;
                for (; i < end && IsAsciiLetterOrDigit(v[i]); i++)
                {
                    if (IsAsciiLetter(v[i]))
                    {
                        letters++;
                        if (digits == 0) lead++;
                        if (tail) mixed = true;
                        if (IsUpper(v[i])) upper = true;
                    }
                    else { digits++; tail = true; }
                }
                if (digits == 0 || letters == 0) continue;
                if (lead >= 3 && !mixed) continue;
                if (!upper && i - s <= 4) continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// C:/Projects/Game, /home/x/.ssh/id_rsa, ./keys/release.keystore, Assets/Plugins/Android/release.keystore. Slashes
        /// alone make no path (correct/horse/battery): it needs a start that only paths have, or the ending of a file.
        /// </summary>
        private static bool IsPath(string v)
        {
            bool drive = v.Length > 2 && char.IsLetter(v[0]) && v[1] == ':' && (v[2] == '/' || v[2] == '\\');
            if (!IsPathPart(v, drive ? 2 : 0, v.Length)) return false;
            int lastSeparator = -1, folders = 0;
            for (int i = drive ? 2 : 0; i < v.Length; i++)
            {
                char c = v[i];
                if (c == '/' || c == '\\') lastSeparator = i;
                else if (!drive && !IsAsciiLetterOrDigit(c) && c != '_' && c != '-' && c != '.' && c != '~') return false;
                // The first character of a part, except in "." and ".." and "~".
                else if ((i == 0 || v[i - 1] == '/' || v[i - 1] == '\\') && !IsDots(v, i)) folders++;
            }
            if (lastSeparator < 0) return false;
            int dot = v.LastIndexOf('.');
            bool ending = dot > lastSeparator + 1 && v.Length - dot >= 2 && v.Length - dot <= 9 && IsLetters(v.Substring(dot + 1));
            if (ending || KnownRoots.Contains(v.TrimEnd('/'))) return true;
            if (folders < 2) return false;
            if (drive || v[0] == '/' || v[0] == '.' || v[0] == '~' || v.StartsWith("\\\\", StringComparison.Ordinal)) return true;
            int first = v.IndexOfAny(new[] { '/', '\\' });
            return v.IndexOfAny(new[] { '/', '\\' }, first + 1) > 0 && FirstFolders.Contains(v.Substring(0, first));
        }

        /// <summary>True when the part of a path that starts here is ".", ".." or "~".</summary>
        private static bool IsDots(string v, int start)
        {
            int i = start;
            while (i < v.Length && (v[i] == '.' || v[i] == '~')) i++;
            return i > start && (i == v.Length || v[i] == '/' || v[i] == '\\');
        }

        // ---- machine-made values ----------------------------------------------------------------------------------------

        /// <summary>
        /// True for a value that a program made, not a person: 16 or more characters of letters and digits that do not read
        /// as words. Asset names and identifiers are built from words and stay.
        /// </summary>
        internal static bool MachineMade(string v)
        {
            if (v == null || v.Length < 16 || v.Length > 4096) return false;
            int digits = 0, letters = 0, hex = 0;
            var distinct = new HashSet<char>();
            foreach (char c in v)
            {
                bool letter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'), digit = c >= '0' && c <= '9';
                if (!letter && !digit && "+/_-=.~".IndexOf(c) < 0) return false;
                distinct.Add(c);
                if (digit) digits++;
                if (letter) letters++;
                if (digit || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) hex++;
            }
            if (hex == v.Length && (v.Length >= 32 || (digits >= 3 && letters >= 2))) return true;
            if (letters < 3 || distinct.Count < 8) return false;
            // A name shows two things, and a value is kept only when it shows both: taken together its pairs of letters
            // are pairs that words are made of, and most of its letters stand in parts that read as words ("Level",
            // "Boss" and "Intro" in Level2BossIntro). Measured: about 1 random value of 16 characters in 100 passes for
            // a name, 1 in 250 from 20 characters on; of 2,900 names taken from source code, fewer than 10 did not.
            int words = 0, score = 0, i = 0;
            while (i < v.Length)
            {
                if (!IsAsciiLetter(v[i])) { i++; continue; }
                int s = i++;
                if (IsUpper(v[s]) && i < v.Length && IsUpper(v[i]))
                    while (i < v.Length && IsUpper(v[i]) && !(i + 1 < v.Length && IsLower(v[i + 1]))) i++;   // HTTP in HTTPServer
                else
                    while (i < v.Length && IsLower(v[i])) i++;
                int length = i - s;
                if (length == 1) { score -= 2; continue; }   // a letter alone between digits is no part of a word
                string part = v.Substring(s, length).ToLowerInvariant();
                bool known = Abbreviations.Contains(part);
                int sum = 0;
                for (int k = 0; k + 1 < length; k++) sum += Pairs[part[k] - 'a'][part[k + 1] - 'a'] - '5';
                score += known ? 2 * (length - 1) : sum;
                if (length >= 3 && (known || sum >= 0)) words += length;
            }
            if (score < 0) return true;
            // With a digit: less than half of the letters stand in words. Without one: less than a third.
            return digits > 0 ? words * 2 < letters : words * 3 < letters;
        }

        private static bool IsAsciiLetter(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'); }
        private static bool IsUpper(char c) { return c >= 'A' && c <= 'Z'; }
        private static bool IsLower(char c) { return c >= 'a' && c <= 'z'; }

        /// <summary>True when a value stands right after a word like guid, sha or commit: a hash, not a secret.</summary>
        private static bool AfterHashWord(string text, List<Tok> toks, int n, int s, int e)
        {
            Tok t = toks[n];
            int dash = text.IndexOf('-', s, Math.Min(8, e - s));
            if (dash > s && IsHashWord(text.Substring(s, dash - s))) return true;   // sha512-...
            if (s > t.Start && (text[s - 1] == '=' || text[s - 1] == ':'))
            {
                int b = s - 1;
                while (b > t.Start && IsAsciiLetterOrDigit(text[b - 1])) b--;
                if (IsHashWord(text.Substring(b, s - 1 - b))) return true;
            }
            return n > 0 && IsHashWord(Word(text, toks[n - 1]));
        }

        private static bool IsHashWord(string w)
        {
            return HashWords.Contains(w) || HashWords.Contains(w.TrimEnd(DigitChars));
        }

        // ---- values of several words, pairs and codes -------------------------------------------------------------------

        private static int PhraseEnd(string text, int start, int lineEnd)
        {
            int end = Math.Min(lineEnd, start + 100);
            int stop = text.IndexOfAny(new[] { ';', ',', '"' }, start, end - start);
            if (stop >= 0) end = stop;
            while (end > start && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] == '.')) end--;
            return end;
        }

        private static bool IsFourLetters(string text, int start, int end)
        {
            if (end - start != 4) return false;
            for (int i = start; i < end; i++) if (text[i] < 'a' || text[i] > 'z') return false;
            return true;
        }

        /// <summary>Four groups of four small letters with a space or a dash between them.</summary>
        private static bool IsGroups(string v)
        {
            if (v.Length != 19) return false;
            for (int i = 0; i < 19; i++)
                if (i % 5 == 4 ? v[i] != ' ' && v[i] != '-' : v[i] < 'a' || v[i] > 'z') return false;
            return true;
        }

        /// <summary>An app password is written as four groups of four letters: "abcd efgh ijkl mnop".</summary>
        private static int AppPasswordEnd(string text, List<Tok> toks, int valueTok, int fallback)
        {
            if (valueTok + 3 >= toks.Count) return fallback;
            for (int k = 1; k <= 3; k++)
                if (!IsFourLetters(text, toks[valueTok + k].Start, ValueEnd(text, toks[valueTok + k].Start, toks[valueTok + k].End))) return fallback;
            return ValueEnd(text, toks[valueTok + 3].Start, toks[valueTok + 3].End);
        }

        /// <summary>"login buildbot / Tr0ub4dor" and "credentials are admin/admin123": the part after the slash.</summary>
        private static void LoginPair(string text, List<Tok> toks, int n, List<Cut> found)
        {
            int next = n + 1;
            while (next < toks.Count && next <= n + 2 && (Copulas.Contains(Word(text, toks[next])) || Operators.Contains(text.Substring(toks[next].Start, toks[next].End - toks[next].Start)))) next++;
            if (next >= toks.Count) return;
            int start = -1, end = -1;
            if (next + 2 < toks.Count && toks[next + 1].End - toks[next + 1].Start == 1 && text[toks[next + 1].Start] == '/') { start = toks[next + 2].Start; end = toks[next + 2].End; }
            else
            {
                int slash = text.IndexOf('/', toks[next].Start, toks[next].End - toks[next].Start);
                // "Login Scenes/Login2 loads slowly": a folder and no login name.
                if (slash > toks[next].Start && FirstFolders.Contains(text.Substring(toks[next].Start, slash - toks[next].Start))) return;
                if (slash > toks[next].Start && slash == text.LastIndexOf('/', toks[next].End - 1, toks[next].End - toks[next].Start)) { start = slash + 1; end = toks[next].End; }
            }
            while (end > start && ",;.)".IndexOf(text[end - 1]) >= 0) end--;
            if (end - start < 4) return;
            string value = text.Substring(start, end - start);
            if (value.IndexOf('.') >= 0 || value.IndexOf(Hidden) >= 0 || IsLetters(value) || IsPlaceholder(value)) return;
            found.Add(Removed(start, end - start, "password", "password"));
        }

        /// <summary>"sign in with name@studio.example and Passw0rd!23": an e-mail address, then a word that is no plain word.</summary>
        private static void MailThenPassword(string text, List<Tok> toks, int n, int at, List<Cut> found)
        {
            int mailStart, mailEnd;
            // Only after a real address: com.unity.inputsystem@1.7.0 is a package.
            if (!EmailAt(text, at, out mailStart, out mailEnd)) return;
            int next = n + 1;
            if (next >= toks.Count) return;
            string link = Word(text, toks[next]);
            if (link == "and" || link == "with" || link == "") next++;
            if (next >= toks.Count || next == n + 1 || IsHidden(text, toks[next])) return;
            int start = toks[next].Start, end = toks[next].End, lineEnd = toks[toks.Count - 1].End;
            while (end > start && ",;.)".IndexOf(text[end - 1]) >= 0) end--;
            string value = text.Substring(start, end - start);
            if (value.Length < 6 || IsLetters(value) || Digits(value) == 0 || Digits(value) == value.Length || value.IndexOf('@') > 0) return;
            if (IsPlaceholder(text, start, end, lineEnd) || IsIndirect(text, start, end, lineEnd)) return;
            found.Add(Removed(start, end - start, "password", "password"));
        }

        private static bool IsCodeWord(string text, List<Tok> toks, int n)
        {
            if (n == 0) return false;
            string word = Word(text, toks[n]);
            if (word != "codes" && word != "code") return false;
            string before = Word(text, toks[n - 1]);
            return before == "backup" || before == "recovery" || before == "2fa" || before == "two-factor" || before == "mfa";
        }

        private static bool IsCode(string text, Tok t)
        {
            string code = Bare(text, t.Start, t.End);
            if (code.Length < 6 || code.Length > 24 || Digits(code) < 2) return false;
            foreach (char c in code) if (!IsAsciiLetterOrDigit(c) && c != '-') return false;
            return true;
        }

        /// <summary>
        /// The run of codes after "backup codes" is cut as one part, so one list does not count as many secrets. The codes
        /// may stand on the same line or one per line below it.
        /// </summary>
        private static void BackupCodes(string text, List<List<Tok>> lines, int li, int from, List<Cut> found)
        {
            List<Tok> toks = lines[li];
            while (from < toks.Count && (Copulas.Contains(Word(text, toks[from])) || Operators.Contains(text.Substring(toks[from].Start, toks[from].End - toks[from].Start)))) from++;
            int first = -1, end = -1;
            for (int n = from; n < toks.Count && (IsCode(text, toks[n]) || IsPiece(text, toks, n, true)); n++)
            {
                if (first < 0) first = toks[n].Start;
                end = toks[n].End;
            }
            // "Backup codes:" as a label: the lines below it, as long as they hold nothing but codes.
            bool label = first < 0 && from >= toks.Count;
            for (int l = li + 1; label && l < lines.Count; l++)
            {
                List<Tok> below = lines[l];
                int k = below.Count > 1 && IsBullet(text, below[0]) ? 1 : 0;
                bool codes = below.Count > k;
                for (int n = k; n < below.Count; n++) codes &= IsCode(text, below[n]) || IsPiece(text, below, n, false);
                if (!codes) break;
                if (first < 0) first = below[k].Start;
                end = below[below.Count - 1].End;
            }
            if (first < 0) return;
            while (end > first && ",;.)".IndexOf(text[end - 1]) >= 0) end--;
            found.Add(Removed(first, end - first, "backup-code", "password"));
        }

        /// <summary>A piece of a code in groups, such as 1234 5678: four to six letters or digits beside a piece of the same length.</summary>
        /// <param name="digits">Letters alone are not enough, because words follow on the same line.</param>
        private static bool IsPiece(string text, List<Tok> toks, int n, bool digits)
        {
            int[] lengths = new[] { n - 1, n, n + 1 }.Select(i =>
            {
                if (i < 0 || i >= toks.Count) return 0;
                string piece = text.Substring(toks[i].Start, toks[i].End - toks[i].Start).TrimEnd(',', ';', '.');
                return piece.Length >= 4 && piece.Length <= 6 && piece.All(IsAsciiLetterOrDigit) && (!digits || piece.Any(char.IsDigit)) ? piece.Length : 0;
            }).ToArray();
            return lengths[1] > 0 && (lengths[0] == lengths[1] || lengths[2] == lengths[1]);
        }

        // ---- personal data ----------------------------------------------------------------------------------------------

        /// <summary>The e-mail address around the "@" at <paramref name="at"/>. git@host:path, package@1.2.3 and icon@2x.png are not addresses.</summary>
        private static bool EmailAt(string text, int at, out int start, out int end)
        {
            start = at;
            end = at + 1;
            while (start > 0 && at - start < 64 && (IsAsciiLetterOrDigit(text[start - 1]) || "._%+-".IndexOf(text[start - 1]) >= 0)) start--;
            while (end < text.Length && end - at < 255 && (IsAsciiLetterOrDigit(text[end]) || text[end] == '.' || text[end] == '-')) end++;
            while (end > at + 1 && !IsAsciiLetterOrDigit(text[end - 1])) end--;
            if (start == at || end - at < 4) return false;
            int dot = text.LastIndexOf('.', end - 1, end - at - 1);
            if (dot < at + 2 || end - dot < 3) return false;
            for (int i = dot + 1; i < end; i++) if (!char.IsLetter(text[i])) return false;
            if (FileEndings.Contains(text.Substring(dot + 1, end - dot - 1))) return false;
            if (char.IsDigit(text[at + 1]) && text[at + 2] == 'x') return false;
            if (end < text.Length && text[end] == ':') return false;
            return !(start > 1 && text[start - 1] == '/' && text[start - 2] == '/');
        }

        private static void FindPersonal(string text, List<Cut> found)
        {
            for (int at = text.IndexOf('@'); at >= 0; at = text.IndexOf('@', at + 1))
            {
                int start, end;
                if (!EmailAt(text, at, out start, out end)) continue;
                // https://username:password@host is an example of an address, and "password@host" is nobody's mail.
                if (start > 0 && text[start - 1] == ':' && IsPlaceholder(text, start, at, at) && text.LastIndexOf("://", start, Math.Min(start + 1, 90), StringComparison.Ordinal) >= 0) continue;
                found.Add(new Cut { Start = start, Length = end - start, Rule = "email", With = "[removed: email]", Secret = false });
            }

            // The home folder, written with either kind of slash, becomes "~".
            string home = Seam(HomePath);
            if (home.Length >= 4)
                foreach (string form in new[] { home, home.Replace('\\', '/'), home.Replace("\\", "\\\\") })
                    for (int at = text.IndexOf(form, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(form, at + 1, StringComparison.OrdinalIgnoreCase))
                    {
                        int end = at + form.Length;
                        // "C:\Users\name2" is another folder; "C:\Users\name." ends a sentence.
                        bool sentence = end < text.Length && text[end] == '.' && (end + 1 == text.Length || char.IsWhiteSpace(text[end + 1]));
                        if (end < text.Length && IsNameChar(text[end]) && !sentence) continue;
                        found.Add(new Cut { Start = at, Length = form.Length, Rule = "home-path", With = "~", Secret = false });
                    }

            // Any other user folder: the name inside it.
            if (text.IndexOf("sers", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("/home/", StringComparison.Ordinal) >= 0)
                for (Match m = UserFolder.Match(text); m.Success; m = m.NextMatch())
                {
                    Group name = m.Groups["n"];
                    if (!SafeFolders.Contains(name.Value)) found.Add(new Cut { Start = name.Index, Length = name.Length, Rule = "user-name", With = "<user>", Secret = false });
                }

            // The PC's name as a whole word. A name that is an ordinary word ("ATLAS") only as it is written, or in capitals.
            string pc = Seam(MachineName);
            bool anyCase = pc.IndexOfAny(DigitChars) >= 0 || pc.IndexOf('-') >= 0;
            if (pc.Length >= 4 && (anyCase || !CommonNames.Contains(pc)))
                for (int at = text.IndexOf(pc, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(pc, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    int end = at + pc.Length;
                    bool whole = (at == 0 || !(char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_')) && (end == text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_'));
                    string hit = text.Substring(at, pc.Length);
                    if (whole && (anyCase || hit == pc || hit == pc.ToUpperInvariant())) found.Add(new Cut { Start = at, Length = pc.Length, Rule = "machine-name", With = "<pc>", Secret = false });
                }

            // Public network addresses. Loopback, private ranges and version numbers stay.
            if (text.IndexOf('.') >= 0)
                for (Match m = IpV4.Match(text); m.Success; m = m.NextMatch())
                    if (IsPublicAddress(text, m)) found.Add(new Cut { Start = m.Index, Length = m.Length, Rule = "ip-address", With = "[removed: address]", Secret = false });
        }

        private static string Seam(Func<string> seam)
        {
            // No catch here on purpose: an error means the text was not fully checked, and then it is refused.
            return (seam == null ? null : seam()) ?? "";
        }

        private static bool IsPublicAddress(string text, Match m)
        {
            int biggest = 0;
            foreach (string part in m.Value.Split(new[] { '.' }))
            {
                int octet = int.Parse(part, System.Globalization.CultureInfo.InvariantCulture);
                if (octet > 255 || (part.Length > 1 && part[0] == '0')) return false;
                biggest = Math.Max(biggest, octet);
            }
            int a = int.Parse(m.Groups["a"].Value, System.Globalization.CultureInfo.InvariantCulture), b = int.Parse(m.Groups["b"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (a == 0 || a == 10 || a == 127 || a >= 224 || (a == 169 && b == 254) || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168)) return false;
            // 1.0.0.0 and 2.4.1.12 are version numbers far more often than addresses.
            if (biggest <= 20) return false;
            // "Spine runtime 4.1.23.1", "upgrade TextMeshPro to 3.2.0.36": a version word stands before the number.
            int from = Math.Max(0, m.Index - 32), lineBreak = text.LastIndexOf('\n', m.Index, m.Index - from + 1);
            if (lineBreak >= 0) from = lineBreak + 1;
            string before = text.Substring(from, m.Index - from).ToLowerInvariant();
            if (before.EndsWith("v", StringComparison.Ordinal)) return false;
            foreach (string word in before.Split(new[] { ' ', '\t', '(', ':', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (VersionWords.Contains(word)) return false;
            // A version starts with a small number. Such a number is an address only in a line that talks about a network.
            if (a > 20) return true;
            foreach (string word in Around(text, m.Index, m.Length).Split(new[] { ' ', '\t', '(', ')', ':', ',', '.', ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (NetworkWords.Contains(word)) return true;
            return false;
        }
    }
}
