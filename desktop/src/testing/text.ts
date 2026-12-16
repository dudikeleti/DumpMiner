// The text a person reads in markup that React rendered, for tests that render without a document.

const REFERENCE = /&(?:#x([\da-f]+)|#(\d+)|(amp|lt|gt|quot|apos));/giu;
const NAMED: Record<string, string> = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" };

/** Text with its character references decoded, each once: `&amp;lt;` reads `&lt;`. */
function decoded(text: string): string {
    return text.replace(REFERENCE, (_, hex: string | undefined, decimal: string | undefined, name: string | undefined) =>
        hex !== undefined
            ? String.fromCodePoint(Number.parseInt(hex, 16))
            : decimal !== undefined
              ? String.fromCodePoint(Number.parseInt(decimal, 10))
              : (NAMED[(name ?? '').toLowerCase()] ?? ''),
    );
}

/**
 * Reads markup as its tags and the text between them. React escapes `<`, `>`, `&` and quotes in text and in attribute
 * values, so each tag ends at the first `>` after its `<`.
 */
function read(markup: string, tag: (name: string) => string): string {
    let text = '';
    let from = 0;
    for (let open = markup.indexOf('<'); open !== -1; open = markup.indexOf('<', from)) {
        const close = markup.indexOf('>', open);
        if (close === -1) {
            break;
        }

        text += decoded(markup.slice(from, open)) + tag(/^<\/?([a-z][\w-]*)/iu.exec(markup.slice(open, close + 1))?.[1]?.toLowerCase() ?? '');
        from = close + 1;
    }

    return text + decoded(markup.slice(from));
}

/** The text of rendered markup: what lies between its tags, with character references decoded. */
export function textOf(markup: string): string {
    return read(markup, () => '');
}

/**
 * The words of rendered markup: its text with each tag read as a space, so the text of adjacent cells stays apart, and
 * runs of white space as one space. A `<wbr>` is a break point inside a word, not a space.
 */
export function wordsOf(markup: string): string {
    return read(markup, (name) => (name === 'wbr' ? '' : ' ')).replace(/\s+/gu, ' ');
}
