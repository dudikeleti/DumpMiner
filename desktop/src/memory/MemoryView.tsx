import { Fragment, useState, useSyncExternalStore } from 'react';
import { useExpert } from '../app/expert';
import { Button } from 'react-aria-components';
import type { MemoryCategory, MemoryReport, Owner, RetainedReport } from '../host/protocol';
import { bytes, count, NBSP, plural, rootKind, rootName, share, type Names } from '../report/format';
import { MemberName, TypeName, useNames } from '../report/names';
import { useBytes } from '../explore/HeapParts';
import { categoryLabel } from './categories';
import { CategoryHelp, hasHelp } from './CategoryHelp';
import { useCurrentPlace, useExplorer } from '../explore/context';
import { CompositionBar } from '../explore/graphs/CompositionBar';
import { bySize, slotOf } from '../explore/graphs/composition';
import { OwnerTreemap } from '../explore/graphs/OwnerTreemap';
import { ViewSwitch } from '../explore/graphs/ViewSwitch';
import { reasonText } from '../report/reasons';
import { Sos, THREAD_STATIC_LIVE } from '../report/Evidence';
import type { MemoryFailure, MemorySession } from './memory-session';

/** Where the dumped process's memory goes, and what keeps its .NET objects alive. */
export function MemoryView({ session }: { session: MemorySession }) {
    const state = useSyncExternalStore(session.subscribe, session.getSnapshot, session.getSnapshot);
    const running = state.phase === 'composition' || state.phase === 'owners';
    return (
        <div className="memory">
            <div className="memory-status">
                <p className="status" role="status">
                    {state.phase === 'composition'
                        ? 'Measuring where the memory goes…'
                        : state.phase === 'owners'
                          ? 'Measuring what keeps the objects alive: this walks the heap…'
                          : state.phase === 'stopped'
                            ? 'Stopped: what was measured is kept.'
                            : state.compositionError === null && state.retainedError === null
                              ? nothingMeasured(state.composition, state.retained)
                                  ? 'Nothing could be measured.'
                                  : partlyMeasured(state.composition, state.retained)
                                    ? 'Partly measured.'
                                    : 'Measured.'
                              : 'Part of it could not be measured.'}
                </p>
                {running && (
                    <Button className="react-aria-Button quiet" onPress={() => session.stop()}>
                        Stop measuring
                    </Button>
                )}
            </div>
            {state.composition !== null && <Composition report={state.composition} />}
            {state.compositionError !== null && <Failure title="Where the memory goes could not be measured" failure={state.compositionError} />}
            {state.retained !== null && <Owners report={state.retained} composition={state.composition} />}
            {state.retainedError !== null && <Failure title="What keeps the objects alive could not be measured" failure={state.retainedError} />}
        </div>
    );
}

/** A run that measured no part of the memory and no owner, as for a dump whose runtime could not be read. */
function nothingMeasured(composition: MemoryReport | null, retained: RetainedReport | null): boolean {
    return (
        (composition === null ||
            (composition.categories.every((c) => c.bytes === null || c.bytes === 0) && measuredParts(composition).every((part) => part.bytes === 0))) &&
        retained?.heap == null
    );
}

/** A run whose reports left a part out, as on a minidump, which holds the sizes of the heap's generations but not its objects. */
function partlyMeasured(composition: MemoryReport | null, retained: RetainedReport | null): boolean {
    return (composition !== null && composition.status !== 'complete') || (retained !== null && retained.status !== 'complete');
}

/**
 * The parts of the managed heap measured when the heap could not be measured whole, largest first, empty ones too: on a
 * minidump, the size of each generation, from the runtime's own records. Only the heap has parts with a size without one.
 */
function measuredParts(report: MemoryReport): MemoryCategory['children'][number][] {
    return report.categories
        .filter((c) => c.category === 'managed-heap' && c.bytes === null)
        .flatMap((c) => c.children.filter((part) => part.bytes !== null))
        .sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0));
}

/** The reason in plain words, then the report's note, without saying the same thing twice when the note starts with it. */
function why(code: string, note: string | null): string {
    const text = reasonText(code);
    if (note === null) {
        return `${text}.`;
    }

    return note.toLowerCase().startsWith(text.toLowerCase()) ? note : `${text}. ${note}`;
}

