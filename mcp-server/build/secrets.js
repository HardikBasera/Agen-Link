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
const NAME = /(pass(?:word|wd|phrase|code)|pwd|(?:keystore|keyalias|store|key)pass)|((?:api|access|private|secret)[ _\-]?key|secret|token)/gi;
// What follows the name: "= value", ": value", `": "value"`, and for a password also "is value".
const AFTER = /["'`]?\s{0,3}(?:(:=|=>|={1,2}|:)|is\s)\s{0,3}["'`]?([^\s"'`]{1,200})/y;
const WEB_PASSWORD = /[A-Za-z][A-Za-z0-9+.\-]{0,20}:\/\/[^\s\/:@'"]{0,64}:([^\s\/'"]{1,128})@[A-Za-z0-9\[]/g;
// Not a value but a stand-in for one. It has to be the WHOLE value: a password may well begin with "test" or "my", or
// hold a dollar sign or a bracket. What may follow it: closing signs, then a space, a quote or the end.
const HARMLESS = [
    /(?:(?:your|my|the)[ _\-]?)?(?:example|sample|test|dummy|fake|null|none|nil|undefined|true|false|string|redacted|removed|hidden|secret|password|pass|pwd|token|key|changeme|placeholder|todo|tbd|x{3,64}|\*{3,64}|\.{3,64})(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/iy,
    // <...>, ${...}, $NAME, %NAME% and {{...}}, each with a name inside
    /(?:<[A-Za-z][\w .\-]{0,60}>|\$\{[A-Za-z_][\w.:\-]{0,60}\}|\$[A-Z_][A-Z0-9_]{1,60}|%[A-Z_][A-Z0-9_]{1,60}%|\{\{ ?[A-Za-z_][\w.\-]{0,60} ?\}\})(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
    // a call that fetches the value: name(...)
    /[A-Za-z_][\w.]{0,100}\([^()\r\n]{0,200}\)(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
    // a file of the Unity project, from its top folder to its extension
    /(?:Assets|Packages|ProjectSettings)(?:[\\/][\w.\-]{1,80}){1,12}(?<=\.[a-z]{2,10})(?=[.,;:)\]}]{0,3}(?:[\s"'`]|$))/y,
];
/** True when the whole value that starts here is a stand-in, a placeholder, a call or a file of the project. */
function harmless(text, start) {
    return HARMLESS.some((shape) => {
        shape.lastIndex = start;
        return shape.test(text);
    });
}
const digitsIn = (s) => s.replace(/[^0-9]/g, "").length;
function realValue(raw, password) {
    // A password: six characters or more with a digit or a sign in it. A plain word cannot be told from prose.
    if (password) {
        const v = raw.replace(/[.,;)\]}]+$/, "");
        return v.length >= 6 && /[0-9!@#$%^&*+?~]/.test(v);
    }
    // A key or token: long, letters and digits mixed. Brackets around it and whatever follows a comma are not part of it.
    const v = raw.replace(/^[(\[{<]+/, "").split(/[,;]/)[0].replace(/[.)\]}>]+$/, "");
    return v.length >= 16 && /^[!-9<-~]+$/.test(v) && /[A-Za-z]/.test(v) && digitsIn(v) >= 2;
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
        if (after[1] === undefined && !password)
            continue; // "the token is ..." is prose
        const start = after.index + after[0].length - after[2].length;
        if (realValue(after[2], password) && !harmless(text, start))
            return true;
    }
    for (const m of text.matchAll(WEB_PASSWORD))
        if (!harmless(m[1], 0))
            return true;
    return false;
}
