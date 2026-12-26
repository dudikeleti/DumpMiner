// How the report's values read on screen: names, sizes, times and the plain words for its codes.

const integer = new Intl.NumberFormat('en-US');

export const count = (value: number): string => integer.format(value);

export const plural = (value: number, one: string, many = `${one}s`): string => `${count(value)} ${value === 1 ? one : many}`;

/** A place in an order: 1st, 2nd, 3rd, 4th, 11th, 21st. */
export function ordinal(n: number): string {
    const tens = n % 100;
    const suffix = tens >= 11 && tens <= 13 ? 'th' : (['th', 'st', 'nd', 'rd'][n % 10] ?? 'th');
    return `${count(n)}${suffix}`;
}

// Joins a number and its unit, so that a line never ends with a number whose unit starts the next: 91.0 MiB, 45 s.
export const NBSP = '\u00a0';

export function bytes(value: number): string {
    const units = ['bytes', 'KiB', 'MiB', 'GiB', 'TiB'];
    let unit = 0;
    let scaled = value;
    // By the figure as it is printed, so that a size just short of a unit reads 1.0 MiB, not 1024.0 KiB.
    while (Number(scaled.toFixed(1)) >= 1024 && unit < units.length - 1) {
        scaled /= 1024;
        unit++;
    }

    return unit === 0 ? exactBytes(value) : `${scaled.toFixed(1)}${NBSP}${units[unit] ?? ''}`;
}

/** Bytes to the byte, as SOS counts them: 9,368,570 bytes. */
export const exactBytes = (value: number): string => `${count(value)}${NBSP}${value === 1 ? 'byte' : 'bytes'}`;

/** A size or count in hexadecimal, as SOS prints sizes: 0x3d50. */
export const hex = (value: number): string => `0x${value.toString(16)}`;

/** An HRESULT as Windows shows it: 0x80131509. */
export const hresult = (value: number): string => `0x${(value >>> 0).toString(16).toUpperCase().padStart(8, '0')}`;

/**
 * A share in percent, rounded down as the report's own texts and the command line round it, so that one share reads the
 * same everywhere and a part short of the whole never reads as all of it. A part too small for a figure reads as less
 * than the smallest one, not as nothing.
 */
export function share(part: number, whole: number, decimals = 0): string {
    if (whole <= 0) {
        return '';
    }

    const steps = 10 ** decimals;
    const rounded = Math.floor((part * (100 * steps)) / whole);
    return rounded === 0 && part > 0 ? `<${(1 / steps).toFixed(decimals)}%` : `${(rounded / steps).toFixed(decimals)}%`;
}

export const duration = (ms: number): string => (Math.round(ms) < 1000 ? `${String(Math.round(ms))}${NBSP}ms` : `${(ms / 1000).toFixed(1)}${NBSP}s`);

/** How long something has run, to the second: 45 s, 1 min 12 s, 2 h 5 min. */
export function elapsed(ms: number): string {
    const seconds = Math.max(0, Math.floor(ms / 1000));
    if (seconds < 60) {
        return `${String(seconds)}${NBSP}s`;
    }

    const minutes = Math.floor(seconds / 60);
    return minutes < 60
        ? `${String(minutes)}${NBSP}min ${String(seconds % 60)}${NBSP}s`
        : `${String(Math.floor(minutes / 60))}${NBSP}h ${String(minutes % 60)}${NBSP}min`;
}

const moment = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });

/** A time from the report, such as when a dump was written, in this machine's time zone and language. */
export const when = (iso: string): string => moment.format(new Date(iso));

/** Splits a .NET name on the dots, or on another separator, outside generic brackets. */
export function nameParts(name: string, separator = '.'): string[] {
    const parts: string[] = [];
    let depth = 0;
    let part = '';
    for (const c of name) {
        if (c === '<' || c === '[') {
            depth++;
        } else if (c === '>' || c === ']') {
            depth--;
        }

        if (c === separator && depth === 0) {
            parts.push(part);
            part = '';
        } else {
            part += c;
        }
    }

    parts.push(part);
    return parts;
}

const KEYWORDS: Readonly<Record<string, string>> = {
    'System.Boolean': 'bool',
    'System.Byte': 'byte',
    'System.SByte': 'sbyte',
    'System.Char': 'char',
    'System.Int16': 'short',
    'System.UInt16': 'ushort',
    'System.Int32': 'int',
    'System.UInt32': 'uint',
    'System.Int64': 'long',
    'System.UInt64': 'ulong',
    'System.IntPtr': 'nint',
    'System.UIntPtr': 'nuint',
    'System.Single': 'float',
    'System.Double': 'double',
    'System.Decimal': 'decimal',
    'System.String': 'string',
    'System.Object': 'object',
    'System.Void': 'void',
};

// Text other than a name, such as "not known": a name has no space but the one after the comma between generic arguments.
const isProse = (name: string): boolean => /\s/.test(name.replace(/, /g, ','));

function csharpType(name: string): string {
    const [, bare = name, suffix = ''] = /^(.*?)((?:\[,*\]|\*|&)*)$/.exec(name) ?? [];
    const own = nameParts(bare).at(-1) ?? bare;
    return (
        (KEYWORDS[bare] ??
            nameParts(own, '+')
                .map((part) => withArguments(part))
                .join('.')) + suffix
    );
}

