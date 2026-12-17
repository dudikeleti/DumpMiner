import { Fragment, type ReactNode } from 'react';

// Characters after which a .NET name, an IL operand or a path may break: a namespace or member dot, a path separator, the
// plus of a nested type, the comma of arguments, the "::" before an IL member or a C++ name's member, the bracket after
// an IL assembly name and the parenthesis that opens a signature.
const BREAK_AFTER = new Set(['.', '\\', '/', '+', ',', ':', ']', '(']);

// In a native frame's name, module!function: after the "!" before the function, and after an underscore between two
// letters or digits, as in __memset_avx2_unaligned_erms, a C function's name that has no other point to break at. An
// IL generic parameter such as !0, and an underscore that starts or ends a name or doubles, are no such point.
const NATIVE_BREAK = /^(![A-Za-z_]|[A-Za-z0-9]_[A-Za-z0-9])$/;

// Characters a piece never starts with: another break character, a space, which breaks anyway, or a closing bracket.
const NO_BREAK_BEFORE = new Set([...BREAK_AFTER, '!', ' ', ')', ']']);

// Where the browser itself breaks inside a word: after the hyphen of [rbp-0x28], or between the angle that closes a
// generic and the bracket of an array or the parenthesis of a signature, as in Task<Int32>[]. A word that holds one is
// kept whole.
const BREAKS_INSIDE = /[-?!}%]|>[[(]/;

/** The pieces of a name, an IL operand or a path, each ending at a point where it may break. */
export function breakPoints(text: string): string[] {
    const parts: string[] = [];
    let start = 0;
    for (let i = 0; i < text.length - 1; i++) {
        const after = BREAK_AFTER.has(text.charAt(i)) || NATIVE_BREAK.test(text.slice(i, i + 2)) || (i > 0 && NATIVE_BREAK.test(text.slice(i - 1, i + 2)));
        if (after && !NO_BREAK_BEFORE.has(text.charAt(i + 1))) {
            parts.push(text.slice(start, i + 1));
            start = i + 1;
        }
    }

    parts.push(text.slice(start));
    return parts;
}

/**
 * A long .NET name or path that breaks only at its own break points (see breakPoints), never inside a word: table
 * cells and buttons keep words whole (styles.css), so without these points a name such as
 * System.Collections.Concurrent would widen its column as one word.
 */
export function Breakable({ text }: { text: string }) {
    const parts = breakPoints(text);
    return parts.length === 1
        ? whole(text)
        : parts.map((part, i) => (
              // The pieces never move, so their position is their identity.
              <Fragment key={i}>
                  {i > 0 && <BreakPoint />}
                  {whole(part)}
              </Fragment>
          ));
}

/**
 * A point where a line may break inside a name, kept out of the accessibility tree: Chrome reads a `<wbr>` as a line
 * break, so a name such as System.<wbr>String would be read and named "System. String".
 */
export function BreakPoint() {
    return <wbr aria-hidden="true" />;
}

// A piece whose words the browser could break inside, with those words kept whole; the spaces still break.
function whole(piece: string) {
    return BREAKS_INSIDE.test(piece)
        ? piece.split(/( +)/).map((word, i) =>
              BREAKS_INSIDE.test(word) ? (
                  <span key={i} className="nowrap">
                      {word}
                  </span>
              ) : (
                  word
              ),
          )
        : piece;
}

// A word of a sentence that holds a .NET name: a dot between a letter, digit, bracket or generic's angle and a letter.
const NAME = /([^ ]*[\w>\]]\.[A-Za-z_][^ ]*)/u;

/**
 * A sentence whose .NET names break at their dots rather than inside a word, as names do elsewhere; its other words,
 * numbers such as 12,000 among them, keep the breaks of text. The text between two names stays one string.
 */
export function NameBreaks({ text }: { text: string }): ReactNode[] {
    // Split around each name, so the names are the odd parts; the parts never move, so their position is their identity.
    return text
        .split(NAME)
        .map((part, i) => (i % 2 === 1 ? <Breakable key={i} text={part} /> : part))
        .filter((part) => part !== '');
}

/** Text that breaks only at its spaces, not at the hyphen in a word such as "fully-initialized" or "Transfer-1". */
export function Words({ text }: { text: string }) {
    return text.split(' ').map((word, i) => (
        <Fragment key={i}>
            {i > 0 && ' '}
            <span className="nowrap">{word}</span>
        </Fragment>
    ));
}