function Failure({ title, failure }: { title: string; failure: MemoryFailure }) {
    return (
        <div className="banner error" role="alert">
            <p>
                <b>{title}.</b> {failure.message}
            </p>
            {failure.hint !== null && <p className="small">{failure.hint}</p>}
        </div>
    );
}

/**
 * A category that could not be measured whole, by its name, or when some of its parts were measured, as the managed heap's
 * generations on a minidump, by what of it was not: the list above has just named those parts as measured.
 */
function unmeasuredLabel(category: MemoryCategory): string {
    if (!category.children.some((part) => part.bytes !== null)) {
        return categoryLabel(category.category);
    }

    return category.category === 'managed-heap' ? 'The objects of the managed heap' : `${categoryLabel(category.category)}, beyond the parts above`;
}

/** The process's memory by category, largest first, each with what it is made of. */
export function Composition({ report }: { report: MemoryReport }) {
    const expert = useExpert();
    const size = useBytes();
    // Largest first, in the order the bar draws them.
    const measured = bySize(report.categories.filter((c) => c.bytes !== null && c.bytes > 0));
    const total = report.totals.committedBytes ?? measured.reduce((sum, c) => sum + (c.bytes ?? 0), 0);
    const largest = measured[0];
    const unmeasured = report.categories.filter((c) => c.bytes === null);
    const parts = measured.length === 0 ? measuredParts(report) : [];
    return (
        <section aria-labelledby="composition">
            <h2 id="composition">Where the memory goes</h2>
            <p>
                {report.totals.committedBytes !== null ? (
                    <>
                        The process had <b>{bytes(total)}</b> committed.
                    </>
                ) : measured.length === 0 ? (
                    // With nothing measured, the status above already says so.
                    parts.length > 0 && <>Only these parts of the managed heap could be measured:</>
                ) : (
                    <>
                        The parts that could be measured add up to <b>{bytes(total)}</b>; the shares below are of that, not of the whole process.
                    </>
                )}
                {largest !== undefined && (
                    <>
                        {' '}
                        The largest part: {categoryLabel(largest.category)}, {bytes(largest.bytes ?? 0)} ({share(largest.bytes ?? 0, total)}).
                    </>
                )}
            </p>
            {parts.length > 0 && (
                <ul className="plain measured-parts">
                    {parts.map((part) => (
                        <li key={part.category}>
                            {categoryLabel(part.category)}: {part.bytes === 0 ? 'empty' : size(part.bytes ?? 0)}
                        </li>
                    ))}
                </ul>
            )}
            {report.status !== 'complete' && (
                <p className="small banner">
                    <b>{measured.length === 0 && parts.length === 0 ? 'Not measured' : 'Partly measured'}</b>:{' '}
                    {why(report.reasonCode ?? report.status, report.note)}
                </p>
            )}
            <CompositionBar report={report} />
            <ul className="plain parts">
                {measured.map((category) => (
                    <Part
                        key={category.category}
                        category={category}
                        total={total}
                        top
                        dotnetThreads={report.dump.runtimes[0]?.threads ?? null}
                        os={report.dump.os}
                        nativeShare={report.nativeShare}
                        privateBytes={report.totals.privateBytes}
                    />
                ))}
            </ul>
            {unmeasured.length > 0 && <p className="small mute">Not measured: {unmeasured.map(unmeasuredLabel).join('; ')}.</p>}
            {expert && <StoredComposition report={report} />}
        </section>
    );
}

/** A number of bytes to the byte, or a dash where the report has none. */
const exact = (value: number | null): string => (value === null ? '–' : count(value));

/**
 * The expert view's composition: every category as the report stores it, to the byte, with the totals, the source in
 * the dump they were read from, and the SOS commands that break the same address space down.
 */
