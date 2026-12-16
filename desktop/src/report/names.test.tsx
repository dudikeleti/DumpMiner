import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import { setExpert } from '../app/expert';
import { textOf } from '../testing/text';
import { MemberName, TypeName } from './names';

describe('the names of types and methods', () => {
    afterEach(() => {
        setExpert(false);
    });

    it('writes a type as C# does, with its full name as the title, and in full in the expert view', () => {
        const type = 'System.Collections.Generic.Dictionary<System.String, Shop.Banking.Account>';
        const plain = renderToStaticMarkup(<TypeName type={type} />);
        expect(textOf(plain)).toBe('Dictionary<string, Account>');
        expect(plain).toContain('title="System.Collections.Generic.Dictionary&lt;System.String, Shop.Banking.Account&gt;"');

        setExpert(true);
        const expert = renderToStaticMarkup(<TypeName type={type} />);
        expect(textOf(expert)).toBe(type);
        expect(expert).not.toContain('title=');
    });

    it('writes a method after its type as C# writes it, and in full in the expert view', () => {
        const method = 'DumpMiner.Corpus.Scenarios.DeadlockScenario+<>c__DisplayClass26_1.<Run>b__0';
        expect(textOf(renderToStaticMarkup(<MemberName name={method} />))).toBe('DeadlockScenario.<>c__DisplayClass26_1.<Run>b__0');
        setExpert(true);
        expect(textOf(renderToStaticMarkup(<MemberName name={method} />))).toBe(method);
    });

    it('gives a name C# writes the same way no title', () => {
        expect(renderToStaticMarkup(<TypeName type="Account" />)).not.toContain('title=');
    });
});
