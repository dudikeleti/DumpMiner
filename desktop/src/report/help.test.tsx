import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { RuleCatalog } from '../host/protocol';
import goldenCatalog from '../../../tests/golden/0.2/rule-catalog.json';
import { Help } from './Help';

const catalog = goldenCatalog as unknown as RuleCatalog;

describe('Help', () => {
    it('renders paragraphs, bulleted lists and inline code', () => {
        const markup = renderToStaticMarkup(<Help markdown={'Read the `Task` first.\n\n- One item.\n- Two `x` items.\n\nLast.'} />);
        expect(markup).toBe('<p>Read the <code>Task</code> first.</p><ul><li>One item.</li><li>Two <code>x</code> items.</li></ul><p>Last.</p>');
    });

    it('shows text that looks like markup as text', () => {
        expect(renderToStaticMarkup(<Help markdown={'Use `<T>` and <b>.'} />)).toBe('<p>Use <code>&lt;T&gt;</code> and &lt;b&gt;.</p>');
    });

    it("renders every rule's sections without leaving a backtick or a list marker as text", () => {
        for (const rule of catalog.rules) {
            for (const section of [rule.whatToDo, rule.whenItCanBeWrong]) {
                expect(section).toBeTruthy();
                const markup = renderToStaticMarkup(<Help markdown={section ?? ''} />);
                expect(markup).not.toContain('`');
                expect(markup).not.toMatch(/<p>- /);
            }
        }
    });
});
