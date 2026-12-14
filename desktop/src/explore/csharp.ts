/**
 * What a piece of C# is. The code view colors few of them: strings, numbers and the names a declaration defines, with
 * punctuation and comments dimmed; keywords and the names code uses stay the color of text.
 */
export type CSharpKind = 'keyword' | 'identifier' | 'definition' | 'string' | 'number' | 'comment' | 'preprocessor' | 'punctuation' | 'operator' | 'space';

/**
 * A piece of C#, in the order of the code: the texts of a lexed piece of code join back into it. Tokens the decompiler
 * classifies itself, such as a reference to a type that opens its code, are pieces of this shape with a kind of their own.
 */
export interface CodeToken {
    readonly kind: CSharpKind;
    readonly text: string;
}

const words = (text: string) => new Set(text.split(/\s+/));

const KEYWORDS = words(`
    abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event
    explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object
    operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch
    this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while
    add and async await dynamic file get global init managed nameof nint not notnull nuint or partial record remove required scoped set
    unmanaged var when where with yield`);

/** The keywords a declared name can follow: a type's, and a modifier's, as a constructor's name follows `public`. */
const BEFORE_NAME = words(`
    bool byte char decimal double dynamic float int long nint nuint object sbyte short string uint ulong ushort var void
    abstract async extern internal new override partial private protected public readonly required sealed static unsafe virtual volatile`);

/** The keywords that start a type, whose name comes next and whose braces hold declarations. */
const TYPE_KEYWORDS = words('class struct interface enum record');

