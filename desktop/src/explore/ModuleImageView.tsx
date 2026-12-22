import { Fragment, type ReactNode } from 'react';
import { useExpert } from '../app/expert';
import type { LoadedModule, ModuleReport } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { bytes, count, plural } from '../report/format';
import { Answered } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';

export type ModuleImage = ModuleReport['images'][number];
type Part = ModuleImage['missing'][number];

const PART: Readonly<Record<Part, string>> = {
    headers: 'the PE headers',
    'cli-header': 'the CLI header',
    metadata: 'the metadata',
    'ready-to-run-header': 'the ReadyToRun header or a section it points to',
    'debug-directory': 'the debug directory',
    imports: 'the import table',
    exports: 'the export table',
    'version-resource': 'the version resource',
};

const FILE_SOURCE: Readonly<Record<Exclude<ModuleImage['source'], 'dump'>, string>> = {
    'local-file': 'the file at the path the dump names, on this machine',
    'symbol-cache': 'the symbol cache',
    'symbol-server': 'a symbol server',
    'program-folder': "the program's folder you chose",
};

/** Words of a list: "a", "a and b", "a, b and c". */
function inWords(items: readonly string[]): string {
    return items.length < 2 ? (items[0] ?? '') : `${items.slice(0, -1).join(', ')} and ${items[items.length - 1] ?? ''}`;
}

/** A target framework moniker as people say it: .NETCoreApp,Version=v8.0 is .NET 8.0. */
export function frameworkWords(moniker: string): string {
    const match = /^\.(NETCoreApp|NETFramework|NETStandard),Version=v(.+)$/.exec(moniker);
    if (match === null) {
        return moniker;
    }

    const [, family, version = ''] = match;
    const name =
        family === 'NETFramework' ? '.NET Framework' : family === 'NETStandard' ? '.NET Standard' : Number.parseInt(version, 10) >= 5 ? '.NET' : '.NET Core';
    return `${name} ${version}`;
}

/** The time a COFF time stamp names, in UTC; it is seconds since 1970. */
const linkedAt = (timeStamp: string): string =>
    new Date(Number.parseInt(timeStamp, 16) * 1000)
        .toISOString()
        .replace('T', ' ')
        .replace(/\.\d+Z$/, ' UTC');

/** What a module's file says about itself, read when the user asks for it. */
export function ModuleImageView({ module }: { module: LoadedModule }) {
    const session = useExplorer()?.session ?? null;
    const query = ask['module-image'](module.imageBase);
    const answer = useAnswer(session, query);
    return (
        <Answered answer={answer} query={query} doing={`Reading the file of ${module.name}`}>
            {(report) => {
                const image = report.images[0];
                return image === undefined ? (
                    <p>DumpMiner read nothing of this module&apos;s file.</p>
                ) : (
                    <ModuleImageDetails image={image} name={module.name} />
                );
            }}
        </Answered>
    );
}

/** Plain view: what the file is, in sentences. Expert view: every field read, as the file stores it. */
export function ModuleImageDetails({ image, name }: { image: ModuleImage; name: string }) {
    const expert = useExpert();
    return (
        <div className="module-image">
            <SourceOf image={image} />
            {expert ? <Fields image={image} name={name} /> : <Summary image={image} />}
        </div>
    );
}

/**
 * Where the values come from, said once. The expert view lists the engine's notes first: of a file read in the dump's
 * place, the first says what the dump lacks, and the source follows it.
 */
