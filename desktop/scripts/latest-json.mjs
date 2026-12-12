// Writes latest.json, which the app's updater reads to learn of a release (src-tauri/src/update.rs): for each
// installer in a folder, where to download it and its signature. Each signature is checked first against the updater's
// public key, so a release signed with a key the app does not trust fails here rather than in every installed app.
//
//   node scripts/latest-json.mjs <folder> --version <semver> --url <release download url> --out <file>
//       [--pubkey <key>]... [--require <target>,...]
//
// The key defaults to the one in src-tauri/tauri.release.conf.json. Several --pubkey options accept a signature by any
// of them, as when each system signed with its own throwaway key. --require names the updater targets the folder must
// have, such as windows-x86_64-nsis.
import { createHash, createPublicKey, verify } from 'node:crypto';
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

const desktop = dirname(dirname(fileURLToPath(import.meta.url)));

// The updater looks for `{os}-{arch}-{installer}` (tauri-plugin-updater's get_urls). Only the installers the release
// workflow builds are listed: an app installed some other way finds no target and is told it cannot update.
const targets = [
    { target: 'windows-x86_64-nsis', matches: (file) => file.endsWith('_x64-setup.exe') },
    { target: 'darwin-aarch64-app', matches: (file) => file.endsWith('.app.tar.gz') },
    { target: 'linux-x86_64-deb', matches: (file) => file.endsWith('_amd64.deb') },
    { target: 'linux-x86_64-rpm', matches: (file) => file.endsWith('.x86_64.rpm') },
];

const { values, positionals } = parseArgs({
    allowPositionals: true,
    options: {
        version: { type: 'string' },
        url: { type: 'string' },
        out: { type: 'string' },
        pubkey: { type: 'string', multiple: true },
        require: { type: 'string', default: '' },
    },
});
const [folder] = positionals;
if (folder === undefined || values.version === undefined || values.url === undefined || values.out === undefined) {
    throw new Error(
        'Usage: latest-json.mjs <folder> --version <semver> --url <release download url> --out <file> [--pubkey <key>]... [--require <target>,...]',
    );
}

const keys = (values.pubkey ?? [JSON.parse(readFileSync(join(desktop, 'src-tauri', 'tauri.release.conf.json'), 'utf8')).plugins.updater.pubkey]).map(publicKey);

const platforms = {};
const files = readdirSync(folder);
for (const { target, matches } of targets) {
    const found = files.filter((file) => matches(file));
    if (found.length > 1) {
        throw new Error(`More than one installer for ${target}: ${found.join(', ')}.`);
    }
    if (found.length === 0) {
        continue;
    }

    const [file] = found;
    const signature = readFileSync(join(folder, `${file}.sig`), 'utf8').trim();
    check(readFileSync(join(folder, file)), signature, keys, file);
    platforms[target] = { signature, url: `${values.url.replace(/\/$/, '')}/${encodeURIComponent(file)}` };
}

const missing = values.require
    .split(',')
    .filter((target) => target !== '')
    .filter((target) => !(target in platforms));
if (missing.length > 0) {
    throw new Error(`No signed installer for ${missing.join(', ')} in ${folder}.`);
}

writeFileSync(
    values.out,
    `${JSON.stringify({ version: values.version, notes: `DumpMiner ${values.version}`, pub_date: new Date().toISOString(), platforms }, null, 2)}\n`,
);
console.log(`${values.out}: ${Object.keys(platforms).join(', ')}`);

/** The Ed25519 key and key id in a minisign public key, which Tauri passes around in base64. */
function publicKey(encoded) {
    const lines = Buffer.from(encoded, 'base64').toString('utf8').trim().split('\n');
    const raw = Buffer.from(lines.at(-1), 'base64');
    if (raw.length !== 42 || raw.subarray(0, 2).toString('latin1') !== 'Ed') {
        throw new Error('The updater public key is not a minisign Ed25519 key.');
    }

    return {
        id: raw.subarray(2, 10),
        key: createPublicKey({ format: 'jwk', key: { kty: 'OKP', crv: 'Ed25519', x: raw.subarray(10).toString('base64url') } }),
    };
}

/** Checks a minisign signature, as the updater does (minisign-verify): the file's, then the trusted comment's. */
function check(content, encoded, keys, file) {
    const lines = Buffer.from(encoded, 'base64').toString('utf8').trim().split('\n');
    const raw = Buffer.from(lines[1], 'base64');
    const algorithm = raw.subarray(0, 2).toString('latin1');
    if (raw.length !== 74 || (algorithm !== 'ED' && algorithm !== 'Ed')) {
        throw new Error(`${file}.sig is not a minisign signature.`);
    }
    const key = keys.find(({ id }) => raw.subarray(2, 10).equals(id))?.key;
    if (key === undefined) {
        throw new Error(`${file} is signed with another key than the updater's public key.`);
    }

    const signature = raw.subarray(10);
    // "ED" signs the file's BLAKE2b-512 hash, the legacy "Ed" the file itself.
    const message = algorithm === 'ED' ? createHash('blake2b512').update(content).digest() : content;
    if (!verify(null, message, key, signature)) {
        throw new Error(`${file}'s signature does not match the file.`);
    }

    const prefix = 'trusted comment: ';
    if (!lines[2]?.startsWith(prefix)) {
        throw new Error(`${file}.sig has no trusted comment.`);
    }
    const comment = Buffer.from(lines[2].slice(prefix.length), 'utf8');
    if (!verify(null, Buffer.concat([signature, comment]), key, Buffer.from(lines[3], 'base64'))) {
        throw new Error(`${file}.sig's trusted comment does not match its signature.`);
    }
}
