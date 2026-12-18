/// <reference types="node" />
import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { contrast, DEFICIENCIES, distance, inSrgb, mix, seenWith, type Oklch } from './color';

const folder = fileURLToPath(new URL('.', import.meta.url));
const themes = readdirSync(folder)
    .filter((file) => file.endsWith('.css'))
    .map((file) => ({ file, css: readFileSync(`${folder}/${file}`, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '') }));

/** A theme's tones, the colors it names, and the token or tone each of its tokens reads. */
function palette(css: string) {
    const tones = new Map<string, Oklch>();
    const reads = new Map<string, string>();
    const mixes: [name: string, one: string, share: number, other: string][] = [];
    for (const [, name = '', value = ''] of css.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)) {
        const color = /^oklch\(([\d.]+) ([\d.]+) ([\d.]+)(?: \/ [\d.]+)?\)$/.exec(value);
        const read = /^var\((--[\w-]+)\)$/.exec(value);
        const mixed = /^color-mix\(in oklab, var\((--[\w-]+)\) ([\d.]+)%, var\((--[\w-]+)\)\)$/.exec(value);
        if (color !== null) {
            tones.set(name, [Number(color[1]), Number(color[2]), Number(color[3])]);
        } else if (read?.[1] !== undefined) {
            reads.set(name, read[1]);
        } else if (mixed !== null) {
            mixes.push([name, mixed[1] ?? '', Number(mixed[2]) / 100, mixed[3] ?? '']);
        }
    }

    // A mix of two of the theme's tones, such as a step of the treemap's ramp, is a color the theme names too.
    for (const [name, one, share, other] of mixes) {
        const [a, b] = [tones.get(one), tones.get(other)];
        if (a !== undefined && b !== undefined) {
            tones.set(name, mix(a, b, share));
        }
    }

    /** The tone a token comes to, through the tokens it reads. */
    const tone = (token: string): string => {
        const next = reads.get(token);
        return next === undefined ? token : tone(next);
    };
    const color = (token: string) => {
        const found = tones.get(tone(token));
        if (found === undefined) {
            throw new Error(`${token} is not one of the theme's tones.`);
        }

        return found;
    };
    return { tones, tone, color };
}

const SURFACES = ['--surface-page', '--surface-raised', '--surface-sunken'];

/** The treemap's steps, from an owner at the top to one five levels down. */
const RAMP = [1, 2, 3, 4, 5].map((step) => `--viz-ramp-${String(step)}`);

/** Text, at 4.5:1 (WCAG 1.4.3), on what it is drawn on. */
const TEXT: [string[], string[]][] = [
    [['--text', '--text-quiet', '--claim', '--cause', '--ok', '--warn', '--error', '--placeholder'], SURFACES],
    [['--text-on-claim'], ['--claim', '--claim-hover', '--claim-pressed']],
    [
        ['--text', '--claim'],
        ['--claim-wash', '--ai-mark', '--selection-bg'],
    ],
    [['--text', '--text-quiet', '--cause'], ['--cause-wash']],
    [['--text', '--text-quiet', '--warn'], ['--warn-wash']],
    [['--text', '--text-quiet', '--error'], ['--error-wash']],
    [['--text'], ['--viz-other']],
    // A tile of the treemap, whose labels, sizes and links are all in ink.
    [['--text'], RAMP],
    // The parts of an object's memory layout, whose bytes and names are in ink, quiet ink for padding.
    [['--text'], ['--layout-runtime', '--layout-value']],
    // A set bit of the header word.
    [['--layout-bit-set-text'], ['--layout-bit-set']],
];

/** The edges of controls, the focus ring and the line under what the AI cited, at 3:1 (WCAG 1.4.11), on every surface. */
const EDGES = ['--edge', '--focus-ring', '--ai-mark-edge'];

/** The washes that say something: the cause's, a warning's (a likely cause, a partial analysis) and what the AI cited. */
const WASHES = ['--cause-wash', '--warn-wash', '--ai-mark'];