function SourceOf({ image }: { image: ModuleImage }) {
    const expert = useExpert();
    const missing = image.missing.map((part) => PART[part]);
    const notes = expert && image.notes.length > 0 && (
        <ul className="plain small mute">
            {image.notes.map((note) => (
                <li key={note}>
                    <Breakable text={note} />
                </li>
            ))}
        </ul>
    );
    if (image.source === 'dump') {
        return (
            <>
                <p>
                    {missing.length === 0 ? (
                        "Read from the file's copy in the dump."
                    ) : expert ? (
                        // The notes say why no file of the same build was read.
                        <>
                            Read from the dump, which lacks {inWords(missing)}, so {missing.length === 1 ? 'that part is' : 'those parts are'} not shown.
                        </>
                    ) : (
                        <>
                            Read from the dump, which lacks {inWords(missing)}. No file of the same build was found, so{' '}
                            {missing.length === 1 ? 'that part is' : 'those parts are'} not shown.
                        </>
                    )}
                </p>
                {notes}
            </>
        );
    }

    const path = (
        <span className="mono">
            <Breakable text={image.sourcePath ?? ''} />
        </span>
    );
    return expert ? (
        <>
            {notes}
            <p>
                Read from {FILE_SOURCE[image.source]}, which has the same build: {path}.
            </p>
        </>
    ) : (
        <p>
            The dump lacks part of this file, so it was read from {FILE_SOURCE[image.source]}, which has the same build: {path}.
        </p>
    );
}

const has = (flags: readonly string[] | undefined, flag: string): boolean => flags?.includes(flag) ?? false;

/** How the code runs, from the CLI header's flags and the PE format, as corflags tells them apart. */
function codeWords(image: ModuleImage): string | null {
    const headers = image.headers;
    const clr = image.clr;
    if (headers === null || clr === null) {
        return null;
    }

    const target = headers.machineTargetOS === null ? headers.machine : `${headers.machine} on ${headers.machineTargetOS}`;
    if (image.readyToRun !== null) {
        return image.readyToRun.ownerComposite !== null
            ? `Its code compiled ahead of time is in ${image.readyToRun.ownerComposite}, a composite ReadyToRun image.`
            : `Holds native code compiled ahead of time (ReadyToRun) for ${target}, which the runtime can use instead of compiling those methods from IL.`;
    }

    if (clr.nGenImage) {
        return `Holds native code compiled ahead of time by NGen, for ${target}.`;
    }

    if (!has(clr.flags, 'ILONLY')) {
        return `Holds native code besides IL (a mixed-mode assembly, such as C++/CLI), for ${target}.`;
    }

    if (has(clr.flags, '32BITREQUIRED')) {
        return 'IL only, and runs only in a 32-bit process (x86).';
    }

    if (headers.format === 'PE32+') {
        return `IL only, and runs only in a 64-bit process (${headers.machine}).`;
    }

    return has(clr.flags, '32BITPREFERRED')
        ? 'IL only, built for any CPU, and prefers a 32-bit process where it can run as one.'
        : 'IL only, built for any CPU: it runs in a 64-bit or a 32-bit process alike.';
}

const versionText = (image: ModuleImage, key: string): string | undefined => image.version?.strings.find((s) => s.key === key)?.value;

