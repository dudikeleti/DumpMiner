import { describe, expect, it } from 'vitest';
import {
    bytes,
    csharpMember,
    csharpName,
    duration,
    firstSentence,
    isUserFrame,
    nameParts,
    plural,
    rootKind,
    rootName,
    share,
    ruleGloss,
    storedShortMember,
    storedShortName,
} from './format';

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
        expect(bytes(1023)).toBe('1,023\u00a0bytes');
        expect(bytes(1536)).toBe('1.5\u00a0KiB');
        expect(bytes(64 * 1024 * 1024)).toBe('64.0\u00a0MiB');
        expect(bytes(1)).toBe('1\u00a0byte');
    });

    it('gives a share as the number it is, when that is a decimal', () => {
        expect(share(0.29, 1, 1)).toBe('29.0%');
    });

    it('gives a size that rounds up to a unit in that unit', () => {
        expect(bytes(1024 * 1024 - 1)).toBe('1.0\u00a0MiB');
        expect(bytes(1023.9 * 1024)).toBe('1023.9\u00a0KiB');
        expect(bytes(1024 ** 3 - 1)).toBe('1.0\u00a0GiB');
    });

    it('rounds a share down, and never to nothing or to the whole', () => {
        expect(share(1, 2)).toBe('50%');
        expect(share(987, 1000)).toBe('98%');
        expect(share(999_999, 1_000_000)).toBe('99%');
        expect(share(5, 5)).toBe('100%');
        expect(share(1, 1000)).toBe('<1%');
        expect(share(0, 1000)).toBe('0%');
        expect(share(1, 0)).toBe('');
        expect(share(0.9996, 1, 1)).toBe('99.9%');
        expect(share(0.0004, 1, 1)).toBe('<0.1%');
    });

    it('shows short times in milliseconds and long ones in seconds', () => {
        expect(duration(12.4)).toBe('12\u00a0ms');
        expect(duration(1250)).toBe('1.3\u00a0s');
        expect(duration(999.6)).toBe('1.0\u00a0s');
    });

    it('splits names only on dots outside generic arguments', () => {
        expect(nameParts('System.Collections.Generic.Dictionary<System.String, Shop.Item>.Add')).toEqual([
            'System',
            'Collections',
            'Generic',
            'Dictionary<System.String, Shop.Item>',
            'Add',
        ]);
        expect(nameParts('System.Collections.Generic.Dictionary<System.String, System.Int32[,]>+Entry', '+')).toEqual([
            'System.Collections.Generic.Dictionary<System.String, System.Int32[,]>',
            'Entry',
        ]);
    });

    it('writes a type as C# does: no namespaces, keywords for the built-in types, nested types after a dot', () => {
        expect(csharpName('System.Collections.Generic.List<System.Byte[]>')).toBe('List<byte[]>');
        expect(csharpName('System.Threading.Tasks.Task<System.Byte[]>')).toBe('Task<byte[]>');
        expect(csharpName('System.Collections.Generic.Dictionary<System.String, System.Collections.Generic.List<System.Int32>>')).toBe(
            'Dictionary<string, List<int>>',
        );
        expect(csharpName('System.Collections.Generic.Dictionary<System.Int64,Shop.Entry>+Entry[]')).toBe('Dictionary<long, Entry>.Entry[]');
        expect(csharpName('System.Int32[,]')).toBe('int[,]');
        expect(csharpName('System.Byte*')).toBe('byte*');
        expect(csharpName('System.Object')).toBe('object');
        expect(csharpName('System.IntPtr')).toBe('nint');
        expect(csharpName('System.Threading.Lock')).toBe('Lock');
        expect(csharpName('Shop.Banking.Account')).toBe('Account');
        expect(csharpName('System.Buffers.SharedArrayPool<System.Byte>')).toBe('SharedArrayPool<byte>');
        expect(csharpName('Free')).toBe('Free');
    });

    it('keeps the names the compiler makes, after the type they are nested in', () => {
        expect(csharpName('DumpMiner.Corpus.Scenarios.DeadlockScenario+<>c__DisplayClass26_1')).toBe('DeadlockScenario.<>c__DisplayClass26_1');
        expect(csharpName('Shop.Mail.Sender+<SendReceiptAsync>d__0')).toBe('Sender.<SendReceiptAsync>d__0');
        expect(csharpName('Shop.Repository+<LoadAsync>d__5<System.Int32>')).toBe('Repository.<LoadAsync>d__5<int>');
        expect(csharpName('<PrivateImplementationDetails>')).toBe('<PrivateImplementationDetails>');
    });

    it('writes a method or a field after its type as C# writes it', () => {
        expect(csharpMember('Shop.Quotes.QuoteClient.GetQuote')).toBe('QuoteClient.GetQuote');
        expect(csharpMember('System.Collections.Generic.Dictionary<System.String, Shop.Item>.Add')).toBe('Dictionary<string, Item>.Add');
        expect(csharpMember('Shop.Quotes.QuoteClient+<>c__DisplayClass4_0.<Prefetch>b__0')).toBe('QuoteClient.<>c__DisplayClass4_0.<Prefetch>b__0');
        expect(csharpMember('Shop.Banking.Account..ctor')).toBe('Account..ctor');
        expect(csharpMember('Shop.Repository.Load<System.Int32>')).toBe('Repository.Load<int>');
        expect(csharpMember('Shop.Sessions.SessionCache.Sessions')).toBe('SessionCache.Sessions');
        expect(csharpMember('Main')).toBe('Main');
    });

    it('shortens a name as the runtime stores it by its namespaces only, for the labels of the expert view', () => {
        expect(storedShortName('System.Delegate+Wrapper[]')).toBe('Delegate+Wrapper[]');
        expect(storedShortName('System.Byte[]')).toBe('Byte[]');
        expect(storedShortName('System.EventHandler<System.Decimal>')).toBe('EventHandler<Decimal>');
        expect(storedShortName('System.Collections.Generic.Dictionary<System.String, Shop.Item>')).toBe('Dictionary<String, Item>');
        expect(storedShortName('Shop.Repository+<LoadAsync>d__5<System.Int32>')).toBe('Repository+<LoadAsync>d__5<Int32>');
        expect(storedShortMember('Shop.Pricing.PriceFeed.PriceChanged')).toBe('PriceFeed.PriceChanged');
        expect(storedShortMember('Shop.Quotes.QuoteClient+<>c__DisplayClass4_0.<Prefetch>b__0')).toBe('QuoteClient+<>c__DisplayClass4_0.<Prefetch>b__0');
        expect(storedShortName('not a type name')).toBe('not a type name');
    });

    it('leaves text that is not a name as it is', () => {
        expect(csharpName('not a type name')).toBe('not a type name');
        expect(csharpMember('finalization queue')).toBe('finalization queue');
        expect(csharpName('0x7f3a29c0b088')).toBe('0x7f3a29c0b088');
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
