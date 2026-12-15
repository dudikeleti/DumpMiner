import { describe, expect, it } from 'vitest';
import { hostSymbols, MICROSOFT_SYMBOL_SERVER, parseHostSymbols, sameSymbols, serverProblem, symbolsWords } from './symbol-options';

const OWN = 'https://symbols.example.com/store';

describe('symbol options', () => {
    it('take HTTPS, or HTTP to this machine only, as the host and the shell do', () => {
        for (const address of [OWN, ` ${OWN} `, 'https://symbols.example.com:8443/', 'http://localhost:8080/symbols', 'http://127.0.0.1/', 'http://[::1]:9/']) {
            expect(serverProblem(address), address).toBeNull();
        }

        expect(serverProblem('')).toMatch(/Enter the address/);
        expect(serverProblem('symbols.example.com')).toMatch(/no web address/);
        expect(serverProblem('http://symbols.example.com/')).toMatch(/only for a server on this machine/);
        expect(serverProblem('http://localhost.example.com/')).toMatch(/only for a server on this machine/);
        expect(serverProblem('ftp://symbols.example.com/')).toMatch(/Start the address with https/);
        // The shell compares the scheme as written.
        expect(serverProblem('HTTPS://symbols.example.com/')).toMatch(/Start the address with https/);
        expect(serverProblem('https://user:secret@symbols.example.com/')).toMatch(/user name and password/);
        expect(serverProblem('https://@symbols.example.com/')).toMatch(/user name and password/);
        expect(serverProblem('https://symbols.example.com/a b')).toMatch(/spaces/);
        expect(serverProblem(`https://symbols.example.com/\n--offline`)).toMatch(/spaces/);
        expect(serverProblem(`https://symbols.example.com/${'a'.repeat(2048)}`)).toMatch(/at most 2048/);
    });

    it('become the options the host starts with, Microsoft’s server last when it backs up the organization’s', () => {
        expect(hostSymbols({ source: 'microsoft', server: OWN })).toEqual({ offline: false, servers: [] });
        expect(hostSymbols({ source: 'offline', server: OWN })).toEqual({ offline: true, servers: [] });
        expect(hostSymbols({ source: 'own', server: ` ${OWN} ` })).toEqual({ offline: false, servers: [OWN] });
        expect(hostSymbols({ source: 'own-then-microsoft', server: OWN })).toEqual({ offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] });
        // Until the server's address is valid, the settings name no host, and the one that runs stays.
        expect(hostSymbols({ source: 'own', server: '' })).toBeNull();
        expect(hostSymbols({ source: 'own-then-microsoft', server: 'http://symbols.example.com/' })).toBeNull();
    });

    it('name the same host only when every option is the same, in the same order', () => {
        expect(sameSymbols({ offline: false, servers: [] }, { offline: false, servers: [] })).toBe(true);
        expect(sameSymbols({ offline: true, servers: [] }, { offline: false, servers: [] })).toBe(false);
        expect(sameSymbols({ offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] }, { offline: false, servers: [MICROSOFT_SYMBOL_SERVER, OWN] })).toBe(
            false,
        );
        expect(sameSymbols({ offline: false, servers: [OWN] }, { offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] })).toBe(false);
    });

    it('say in words which are in use', () => {
        expect(symbolsWords({ offline: false, servers: [] })).toBe("Microsoft's public symbol server");
        expect(symbolsWords({ offline: true, servers: [] })).toBe('this machine and the symbol cache only, offline');
        expect(symbolsWords({ offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] })).toBe(`${OWN}, then Microsoft's`);
    });

    it('reach the development relay only as the settings can make them', () => {
        expect(parseHostSymbols(JSON.stringify({ offline: false, servers: [OWN, MICROSOFT_SYMBOL_SERVER] }))).toEqual({
            offline: false,
            servers: [OWN, MICROSOFT_SYMBOL_SERVER],
        });
        expect(parseHostSymbols(JSON.stringify({ offline: true, servers: [] }))).toEqual({ offline: true, servers: [] });
        for (const json of [
            'not json',
            'null',
            '[]',
            JSON.stringify({ servers: [] }),
            JSON.stringify({ offline: true, servers: [OWN] }),
            JSON.stringify({ offline: false, servers: [OWN, OWN, OWN] }),
            JSON.stringify({ offline: false, servers: [` ${OWN}`] }),
            JSON.stringify({ offline: false, servers: ['http://symbols.example.com/'] }),
            JSON.stringify({ offline: false, servers: [42] }),
        ]) {
            expect(parseHostSymbols(json), json).toBeNull();
        }
    });
});
