/// <reference types="node" />
import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { THEMES } from './theme';

const src = fileURLToPath(new URL('..', import.meta.url));
const sheets = readdirSync(src, { recursive: true, encoding: 'utf8' })
    .filter((path) => path.endsWith('.css'))
    .map((path) => ({ path: path.replaceAll('\\', '/'), css: readFileSync(`${src}/${path}`, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '') }));
const themes = sheets.filter((sheet) => sheet.path.startsWith('themes/'));
const rules = sheets.filter((sheet) => !sheet.path.startsWith('themes/'));

/**
 * Custom properties the page sets on an element: the reference graph its width, React Aria a popover's trigger width,
 * the IL listing a line's depth of nesting.
 */
const SET_BY_SCRIPT = ['--graph-width', '--trigger-width', '--depth'];

const declared = (css: string) => new Set([...css.matchAll(/(--[\w-]+)\s*:/g)].map((m) => m[1] ?? ''));
const read = (css: string) => new Set([...css.matchAll(/var\(\s*(--[\w-]+)/g)].map((m) => m[1] ?? ''));
const union = (sets: Set<string>[]) => new Set(sets.flatMap((set) => [...set]));

describe('Themes', () => {
    const local = union(rules.map((sheet) => declared(sheet.css)));
    const tokensRead = [...union(rules.map((sheet) => read(sheet.css)))].filter((name) => !local.has(name) && !SET_BY_SCRIPT.includes(name));

    it('finds the themes and the rules that read them', () => {
        expect(themes.map((sheet) => sheet.path).sort()).toEqual(['themes/darkroom.css', 'themes/folio.css', 'themes/graphite.css', 'themes/petrol.css']);
        expect(rules.map((sheet) => sheet.path)).toContain('styles.css');
        expect(tokensRead).toContain('--surface-page');
    });

    it.each(themes.map((sheet) => [sheet.path, sheet.css]))('%s gives a value to every token a rule reads, and to no token nothing reads', (_, css) => {
        const tokens = declared(css);
        expect(tokensRead.filter((name) => !tokens.has(name))).toEqual([]);
        const readAnywhere = union(sheets.map((sheet) => read(sheet.css)));
        expect([...tokens].filter((name) => !readAnywhere.has(name))).toEqual([]);
    });

    it("gives every theme of the setting its colors: Folio's on :root, which the others' data-theme selectors take the place of", () => {
        expect(themes.find((sheet) => sheet.path === 'themes/folio.css')?.css).toMatch(/^:root \{/m);
        const selectors = themes.map((sheet) => sheet.css).join('\n');
        for (const theme of THEMES.filter((name) => name !== 'folio')) {
            expect(selectors).toContain(`:root[data-theme='${theme}']`);
        }
    });

    it('gives every theme the same tokens', () => {
        for (const sheet of themes) {
            expect([...declared(sheet.css)].sort()).toEqual([...declared(themes[0]?.css ?? '')].sort());
        }
    });
});