function StoredComposition({ report }: { report: MemoryReport }) {
    const rows = report.categories.flatMap((category) => [{ category, part: false }, ...category.children.map((child) => ({ category: child, part: true }))]);
    const { totals, processCounters } = report;
    const [open, setOpen] = useState<ReadonlySet<string>>(() => new Set());
    const toggle = (category: string) => setOpen((now) => (now.has(category) ? new Set([...now].filter((c) => c !== category)) : new Set([...now, category])));
    return (
        <div className="stored-composition">
            <h3 className="small">As the report stores it</h3>
            <p className="small">
                Read from the dump&apos;s <span className="mono">{report.source}</span>: committed {exact(totals.committedBytes)}&nbsp;bytes, private{' '}
                {exact(totals.privateBytes)}, reserved {exact(totals.reservedBytes)}, resident {exact(totals.residentBytes)}.
                {processCounters !== null &&
                    ` The process's own counters: private ${exact(processCounters.privateBytes)}${NBSP}bytes, working set ${exact(processCounters.workingSetBytes)}, virtual ${exact(processCounters.virtualBytes)}.`}
                {report.nativeShare !== null &&
                    ` DM0200 counts ${exact(report.nativeShare.nativeBytes)}${NBSP}bytes of native memory, ${String(report.nativeShare.percent)}% of ${exact(report.nativeShare.privateBytes)}${NBSP}bytes of private memory${
                        totals.privateBytes !== null && report.nativeShare.privateBytes < totals.privateBytes
                            ? `: the private ${exact(totals.privateBytes)} less the ${exact(totals.privateBytes - report.nativeShare.privateBytes)}${NBSP}bytes of native pages that hold no data or that the dump lacks, which it leaves out of the native memory too`
                            : ''
                    }.`}{' '}
                A dash is a number the report does not have.
            </p>
            <div className="table-wrap" role="region" aria-label="The categories as the report stores them" tabIndex={0}>
                <table className="changes explore-table stored-categories">
                    <thead>
                        <tr>
                            <th scope="col">Category</th>
                            <th scope="col" className="num">
                                Bytes
                            </th>
                            <th scope="col" className="num">
                                Count
                            </th>
                            <th scope="col" className="num">
                                Free
                            </th>
                            <th scope="col" className="num">
                                Written
                            </th>
                            <th scope="col" className="num">
                                Missing
                            </th>
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map(({ category, part }) => {
                            const id = category.category;
                            const explained = open.has(id) && hasHelp(id);
                            return (
                                <Fragment key={id}>
                                    <tr className={part ? 'part' : undefined}>
                                        <th scope="row" className="small">
                                            <span className="category-cell">
                                                {part && <span aria-hidden="true">└</span>}
                                                <span>
                                                    {hasHelp(id) ? (
                                                        <Button
                                                            className="react-aria-Button link toggle"
                                                            aria-expanded={explained}
                                                            {...(explained ? { 'aria-controls': `memory-help-${id}` } : {})}
                                                            onPress={() => toggle(id)}
                                                        >
                                                            <span className="twisty" aria-hidden="true">
                                                                ▸
                                                            </span>{' '}
                                                            {categoryLabel(id)}
                                                        </Button>
                                                    ) : (
                                                        categoryLabel(id)
                                                    )}{' '}
                                                    <span className="mono mute nowrap">{id}</span>
                                                </span>
                                            </span>
                                        </th>
                                        <td className="num mono small">{exact(category.bytes)}</td>
                                        <td className="num mono small">{exact(category.count)}</td>
                                        <td className="num mono small">{exact(category.freeBytes)}</td>
                                        <td className="num mono small">{exact(category.writtenBytes)}</td>
                                        <td className="num mono small">{exact(category.missingBytes)}</td>
                                    </tr>
                                    {explained && (
                                        <tr className="category-explained" id={`memory-help-${id}`}>
                                            <td colSpan={6}>
                                                <CategoryHelp category={id} />
                                            </td>
                                        </tr>
                                    )}
                                </Fragment>
                            );
                        })}
                    </tbody>
                </table>
            </div>
            <ul className="plain small mute column-legend">
                <li>
                    <b>Category</b>: open a name for what it counts, how DumpMiner measured it, and where SOS and the other views show it. Each byte counts
                    once, in the first category that claims it, in this order: the GC&apos;s memory, the runtime&apos;s heaps, thread stacks, images, mapped
                    files; native memory nothing else accounts for is what is left.
                </li>
                <li>
                    <b>Count</b>: the threads of the stacks, the modules of the images.
                </li>
                <li>
                    <b>Free</b>: of the bytes of the managed heap and its parts, the free space between objects, as gcheapstat prints it.
                </li>
                <li>
                    <b>Written</b>: of the native memory nothing else accounts for, the bytes in pages that hold data.
                </li>
                <li>
                    <b>Missing</b>: of the same, the bytes in pages the dump lacks, which may or may not hold data.
                </li>
            </ul>
            <Sos
                commands={['maddress -summary', 'eeheap -gc']}
                note="maddress breaks the address space down by what uses it, and runs in WinDbg and cdb, not in dotnet-dump; eeheap -gc lists the GC's own heap."
            />
        </div>
    );
}

