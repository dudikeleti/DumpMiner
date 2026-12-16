import type { ReactNode } from 'react';
import { reasonText } from './reasons';

/**
 * A section of a rule's documentation as the rule catalog gives it: Markdown limited to paragraphs, bulleted lists
 * and inline code, with each paragraph and list item on one line and an empty line between blocks. The tests of the
 * catalog reject anything else, so nothing more is rendered here.
 */
export function Help({ markdown }: { markdown: string }) {
    return markdown.split('\n\n').map((block, i) =>
        block.startsWith('- ') ? (
            <ul key={i}>
                {block.split('\n').map((item, j) => (
                    <li key={j}>{inline(item.replace(/^- /, ''))}</li>
                ))}
            </ul>
        ) : (
            <p key={i}>{inline(block)}</p>
        ),
    );
}

/** A line whose spans between backticks are code. */
function inline(text: string): ReactNode[] {
    return text.split('`').map((part, i) => (i % 2 === 1 ? <code key={i}>{part}</code> : part));
}

/**
 * A section of a rule's documentation in the words of the plain view, which hides check IDs: a check by its name rather
 * than its ID, "check" rather than "rule", and what an outcome means rather than its code. Anything else is left as it is.
 */
export function plainHelp(markdown: string, titleOf: (ruleId: string) => string | undefined): string {
    return markdown
        .replace(
            /its outcome is `inconclusive` with (?:reason|`reasonCode`) `([a-z-]+)`/g,
            (_, code: string) => `it cannot decide, because ${reasonText(code)}`,
        )
        .replace(/the reason of a ruled-out result|the `ruled-out` message/g, 'the message that rules the problem out')
        .replace(/ \(`[a-z]+(?:-[a-z]+)+`\)/g, '')
        .replace(/\b([Tt])(he|his) rule\b/g, '$1$2 check')
        .replace(/\bDM\d{4}\b/g, (id: string, at: number, text: string) => {
            const title = titleOf(id);
            if (title === undefined) {
                return id;
            }

            const before = text.slice(0, at);
            const starts = before === '' || /(?:^|\n)(?:- )?$|[.!?] $/.test(before);
            return `${starts ? 'The' : 'the'} ${title} check`;
        });
}
