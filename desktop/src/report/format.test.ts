import { describe, expect, it } from 'vitest';
import { bytes, duration, firstSentence, isUserFrame, nameParts, plural, rootKind, rootName, ruleGloss, shortName } from './format';

describe('format', () => {
    it('gives a root’s name only where it says more than the root’s kind', () => {
        expect(rootName({ kind: 'static-field', name: 'Shop.Cache.Items' })).toBe('Shop.Cache.Items');
        expect(rootName({ kind: 'stack', name: null })).toBeNull();
        expect(rootKind('finalizer-queue')).toBe('finalization queue');
        expect(rootName({ kind: 'finalizer-queue', name: 'finalization queue' })).toBeNull();
    });

    it('counts with a separator and a plural', () => {
        expect(plural(1, 'thread')).toBe('1 thread');
        expect(plural(12_345, 'thread')).toBe('12,345 threads');
        expect(plural(2, 'child', 'children')).toBe('2 children');
    });

    it('scales sizes in powers of 1024', () => {
        expect(bytes(1023)).toBe('1,023 bytes');
        expect(bytes(1536)).toBe('1.5 KiB');
        expect(bytes(64 * 1024 * 1024)).toBe('64.0 MiB');
    });

    it('shows short times in milliseconds and long ones in seconds', () => {
        expect(duration(12.4)).toBe('12 ms');
        expect(duration(1250)).toBe('1.3 s');
    });

    it('splits names only on dots outside generic arguments', () => {
        expect(nameParts('System.Collections.Generic.Dictionary<System.String, Shop.Item>.Add')).toEqual([
            'System',
            'Collections',
            'Generic',
            'Dictionary<System.String, Shop.Item>',
            'Add',
        ]);
        expect(shortName('Shop.Quotes.QuoteClient.GetQuote')).toBe('QuoteClient.GetQuote');
        expect(shortName('Shop.Cache')).toBe('Shop.Cache');
        expect(shortName('not a type name')).toBe('not a type name');
    });

    it('takes managed frames outside the .NET assemblies as the program own code', () => {
        expect(isUserFrame({ kind: 'managed', module: 'Shop.dll' })).toBe(true);
        expect(isUserFrame({ kind: 'managed', module: 'System.Private.CoreLib.dll' })).toBe(false);
        expect(isUserFrame({ kind: 'managed', module: 'Microsoft.Extensions.Http.dll' })).toBe(false);
        expect(isUserFrame({ kind: 'managed', module: null })).toBe(false);
        expect(isUserFrame({ kind: 'native', module: 'Shop.dll' })).toBe(false);
    });

    it('glosses a rule by the first sentence of its description', () => {
        expect(ruleGloss('Reports threads that wait on each other. In a crash dump this is rare.')).toBe('Threads that wait on each other.');
        expect(ruleGloss('Finds Shop.Cache growth')).toBe('Finds Shop.Cache growth');
    });

    it('cuts a text after its first sentence, but not inside parentheses', () => {
        expect(firstSentence('The dump was not analysed (the engine said: no D.L.L. found. Retry.). Copy the file. Then open it again.')).toEqual([
            'The dump was not analysed (the engine said: no D.L.L. found. Retry.).',
            'Copy the file. Then open it again.',
        ]);
        expect(firstSentence('Version 11.0.1 is missing.')).toEqual(['Version 11.0.1 is missing.', '']);
    });
});
