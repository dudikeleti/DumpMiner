/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { runInNewContext } from 'node:vm';
import { describe, expect, it } from 'vitest';
import { parseThemeChoice, THEME_CHOICES, THEME_KEY, THEMES, themeFor, windowLook } from './theme';

const desktop = fileURLToPath(new URL('../..', import.meta.url));
const prePaint = (page: string): string => {
    const script = /<script>([\s\S]*?)<\/script>/.exec(readFileSync(`${desktop}/${page}`, 'utf8'))?.[1];
    if (script === undefined) {
        throw new Error(`${page} has no inline script.`);
    }

    return script;
};

/** The theme the page's script sets before the first paint, with `stored` in storage while the system is dark or light. */
function prePainted(page: string, stored: string | null | Error, systemDark: boolean): string | undefined {
    const root = { dataset: {} as Record<string, string> };
    runInNewContext(prePaint(page), {
        localStorage: {
            getItem: (key: string) => {
                if (stored instanceof Error) {
                    throw stored;
                }

                return key === THEME_KEY ? stored : null;
            },
        },
        matchMedia: (query: string) => ({ matches: query === '(prefers-color-scheme: dark)' && systemDark }),
        document: { documentElement: root },
    });
    return root.dataset.theme;
}

describe('the theme setting', () => {
    it('follows the system unless a theme is chosen, also when storage holds something else', () => {
        expect(THEME_CHOICES).toEqual(['system', 'folio', 'graphite', 'darkroom', 'petrol']);
        expect(THEMES.map((theme) => parseThemeChoice(theme))).toEqual(THEMES);
        for (const value of [null, '', 'system', 'Graphite', 'dark', '{}']) {
            expect(parseThemeChoice(value)).toBe('system');
        }
    });

    it('shows Folio while the system is light and Graphite while it is dark, and a chosen theme always', () => {
        expect(themeFor('system', false)).toBe('folio');
        expect(themeFor('system', true)).toBe('graphite');
        for (const theme of THEMES) {
            expect(themeFor(theme, false)).toBe(theme);
            expect(themeFor(theme, true)).toBe(theme);
        }
    });

    it("gives the windows the theme's title bar, the system's while following it, and the page's background", () => {
        // A background as getComputedStyle gives it.
        const computed = (fn: string, ...values: number[]) => `${fn}(${values.join(', ')})`;
        const spaced = (fn: string, ...values: (number | string)[]) => `${fn}(${values.join(' ')})`;
        expect(windowLook('system', computed('rgb', 14, 17, 22))).toEqual({ theme: null, background: [14, 17, 22] });
        expect(windowLook('folio', computed('rgb', 255, 255, 255))).toEqual({ theme: 'light', background: [255, 255, 255] });
        expect(windowLook('graphite', computed('rgba', 14, 17, 22, 1))?.theme).toBe('dark');
        expect(windowLook('darkroom', computed('rgb', 1, 2, 3))?.theme).toBe('dark');
        expect(windowLook('petrol', computed('rgb', 1, 2, 3))?.theme).toBe('dark');
        // A theme's background computes to the OKLCH it was written in.
        expect(windowLook('folio', spaced('oklch', 0.985, 0.002, 90))).toEqual({ theme: 'light', background: [250, 250, 249] });
        expect(windowLook('graphite', spaced('oklch', '18.5%', 0.004, 255))?.background).toEqual([17, 19, 20]);
        // A background that is not a plain color is left to the page.
        expect(windowLook('folio', computed('rgba', 0, 0, 0, 0))).toBeNull();
        expect(windowLook('folio', spaced('oklch', 0.985, 0.002, 90, '/', 0.5))).toBeNull();
        expect(windowLook('folio', computed('color', 1, 1, 1))).toBeNull();
    });
});

describe.each(['index.html', 'key.html'])("%s's script before the first paint", (page) => {
    it('is the same in both windows', () => {
        expect(prePaint(page)).toBe(prePaint('index.html'));
    });

    it.each([false, true])('sets the theme the page would, while the system is dark: %s', (systemDark) => {
        for (const stored of [null, 'system', 'nonsense', ...THEMES]) {
            expect(prePainted(page, stored, systemDark)).toBe(themeFor(parseThemeChoice(stored), systemDark));
        }

        expect(prePainted(page, new Error('The storage is out of reach.'), systemDark)).toBe(themeFor('system', systemDark));
    });
});
