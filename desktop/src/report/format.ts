// How the report's values read on screen: names, sizes, times and the plain words for its codes.

const integer = new Intl.NumberFormat('en-US');

export const count = (value: number): string => integer.format(value);

export const plural = (value: number, one: string, many = `${one}s`): string => `${count(value)} ${value === 1 ? one : many}`;

export function bytes(value: number): string {
    const units = ['bytes', 'KiB', 'MiB', 'GiB', 'TiB'];
    let unit = 0;
    let scaled = value;
    while (scaled >= 1024 && unit < units.length - 1) {
        scaled /= 1024;
        unit++;
    }

    return unit === 0 ? `${count(value)} bytes` : `${scaled.toFixed(1)} ${units[unit] ?? ''}`;
}

/** An HRESULT as Windows shows it: 0x80131509. */
export const hresult = (value: number): string => `0x${(value >>> 0).toString(16).toUpperCase().padStart(8, '0')}`;

/** A share in percent; one decimal near 100, so that a part short of the whole never reads as all of it. */
export function share(part: number, whole: number): string {
    if (whole <= 0) {
        return '';
    }

    const percent = (part / whole) * 100;
    return percent > 99 && percent < 100 ? `${percent.toFixed(1)}%` : `${String(Math.round(percent))}%`;
}

export const duration = (ms: number): string => (ms < 1000 ? `${String(Math.round(ms))} ms` : `${(ms / 1000).toFixed(1)} s`);

/** How long something has run, to the second: 45 s, 1 min 12 s, 2 h 5 min. */
export function elapsed(ms: number): string {
    const seconds = Math.max(0, Math.floor(ms / 1000));
    if (seconds < 60) {
        return `${String(seconds)} s`;
    }

    const minutes = Math.floor(seconds / 60);
    return minutes < 60 ? `${String(minutes)} min ${String(seconds % 60)} s` : `${String(Math.floor(minutes / 60))} h ${String(minutes % 60)} min`;
}

const moment = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });

/** A time from the report, such as when a dump was written, in this machine's time zone and language. */
export const when = (iso: string): string => moment.format(new Date(iso));

/** Splits a .NET name on the dots outside generic brackets. */
export function nameParts(name: string): string[] {
    const parts: string[] = [];
    let depth = 0;
    let part = '';
    for (const c of name) {
        if (c === '<' || c === '[') {
            depth++;
        } else if (c === '>' || c === ']') {
            depth--;
        }

        if (c === '.' && depth === 0) {
            parts.push(part);
            part = '';
        } else {
            part += c;
        }
    }

    parts.push(part);
    return parts;
}

/** A type or method name without its namespace, such as `QuoteClient.GetQuote`; other text stays as it is. */
export function shortName(name: string): string {
    if (/\s/.test(name.replace(/, /g, ','))) {
        return name;
    }

    const parts = nameParts(name);
    return parts.length > 2 ? parts.slice(-2).join('.') : name;
}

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
