/**
 * Where the host gets what a dump needs and this machine lacks: the runtime's debugging component (the DAC) and the
 * module images a dump left out. Microsoft's public symbol server publishes every DAC; an organization's own server
 * may hold its modules only, or mirror Microsoft's.
 */
export type SymbolSource = 'microsoft' | 'own-then-microsoft' | 'own' | 'offline';

export const SYMBOL_SOURCES: readonly SymbolSource[] = ['microsoft', 'own-then-microsoft', 'own', 'offline'];

export interface SymbolSettings {
    readonly source: SymbolSource;
    /** The organization's symbol server, for the sources that use one; kept when another source is chosen. */
    readonly server: string;
}

/** What `dumpminer host` uses when it is given no symbol option (src/DumpMiner.Core/Symbols/SymbolStore.cs). */
export const MICROSOFT_SYMBOL_SERVER = 'https://msdl.microsoft.com/download/symbols/';

export const DEFAULT_SYMBOLS: SymbolSettings = { source: 'microsoft', server: '' };

/** What the shell or the development relay starts the host with: the command-line tool's own options. */
export interface HostSymbols {
    readonly offline: boolean;
    /** The servers in the order they are asked; empty for the host's default, Microsoft's. */
    readonly servers: readonly string[];
}

/** The longest address the shell passes on (src-tauri/src/host.rs). */
const MAX_SERVER_LENGTH = 2048;

/**
 * Why an address cannot be a symbol server, or null when it can: the host takes HTTPS, or HTTP to a server on this
 * machine, as the command-line tool's `--symbol-server` does. The shell checks the same before it starts the host.
 */
export function serverProblem(address: string): string | null {
    const text = address.trim();
    if (text === '') {
        return 'Enter the address of the symbol server.';
    }

    // Written as the shell compares it: a lowercase scheme, and nothing a URL would have to encode.
    // eslint-disable-next-line no-control-regex
    if (/[\s\u0000-\u001f\u007f]/u.test(text)) {
        return 'Leave spaces out of the address.';
    }

    if (text.length > MAX_SERVER_LENGTH) {
        return `Use an address of at most ${MAX_SERVER_LENGTH} characters.`;
    }

    let url: URL;
    try {
        url = new URL(text);
    } catch {
        return 'This is no web address: it starts with https://.';
    }

    const local = ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname);
    if (text.startsWith('https://') || (text.startsWith('http://') && local)) {
        const authority = text.slice(text.indexOf('//') + 2).split(/[/?#]/u)[0] ?? '';
        return authority.includes('@') ? 'Leave the user name and password out of the address.' : null;
    }

    return url.protocol === 'http:' && !local ? 'Use https://: plain http:// is taken only for a server on this machine.' : 'Start the address with https://.';
}

/** The options the host starts with for these settings; null when the chosen source needs a server whose address is not valid. */
export function hostSymbols(settings: SymbolSettings): HostSymbols | null {
    switch (settings.source) {
        case 'microsoft':
            return { offline: false, servers: [] };
        case 'offline':
            return { offline: true, servers: [] };
        case 'own':
        case 'own-then-microsoft': {
            if (serverProblem(settings.server) !== null) {
                return null;
            }

            const own = settings.server.trim();
            return { offline: false, servers: settings.source === 'own' ? [own] : [own, MICROSOFT_SYMBOL_SERVER] };
        }
    }
}

/** The most servers a host is started with: an organization's, then Microsoft's. */
export const MAX_SYMBOL_SERVERS = 2;

/**
 * Host options sent as JSON, as the development relay takes them; null unless they are ones the settings can make:
 * offline with no server, or at most two servers the host takes, each written without spaces around it.
 */
export function parseHostSymbols(json: string): HostSymbols | null {
    let value: unknown;
    try {
        value = JSON.parse(json);
    } catch {
        return null;
    }

    if (typeof value !== 'object' || value === null) {
        return null;
    }

    const { offline, servers } = value as { offline?: unknown; servers?: unknown };
    if (typeof offline !== 'boolean' || !Array.isArray(servers) || servers.length > MAX_SYMBOL_SERVERS || (offline && servers.length > 0)) {
        return null;
    }

    const valid = servers.filter((server): server is string => typeof server === 'string' && server === server.trim() && serverProblem(server) === null);
    return valid.length === servers.length ? { offline, servers: valid } : null;
}

/** Two sets of host options are the same host. */
export const sameSymbols = (a: HostSymbols, b: HostSymbols): boolean =>
    a.offline === b.offline && a.servers.length === b.servers.length && a.servers.every((server, i) => server === b.servers[i]);

/** The options in words, as the settings say which are in use. */
export function symbolsWords(symbols: HostSymbols): string {
    if (symbols.offline) {
        return 'this machine and the symbol cache only, offline';
    }

    if (symbols.servers.length === 0) {
        return "Microsoft's public symbol server";
    }

    return symbols.servers.map((server) => (server === MICROSOFT_SYMBOL_SERVER ? "Microsoft's" : server)).join(', then ');
}
