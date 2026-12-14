/// <reference types="node" />
import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { contrast, inSrgb, type Oklch } from './color';

const folder = fileURLToPath(new URL('.', import.meta.url));
const themes = readdirSync(folder)
    .filter((file) => file.endsWith('.css'))
    .map((file) => ({ file, css: readFileSync(`${folder}/${file}`, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '') }));

/** A theme's tones, the colors it names, and the token or tone each of its tokens reads. */
function palette(css: string) {
    const tones = new Map<string, Oklch>();
    const reads = new Map<string, string>();
    for (const [, name = '', value = ''] of css.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)) {
        const color = /^oklch\(([\d.]+) ([\d.]+) ([\d.]+)(?: \/ [\d.]+)?\)$/.exec(value);
        const read = /^var\((--[\w-]+)\)$/.exec(value);
        if (color !== null) {
            tones.set(name, [Number(color[1]), Number(color[2]), Number(color[3])]);
        } else if (read?.[1] !== undefined) {
            reads.set(name, read[1]);
        }
    }

    /** The tone a token comes to, through the tokens it reads. */
    const tone = (token: string): string => {
        const next = reads.get(token);
        return next === undefined ? token : tone(next);
    };
    const color = (token: string): Oklch => {
        const found = tones.get(tone(token));
        if (found === undefined) {
            throw new Error(`${token} is not one of the theme's tones.`);
        }

        return found;
    };
    return { tones, tone, color };
}

const SURFACES = ['--surface-page', '--surface-raised', '--surface-sunken'];

/** Text, at 4.5:1 (WCAG 1.4.3), on what it is drawn on. */
const TEXT: [string[], string[]][] = [
    [['--text', '--text-quiet', '--claim', '--cause', '--ok', '--warn', '--placeholder'], SURFACES],
    [['--text-on-claim'], ['--claim', '--claim-hover', '--claim-pressed']],
    [
        ['--text', '--claim'],
        ['--claim-wash', '--ai-mark', '--selection-bg'],
    ],
    [['--text', '--text-quiet', '--cause'], ['--cause-wash']],
    [
        ['--text', '--text-quiet', '--warn'],
        ['--warn-wash', '--code-here'],
    ],
    [['--text'], ['--viz-other']],
];

/** The edges of controls and the focus ring, at 3:1 (WCAG 1.4.11), on every surface. */
const EDGES = ['--edge', '--focus-ring'];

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

    it("marks what the AI cited apart from a warning's colors", () => {
        expect(tone('--ai-mark')).not.toBe(tone('--warn-wash'));
        expect(tone('--ai-mark-edge')).not.toBe(tone('--warn'));
    });
});