function Part({
    category,
    total,
    top = false,
    dotnetThreads = null,
    os = 'windows',
    nativeShare = null,
    privateBytes = null,
}: {
    category: MemoryCategory | MemoryCategory['children'][number];
    total: number;
    /** Whether it is a part of the whole, which the bar draws, rather than a part of a part. */
    top?: boolean;
    /** How many live .NET threads there are, which the Report counts. */
    dotnetThreads?: number | null;
    os?: MemoryReport['dump']['os'];
    /** The share of the private memory the Report gives native memory, where the list gives a share of the committed memory. */
    nativeShare?: MemoryReport['nativeShare'];
    /** The process's private memory, of which the share's can leave out the native pages that hold no data. */
    privateBytes?: number | null;
}) {
    const size = category.bytes ?? 0;
    const children = category.children.filter((c) => c.bytes !== null && c.bytes > 0).sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0));
    // A part of the whole has its color in the bar, and its parts take it too; the swatch ties the row to its block.
    const slot = top ? slotOf(category.category) : null;
    const row = (
        <>
            <span className="part-name">
                {top && <span className={`swatch ${slot === null ? 'part-other' : `slot-${String(slot)}`}`} aria-hidden="true" />}
                {children.length > 0 && (
                    <span className="twisty" aria-hidden="true">
                        ▸{' '}
                    </span>
                )}
                {categoryLabel(category.category)}
                {category.count !== null && <span className="small mute"> · {countOf(category.category, category.count)}</span>}
            </span>
            <span className="part-size">
                {bytes(size)} <span className="small mute">{share(size, total)}</span>
            </span>
            <span className="meter" aria-hidden="true">
                <span style={{ inlineSize: `${String(Math.max(0.5, (size / Math.max(total, 1)) * 100))}%` }} />
            </span>
        </>
    );
    return (
        <li className={`part ${category.category}${top ? ` ${slot === null ? 'part-other' : `slot-${String(slot)}`}` : ''}`}>
            {children.length > 0 ? (
                <details>
                    <summary className="part-row">{row}</summary>
                    <ul className="plain parts">
                        {children.map((child) => (
                            <Part key={child.category} category={child} total={total} />
                        ))}
                    </ul>
                </details>
            ) : (
                <div className="part-row">{row}</div>
            )}
            {category.category === 'native-unclaimed' && category.writtenBytes !== null && (
                <p className="small mute">
                    {bytes(category.writtenBytes)} of it holds data{category.missingBytes ? ', or more: the dump lacks some of its pages' : ''}.
                    {nativeShare !== null &&
                        ` The Report counts ${nativeShare.nativeBytes === category.writtenBytes ? 'that part' : nativeShare.nativeBytes === size ? 'all of it' : `${bytes(nativeShare.nativeBytes)} of it`}: ${share(nativeShare.nativeBytes, nativeShare.privateBytes)} of ${bytes(nativeShare.privateBytes)} of private memory${privateBytes !== null && nativeShare.privateBytes < privateBytes ? `, which, like the ${bytes(nativeShare.nativeBytes)}, leaves out native pages that hold no data${category.missingBytes ? ' or that the dump lacks' : ''}` : ''}. The ${share(size, total)} above is of all the memory the process committed.`}{' '}
                    A native leak or a native cache shows up here while the .NET heap stays small.
                </p>
            )}
            {category.category === 'stacks' && (
                <p className="small mute">
                    The room the threads set aside for their calls. Each thread has its own size, which the program or the runtime chose when the thread
                    started, so this total does not tell what one thread costs. It counts every thread of the process, native ones too
                    {dotnetThreads !== null && `, where the Report counts the ${plural(dotnetThreads, 'live .NET thread')}`}.
                    {os === 'linux' && ' On Linux a stack counts in full, as the room it was given, though a thread writes only the part it uses.'} It grows
                    with the number of threads, not with the data the program keeps.
                </p>
            )}
            {category.category === 'images' && (
                <p className="small mute">
                    The code of the program, of .NET and of native libraries, loaded from their files. It grows with what the program loads, not with the data
                    it keeps.
                </p>
            )}
        </li>
    );
}