// A type's name as the runtime stores it, without namespaces: System.Delegate+Wrapper[] is Delegate+Wrapper[].
function storedType(name: string): string {
    const [, bare = name, suffix = ''] = /^(.*?)((?:\[,*\]|\*|&)*)$/.exec(name) ?? [];
    const own = nameParts(bare).at(-1) ?? bare;
    return (
        nameParts(own, '+')
            .map((part) => withArguments(part, storedType))
            .join('+') + suffix
    );
}

// A type's or method's own name with its generic arguments as C# writes them, or as `type` writes them. A name the
// compiler made, such as <PrivateImplementationDetails>, opens with its bracket and has none.
function withArguments(name: string, type: (argument: string) => string = csharpType): string {
    if (!name.endsWith('>')) {
        return name;
    }

    let depth = 0;
    for (let i = name.length - 1; i > 0; i--) {
        depth += name[i] === '>' ? 1 : name[i] === '<' ? -1 : 0;
        if (depth === 0) {
            const args = nameParts(name.slice(i + 1, -1), ',').map((arg) => type(arg.trim()));
            return `${name.slice(0, i)}<${args.join(', ')}>`;
        }
    }

    return name;
}

/**
 * A type's name as C# writes it, without namespaces: `List<byte[]>`, `Dictionary<string, int>`, and a nested type
 * after its outer type, `DeadlockScenario.<>c__DisplayClass26_1`. Other text stays as it is.
 */
export const csharpName = (type: string): string => (isProse(type) ? type : csharpType(type));

/** A method's or a field's name after its type's name as C# writes it: `QuoteClient.GetQuote`. Other text stays as it is. */
export function csharpMember(name: string): string {
    return shortMember(name, csharpType);
}

/**
 * A type's name as the runtime stores it, the way SOS prints it, without namespaces: `Delegate+Wrapper[]`, `Byte[]`,
 * `EventHandler<Decimal>`. Other text stays as it is.
 */
export const storedShortName = (type: string): string => (isProse(type) ? type : storedType(type));

/** A method's or a field's name after its type's name as the runtime stores it, without namespaces. */
export function storedShortMember(name: string): string {
    return shortMember(name, storedType);
}

function shortMember(name: string, type: (type: string) => string): string {
    const parts = nameParts(name);
    let member = parts.pop() ?? '';
    // A constructor's name, .ctor, starts with a dot of its own.
    if (parts.at(-1) === '') {
        parts.pop();
        member = `.${member}`;
    }

    return isProse(name) || parts.length === 0 ? name : `${type(parts.join('.'))}.${withArguments(member, type)}`;
}

/** How a view writes the names of types and of their methods and fields. */
export interface Names {
    readonly type: (type: string) => string;
    readonly member: (name: string) => string;
}

/** Names as C# writes them, for the plain view. */
export const csharpNames: Names = { type: csharpName, member: csharpMember };

/** Names in full, namespaces and all, as SOS prints them, for the expert view. */
export const fullNames: Names = { type: (type) => type, member: (name) => name };

/**
 * Whether a frame is the program's own code rather than .NET's. The report does not say, so this guesses from the
 * module: everything outside the System, Microsoft, mscorlib and netstandard assemblies.
 */
export const isUserFrame = (frame: { kind: string; module?: string | null }): boolean =>
    frame.kind === 'managed' && typeof frame.module === 'string' && frame.module !== '' && !/^(System|Microsoft|mscorlib|netstandard)\b/.test(frame.module);

/**
 * What a rule looks for, in one sentence, from the first sentence of its catalog description: "Reports threads that
 * wait..." becomes "Threads that wait...".
 */
export function ruleGloss(description: string): string {
    const first = /^.+?[.!?](?=\s|$)/.exec(description)?.[0] ?? description;
    const gloss = first.replace(/^Reports\s+/, '');
    return gloss.charAt(0).toUpperCase() + gloss.slice(1);
}

/**
 * A text cut after its first sentence: at the first full stop outside parentheses that a space follows, so that an
 * error quoted in parentheses stays whole. The rest is empty when the text is one sentence.
 */
export function firstSentence(text: string): [head: string, rest: string] {
    let depth = 0;
    for (let i = 0; i < text.length - 1; i++) {
        const c = text[i];
        depth += c === '(' ? 1 : c === ')' ? -1 : 0;
        if (c === '.' && depth === 0 && /\s/.test(text[i + 1] ?? '')) {
            return [text.slice(0, i + 1), text.slice(i + 1).trim()];
        }
    }

    return [text, ''];
}

const ROOT_KIND: Record<string, string> = {
    stack: 'local variable on a thread',
    'static-field': 'static field',
    'thread-static': 'thread-static field',
    handle: 'GC handle',
    'finalizer-queue': 'finalization queue',
    multiple: 'several roots',
    other: 'root of another kind',
};

/** What kind of GC root a root is, in words: `static-field` is "static field". */
export const rootKind = (kind: string): string => ROOT_KIND[kind] ?? kind;

/**
 * A root's name where it says more than its kind: the finalization queue's name only says its kind again, and a root
 * named after its kind would read twice, as "finalization queue finalization queue".
 */
export const rootName = (root: { readonly kind: string; readonly name: string | null }): string | null =>
    root.name === null || root.name.toLowerCase() === rootKind(root.kind).toLowerCase() ? null : root.name;

/** A source file by its name, or in the expert view by the path the PDB records. */
export function sourceFile(file: string, expert: boolean): string {
    return expert ? file : (file.split(/[\\/]/).at(-1) ?? file);
}
