// A small check for obvious secrets, for the project notes: they are plain text inside the project folder, which may
// be shared with a team or pushed to a public repository. It looks for four things: a private-key block, a token with
// a well-known beginning, a name such as "password" or "api_key" followed by a real-looking value, and a web address
// with a password in it. It is not the big scrubber of the personal memory (that one lives in the Editor); it only
// has to stop the plain cases, and it must leave game words alone: jump keys, shop tokens, secret rooms.
//
// Every pattern takes time in proportion to the text: fixed beginnings, counted repeats, no repeat inside a repeat.
// tools/test/user-memory.test.mjs runs each against 30,000 characters built to be slow.
const KEY_BLOCK = /-{2,5}BEGIN[ A-Z0-9_\-]{0,100}PRIVATE KEY|PuTTY-User-Key-File-/;
// Tokens that say what they are by how they begin. A token starts its own run of characters.
const TOKENS = [
    /\b(?:AKIA|ASIA|ABIA|ACCA)[A-Z2-7]{16}\b/g, // Amazon
    /\b(?:gh[pousr]_[A-Za-z0-9]{36,255}|github_pat_[A-Za-z0-9_]{36,255})/g, // GitHub
    /\bgl(?:pat|dt|rt)-[A-Za-z0-9_\-=.]{20,320}/g, // GitLab
    /\b(?:sk|rk)_(?:live|test|prod)_[A-Za-z0-9]{10,247}\b/g, // Stripe
    /\bAIza[A-Za-z0-9_\-]{35}(?![A-Za-z0-9_\-])/g, // Google
    /\bya29\.[A-Za-z0-9_\-]{30,400}/g,
    /\bxox[abeoprs]-[A-Za-z0-9\-]{10,250}/g, // Slack
    /\b(?:npm_[A-Za-z0-9]{36}|hf_[A-Za-z0-9]{34})\b/g, // npm, Hugging Face
    /(?<![A-Za-z0-9_\-])eyJ[A-Za-z0-9_\-]{10,2000}\.eyJ[A-Za-z0-9_\-]{10,4000}/g, // a signed web token
    /(?:hooks\.slack\.com\/services|discord(?:app)?\.com\/api\/webhooks)\/[A-Za-z0-9_\-\/]{20,200}/g, // a webhook address
];
// "sk-..." keys of the AI services: long, and never without digits (a long dashed name is not a key).
const SK_KEY = /(?<![A-Za-z0-9_\-])sk[-_][A-Za-z0-9_\-]{32,200}/g;
// A name that says "the next thing is a secret": group 1 a password, group 2 a key or token.
// A bare "key", "pass" or "tokens" is not one: those are keyboard keys, render passes and shop currency.
const NAME = /(pass(?:words?|wd|phrase|code)|pwd|(?:keystore|keyalias|store|key)pass)|(api[ _\-]?keys?|(?:access|private|secret)[ _\-]?key|secret|token)/gi;
// What follows the name: "= value", ": value", "is: value", `": "value"`, the next cell of a table, and for a password
// also "is value". Markdown signs may close the name before or after the separator, and may open the value.
// Groups: 1 the separator, 2 stars or underscores in front of the value, 3 its quote, 4 the value.
const AFTER = /[*_"'`]{0,4}\s{0,20}(?:(?:is\s{0,3})?(:=|=>|={1,2}|[:|\uFF1A])|is\s)(?:[*_`]{1,4}(?=\s))?\s{0,20}([*_]{0,3})(["'`]?)([^\s"'`]{1,200})/y;
const WEB_PASSWORD = /[A-Za-z][A-Za-z0-9+.\-]{0,20}:\/\/[^\s\/:@'"]{0,64}:([^\s\/'"]{1,128})@[A-Za-z0-9\[]/g;
// Not a value but a stand-in for one. It has to be the WHOLE value: a password may well begin with "test" or "my", or
// hold a dollar sign or a bracket. What may follow it: closing signs, then a space, a quote or the end.
const HARMLESS = [
    /(?:(?:your|my|the)[ _\-]?)?(?:example|sample|test|dummy|fake|null|none|nil|undefined|true|false|string|redacted|removed|hidden|secret|password|pass|pwd|token|key|changeme|placeholder|todo|tbd|x{3,64}|\*{3,64}|\.{3,64})(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/iy,
    // <...>, ${...}, $NAME, %NAME% and {{...}}, each with a name inside
    /(?:<[A-Za-z][\w .\-]{0,60}>|\$\{[A-Za-z_][\w.:\-]{0,60}\}|\$[A-Z_][A-Z0-9_]{1,60}|%[A-Z_][A-Z0-9_]{1,60}%|\{\{ ?[A-Za-z_][\w.\-]{0,60} ?\}\})(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
    // a call that fetches the value: name(...)
    /[A-Za-z_][\w.]{0,100}\([^()\r\n]{0,200}\)(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
    // a file of the Unity project, from its top folder to its extension; a line number may follow
    /(?:Assets|Packages|ProjectSettings)(?:[\\/][\w.\-]{1,80}){1,12}(?<=\.[a-z]{2,10})(?::\d{1,5})?(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
    // the name of such a file alone, by an extension that Unity knows
    /[\w\-]{1,80}\.(?:unity|prefab|asset|mat|cs|shader|shadergraph|compute|hlsl|uxml|uss|asmdef|anim|controller|inputactions|fbx|obj|blend|png|jpe?g|tga|psd|exr|wav|mp3|ogg|ttf|otf)(?::\d{1,5})?(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/iy,
];
// The name of a place or a thing in the game: capitalised words and short numbers, joined by underscores.
const GAME_NAME = /^(?:(?:[A-Z][a-z]{1,20}){1,4}\d{0,3}|\d{1,3})(?:_(?:(?:[A-Z][a-z]{1,20}){1,4}\d{0,3}|\d{1,3})){1,8}$/;
// A variable: words with at most a short number at the end of each, "confirmPassword2" or "saved.pin_2". Letters and
// digits in any other mix are taken for a value.
const VARIABLE = /^_?[A-Za-z]{1,40}\d{0,4}(?:[._](?:[A-Za-z]{1,40}\d{0,4}|\d{1,4})){0,8}$/;
// After "the password is": a word that ends a sentence ("required!"), or a length ("4-digit").
const PROSE = /^(?:[A-Za-z]{1,40}[!?]?[*_]{0,3}|\d{1,3}-(?:digit|character|letter|number)s?)$/;
/** True when the whole value that starts here is a stand-in, a placeholder, a call or a file of the project. */
function harmless(text, start) {
    return HARMLESS.some((shape) => {
        shape.lastIndex = start;
        return shape.test(text);
    });
}
const digitsIn = (s) => s.replace(/[^0-9]/g, "").length;
/** The value without the signs that end a sentence or close a bracket. */
const trimmed = (s) => s.replace(/[.,;)\]}]+$/, "");
/** A password: six characters or more with a digit or a sign in it. A plain word cannot be told from prose. */
function realPassword(raw) {
    const v = trimmed(raw);
    return v.length >= 6 && /[0-9!@#$%^&*+?~]/.test(v);
}
/** A key or token: long, letters and digits mixed. Brackets around it and whatever follows a comma are not part of it. */
function realKey(raw, bareName) {
    const v = raw.replace(/^[(\[{<]+/, "").split(/[,;]/)[0].replace(/[.)\]}>]+$/, "");
    if (bareName && GAME_NAME.test(v))
        return false;
    // Parts with a colon between them are judged one by one: "123456:key". "https://..." and "C:\..." are places.
    return v.split(":").some((part, i) => part.length >= 16 && /^[!-~]+$/.test(part) && /[A-Za-z]/.test(part) && digitsIn(part) >= 2 && !(i > 0 && /^[\\/]/.test(part)));
}
/** True when the text holds what looks like a password, a key or a token. Never says which, and keeps nothing. */
export function holdsSecret(text) {
    if (KEY_BLOCK.test(text))
        return true;
    for (const token of TOKENS) {
        for (const m of text.matchAll(token))
            if (!m[0].endsWith("EXAMPLE"))
                return true; // the sample key of the manuals
    }
    for (const m of text.matchAll(SK_KEY))
        if (digitsIn(m[0]) >= 4)
            return true;
    for (const m of text.matchAll(NAME)) {
        AFTER.lastIndex = m.index + m[0].length;
        const after = AFTER.exec(text);
        if (!after)
            continue;
        const password = m[1] !== undefined;
        const [, separator, signs, quote] = after;
        let value = after[4];
        let start = after.index + after[0].length - value.length;
        if (separator === "|")
            value = value.split("|")[0]; // the cell ends here
        if (signs && !quote) {
            // Stars around the value are Markdown; stars only in front of it belong to it.
            const inner = trimmed(value);
            if (inner.endsWith(signs))
                value = inner.slice(0, -signs.length);
            else {
                value = signs + value;
                start -= signs.length;
            }
        }
        if (separator === undefined && (!password || PROSE.test(trimmed(value))))
            continue; // "the token is ..." is prose
        if (separator === "==" && !quote && VARIABLE.test(trimmed(value)))
            continue; // compared, not set
        const bareName = /^(?:secret|token)$/i.test(m[0]) && !/[\w\-]/.test(text.charAt(m.index - 1));
        if ((password ? realPassword(value) : realKey(value, bareName)) && !harmless(text, start))
            return true;
    }
    for (const m of text.matchAll(WEB_PASSWORD))
        if (!harmless(m[1], 0))
            return true;
    return false;
}
