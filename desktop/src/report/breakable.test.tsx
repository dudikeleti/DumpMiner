import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { Breakable, breakPoints, NameBreaks } from './Breakable';

describe('breakPoints', () => {
    it('breaks a .NET name after each dot, the plus of a nested type and the comma of type arguments', () => {
        expect(breakPoints('System.Collections.Generic.Dictionary<System.Int64,Shop.Entry>+Entry[]')).toEqual([
            'System.',
            'Collections.',
            'Generic.',
            'Dictionary<System.',
            'Int64,',
            'Shop.',
            'Entry>+',
            'Entry[]',
        ]);
    });

    it('breaks a generic type after its angle only when it and the first word of its argument are long', () => {
        expect(breakPoints('System.Reactive.ObserveOnObserverLongRunning<DumpMiner.PriceChange>.Drain')).toEqual([
            'System.',
            'Reactive.',
            'ObserveOnObserverLongRunning<',
            'DumpMiner.',
            'PriceChange>.',
            'Drain',
        ]);
        expect(breakPoints('LoggingBehavior`2<ValidationBehavior`2<Orders.Order>>')).toEqual([
            'LoggingBehavior`2<',
            'ValidationBehavior`2<',
            'Orders.',
            'Order>>',
        ]);
        expect(breakPoints('<ObserveOnObserverLongRunning>k__BackingField')).toEqual(['<ObserveOnObserverLongRunning>k__BackingField']);
    });

    it('breaks an IL operand after its assembly, its dots, the "::" before the member and the parenthesis of the signature', () => {
        expect(breakPoints('void [System.Threading]System.Threading.Monitor::Enter(object, bool&)')).toEqual([
            'void [System.',
            'Threading]',
            'System.',
            'Threading.',
            'Monitor::',
            'Enter(',
            'object, bool&)',
        ]);
        expect(breakPoints('instance void Barrier::SignalAndWait()')).toEqual(['instance void Barrier::', 'SignalAndWait()']);
    });

    it('breaks a path after each separator, and a sentence nowhere a space does not already', () => {
        expect(breakPoints('C:\\Program Files\\dotnet\\System.Runtime.dll')).toEqual(['C:\\', 'Program Files\\', 'dotnet\\', 'System.', 'Runtime.', 'dll']);
        expect(breakPoints('/usr/share/dotnet/')).toEqual(['/', 'usr/', 'share/', 'dotnet/']);
        expect(breakPoints('libc.so.6!__memset_avx512_unaligned_erms+0x7a')).toEqual([
            'libc.',
            'so.',
            '6!',
            '__memset_',
            'avx512_',
            'unaligned_',
            'erms+',
            '0x7a',
        ]);
        expect(breakPoints('libcoreclr.so!WKS::gc_heap::mark_object_simple+0x4d')).toEqual([
            'libcoreclr.',
            'so!',
            'WKS::',
            'gc_',
            'heap::',
            'mark_',
            'object_',
            'simple+',
            '0x4d',
        ]);
        expect(breakPoints('class Box`1<!0>::Get')).toEqual(['class Box`1<!0>::', 'Get']);
        expect(breakPoints('<Name>k__BackingField')).toEqual(['<Name>k__BackingField']);
        // A break would split what these mean: an accessor's prefix, and a closure class's number.
        expect(breakPoints('Account.get_Balance')).toEqual(['Account.', 'get_Balance']);
        expect(breakPoints('Account.remove_Changed')).toEqual(['Account.', 'remove_Changed']);
        expect(breakPoints('ScenarioContext+<>c__DisplayClass3_0')).toEqual(['ScenarioContext+', '<>c__DisplayClass3_0']);
        expect(breakPoints('The module references it. Read here.')).toEqual(['The module references it. Read here.']);
        expect(breakPoints('Close')).toEqual(['Close']);
    });
});

describe('Breakable', () => {
    it('hides its break points from assistive technology, which would read each as a line break inside the name', () => {
        expect(renderToStaticMarkup(<Breakable text="System.String" />)).toBe('System.<wbr aria-hidden="true"/>String');
    });

    it('marks each break point and keeps whole a word the browser would break at its hyphen', () => {
        expect(renderToStaticMarkup(<Breakable text="lea rdi,[rbp-0x28]" />)).toBe('lea rdi,<wbr aria-hidden="true"/><span class="nowrap">[rbp-0x28]</span>');
        expect(renderToStaticMarkup(<Breakable text="mov rax, qword ptr [rbp-0x38]" />)).toBe('mov rax, qword ptr <span class="nowrap">[rbp-0x38]</span>');
        expect(renderToStaticMarkup(<Breakable text="System.String" />)).toBe('System.<wbr aria-hidden="true"/>String');
    });

    it("keeps whole a generic's closing angle with the array bracket or the signature's parenthesis after it", () => {
        expect(renderToStaticMarkup(<Breakable text="System.Threading.Tasks.Task<System.Int32>[]" />)).toBe(
            'System.<wbr aria-hidden="true"/>Threading.<wbr aria-hidden="true"/>Tasks.<wbr aria-hidden="true"/>Task&lt;System.<wbr aria-hidden="true"/><span class="nowrap">Int32&gt;[]</span>',
        );
        expect(renderToStaticMarkup(<Breakable text="Func<Int32>(Int32)" />)).toBe(
            '<span class="nowrap">Func&lt;Int32&gt;(</span><wbr aria-hidden="true"/>Int32)',
        );
        expect(renderToStaticMarkup(<Breakable text="List<Int32>" />)).toBe('List&lt;Int32&gt;');
    });

    it('marks a word longer than a line of a narrow window, which may break where it stands in text', () => {
        expect(renderToStaticMarkup(<Breakable text={`App.${'N'.repeat(29)}>[]`} />)).toContain('<span class="nowrap">');
        expect(renderToStaticMarkup(<Breakable text={`App.${'N'.repeat(30)}>[]`} />)).toContain('<span class="nowrap long">');
    });
});

describe('NameBreaks', () => {
    it('breaks only the names of a sentence, and keeps the text between two names one string', () => {
        const parts = NameBreaks({ text: 'The finalizer thread waits in System.Threading.Monitor.Wait for Shop.Account, 2 times.' });
        expect(parts.filter((part) => typeof part === 'string')).toEqual(['The finalizer thread waits in ', ' for ', ' 2 times.']);
        expect(renderToStaticMarkup(<p>{parts}</p>)).toBe(
            '<p>The finalizer thread waits in System.<wbr aria-hidden="true"/>Threading.<wbr aria-hidden="true"/>Monitor.<wbr aria-hidden="true"/>Wait for Shop.<wbr aria-hidden="true"/>Account, 2 times.</p>',
        );
    });

    it('leaves a sentence without a name whole, a number such as 12,000 and an ending dot included', () => {
        expect(NameBreaks({ text: 'It kept 12,000 objects more. Nothing else grew.' })).toEqual(['It kept 12,000 objects more. Nothing else grew.']);
    });
});
