import { Fragment, useEffect, useRef, useState, type RefObject } from 'react';
import { Button, Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { LoadedModule, ModuleReport, NativeLibrary } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, hex, plural } from '../report/format';
import { Answered } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { PlaceLink } from './links';
import { MetadataView } from './MetadataView';
import { ModuleImageView } from './ModuleImageView';
import { TokenView } from './TokenView';
import { metadataPlace } from './places';
import { Domains, RuntimeTypeView } from './RuntimeView';
import { FolderChoice, SaveOutcome, useSave } from './SaveToFolder';
import { Breakable } from '../report/Breakable';

/** Whether a module matches what the user typed, in its file name or its path, ignoring case. */
export const moduleMatches = (module: Pick<LoadedModule, 'name' | 'path'>, text: string): boolean => {
    const wanted = text.trim().toLowerCase();
    return wanted === '' || module.name.toLowerCase().includes(wanted) || (module.path?.toLowerCase().includes(wanted) ?? false);
};

/** The modules loaded in the dumped process: .NET assemblies and native libraries. */
export function ModulesView({
    module,
    metadata = null,
    runtime = null,
    token = null,
}: {
    module: string | null;
    metadata?: string | null;
    runtime?: string | null;
    token?: string | null;
}) {
    const explorer = useExplorer();
    const query = ask.modules();
    const answer = useAnswer(explorer?.session ?? null, query);
    if (token !== null) {
        return (
            <div className="explore modules-view">
                <TokenView value={token} />
            </div>
        );
    }

    if (runtime !== null) {
        return (
            <div className="explore modules-view">
                <RuntimeTypeView methodTable={runtime} />
            </div>
        );
    }

    if (metadata !== null) {
        return (
            <div className="explore modules-view">
                <MetadataView target={metadata} />
            </div>
        );
    }

    return (
        <div className="explore modules-view">
            <section aria-labelledby="modules">
                <h2 id="modules" tabIndex={-1}>
                    Modules
                </h2>
                <Answered answer={answer} query={query} doing="Reading the modules">
                    {(report) => <Modules report={report} focus={module} />}
                </Answered>
            </section>
            {module === null && <Domains />}
        </div>
    );
}