const PUNCTUATION = '(){}[];,.';
const SPACE = /\s+/y;
const IDENTIFIER = /@?[\p{L}_][\p{L}\p{Mn}\p{Mc}\p{Nd}\p{Pc}\p{Cf}]*/uy;
const NUMBER = /0[xX][\da-fA-F_]+[uUlL]*|0[bB][01_]+[uUlL]*|(?:\d[\d_]*(?:\.\d[\d_]*)?|\.\d[\d_]*)(?:[eE][+-]?\d[\d_]*)?[fFdDmMuUlL]*/y;
const STRING_START = /(\$*)(@?)(\$*)("+)/y;

/** Where a declaration's name ends: at its type parameters and then its parameters, its end, its value or its accessors. */
const AFTER_NAME = /^\s*(?:<(?:[\w\s,.?[\]()]|<(?:[\w\s,.?[\]()]|<[^<>]*>)*>)*>)?\s*(?:\(|;|=(?!=)|\{)/u;

/** Where a sticky pattern's match at `at` ends; null when it does not match there. */
function matchEnd(pattern: RegExp, code: string, at: number): number | null {
    pattern.lastIndex = at;
    return pattern.test(code) ? pattern.lastIndex : null;
}

const lineEnd = (code: string, at: number): number => {
    const end = code.indexOf('\n', at);
    return end < 0 ? code.length : end;
};

/** How many times `c` repeats from `at`. */
const run = (code: string, at: number, c: string): number => {
    let end = at;
    while (code.charAt(end) === c) {
        end++;
    }

    return end - at;
};

interface StringStart {
    readonly dollars: number;
    readonly verbatim: boolean;
    /** The quotes that open it, and close it: one, or three or more for a raw string. */
    readonly quotes: number;
    /** The prefix and the opening quotes. */
    readonly length: number;
}

/** The string literal that starts at `at`, if one does. */
function stringAt(code: string, at: number): StringStart | null {
    STRING_START.lastIndex = at;
    const match = STRING_START.exec(code);
    const [, before = '', at_ = '', after = '', quotes = ''] = match ?? [];
    if (match === null || (before !== '' && after !== '')) {
        return null;
    }

    const verbatim = at_ === '@';
    // Two quotes are an empty string, and a verbatim string doubles the quotes it holds; three or more open a raw string.
    const opening = !verbatim && quotes.length >= 3 ? quotes.length : 1;
    return { dollars: before.length + after.length, verbatim, quotes: opening, length: match[0].length - quotes.length + opening };
}

/** Whether a token can come just before a declared name: a type, a modifier, or the end of a generic, array, nullable or tuple type. */
function precedesName(token: CodeToken): boolean {
    switch (token.kind) {
        case 'identifier':
            return true;
        case 'keyword':
            return BEFORE_NAME.has(token.text);
        case 'operator':
            return /[>?*]$/.test(token.text);
        case 'punctuation':
            return token.text === ']' || token.text === ')';
        case 'definition':
        case 'string':
        case 'number':
        case 'comment':
        case 'preprocessor':
        case 'space':
            return false;
        default:
            return token.kind satisfies never;
    }
}

interface Scope {
    /** Declarations (a type's members, a file's), an enum's members, or code. */
    readonly kind: 'declarations' | 'enum' | 'code';
    /** Parentheses and brackets open in it. */
    nesting: number;
    /** Whether it is past a declaration's `=` or `=>`, in a value rather than at a name. */
    inValue: boolean;
}

class Lexer {
    readonly tokens: CodeToken[] = [];
    private readonly code: string;

    constructor(code: string) {
        this.code = code;
    }

    private push(kind: CSharpKind, text: string): void {
        const last = this.tokens.at(-1);
        if (text === '') {
            return;
        }

        if (last?.kind === kind && (kind === 'space' || kind === 'operator' || kind === 'string')) {
            this.tokens[this.tokens.length - 1] = { kind, text: last.text + text };
        } else {
            this.tokens.push({ kind, text });
        }
    }

    /**
     * Lexes code from `at`: the whole code, or the expression in a hole of an interpolated string, which stops at the
     * brace that closes the hole or at the colon before its format. Returns where it stopped.
     */
    lexCode(at: number, hole: boolean): number {
        const code = this.code;
        const scopes: Scope[] = [{ kind: 'declarations', nesting: 0, inValue: false }];
        let holeNesting = 0;
        let lineStart = !hole;
        let last: CodeToken | undefined;
        let nameNext = false;
        let body: Scope['kind'] | null = null;
        const significant = (kind: CSharpKind, text: string) => {
            this.push(kind, text);
            last = { kind, text };
            lineStart = false;
        };

        let i = at;
        while (i < code.length) {
            const c = code.charAt(i);
            const scope = scopes[scopes.length - 1] ?? { kind: 'code', nesting: 0, inValue: false };
            const spaceEnd = matchEnd(SPACE, code, i);
            const wordEnd = matchEnd(IDENTIFIER, code, i);
            if (spaceEnd !== null) {
                const space = code.slice(i, spaceEnd);
                this.push('space', space);
                lineStart ||= space.includes('\n');
                i = spaceEnd;
            } else if (lineStart && c === '#') {
                const end = lineEnd(code, i);
                this.push('preprocessor', code.slice(i, end));
                i = end;
            } else if (code.startsWith('//', i)) {
                const end = lineEnd(code, i);
                this.push('comment', code.slice(i, end));
                i = end;
            } else if (code.startsWith('/*', i)) {
                const close = code.indexOf('*/', i + 2);
                const end = close < 0 ? code.length : close + 2;
                this.push('comment', code.slice(i, end));
                i = end;
            } else if (stringAt(code, i) !== null) {
                i = this.lexString(i);
                last = { kind: 'string', text: '' };
                lineStart = false;
            } else if (c === "'") {
                let end = i + 1;
                while (end < code.length && code.charAt(end) !== "'" && code.charAt(end) !== '\n') {
                    end += code.charAt(end) === '\\' ? 2 : 1;
                }

                end = Math.min(code.length, code.charAt(end) === "'" ? end + 1 : end);
                significant('string', code.slice(i, end));
                i = end;
            } else if (wordEnd !== null) {
                const word = code.slice(i, wordEnd);
                i = wordEnd;
                if (KEYWORDS.has(word)) {
                    // `where T : class` names no type.
                    if (!hole && TYPE_KEYWORDS.has(word) && last?.text !== ':' && last?.text !== ',') {
                        nameNext = true;
                        body = word === 'enum' ? 'enum' : 'declarations';
                    } else if (!hole && word === 'namespace') {
                        body = 'declarations';
                    }

                    significant('keyword', word);
                    continue;
                }

                const defines =
                    !hole &&
                    scope.nesting === 0 &&
                    !scope.inValue &&
                    (nameNext ||
                        (scope.kind === 'declarations' && last !== undefined && precedesName(last) && AFTER_NAME.test(code.slice(i, i + 200))) ||
                        (scope.kind === 'enum' && (last?.text === '{' || last?.text === ',' || last?.text === ']')));
                nameNext = false;
                significant(defines ? 'definition' : 'identifier', word);
            } else if (/\d/.test(c) || (c === '.' && /\d/.test(code.charAt(i + 1)) && code.charAt(i - 1) !== '.')) {
                const end = matchEnd(NUMBER, code, i) ?? i + 1;
                significant('number', code.slice(i, end));
                i = end;
            } else if (PUNCTUATION.includes(c)) {
                if (hole) {
                    if (c === '}' && holeNesting === 0) {
                        return i;
                    }

                    holeNesting += '([{'.includes(c) ? 1 : ')]}'.includes(c) ? -1 : 0;
                } else if (c === '{') {
                    scopes.push({ kind: body ?? 'code', nesting: 0, inValue: false });
                    body = null;
                } else if (c === '}') {
                    if (scopes.length > 1) {
                        scopes.pop();
                    }
                } else if (c === '(' || c === '[') {
                    scope.nesting++;
                } else if (c === ')' || c === ']') {
                    scope.nesting = Math.max(0, scope.nesting - 1);
                } else if (c === ';' && scope.nesting === 0) {
                    scope.inValue = false;
                    body = null;
                } else if (c === ',' && scope.kind === 'enum' && scope.nesting === 0) {
                    scope.inValue = false;
                }

                significant('punctuation', c);
                i++;
            } else {
                if (hole && c === ':' && holeNesting === 0 && code.charAt(i + 1) !== ':' && code.charAt(i - 1) !== ':') {
                    return i;
                }

                // A declaration's `=` or `=>`, not `==`, `<=` or `+=`.
                if (!hole && c === '=' && code.charAt(i + 1) !== '=' && !/[=!<>+\-*/%&|^?]/.test(code.charAt(i - 1)) && scope.nesting === 0) {
                    scope.inValue = true;
                }

                significant('operator', c);
                i++;
            }
        }

        return i;
    }

    /** Lexes the string literal at `at`, with the code in its holes when it is interpolated. Returns where it ends. */
    private lexString(at: number): number {
        const code = this.code;
        const { dollars, verbatim, quotes, length } = stringAt(code, at) ?? { dollars: 0, verbatim: false, quotes: 1, length: 1 };
        const raw = quotes >= 3;
        let from = at;
        const content = (end: number) => {
            this.push('string', code.slice(from, end));
            from = end;
        };

        let i = at + length;
        while (i < code.length) {
            const c = code.charAt(i);
            if (c === '"' && raw) {
                const closing = run(code, i, '"');
                i += closing;
                if (closing >= quotes) {
                    break;
                }
            } else if (c === '"') {
                if (verbatim && code.charAt(i + 1) === '"') {
                    i += 2;
                    continue;
                }

                i++;
                break;
            } else if (c === '\\' && !raw && !verbatim) {
                i += 2;
            } else if (c === '\n' && !raw && !verbatim) {
                break;
            } else if (c === '{' && dollars > 0) {
                // A hole opens at `{`, or at as many braces as the raw string has `$`s; `{{` is a brace.
                const braces = run(code, i, '{');
                i += braces;
                if (raw ? braces < dollars : braces % 2 === 0) {
                    continue;
                }

                content(i);
                i = this.lexCode(i, true);
                from = i;
                if (code.charAt(i) === ':') {
                    while (i < code.length && code.charAt(i) !== '}' && code.charAt(i) !== '\n') {
                        i++;
                    }
                }

                i += Math.min(raw ? dollars : 1, run(code, i, '}'));
            } else {
                i++;
            }
        }

        // A UTF-8 literal.
        if (/^u8(?![\p{L}\d_])/iu.test(code.slice(i, i + 3))) {
            i += 2;
        }

        i = Math.min(i, code.length);
        content(i);
        return i;
    }
}

/** The pieces of a piece of C#, which join back into it. */
export function lexCSharp(code: string): CodeToken[] {
    const lexer = new Lexer(code);
    lexer.lexCode(0, false);
    return lexer.tokens;
}
