import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { DEFAULT_SYMBOLS, MICROSOFT_SYMBOL_SERVER, type HostSymbols } from '../host/symbol-options';

const OWN = 'https://symbols.example.com/store';
const MICROSOFT: HostSymbols = { offline: false, servers: [] };
const textOf = (markup: string) => markup.replace(/<[^>]*>/g, '').replaceAll('&#x27;', "'");

const storage = (store: Map<string, string>) => ({
    getItem: (key: string) => store.get(key) ?? null,
    setItem: (key: string, value: string) => store.set(key, value),
});

describe('symbol server settings', () => {
    afterEach(() => {
        vi.unstubAllGlobals();
        vi.resetModules();
    });

    it('say what is in use now, and when a different choice takes over', async () => {
        const { symbolsStatus } = await import('./SymbolSettings');
        expect(symbolsStatus(null, MICROSOFT)).toBe('Applies when DumpMiner starts.');
        expect(symbolsStatus(MICROSOFT, MICROSOFT)).toBe("In use now: Microsoft's public symbol server.");
        expect(symbolsStatus(MICROSOFT, { offline: true, servers: [] })).toBe(
            "In use now: Microsoft's public symbol server. Your choice takes over once no dump is open: DumpMiner starts again for it, and a dump open now keeps what it opened with.",
        );
        expect(symbolsStatus({ offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] }, null)).toBe(
            `In use now: ${OWN}, then Microsoft's. Your choice needs the server's address first.`,
        );
    });

    it('offer a closed list, with an address field only for an organization’s server', async () => {
        const store = new Map<string, string>();
        vi.stubGlobal('localStorage', storage(store));
        const symbols = await import('./symbols');
        const { SymbolSettings } = await import('./SymbolSettings');

        const plain = textOf(renderToStaticMarkup(<SymbolSettings />));
        for (const choice of [
            "Microsoft's public symbol server",
            "My organization's server, then Microsoft's",
            "Only my organization's server",
            'Nothing from the network (offline)',
        ]) {
            expect(plain).toContain(choice);
        }

        expect(plain).toContain("Your application's own files are never asked for.");
        expect(plain).not.toContain('Use this server');
        expect(plain).toContain('Applies when DumpMiner starts.');

        symbols.setSymbolSettings({ source: 'own-then-microsoft', server: OWN });
        symbols.setAppliedSymbols(MICROSOFT);
        const own = renderToStaticMarkup(<SymbolSettings />);
        expect(textOf(own)).toContain("Your organization's symbol server");
        expect(own).toContain(`value="${OWN}"`);
        expect(textOf(own)).toContain('Your choice takes over once no dump is open');
    });

    it('are kept for the next start, and anything else stored means Microsoft’s server', async () => {
        const store = new Map<string, string>();
        vi.stubGlobal('localStorage', storage(store));
        (await import('./symbols')).setSymbolSettings({ source: 'own', server: OWN });
        vi.resetModules();
        expect((await import('./symbols')).symbolSettings()).toEqual({ source: 'own', server: OWN });

        store.set('dumpminer.symbols', '{"source":"anywhere","server":3}');
        vi.resetModules();
        expect((await import('./symbols')).symbolSettings()).toEqual(DEFAULT_SYMBOLS);

        vi.stubGlobal('localStorage', {
            getItem: () => {
                throw new Error('denied');
            },
        });
        vi.resetModules();
        expect((await import('./symbols')).symbolSettings()).toEqual(DEFAULT_SYMBOLS);
    });
});