/** The folder of a path, Windows' or another system's. */
const folderOf = (path: string): string => path.slice(0, Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\')));

/** The program's own module, named by the dump's entry assembly, and the folder it was loaded from. */
function program(report: ModuleReport): { module: LoadedModule | undefined; folder: string | null } {
    const entry = report.dump.entryAssembly?.toLowerCase();
    const module = entry === undefined ? undefined : report.modules.find((m) => m.inRuntimeList && m.name.toLowerCase().replace(/\.(dll|exe)$/, '') === entry);
    return { module, folder: module?.path == null ? null : folderOf(module.path) };
}

/** How many modules a sentence names before it counts them instead. */
const BESIDE_NAMED = 3;

/** Module names NuGet reserves for Microsoft: in a program's folder, such a module is a Microsoft package, not the team's code. */
const fromMicrosoft = (m: LoadedModule): boolean => /^(System|Microsoft)\./i.test(m.name);

/** Module names in a sentence, up to a few; more are counted. */
function Named({ modules, noun }: { modules: readonly LoadedModule[]; noun: string }) {
    return modules.length > BESIDE_NAMED ? (
        <>{plural(modules.length, noun)}</>
    ) : (
        <>
            {modules.map((m, i) => (
                <span key={m.imageBase}>
                    {i > 0 && (i === modules.length - 1 ? ' and ' : ', ')}
                    <span className="mono">{m.name}</span>
                </span>
            ))}
        </>
    );
}

/** The modules in the program's folder, which ship with it: its own code, packages it uses, and Microsoft's packages. */
function Beside({ modules }: { modules: readonly LoadedModule[] }) {
    const microsoft = modules.filter(fromMicrosoft);
    const others = modules.filter((m) => !fromMicrosoft(m));
    return (
        <>
            {others.length > 0 && (
                <>
                    <Named modules={others} noun="other module" /> {others.length === 1 ? 'ships' : 'ship'} with it, in the same folder: your own code or{' '}
                    {others.length === 1 ? 'a package' : 'packages'} your program uses.{' '}
                </>
            )}
            {microsoft.length > 0 && (
                <>
                    <Named modules={microsoft} noun="module" />, in the same folder, {microsoft.length === 1 ? 'is a package' : 'are packages'} from Microsoft:
                    names that begin with System. or Microsoft. are Microsoft&apos;s.{' '}
                </>
            )}
        </>
    );
}

function Modules({ report, focus }: { report: ModuleReport; focus: string | null }) {
    const expert = useExpert();
    const [filter, setFilter] = useKept('modules.filter', '');
    const [chosen, setChosen] = useState<LoadedModule | null>(null);
    // The modules whose file the user opened, by image base: each is read when it is first opened.
    const [opened, setOpened] = useState<ReadonlySet<string>>(new Set());
    const toggle = (imageBase: string): void =>
        setOpened((current) => {
            const next = new Set(current);
            if (!next.delete(imageBase)) {
                next.add(imageBase);
            }

            return next;
        });
    const saveHeading = useRef<HTMLHeadingElement>(null);
    const focused = useRef<HTMLTableRowElement>(null);
    useEffect(() => {
        focused.current?.scrollIntoView({ block: 'center' });
        focused.current?.focus();
    }, [focus]);

    const managed = report.modules.filter((m) => m.inRuntimeList).length;
    const native = report.modules.length - managed;
    const own = program(report);
    const besideIt = own.folder === null ? [] : report.modules.filter((m) => m !== own.module && m.path !== null && folderOf(m.path) === own.folder);
    const kind = (m: LoadedModule): string =>
        m === own.module
            ? 'your program'
            : `${m.inRuntimeList ? '.NET assembly' : 'native DLL'}${own.folder !== null && m.path !== null && folderOf(m.path) === own.folder ? (fromMicrosoft(m) ? ", a Microsoft package in your program's folder" : ", in your program's folder") : ''}`;
    const shown = report.modules.filter((m) => m.name === focus || moduleMatches(m, filter));
    const libraries = report.nativeLibraries;
    const librariesShown = libraries.filter((l) => l.name === focus || moduleMatches(l, filter));
    // Mach-O images on macOS, ELF files on Linux: one dump holds one kind.
    const libraryFiles =
        libraries[0]?.format === 'mach-o' ? 'Mach-O images: the executable and its .dylib libraries' : 'ELF files: the executable and its .so libraries';
    const focusedLibrary = shown.some((m) => m.name === focus) ? null : focus;
    return (
        <>
            <p>
                {plural(report.modules.length + libraries.length, 'module')} loaded: {plural(managed, '.NET assembly', '.NET assemblies')}
                {native > 0 && ` and ${plural(native, 'native DLL')}`}
                {libraries.length > 0 && ` and ${plural(libraries.length, 'native library', 'native libraries')}`}.{' '}
                {own.module !== undefined && (
                    <>
                        Your program is <span className="mono">{own.module.name}</span>. <Beside modules={besideIt} />
                        To read a module&apos;s code, save its file under &quot;Save the modules&apos; files&quot;, below the list.{' '}
                    </>
                )}
                <span className="small mute">
                    {libraries.length === 0
                        ? 'The list holds .NET assemblies, and on Windows native DLLs too.'
                        : 'The list holds .NET assemblies; the native libraries are in their own list, below it.'}
                </span>
            </p>
            {report.modulesWithoutImage.length > 0 && (
                <p className="small">
                    The runtime also lists {plural(report.modulesWithoutImage.length, 'module')} that {report.modulesWithoutImage.length === 1 ? 'has' : 'have'}{' '}
                    no file image in memory, such as code made at run time with System.Reflection.Emit, so{' '}
                    {report.modulesWithoutImage.length === 1 ? 'it' : 'they'} cannot be saved to a file:{' '}
                    <span className="mono">{report.modulesWithoutImage.join(', ')}</span>.
                </p>
            )}
            <SearchField className="filter" value={filter} onChange={setFilter}>
                <Label>Find modules by name or path</Label>
                <Input />
            </SearchField>
            {filter.trim() !== '' && (
                <p className="small mute" role="status">
                    {libraries.length === 0
                        ? shown.length === 0
                            ? 'No module matches.'
                            : `${plural(shown.length, 'module')} of ${count(report.modules.length)}.`
                        : shown.length === 0 && librariesShown.length === 0
                          ? 'No module or native library matches.'
                          : `${plural(shown.length, 'module')} of ${count(report.modules.length)}, ${plural(librariesShown.length, 'native library', 'native libraries')} of ${count(libraries.length)}.`}
                </p>
            )}
            {shown.length > 0 && (
                <div className="table-wrap modules-wrap">
                    <table className="changes explore-table modules">
                        <thead>
                            <tr>
                                <th scope="col">Module</th>
                                <th scope="col">Kind</th>
                                <th scope="col" className="num">
                                    Size
                                </th>
                                {/* Where a module was loaded matters to a debugger user; in the plain view the table fits 400 px without it. */}
                                {expert && (
                                    <>
                                        <th scope="col">ImageBase</th>
                                        <th scope="col" className="num">
                                            Runtime&apos;s size
                                        </th>
                                        <th scope="col">Layout</th>
                                        <th scope="col">Module address</th>
                                        <th scope="col">Assembly address</th>
                                    </>
                                )}
                            </tr>
                        </thead>
                        <tbody>
                            {shown.map((m) => (
                                <Fragment key={m.imageBase}>
                                    <tr
                                        ref={m.name === focus ? focused : undefined}
                                        tabIndex={m.name === focus ? -1 : undefined}
                                        className={m.name === focus ? 'focused' : undefined}
                                    >
                                        <th scope="row">
                                            <span className="mono">
                                                <Breakable text={m.name} />
                                            </span>
                                            <span className="small mute mono module-path">
                                                <Breakable text={m.path ?? 'no path: loaded from bytes'} />
                                            </span>
                                            <span className="small module-actions">
                                                {/* It opens in place, so it is a twisty that turns, as every disclosure is, not a link. */}
                                                <Button
                                                    className="react-aria-Button link toggle"
                                                    aria-expanded={opened.has(m.imageBase)}
                                                    {...(opened.has(m.imageBase) ? { 'aria-controls': imageRowId(m) } : {})}
                                                    onPress={() => toggle(m.imageBase)}
                                                >
                                                    <span className="twisty" aria-hidden="true">
                                                        ▸
                                                    </span>{' '}
                                                    About its file
                                                </Button>
                                                {m.inRuntimeList && <PlaceLink to={metadataPlace(m.name)}>Its types</PlaceLink>}
                                                <Button
                                                    className="react-aria-Button link"
                                                    onPress={() => {
                                                        setChosen(m);
                                                        // The save section is below the list: the next step is there.
                                                        requestAnimationFrame(() => saveHeading.current?.focus());
                                                    }}
                                                >
                                                    Save its file
                                                </Button>
                                            </span>
                                        </th>
                                        <td>
                                            {kind(m)}
                                            {m.timesLoaded > 1 && `, loaded ${plural(m.timesLoaded, 'time')}`}
                                            {expert && !m.inLoaderList && <span className="small mute"> · not in the loader's list</span>}
                                        </td>
                                        <td className={expert ? 'num mono small' : 'num'}>{expert ? hex(m.sizeBytes) : bytes(m.sizeBytes)}</td>
                                        {expert && (
                                            <>
                                                <td className="mono small">{m.imageBase}</td>
                                                <RuntimeCells runtime={m.runtime} />
                                            </>
                                        )}
                                    </tr>
                                    {opened.has(m.imageBase) && (
                                        <tr id={imageRowId(m)} className="module-image-row">
                                            <td colSpan={expert ? 8 : 3}>
                                                <ModuleImageView module={m} />
                                            </td>
                                        </tr>
                                    )}
                                </Fragment>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {expert && shown.length > 0 && (
                <p className="small mute">
                    Size is what the loader&apos;s list in the dump gives for the image at the row&apos;s ImageBase; for a module not in that list, it is the
                    runtime&apos;s. <span className="mono">lm</span> can list a file at another base, with another size, where the file is mapped too; a .NET
                    assembly&apos;s ImageBase here is where the runtime loaded it, as <span className="mono">clrmodules -v</span> prints it. The runtime&apos;s
                    size is <span className="mono">clrmodules -v</span>&apos;s Size: the file&apos;s size for a Flat layout, the PE header&apos;s SizeOfImage
                    for a Mapped or Loaded one.
                </p>
            )}
            {expert && <Sos commands={native > 0 || libraries.length > 0 ? ['clrmodules -v', 'lm'] : ['clrmodules -v']} />}
            {librariesShown.length > 0 && <NativeLibraries libraries={librariesShown} files={libraryFiles} focus={focusedLibrary} focused={focused} />}
            <SaveModules
                // What was written belongs to the modules chosen then: another choice starts with no result shown.
                key={chosen?.imageBase ?? (filter.trim() === '' ? 'all' : `shown:${shown.map((m) => m.imageBase).join(' ')}`)}
                shown={filter.trim() === '' ? null : shown}
                total={report.modules.length}
                chosen={chosen}
                onAll={() => setChosen(null)}
                heading={saveHeading}
            />
        </>
    );
}

/**
 * The native libraries that are not PE files: the ELF files of a Linux process, the Mach-O images of a macOS one. They
 * are listed, not saved: saving rebuilds PE files only.
 */
function NativeLibraries({
    libraries,
    files,
    focus,
    focused,
}: {
    libraries: readonly NativeLibrary[];
    files: string;
    focus: string | null;
    focused: RefObject<HTMLTableRowElement | null>;
}) {
    const expert = useExpert();
    return (
        <section aria-labelledby="native-libraries">
            <h3 id="native-libraries" tabIndex={-1}>
                Native libraries
            </h3>
            <p>
                The native code the process loaded, as {files}: the executable that started it, the libraries of the .NET runtime and those of the system. Their
                files cannot be saved here.{' '}
                <span className="small mute">
                    .NET&apos;s own libraries record their version in the file, read from the dump or, where the dump lacks it, from the same build&apos;s file
                    on this machine; DumpMiner reads no version of other libraries.{' '}
                    {expert
                        ? 'The build ID names the exact build: debuggers and symbol servers look files up by it.'
                        : 'The Expert view shows the build ID, which names the exact build.'}
                </span>
            </p>
            <div className="table-wrap" role="region" aria-labelledby="native-libraries" tabIndex={0}>
                <table className="changes explore-table native-libraries">
                    <thead>
                        <tr>
                            <th scope="col">Library</th>
                            <th scope="col">Version</th>
                            <th scope="col" className="num">
                                Size
                            </th>
                            {expert && (
                                <>
                                    <th scope="col">ImageBase</th>
                                    <th scope="col">Build ID</th>
                                </>
                            )}
                        </tr>
                    </thead>
                    <tbody>
                        {libraries.map((l) => (
                            <tr
                                key={l.imageBase}
                                ref={l.name === focus ? focused : undefined}
                                tabIndex={l.name === focus ? -1 : undefined}
                                className={l.name === focus ? 'focused' : undefined}
                            >
                                <th scope="row">
                                    <span className="mono">
                                        <Breakable text={l.name} />
                                    </span>
                                    {l.path !== null && (
                                        <span className="small mute mono module-path">
                                            <Breakable text={l.path} />
                                        </span>
                                    )}
                                </th>
                                <td className={l.version === null ? 'mute' : 'mono'}>{l.version ?? 'not read'}</td>
                                <td className={expert ? 'num mono small' : 'num'}>{expert ? hex(l.sizeBytes) : bytes(l.sizeBytes)}</td>
                                {expert && (
                                    <>
                                        <td className="mono small">{l.imageBase}</td>
                                        <td className="mono small">
                                            {l.buildId === null ? <span className="mute">none in the dump</span> : <Breakable text={l.buildId} />}
                                        </td>
                                    </>
                                )}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {expert && (
                <p className="small mute">
                    Size is the span of the library&apos;s loadable segments in memory, from its ImageBase, the zero-filled .bss at the end included;{' '}
                    <span className="mono">lm</span> prints the size of the file&apos;s mappings, which can leave the .bss out.
                </p>
            )}
        </section>
    );
}

/** The id of the row that shows what a module's file says about itself. */
const imageRowId = (module: LoadedModule): string => `module-image-${module.imageBase}`;

/** What the runtime keeps of a module, as clrmodules -v prints it; blank cells for a module no runtime lists. */
function RuntimeCells({ runtime }: { runtime: LoadedModule['runtime'] }) {
    if (runtime == null) {
        return (
            <td colSpan={4} className="small mute">
                not a .NET assembly
            </td>
        );
    }

    return (
        <>
            <td className="num mono small">{hex(runtime.sizeBytes)}</td>
            <td className="small">{runtime.layout}</td>
            <td className="mono small">{runtime.address}</td>
            <td className="mono small">{runtime.assemblyAddress ?? <span className="mute">none</span>}</td>
        </>
    );
}

const SOURCE: Readonly<Record<NonNullable<Extraction['source']>, string>> = {
    dump: "rebuilt from the dump's memory",
    'local-file': 'the same build, from the path the dump names on this machine',
    'symbol-cache': 'the same build, from the symbol cache',
    'symbol-server': 'the same build, downloaded from a symbol server',
    'program-folder': "the same build, from the program's folder",
};

type Extraction = ModuleReport['extractions'][number];

/** What is wrong with a saved module's file, in words; empty when nothing is. */
function caveats(extraction: Extraction): string[] {
    const notes: string[] = [];
    if (extraction.error !== null) {
        notes.push(extraction.error);
    }

    if (extraction.pagesMissing > 0) {
        notes.push(`${plural(extraction.pagesMissing, 'page')} that the dump does not hold ${extraction.pagesMissing === 1 ? 'is' : 'are'} zeros`);
    }

    if (extraction.dataWrittenByProcess === true) {
        notes.push('its data sections hold the values the process wrote, not those of the original file');
    }

    if (extraction.signatureOmitted) {
        notes.push('it lacks the signature of the original file');
    }

    return notes;
}

/**
 * Saves the modules' files, the one chosen in the list, those the filter shows or all of them, into a new folder for
 * the dump inside a folder the user chooses, so that a decompiler can read their code. Modules are named by the
 * address each is loaded at, so that exactly those listed are written.
 */
function SaveModules({
    shown,
    total,
    chosen,
    onAll,
    heading,
}: {
    shown: readonly LoadedModule[] | null;
    total: number;
    chosen: LoadedModule | null;
    onAll: () => void;
    heading: RefObject<HTMLHeadingElement | null>;
}) {
    const session = useExplorer()?.session ?? null;
    const imageBases = chosen !== null ? [chosen.imageBase] : (shown?.map((m) => m.imageBase) ?? []);
    const [saving, save] = useSave((folder) => (session === null ? Promise.reject(new Error('No dump is open.')) : session.saveModules(folder, imageBases)));
    if (session === null || (chosen === null && shown?.length === 0)) {
        return null;
    }

    return (
        <section aria-labelledby="save-modules">
            <h3 id="save-modules" ref={heading} tabIndex={-1}>
                {chosen === null ? (
                    "Save the modules' files"
                ) : (
                    <>
                        Save the file of <span className="mono">{chosen.name}</span>
                    </>
                )}
            </h3>
            <p>
                To read a module&apos;s code in a decompiler, save its file. DumpMiner rebuilds each file from the dump, or takes the same build from this
                machine or from a symbol server (a site, such as Microsoft&apos;s, that serves the files of published builds), and writes the files into a new
                folder named after the dump, inside the folder you choose.{' '}
                {chosen === null
                    ? 'Press "Save its file" on a module to save that one only, or type a name in "Find modules by name or path" to save only the modules the list then shows.'
                    : `Only ${chosen.name}, loaded at ${chosen.imageBase}, is written.`}
            </p>
            {chosen !== null && (
                <Button className="react-aria-Button quiet" onPress={onAll}>
                    {shown === null ? `Choose all ${count(total)} modules instead` : `Choose the ${plural(shown.length, 'module')} shown instead`}
                </Button>
            )}{' '}
            <FolderChoice
                action={
                    chosen !== null
                        ? `Save ${chosen.name}`
                        : shown === null
                          ? `Save all ${count(total)} modules`
                          : `Save the ${plural(shown.length, 'module')} shown`
                }
                title={chosen !== null ? `Save ${chosen.name} in a folder` : 'Save the modules in a folder'}
                isDisabled={saving.status === 'saving'}
                onFolder={save}
            />
            <SaveOutcome saving={saving}>{(result) => <Saved extractions={result.extractions} />}</SaveOutcome>
        </section>
    );
}

function Saved({ extractions }: { extractions: readonly Extraction[] }) {
    const written = extractions.filter((e) => e.outputPath !== null);
    const folder = written[0]?.outputPath == null ? null : folderOf(written[0].outputPath);
    return (
        <>
            <p>
                Wrote {count(written.length)} of {plural(extractions.length, 'module')}
                {folder !== null && (
                    <>
                        {' '}
                        into <span className="mono">{folder}</span>
                    </>
                )}
                .
            </p>
            <div className="table-wrap">
                <table className="changes explore-table saved-modules">
                    <thead>
                        <tr>
                            <th scope="col">Module</th>
                            <th scope="col">Where the file came from</th>
                            <th scope="col">Caveats</th>
                        </tr>
                    </thead>
                    <tbody>
                        {extractions.map((e) => (
                            <tr key={e.module.imageBase}>
                                <th scope="row" className="mono">
                                    <Breakable text={e.module.name} />
                                </th>
                                <td>{e.source === null ? <span className="mute">not written</span> : SOURCE[e.source]}</td>
                                <td>{caveats(e).join('; ') || <span className="mute">none</span>}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        </>
    );
}
