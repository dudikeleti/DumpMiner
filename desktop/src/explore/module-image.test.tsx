import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import { setExpert } from '../app/expert';
import { frameworkWords, ModuleImageDetails, type ModuleImage } from './ModuleImageView';

afterEach(() => setExpert(false));

const text = (image: ModuleImage): string =>
    renderToStaticMarkup(<ModuleImageDetails image={image} name="DumpMiner.Corpus.dll" />)
        .replace(/<[^>]+>/g, '')
        .replace(/&#x27;/g, "'");

const NONE = { pdb: null, checksumAlgorithm: null, checksum: null, perfMapFile: null, exDllCharacteristics: null } as const;

const assemblyHeaders: NonNullable<ModuleImage['headers']> = {
    format: 'PE32',
    machine: 'I386',
    machineValue: '0x014c',
    timeStamp: '0x9f6f2c36',
    characteristics: ['EXECUTABLE_IMAGE', 'LARGE_ADDRESS_AWARE'],
    subsystem: 'WINDOWS_CUI',
    dllCharacteristics: ['HIGH_ENTROPY_VA', 'DYNAMIC_BASE', 'NX_COMPAT', 'NO_SEH', 'TERMINAL_SERVER_AWARE'],
    linkerVersion: '48.00',
    headerImageBase: '0x400000',
    sizeOfImage: 532480,
    checkSum: '0x00000000',
    entryPoint: '0x0007ca22',
    sections: [
        { name: '.text', virtualAddress: '0x00002000', virtualSize: 502480, rawSize: 502784, characteristics: ['CNT_CODE', 'MEM_EXECUTE', 'MEM_READ'] },
        { name: '.rsrc', virtualAddress: '0x0007e000', virtualSize: 1884, rawSize: 2048, characteristics: ['CNT_INITIALIZED_DATA', 'MEM_READ'] },
    ],
    machineTargetOS: null,
};

// The program assembly of the idle corpus dump as `dumpminer modules --image --json` reads it; the dump lacks its .rsrc page.
const assembly: ModuleImage = {
    imageBase: '0x7f0409184000',
    source: 'local-file',
    sourcePath: '/app/DumpMiner.Corpus.dll',
    missing: [],
    notes: ['The dump lacks the version resource.'],
    headers: assemblyHeaders,
    clr: {
        headerVersion: '2.5',
        flags: ['ILONLY'],
        strongNameSignatureSize: 0,
        metadataVersion: 'v4.0.30319',
        entryPointToken: '0x06000061',
        nGenImage: false,
    },
    readyToRun: null,
    assembly: {
        name: 'DumpMiner.Corpus',
        version: '2.0.0.0',
        culture: null,
        publicKeyToken: null,
        fileVersion: '2.0.0.0',
        informationalVersion: '2.0.0-dev+2c8bb0d31d426b79a6021b2a129a437825a29f3a',
        sourceRevision: '2c8bb0d31d426b79a6021b2a129a437825a29f3a',
        repositoryUrl: 'https://github.com/dudikeleti/DumpMiner',
        targetFramework: '.NETCoreApp,Version=v11.0',
        configuration: 'Release',
        company: 'DumpMiner',
        product: 'DumpMiner',
    },
    debug: [
        {
            ...NONE,
            type: 'code-view',
            typeValue: 2,
            majorVersion: 256,
            minorVersion: 20557,
            dataSize: 100,
            pdb: { path: '/src/obj/Release/net11.0/DumpMiner.Corpus.pdb', signature: '4e852bd2-02d3-460c-965e-fc63348a6118', age: 1, portable: true },
        },
        { ...NONE, type: 'reproducible', typeValue: 16, majorVersion: 0, minorVersion: 0, dataSize: 0 },
    ],
    signature: null,
    imports: { modules: [{ name: 'mscoree.dll', functions: 1 }], functions: 1 },
    exports: null,
    version: {
        fileVersion: '2.0.0.0',
        productVersion: '2.0.0.0',
        fileFlags: [],
        strings: [{ key: 'ProductVersion', value: '2.0.0-dev+2c8bb0d31d426b79a6021b2a129a437825a29f3a' }],
        language: '000004b0',
    },
};

// A native DLL read from a Windows dump whose resource page is not in it, with no file of the same build at hand.
const native: ModuleImage = {
    ...assembly,
    imageBase: '0x7ffa10000000',
    source: 'dump',
    sourcePath: null,
    missing: ['version-resource'],
    notes: ['No file of the same build was found.'],
    headers: {
        ...assemblyHeaders,
        format: 'PE32+',
        machine: 'AMD64',
        machineValue: '0x8664',
        characteristics: ['EXECUTABLE_IMAGE', 'LARGE_ADDRESS_AWARE', 'DLL'],
        dllCharacteristics: ['HIGH_ENTROPY_VA', 'DYNAMIC_BASE', 'NX_COMPAT', 'GUARD_CF'],
    },
    clr: null,
    assembly: null,
    debug: [
        {
            ...NONE,
            type: 'code-view',
            typeValue: 2,
            majorVersion: 0,
            minorVersion: 0,
            dataSize: 36,
            pdb: { path: 'kernel32.pdb', signature: '0c2e1b4a-5b1e-4d7f-9a6f-2f0c1e2d3a4b', age: 1, portable: false },
        },
    ],
    signature: { tableSize: 0x2a40, held: false, certificateType: null },
    imports: {
        modules: [
            { name: 'ntdll.dll', functions: 30 },
            { name: 'api-ms-win-core-rtlsupport-l1-1-0.dll', functions: 2 },
        ],
        functions: 32,
    },
    exports: { name: 'KERNEL32.dll', functions: 1650, names: 1648 },
    version: null,
};

describe('ModuleImageDetails', () => {
    it('tells an assembly in the Plain view: identity, framework, commit, PDB and where it was read from', () => {
        const plain = text(assembly);
        expect(plain).toContain(
            'The dump lacks part of this file, so it was read from the file at the path the dump names, on this machine, which has the same build: /app/DumpMiner.Corpus.dll.',
        );
        expect(plain).toContain('.NET assembly DumpMiner.Corpus, version 2.0.0.0, built for .NET 11.0 in its Release configuration.');
        expect(plain).toContain('Built from commit 2c8bb0d31d426b79a6021b2a129a437825a29f3a of https://github.com/dudikeleti/DumpMiner');
        expect(plain).toContain('IL only, built for any CPU');
        expect(plain).toContain('Its symbols are in DumpMiner.Corpus.pdb, a portable PDB');
        expect(plain).toContain('Built deterministically');
        expect(plain).toContain('It has no Authenticode signature.');
        // Exploit protections and import counts are a native file's facts; an IL-only assembly's say nothing.
        expect(plain).not.toContain('ASLR');
        // The Plain view leaves the notes and the raw fields to the Expert view.
        expect(plain).not.toContain('The dump lacks the version resource.');
        expect(plain).not.toContain('0x014c');
    });

    it('says a part the dump lacks is not shown when no file of the same build was found', () => {
        const plain = text(native);
        expect(plain).toContain('Read from the dump, which lacks the version resource. No file of the same build was found, so that part is not shown.');
        expect(plain).toContain('Native DLL for AMD64.');
        expect(plain).toContain('Exploit protections in its header: ASLR on, DEP on, Control Flow Guard on.');
        expect(plain).toContain('Imports 32 functions from 2 DLLs.');
        expect(plain).toContain('Exports 1,650 functions, 1,648 by name.');
        // A loaded image does not hold its certificate table: the header only points to one.
        expect(plain).not.toContain('has an Authenticode signature (');
    });

    it('says once where the values come from in the Expert view: what the dump lacks, then the file of the same build', () => {
        setExpert(true);
        const expert = text(assembly);
        expect(expert).toContain(
            'The dump lacks the version resource.Read from the file at the path the dump names, on this machine, which has the same build: /app/DumpMiner.Corpus.dll.',
        );
        expect(expert.split('/app/DumpMiner.Corpus.dll')).toHaveLength(2);
        expect(expert).not.toContain('The dump lacks part of this file');
    });

    it('lists every field as the file stores it in the Expert view, with the notes on where each came from', () => {
        setExpert(true);
        const expert = text(native);
        // Each fact once: what the dump lacks, then why no file of the same build stands in for it.
        expect(expert).toContain('Read from the dump, which lacks the version resource, so that part is not shown.No file of the same build was found.');
        expect(expert.split('lacks the version resource')).toHaveLength(2);
        expect(expert.split('No file of the same build was found')).toHaveLength(2);
        expect(expert).toContain('PE headers');
        expect(expert).toContain('0x8664');
        expect(expert).toContain('HIGH_ENTROPY_VA DYNAMIC_BASE NX_COMPAT GUARD_CF');
        expect(expert).toContain('.text');
        expect(expert).toContain('Debug directory');
        expect(expert).toContain('code-view');
        expect(expert).toContain('ntdll.dll (30)');
        expect(expert).toContain('KERNEL32.dll');
    });
});

describe('frameworkWords', () => {
    it.each([
        ['.NETCoreApp,Version=v11.0', '.NET 11.0'],
        ['.NETCoreApp,Version=v3.1', '.NET Core 3.1'],
        ['.NETFramework,Version=v4.8', '.NET Framework 4.8'],
        ['.NETStandard,Version=v2.0', '.NET Standard 2.0'],
        ['Silverlight,Version=v5.0', 'Silverlight,Version=v5.0'],
    ])('says %s as %s', (moniker, words) => expect(frameworkWords(moniker)).toBe(words));
});