function countOf(category: string, value: number): string {
    switch (category) {
        case 'stacks':
            return plural(value, 'thread');
        case 'images':
        case 'managed-images':
        case 'native-images':
            return plural(value, 'module');
        default:
            return count(value);
    }
}

/**
 * Why the heap's sizes differ between this view and the Report: each counts something else, and a reader who meets three
 * sizes of one heap must not have to guess which is right.
 */
function Sizes({ live, composition }: { live: number; composition: MemoryReport | null }) {
    const bytes = useBytes();
    const gc = composition?.categories.find((c) => c.category === 'managed-heap')?.bytes ?? null;
    return (
        <p className="small mute">
            Sizes of the heap count different things: the live objects, {bytes(live)}, are those still in use
            {gc !== null && gc > live && `; the GC holds ${bytes(gc)}, with objects it has not freed yet, free space and its own tables`}. An owner&apos;s size
            counts every object that one of its objects alone keeps alive. An owner of several objects can free more when all of them go, as what-if shows,
            since what only several of them together keep alive is not in its size. Where a check of the Report says &ldquo;at least&rdquo;, it counts only
            objects that a single reference holds, so an object that two of the owner&apos;s own objects reference, such as a dictionary&apos;s key, counts here
            but not there.
        </p>
    );
}

const rootWords = (root: Owner['root'], names: Names): string => {
    if (root.kind === 'multiple') {
        return 'several roots together';
    }

    const name = rootName(root);
    return root.name === null ? `a ${rootKind(root.kind)}` : `the ${rootKind(root.kind)}${name === null ? '' : ` ${names.member(name)}`}`;
};