describe.each(themes)("$file's palette", ({ css }) => {
    const { tones, tone, color } = palette(css);

    it('names its colors as tones in OKLCH, each inside sRGB', () => {
        expect(tones.size).toBeGreaterThan(10);
        expect([...tones].filter(([, value]) => !inSrgb(value)).map(([name]) => name)).toEqual([]);
    });

    it.each(TEXT.flatMap(([texts, grounds]) => texts.flatMap((text) => grounds.map((ground) => [text, ground]))))('reads %s on %s at 4.5:1', (text, ground) => {
        expect(contrast(color(text), color(ground))).toBeGreaterThanOrEqual(4.5);
    });

    it.each(EDGES.flatMap((edge) => SURFACES.map((surface) => [edge, surface])))('draws %s on %s at 3:1', (edge, surface) => {
        expect(contrast(color(edge), color(surface))).toBeGreaterThanOrEqual(3);
    });

    // 2 apart in OKLab is about the least difference one sees side by side, and 5 is plain to see: a card that warns,
    // or a name the AI cited, must not look like any other panel, and a likely cause must not look like the cause.
    it.each(['--warn-wash', '--ai-mark'].flatMap((wash) => SURFACES.map((surface) => [wash, surface])))(
        'keeps %s 5 apart in OKLab from %s',
        (wash, surface) => {
            expect(distance(color(wash), color(surface))).toBeGreaterThanOrEqual(5);
        },
    );

    it.each(WASHES.flatMap((one, index) => WASHES.slice(index + 1).map((other) => [one, other])))('tells %s from %s, 5 apart in OKLab', (one, other) => {
        expect(distance(color(one), color(other))).toBeGreaterThanOrEqual(5);
    });

    it("draws DumpMiner's own errors apart from the cause's colors", () => {
        expect(distance(color('--error'), color('--cause'))).toBeGreaterThanOrEqual(20);
        expect(tone('--error-wash')).not.toBe(tone('--cause-wash'));
    });

    it("marks what the AI cited apart from a warning's colors", () => {
        expect(tone('--ai-mark')).not.toBe(tone('--warn-wash'));
        expect(tone('--ai-mark-edge')).not.toBe(tone('--warn'));
    });

    describe("a chart's colors", () => {
        /** The colors of a chart's parts, which the composition bar draws side by side. */
        const PARTS = [1, 2, 3, 4, 5, 6].map((part) => `--viz-cat-${String(part)}`);
        const pairs = PARTS.flatMap((one, index) => PARTS.slice(index + 1).map((other) => [one, other]));

        it.each(PARTS)('draws %s 25 apart in OKLab from the page', (part) => {
            expect(distance(color(part), color('--surface-page'))).toBeGreaterThanOrEqual(25);
        });

        it.each(PARTS.flatMap((part) => ['--claim', '--cause'].map((meaning) => [part, meaning])))('keeps %s 12 apart in OKLab from %s', (part, meaning) => {
            expect(distance(color(part), color(meaning))).toBeGreaterThanOrEqual(12);
        });

        // A part is a graphical object: WCAG 1.4.11 asks 3:1 against what is next to it, the page, from the part or from
        // the edge the theme draws around every part.
        it.each(PARTS)('draws %s, or its edge, at 3:1 against the page', (part) => {
            const edged = tone('--viz-cat-edge') !== '--viz-cat-edge';
            const page = color('--surface-page');
            expect(Math.max(contrast(color(part), page), edged ? contrast(color('--viz-cat-edge'), page) : 0)).toBeGreaterThanOrEqual(3);
        });

        it.each(PARTS)('reads the label on %s at 4.5:1', (part) => {
            expect(contrast(color(`${part}-label`), color(part))).toBeGreaterThanOrEqual(4.5);
        });

        it.each(pairs)('tells %s from %s, 8 apart in OKLab', (one, other) => {
            expect(distance(color(one), color(other))).toBeGreaterThanOrEqual(8);
        });

        it.each(Object.keys(DEFICIENCIES) as (keyof typeof DEFICIENCIES)[])('tells every two parts apart with %s, 5 apart in OKLab', (deficiency) => {
            const closest = Math.min(...pairs.map(([one = '', other = '']) => distance(seenWith(color(one), deficiency), seenWith(color(other), deficiency))));
            expect(closest).toBeGreaterThanOrEqual(5);
        });
    });

    describe("a memory layout's parts", () => {
        /**
         * The fills of an object's bytes: the runtime's own (header, method table, lengths), a value, and a reference,
         * which is a link. Padding is the page, striped.
         */
        const FILLS = ['--layout-runtime', '--layout-value', '--claim-wash'];
        const pairs = FILLS.flatMap((one, index) => FILLS.slice(index + 1).map((other) => [one, other]));

        // Every part is also named next to its bytes, so color is not the only way to tell them apart (WCAG 1.4.1), but
        // the map is read by its fills: they are held apart as a chart's parts are.
        it.each(pairs)('tells %s from %s, 8 apart in OKLab', (one, other) => {
            expect(distance(color(one), color(other))).toBeGreaterThanOrEqual(8);
        });

        it.each(Object.keys(DEFICIENCIES) as (keyof typeof DEFICIENCIES)[])('tells every two fills apart with %s, 5 apart in OKLab', (deficiency) => {
            const closest = Math.min(...pairs.map(([one = '', other = '']) => distance(seenWith(color(one), deficiency), seenWith(color(other), deficiency))));
            expect(closest).toBeGreaterThanOrEqual(5);
        });

        it.each(FILLS)('draws %s 3 apart in OKLab from the page', (fill) => {
            expect(distance(color(fill), color('--surface-page'))).toBeGreaterThanOrEqual(3);
        });

        // A set bit of the header word, drawn under the map, is marked so that it reads as no part's fill.
        it.each(FILLS)('tells a set bit from %s, 8 apart in OKLab', (fill) => {
            expect(distance(color('--layout-bit-set'), color(fill))).toBeGreaterThanOrEqual(8);
        });

        it.each(Object.keys(DEFICIENCIES) as (keyof typeof DEFICIENCIES)[])('tells a set bit from every fill with %s, 5 apart in OKLab', (deficiency) => {
            const closest = Math.min(...FILLS.map((fill) => distance(seenWith(color('--layout-bit-set'), deficiency), seenWith(color(fill), deficiency))));
            expect(closest).toBeGreaterThanOrEqual(5);
        });
    });

    describe("the treemap's ramp", () => {
        // An owner at the top reads as a fill, not an empty frame, and one inside another apart from its holder: the
        // limits the e2e tests measure on the drawn tiles.
        it('draws the first step 10 apart in OKLab from the page', () => {
            expect(distance(color('--viz-ramp-1'), color('--surface-page'))).toBeGreaterThanOrEqual(10);
        });

        it.each(RAMP.slice(1).map((step, index) => [step, RAMP[index] ?? '']))('draws %s 4 apart in OKLab from %s', (step, before) => {
            expect(distance(color(step), color(before))).toBeGreaterThanOrEqual(4);
        });

        // A tile can be neither pressed nor a cause: its fill keeps away from cobalt and vermilion as a chart's colors do.
        it.each(RAMP.flatMap((step) => ['--claim', '--cause'].map((meaning) => [step, meaning])))('keeps %s 12 apart in OKLab from %s', (step, meaning) => {
            expect(distance(color(step), color(meaning))).toBeGreaterThanOrEqual(12);
        });
    });

    describe("code's colors", () => {
        /** The colors of code, which are drawn on every surface and on the frame's line. */
        const CODE = ['--code-string', '--code-number', '--code-def', '--code-punct', '--code-comment'];
        const CODE_GROUNDS = [...SURFACES, '--code-here'];

        it.each(CODE.flatMap((code) => CODE_GROUNDS.map((ground) => [code, ground])))('reads %s on %s at 4.5:1', (code, ground) => {
            expect(contrast(color(code), color(ground))).toBeGreaterThanOrEqual(4.5);
        });

        it.each(['--text', '--text-quiet', '--claim', '--cause'])("reads %s on the frame's line at 4.5:1", (text) => {
            expect(contrast(color(text), color('--code-here'))).toBeGreaterThanOrEqual(4.5);
        });

        it.each(CODE.flatMap((code) => ['--claim', '--cause', '--ai-mark-edge'].map((meaning) => [code, meaning])))(
            'keeps %s 12 apart in OKLab from %s',
            (code, meaning) => {
                expect(distance(color(code), color(meaning))).toBeGreaterThanOrEqual(12);
            },
        );

        it.each([
            ['--code-string', '--code-number'],
            ['--code-string', '--code-def'],
            ['--code-number', '--code-def'],
        ])('tells %s from %s, 10 apart in OKLab', (one, other) => {
            expect(distance(color(one), color(other))).toBeGreaterThanOrEqual(10);
        });
    });
});

describe('the dark themes', () => {
    const dark = themes.filter(({ css }) => /color-scheme:\s*dark/.test(css)).map(({ file, css }) => ({ file, ...palette(css) }));
    const pairs = dark.flatMap((one, index) => dark.slice(index + 1).map((other) => [one, other] as const));

    it('are three', () => {
        expect(dark.map(({ file }) => file).sort()).toEqual(['darkroom.css', 'graphite.css', 'petrol.css']);
    });

    // Near black the eye sees little color, and a laptop's panel shows less: 2 apart in OKLab is about the least
    // difference one sees side by side, so each theme's surfaces, links, text and its largest colored block, the cause's
    // card, keep 5 from every other theme's, enough to know a theme by itself. A warning's and the AI's colors keep
    // their meaning in every theme instead.
    const OWN = [...SURFACES, '--claim', '--claim-wash', '--cause-wash', '--text', '--text-quiet'];
    it.each(pairs.flatMap(([one, other]) => OWN.map((token) => [one.file, other.file, token, one, other] as const)))(
        'keep %s and %s 5 apart in OKLab on %s',
        (_one, _other, token, one, other) => {
            expect(distance(one.color(token), other.color(token))).toBeGreaterThanOrEqual(5);
        },
    );
});