function Summary({ image }: { image: ModuleImage }) {
    const headers = image.headers;
    const assembly = image.assembly;
    const pdb = image.debug.find((d) => d.pdb !== null)?.pdb ?? null;
    const embedded = image.debug.some((d) => d.type === 'embedded-portable-pdb');
    const deterministic = image.debug.some((d) => d.type === 'reproducible');
    const debugRead = headers !== null && !image.missing.includes('debug-directory');
    const fileVersion = assembly?.fileVersion ?? image.version?.fileVersion ?? null;
    const productVersion = assembly?.informationalVersion ?? versionText(image, 'ProductVersion') ?? null;
    const company = assembly?.company ?? versionText(image, 'CompanyName') ?? null;
    const code = codeWords(image);
    const facts: ReactNode[] = [];
    if (assembly !== null) {
        facts.push(
            <>
                .NET assembly <span className="mono">{assembly.name}</span>, version <span className="mono">{assembly.version}</span>
                {assembly.targetFramework !== null && <>, built for {frameworkWords(assembly.targetFramework)}</>}
                {assembly.configuration !== null && <> in its {assembly.configuration} configuration</>}.
            </>,
        );
    } else if (headers !== null && image.clr === null && !image.missing.includes('cli-header')) {
        facts.push(
            <>
                Native {has(headers.characteristics, 'DLL') ? 'DLL' : 'program'} for {headers.machine}.
            </>,
        );
    }

    if (fileVersion !== null || productVersion !== null) {
        facts.push(
            <>
                {fileVersion !== null && (
                    <>
                        File version <span className="mono">{fileVersion}</span>.{' '}
                    </>
                )}
                {productVersion !== null && (
                    <>
                        Product version{' '}
                        <span className="mono">
                            <Breakable text={productVersion} />
                        </span>
                        .
                    </>
                )}
                {company !== null && <> From {company}.</>}
            </>,
        );
    }

    if (assembly?.sourceRevision != null) {
        facts.push(
            <>
                Built from commit <span className="mono">{assembly.sourceRevision}</span>
                {assembly.repositoryUrl !== null && (
                    <>
                        {' '}
                        of{' '}
                        <span className="mono">
                            <Breakable text={assembly.repositoryUrl} />
                        </span>
                    </>
                )}
                , as the .NET SDK records it after the + of the product version.
            </>,
        );
    }

    if (code !== null) {
        facts.push(code);
    }

    if (debugRead) {
        facts.push(
            embedded ? (
                'Its portable PDB, the file of its symbols, is embedded in it.'
            ) : pdb !== null ? (
                <>
                    Its symbols are in{' '}
                    <span className="mono">
                        <Breakable text={pdb.path.slice(Math.max(pdb.path.lastIndexOf('/'), pdb.path.lastIndexOf('\\')) + 1)} />
                    </span>
                    , a {pdb.portable ? 'portable' : 'Windows'} PDB, which a symbol server finds by the ID <span className="mono nowrap">{pdb.signature}</span>{' '}
                    and age <span className="mono">{pdb.age}</span>.
                </>
            ) : (
                'It names no PDB.'
            ),
        );
        facts.push(
            deterministic
                ? 'Built deterministically: the same source gives the same file, and the time stamp in its header is a hash, not a date.'
                : `Its header says it was linked at ${linkedAt(headers.timeStamp)}.`,
        );
    }

    if (has(image.clr?.flags, 'STRONGNAMESIGNED')) {
        facts.push(
            <>
                Strong-name signed
                {assembly?.publicKeyToken != null && (
                    <>
                        , with the public key token <span className="mono">{assembly.publicKeyToken}</span>
                    </>
                )}
                .
            </>,
        );
    }

    if (headers !== null) {
        facts.push(
            image.signature === null
                ? 'It has no Authenticode signature.'
                : image.signature.held
                  ? `It has an Authenticode signature (${bytes(image.signature.tableSize)}). DumpMiner does not check it.`
                  : `Its header points to an Authenticode signature of ${bytes(image.signature.tableSize)}, which the loader does not map into memory, so the dump does not hold it. DumpMiner does not check it.`,
        );
    }

    if (headers !== null && image.clr === null && !image.missing.includes('cli-header')) {
        const on = (flag: string): string => (has(headers.dllCharacteristics, flag) ? 'on' : 'off');
        facts.push(`Exploit protections in its header: ASLR ${on('DYNAMIC_BASE')}, DEP ${on('NX_COMPAT')}, Control Flow Guard ${on('GUARD_CF')}.`);
        if (image.imports !== null) {
            facts.push(`Imports ${plural(image.imports.functions, 'function')} from ${plural(image.imports.modules.length, 'DLL')}.`);
        }

        if (image.exports !== null) {
            facts.push(`Exports ${plural(image.exports.functions, 'function')}, ${count(image.exports.names)} by name.`);
        }
    }

    return (
        <ul className="plain module-image-facts">
            {facts.map((fact, i) => (
                // The facts are built in a fixed order, so their position is their identity.
                <li key={i}>{fact}</li>
            ))}
        </ul>
    );
}

