import { Fragment } from 'react';

// Characters after which a .NET name, an IL operand or a path may break: a namespace or member dot, a path separator, the
// plus of a nested type, the comma of arguments, the "::" before an IL member, the bracket after an IL assembly name and
// the parenthesis that opens a signature.
const BREAK_AFTER = new Set(['.', '\\', '/', '+', ',', ':', ']', '(']);

// Characters a piece never starts with: another break character, a space, which breaks anyway, or a closing bracket.
const NO_BREAK_BEFORE = new Set([...BREAK_AFTER, ' ', ')', ']']);

// Where the browser itself breaks inside a word: after the hyphen of [rbp-0x28], or between the angle that closes a
// generic and the bracket of an array or the parenthesis of a signature, as in Task<Int32>[]. A word that holds one is
// kept whole.
const BREAKS_INSIDE = /[-?!}%]|>[[(]/;

/** The pieces of a name, an IL operand or a path, each ending at a point where it may break. */
export function breakPoints(text: string): string[] {
    const parts: string[] = [];
    let start = 0;
    for (let i = 0; i < text.length - 1; i++) {
        if (BREAK_AFTER.has(text.charAt(i)) && !NO_BREAK_BEFORE.has(text.charAt(i + 1))) {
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
                  {i > 0 && <wbr />}
                  {whole(part)}
              </Fragment>
          ));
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

/**
 * A sentence whose .NET names break at their dots rather than inside a word, as names do elsewhere; its other words,
 * numbers such as 12,000 among them, keep the breaks of text.
 */
export function NameBreaks({ text }: { text: string }) {
    return text.split(/( +)/).map((word, i) =>
        // The words never move, so their position is their identity.
        /[\w>\]]\.[A-Za-z_]/u.test(word) ? <Breakable key={i} text={word} /> : word,
    );
}
