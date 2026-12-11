import type { ReactNode } from 'react';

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