/**
 * The fields whose values are names, which read as words; every other value is a number, a version or an ID, which
 * the lists set in the code font, so that equal values look the same in every list.
 */
const NAMES: ReadonlySet<string> = new Set([
    'AssemblyConfiguration',
    'AssemblyCompany',
    'AssemblyProduct',
    'Comments',
    'CompanyName',
    'FileDescription',
    'LegalCopyright',
    'LegalTrademarks',
    'PrivateBuild',
    'ProductName',
    'SpecialBuild',
]);

function Value({ text, id }: { text: string; id: boolean }) {
    return id ? (
        <span className="mono">
            <Breakable text={text} />
        </span>
    ) : (
        <Breakable text={text} />
    );
}

function Row({ name, children }: { name: string; children: ReactNode }) {
    return (
        <>
            <dt>{name}</dt>
            <dd>{children}</dd>
        </>
    );
}

const flagList = (flags: readonly string[]): ReactNode =>
    flags.length === 0 ? <span className="mute">none</span> : <span className="mono">{flags.join(' ')}</span>;

/** Every field, by the names dumpbin, corflags and R2RDump give them. */
function Fields({ image, name }: { image: ModuleImage; name: string }) {
    const { headers, clr, readyToRun, assembly, version } = image;
    return (
        <div className="image-fields">
            {headers !== null && (
                <>
                    <h4>PE headers</h4>
                    <dl className="facts">
                        <Row name="Format">{headers.format}</Row>
                        <Row name="Machine">
                            <span className="mono">{headers.machineValue}</span> {headers.machine}
                            {headers.machineTargetOS !== null && (
                                <>, ReadyToRun code for {headers.machineTargetOS} (crossgen2 XORs the machine with a value per system)</>
                            )}
                        </Row>
                        <Row name="TimeDateStamp">
                            <span className="mono">{headers.timeStamp}</span>
                        </Row>
                        <Row name="Characteristics">{flagList(headers.characteristics)}</Row>
                        <Row name="Subsystem">
                            <span className="mono">{headers.subsystem}</span>
                        </Row>
                        <Row name="DllCharacteristics">{flagList(headers.dllCharacteristics)}</Row>
                        <Row name="Linker">
                            <span className="mono">{headers.linkerVersion}</span>
                        </Row>
                        <Row name="ImageBase">
                            <span className="mono">{headers.headerImageBase}</span>
                        </Row>
                        <Row name="SizeOfImage">
                            <span className="mono">0x{headers.sizeOfImage.toString(16)}</span>
                        </Row>
                        <Row name="CheckSum">
                            <span className="mono">{headers.checkSum}</span>
                        </Row>
                        <Row name="AddressOfEntryPoint">
                            <span className="mono">{headers.entryPoint}</span>
                        </Row>
                    </dl>
                    <div className="table-wrap" role="region" aria-label={`The sections of ${name}`} tabIndex={0}>
                        <table className="changes explore-table image-sections">
                            <caption className="small mute">Sections</caption>
                            <thead>
                                <tr>
                                    <th scope="col">Name</th>
                                    <th scope="col">VirtualAddress</th>
                                    <th scope="col" className="num">
                                        VirtualSize
                                    </th>
                                    <th scope="col" className="num">
                                        SizeOfRawData
                                    </th>
                                    <th scope="col">Characteristics</th>
                                </tr>
                            </thead>
                            <tbody>
                                {headers.sections.map((s) => (
                                    <tr key={s.virtualAddress}>
                                        <th scope="row" className="mono">
                                            {s.name}
                                        </th>
                                        <td className="mono small">{s.virtualAddress}</td>
                                        <td className="num mono small">0x{s.virtualSize.toString(16)}</td>
                                        <td className="num mono small">0x{s.rawSize.toString(16)}</td>
                                        <td className="mono small">{s.characteristics.join(' ')}</td>
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                </>
            )}
            {clr !== null && (
                <>
                    <h4>CLI header</h4>
                    <dl className="facts">
                        <Row name="Runtime version">
                            <span className="mono">{clr.headerVersion}</span>
                        </Row>
                        <Row name="Flags">{flagList(clr.flags)}</Row>
                        <Row name="Metadata version">
                            {clr.metadataVersion === null ? <span className="mute">not read</span> : <span className="mono">{clr.metadataVersion}</span>}
                        </Row>
                        {clr.entryPointToken !== null && (
                            <Row name="EntryPointToken">
                                <span className="mono">{clr.entryPointToken}</span>
                            </Row>
                        )}
                        <Row name="StrongNameSignature">
                            {clr.strongNameSignatureSize === 0 ? <span className="mute">none</span> : bytes(clr.strongNameSignatureSize)}
                        </Row>
                        {clr.nGenImage && <Row name="ManagedNativeHeader">NGen code (no ReadyToRun signature)</Row>}
                    </dl>
                </>
            )}
            {readyToRun !== null && (
                <>
                    <h4>ReadyToRun header</h4>
                    <dl className="facts">
                        <Row name="Version">
                            <span className="mono">
                                {readyToRun.majorVersion}.{readyToRun.minorVersion}
                            </span>
                        </Row>
                        <Row name="Flags">{flagList(readyToRun.flags)}</Row>
                        {readyToRun.compiler !== null && <Row name="Compiler">{readyToRun.compiler}</Row>}
                        {readyToRun.ownerComposite !== null && (
                            <Row name="OwnerCompositeExecutable">
                                <span className="mono">{readyToRun.ownerComposite}</span>
                            </Row>
                        )}
                        {readyToRun.componentAssemblies !== null && <Row name="ComponentAssemblies">{count(readyToRun.componentAssemblies)}</Row>}
                    </dl>
                </>
            )}
            {assembly !== null && (
                <>
                    <h4>Assembly</h4>
                    <dl className="facts">
                        <Row name="Identity">
                            <span className="mono">
                                <Breakable
                                    text={`${assembly.name}, Version=${assembly.version}, Culture=${assembly.culture ?? 'neutral'}, PublicKeyToken=${assembly.publicKeyToken ?? 'null'}`}
                                />
                            </span>
                        </Row>
                        {(
                            [
                                ['AssemblyFileVersion', assembly.fileVersion],
                                ['AssemblyInformationalVersion', assembly.informationalVersion],
                                ['Source revision', assembly.sourceRevision],
                                ['RepositoryUrl', assembly.repositoryUrl],
                                ['TargetFramework', assembly.targetFramework],
                                ['AssemblyConfiguration', assembly.configuration],
                                ['AssemblyCompany', assembly.company],
                                ['AssemblyProduct', assembly.product],
                            ] as const
                        ).map(
                            ([name, value]) =>
                                value !== null && (
                                    <Row key={name} name={name}>
                                        <Value text={value} id={!NAMES.has(name)} />
                                    </Row>
                                ),
                        )}
                    </dl>
                </>
            )}
            {image.debug.length > 0 && (
                <div className="table-wrap" role="region" aria-label={`The debug directory of ${name}`} tabIndex={0}>
                    <table className="changes explore-table image-debug">
                        <caption className="small mute">Debug directory</caption>
                        <thead>
                            <tr>
                                <th scope="col">Type</th>
                                <th scope="col">Version</th>
                                <th scope="col" className="num">
                                    Size
                                </th>
                                <th scope="col">Data</th>
                            </tr>
                        </thead>
                        <tbody>
                            {image.debug.map((d, i) => (
                                // Entries keep the file's order, and two can have the same type.
                                <tr key={i}>
                                    <th scope="row" className="mono">
                                        {d.type}
                                    </th>
                                    <td className="mono small">
                                        0x{d.majorVersion.toString(16)}.0x{d.minorVersion.toString(16)}
                                    </td>
                                    <td className="num mono small">0x{d.dataSize.toString(16)}</td>
                                    <td className="mono small">
                                        <DebugData entry={d} />
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            <h4>Signature, imports and exports</h4>
            <dl className="facts">
                <Row name="Certificate table">
                    {image.signature === null ? (
                        <span className="mute">none</span>
                    ) : (
                        <>
                            {bytes(image.signature.tableSize)}
                            {image.signature.held
                                ? `, ${image.signature.certificateType ?? 'of an unknown type'}; not checked`
                                : ', not in the dump: the loader does not map it'}
                        </>
                    )}
                </Row>
                <Row name="Imports">
                    {image.imports === null ? (
                        <span className="mute">{image.missing.includes('imports') ? 'not read' : 'none'}</span>
                    ) : (
                        <>
                            {plural(image.imports.functions, 'function')} from{' '}
                            {image.imports.modules.map((m, i) => (
                                <Fragment key={`${m.name}-${String(i)}`}>
                                    {i > 0 && ', '}
                                    <span className="mono">{m.name}</span> ({count(m.functions)})
                                </Fragment>
                            ))}
                        </>
                    )}
                </Row>
                <Row name="Exports">
                    {image.exports === null ? (
                        <span className="mute">{image.missing.includes('exports') ? 'not read' : 'none'}</span>
                    ) : (
                        <>
                            {plural(image.exports.functions, 'function')}, {count(image.exports.names)} by name
                            {image.exports.name !== null && (
                                <>
                                    , as <span className="mono">{image.exports.name}</span>
                                </>
                            )}
                        </>
                    )}
                </Row>
            </dl>
            {version !== null && (
                <>
                    <h4>Version resource</h4>
                    <dl className="facts">
                        <Row name="FILEVERSION">
                            <span className="mono">{version.fileVersion}</span>
                        </Row>
                        <Row name="PRODUCTVERSION">
                            <span className="mono">{version.productVersion}</span>
                        </Row>
                        <Row name="FILEFLAGS">{flagList(version.fileFlags)}</Row>
                        {version.language !== null && (
                            <Row name="String table">
                                <span className="mono">{version.language}</span>
                            </Row>
                        )}
                        {version.strings.map((s) => (
                            <Row key={s.key} name={s.key}>
                                <Value text={s.value} id={!NAMES.has(s.key)} />
                            </Row>
                        ))}
                    </dl>
                </>
            )}
            <p className="small mute">
                dotnet-dump&apos;s <span className="mono nowrap">modules -v</span> prints each module&apos;s file version and PDB, and WinDbg&apos;s{' '}
                <span className="mono nowrap">lmv m name</span> its version resource. From a saved file,{' '}
                <span className="mono nowrap">dumpbin /headers /imports /exports</span> and <span className="mono nowrap">corflags</span> read the same fields.
            </p>
        </div>
    );
}

/** An entry's data as the file stores it; an ID or a checksum is one value and never wraps. */
function DebugData({ entry }: { entry: ModuleImage['debug'][number] }) {
    if (entry.pdb !== null) {
        return (
            <>
                <Breakable text={entry.pdb.path} /> <span className="nowrap">{entry.pdb.signature}</span> age {entry.pdb.age}
                {entry.pdb.portable ? ' portable' : ''}
            </>
        );
    }

    if (entry.checksumAlgorithm !== null) {
        return (
            <>
                {entry.checksumAlgorithm} <span className="nowrap">{entry.checksum}</span>
            </>
        );
    }

    return entry.perfMapFile !== null ? <Breakable text={entry.perfMapFile} /> : (entry.exDllCharacteristics?.join(' ') ?? null);
}
