import { describe, expect, it } from 'vitest';
import goldenDecompile from '../../../tests/golden/1.2/decompile-report.json';
import { lexCSharp, type CSharpKind } from './csharp';

/** The pieces of a kind, by their text. */
const of = (code: string, kind: CSharpKind) =>
    lexCSharp(code)
        .filter((t) => t.kind === kind)
        .map((t) => t.text);

const SAMPLE = `using System;
#nullable enable
namespace Shop.Pricing
{
    /// <summary>Prices.</summary>
    [Serializable]
    public sealed class PriceWidget<T> : IDisposable where T : class, new()
    {
        private readonly object _sync = new object();
        private Dictionary<string, List<int>> _cache;
        public int Count { get; private set; }
        public string Name => $"widget {Count}";
        public event EventHandler? Changed;

        public PriceWidget(int retries = 3)
        {
            var label = "prices";
            Load(label, 0x1F, 1.5e-3, 10UL);
        }

        public void Refresh(int retries = 3)
        {
            lock (_sync) _cache.Load("prices"); /* inline */
        }

        private static T Make<TItem>(TItem item) where TItem : struct => default;
    }

    public enum Tier : byte { Low = 1, High }
}
`;

describe('lexCSharp', () => {
    it('gives back the code it lexed, piece by piece', () => {
        for (const code of [SAMPLE, goldenDecompile.code, '', '"unterminated', '$"{x', '@"a""', '/* open', "'", '$$"""{{{x}}}"""', '}}}{{']) {
            expect(
                lexCSharp(code)
                    .map((t) => t.text)
                    .join(''),
            ).toBe(code);
        }
    });

    it('colors no keyword, and leaves the names code uses as text', () => {
        expect(of(SAMPLE, 'keyword')).toEqual(expect.arrayContaining(['public', 'class', 'lock', 'var', 'new', 'void']));
        expect(of(SAMPLE, 'identifier')).toEqual(expect.arrayContaining(['System', 'IDisposable', 'Load', 'label', '_sync']));
    });

    it('marks the names declarations define: types, members, constructors and enum members, and nothing in code', () => {
        expect(of(SAMPLE, 'definition')).toEqual([
            'PriceWidget',
            '_sync',
            '_cache',
            'Count',
            'Name',
            'Changed',
            'PriceWidget',
            'Refresh',
            'Make',
            'Tier',
            'Low',
            'High',
        ]);
    });

    it('finds the method the decompiler writes for a frame', () => {
        expect(of(goldenDecompile.code, 'definition')).toEqual(['Transfer']);
        expect(of(goldenDecompile.code, 'number')).toEqual(['1m', '1m']);
    });

    it('reads numbers in every form C# writes them', () => {
        expect(of('x = 42 + 0x1F_FF + 0b1010u + 1_000L + 1.5e-3 + .5f + 2.0m + 1..5;', 'number')).toEqual([
            '42',
            '0x1F_FF',
            '0b1010u',
            '1_000L',
            '1.5e-3',
            '.5f',
            '2.0m',
            '1',
            '5',
        ]);
        expect(of('Item1 + x2', 'number')).toEqual([]);
    });

    it('reads strings with escapes, verbatim strings, characters and UTF-8 literals', () => {
        expect(of(String.raw`a("say \"hi\"", 'x', '\'', @"C:\dir ""q""", "b"u8);`, 'string')).toEqual([
            String.raw`"say \"hi\""`,
            "'x'",
            String.raw`'\''`,
            String.raw`@"C:\dir ""q"""`,
            '"b"u8',
        ]);
        expect(of('"a" // "not a string"', 'string')).toEqual(['"a"']);
        expect(of('"a\nb"', 'string')).toEqual(['"a', '"']);
        expect(of('@"a\nb"', 'string')).toEqual(['@"a\nb"']);
    });

    it('reads raw strings, which end at as many quotes as open them', () => {
        expect(of('x = """\n  say "hi" and ""twice""\n  """;', 'string')).toEqual(['"""\n  say "hi" and ""twice""\n  """']);
        expect(of('x = """"a """ b"""";', 'string')).toEqual(['""""a """ b""""']);
    });

    it('lexes the code in the holes of interpolated strings, apart from their text and format', () => {
        const tokens = lexCSharp('$"{name,5}: {total:N2} {{braces}} {(ok ? "yes" : "no")} {global::System.Math.PI}"');
        expect(tokens.filter((t) => t.kind === 'string').map((t) => t.text)).toEqual(['$"{', '}: {', ':N2} {{braces}} {', '"yes"', '"no"', '} {', '}"']);
        expect(tokens.filter((t) => t.kind === 'identifier').map((t) => t.text)).toEqual(['name', 'total', 'ok', 'System', 'Math', 'PI']);
        expect(tokens.filter((t) => t.kind === 'number').map((t) => t.text)).toEqual(['5']);
        expect(of('$@"{a}\n""{b}"""', 'identifier')).toEqual(['a', 'b']);
        expect(of('@$"{a}"', 'identifier')).toEqual(['a']);
        expect(of('$"outer {$"inner {x}"}"', 'identifier')).toEqual(['x']);
    });

    it('opens a hole of a raw interpolated string at as many braces as it has $', () => {
        const tokens = lexCSharp('$$"""{"a": {{value}}, "b": {}}"""');
        expect(tokens.filter((t) => t.kind === 'identifier').map((t) => t.text)).toEqual(['value']);
        expect(tokens.filter((t) => t.kind === 'string').map((t) => t.text)).toEqual(['$$"""{"a": {{', '}}, "b": {}}"""']);
    });

    it('reads comments and preprocessor lines, and a # elsewhere is not one', () => {
        expect(of('a; // one\n/* two\n lines */ b;\n/// <doc/>', 'comment')).toEqual(['// one', '/* two\n lines */', '/// <doc/>']);
        expect(of('#region Fields\n  #if DEBUG\nx = 1; # not\n#endregion', 'preprocessor')).toEqual(['#region Fields', '#if DEBUG', '#endregion']);
    });

    it('tells punctuation from operators, which are not dimmed', () => {
        expect(of('a.b(c[0], d); { }', 'punctuation')).toEqual(['.', '(', '[', ']', ',', ')', ';', '{', '}']);
        expect(of('x = !a && b >= c ?? d;', 'operator')).toEqual(['=', '!', '&&', '>=', '??']);
    });

    it('takes a verbatim identifier for a name, not a keyword', () => {
        expect(of('{ return @class; }', 'identifier')).toEqual(['@class']);
        expect(of('int @class;', 'definition')).toEqual(['@class']);
    });
});