/** What keeps the managed heap's objects alive: the owners that retain the most, each under the owner that holds it. */
export function Owners({ report, composition = null }: { report: RetainedReport; composition?: MemoryReport | null }) {
    const expert = useExpert();
    // Exact in the expert view, as SOS prints sizes.
    const bytes = useBytes();
    const names = useNames();
    const { heap, owners } = report;
    const top = owners?.items.find((owner) => owner.parent === null);
    const explorer = useExplorer();
    const place = useCurrentPlace();
    const drawable = explorer !== null && heap !== null && owners !== null && owners.items.length > 0;
    const treemap = drawable && !(place?.tab === 'memory' && place.owners === 'list');
    return (
        <section aria-labelledby="owners">
            <h2 id="owners">What keeps the objects alive</h2>
            {report.status !== 'complete' && (
                <p className="small banner">
                    <b>{report.status === 'failed' ? 'Not measured' : 'Partly measured'}</b>: {reasonText(report.reasonCode ?? report.status)}.
                </p>
            )}
            {heap !== null && (
                <p>
                    {top === undefined ? (
                        <>
                            No single owner keeps {bytes(report.thresholds.minBytes)} or more alive. The heap holds {bytes(heap.liveBytes)} in{' '}
                            {plural(heap.liveObjects, 'live object')}.
                        </>
                    ) : (
                        <>
                            <b className="owner-root" title={top.root.name ?? undefined}>
                                {rootWords(top.root, names).replace(/^./, (c) => c.toUpperCase())}
                            </b>{' '}
                            {top.root.kind === 'multiple' ? 'keep' : 'keeps'} <b>{bytes(top.retainedBytes)}</b> alive:{' '}
                            {share(top.retainedBytes, heap.liveBytes)} of the {bytes(heap.liveBytes)} in {plural(heap.liveObjects, 'live object')}.
                        </>
                    )}
                </p>
            )}
            {heap !== null && top !== undefined && <Sizes live={heap.liveBytes} composition={composition} />}
            {drawable && (
                <ViewSwitch
                    graph={treemap}
                    onChange={(graph) => explorer.replace(graph ? { tab: 'memory' } : { tab: 'memory', owners: 'list' })}
                    label="Show what keeps the objects alive as"
                    list="List"
                />
            )}
            {treemap && <OwnerTreemap report={report} />}
            {!treemap && owners !== null && owners.items.some((owner) => owner.parent !== null) && (
                // The deepest row is the most concrete and the easiest to blame, though it is only what the memory is made of.
                <p className="small">
                    Each row keeps the rows under it alive. The top row is what holds on to the memory; the rows at the bottom are what the memory is made of,
                    not why it stays.
                </p>
            )}
            {!treemap && owners !== null && owners.items.length > 0 && heap !== null && <OwnerTree items={owners.items} live={heap.liveBytes} />}
            {heap !== null && heap.sharedBytes > 0 && (
                <p className="small mute">
                    {bytes(heap.sharedBytes)} is kept alive only by several roots together, so letting go of one of them frees none of it.
                </p>
            )}
            {owners !== null && (
                <p className="small mute">
                    Owners that keep less than {bytes(report.thresholds.minBytes)} alive are not listed
                    {owners.truncated && `, nor any past the first ${count(report.thresholds.top)}`}.
                </p>
            )}
            {expert && heap !== null && (
                <Sos
                    commands={['dumpheap -stat -live']}
                    note={`SOS has no view of what each owner keeps alive. dumpheap -stat lists the live objects by type; objsize with an object's address counts every object it reaches, also those that something else keeps alive too, and gcroot with that address lists its roots. ${THREAD_STATIC_LIVE} gcroot finds no root for such an object either.`}
                />
            )}
        </section>
    );
}

function OwnerTree({ items, live }: { items: readonly Owner[]; live: number }) {
    const expert = useExpert();
    const bytes = useBytes();
    const bySignature = new Map(items.map((owner) => [owner.signature, owner]));
    // Only owners in the list count: one whose holder was left out starts again from its root.
    const depth = (owner: Owner): number => {
        let level = 0;
        for (let parent = bySignature.get(owner.parent ?? ''); parent !== undefined && level < items.length; level++) {
            parent = bySignature.get(parent.parent ?? '');
        }

        return level;
    };
    const deepest = Math.max(1, ...items.map(depth));
    return (
        <ul className="plain owner-tree">
            {items.map((owner) => {
                const last = owner.steps.at(-1);
                const level = depth(owner);
                const name = rootName(owner.root);
                return (
                    // A chain of owners can be longer than the list is wide: its steps then shrink, so that the deepest row has room.
                    <li
                        key={owner.signature}
                        className="owner"
                        style={{ paddingInlineStart: `calc(${String(level)} * min(1.25rem, 40% / ${String(deepest)}))` }}
                    >
                        <span className="owner-name">
                            {level === 0 ? (
                                <span className="mute">
                                    <span className="small">{rootKind(owner.root.kind)}</span>{' '}
                                    {name !== null && (
                                        <span className="mono">
                                            <MemberName name={name} />
                                        </span>
                                    )}{' '}
                                    →{' '}
                                </span>
                            ) : (
                                <span className="mute">{last?.field == null ? '→ ' : `.${last.field} → `}</span>
                            )}
                            <span className="mono">{last !== undefined && <TypeName type={last.type} />}</span>
                            {expert && (
                                <span className="small mute">
                                    {' '}
                                    <span className="mono">{owner.signature}</span> · its own objects: {bytes(owner.shallowBytes)}
                                </span>
                            )}
                        </span>
                        <span className="part-size">
                            {bytes(owner.retainedBytes)} <span className="small mute">{plural(owner.objectCount, 'object')}</span>
                        </span>
                        <span className="meter" aria-hidden="true">
                            <span style={{ inlineSize: `${String(Math.max(0.5, (owner.retainedBytes / Math.max(live, 1)) * 100))}%` }} />
                        </span>
                    </li>
                );
            })}
        </ul>
    );
}
