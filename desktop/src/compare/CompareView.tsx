import { open as chooseFiles } from '@tauri-apps/plugin-dialog';
import { useState, useSyncExternalStore, type ReactNode } from 'react';
import { useExpert } from '../app/expert';
import { Button, FieldError, Form, Input, Label, TextField } from 'react-aria-components';
import type { DiffDump, DiffReport, OwnerChange, TypeChange } from '../host/protocol';
import { isFullPath } from '../host/paths';
import { inTauri } from '../host/tauri-transport';
import { bytes, count, plural, rootKind, rootName, when } from '../report/format';
import { NameBreaks } from '../report/Breakable';
import { MemberName, TypeName } from '../report/names';
import {
    MAX_DUMPS,
    againstFileTimes,
    againstTime,
    allTimed,
    apps,
    type CompareFailure,
    type CompareSession,
    type CompareState,
    type ListOrder,
} from './compare-session';
import { useCurrentPlace, useExplorer } from '../explore/context';
import { GrowthCharts, MeasureSwitch, type Measure } from '../explore/graphs/GrowthCharts';
import { ViewSwitch } from '../explore/graphs/ViewSwitch';
import { useBytes } from '../explore/HeapParts';
import { stepGloss } from '../explore/chains';
import { PlaceLink } from '../explore/links';
import { typePlace } from '../explore/places';
import { Sos, THREAD_STATIC_LIVE } from '../report/Evidence';
import { ownerChains } from './owner-chains';

/** The file name of a path from any operating system. */
const fileName = (path: string): string => path.split(/[\\/]/).at(-1) ?? path;

/** A, B, C: how the result names the dumps, in the order compared. */
const letter = (index: number): string => String.fromCharCode(65 + index);

const signed = (value: number, format: (abs: number) => string): string => `${value < 0 ? '−' : '+'}${format(Math.abs(value))}`;

function status(state: CompareState): string {
    if (state.phase === 'opening') {
        return `Opening ${fileName(state.dumps.at(-1)?.path ?? '')}…`;
    }

    if (state.phase === 'comparing') {
        return 'Measuring the live objects of each dump and what keeps them alive: this walks every heap…';
    }

    if (state.stopped) {
        return 'Stopped.';
    }

    if (state.report !== null) {
        return state.stale ? 'The list changed since the comparison: compare again to update the result.' : 'Compared.';
    }

    return '';
}

/** Before a second dump is listed there is no order to tell, only what to add. */
const ADD_SAID = 'Add dumps of this process taken before or after this one: DumpMiner lists them oldest first and says how it knows their order.';

/** How the list of dumps is ordered, in words. */
const ORDER_SAID: Record<ListOrder, string> = {
    recorded: 'DumpMiner lists them oldest first, by the time each dump records.',
    'file times':
        'These dumps do not record when they were written, so DumpMiner lists them oldest first by when their files were written: A is the first. Copying a file changes its time, so if these files are copies, check the order; Earlier and Later move a dump.',
    names: 'These dumps do not record when they were written, so DumpMiner lists them in the order of their names, numbers counted as numbers (2 before 10): A is the first. A name does not say when a dump was taken, so say the order before comparing: move a dump with Earlier or Later, or keep this order.',
    yours: 'These dumps do not record when they were written, so they are in the order you put them, oldest first: A is the first dump taken. Earlier and Later move a dump.',
};

/** Compares the dump of the report with other dumps of the same process to find what grew. */
export function CompareView({ session }: { session: CompareSession }) {
    const state = useSyncExternalStore(session.subscribe, session.getSnapshot, session.getSnapshot);
    const [path, setPath] = useState('');
    const app = inTauri();
    const idle = state.phase === 'idle';
    const opened = state.dumps.filter((dump) => dump.handle !== null);
    const outOfOrder = againstTime(opened);
    const againstFiles = againstFileTimes(state.dumps);
    const otherApps = apps(opened);
    const folder = state.beside?.folder ?? null;
    const listed = new Set(state.dumps.map((dump) => dump.path));
    const beside = state.beside?.dumps.filter((file) => !listed.has(file.path)) ?? [];
    // File times that do not tell the files apart, as when they were copied together, would only invite a guess at the order.
    const fileTimes = [...state.dumps.map((dump) => dump.modifiedAt), ...beside.map((file) => file.modifiedAt)].filter((at) => at !== null);
    // Told apart as shown: to the second.
    const timesTell = new Set(fileTimes.map(when)).size === fileTimes.length;
    // Whether the files of the dumps listed were written at one moment, which only matters once there is an order to tell.
    const listedTimes = state.dumps.map((dump) => dump.modifiedAt).filter((at) => at !== null);
    const sameMoment = state.dumps.length > 1 && listedTimes.length > 1 && new Set(listedTimes.map(when)).size < listedTimes.length;

    const choose = async () => {
        const chosen = await chooseFiles({
            multiple: true,
            directory: false,
            title: 'Add dumps of this process',
            ...(folder === null ? {} : { defaultPath: folder }),
        });
        for (const file of chosen ?? []) {
            await session.add(file);
        }
    };

    return (
        <div className="compare">
            <section aria-labelledby="compare-dumps">
                <h2 id="compare-dumps">Compare with other dumps of this process</h2>
                <p>
                    Dumps of one process written minutes apart show what grows: memory that leaks grows in every dump, while a cache stops growing once it is
                    full. {state.dumps.length < 2 ? ADD_SAID : ORDER_SAID[allTimed(opened) ? 'recorded' : state.order]}
                </p>
                <ol className="plain dump-list">
                    {state.dumps.map((dump, index) => (
                        <li key={dump.path} className="dump-item">
                            <span className="letter" aria-hidden="true">
                                {letter(index)}
                            </span>
                            <span className="dump-name">
                                <span className="mono" title={dump.path}>
                                    {fileName(dump.path)}
                                </span>
                                {dump.capturedAt !== null && <span className="small mute"> · written {when(dump.capturedAt)}</span>}
                                {dump.capturedAt === null && dump.modifiedAt !== null && timesTell && (
                                    <span className="small mute"> · file written {when(dump.modifiedAt)}</span>
                                )}
                                {dump.own && <span className="small mute"> · the dump of this report</span>}
                                {dump.handle === null && <span className="small mute"> · opening…</span>}
                            </span>
                            <span className="dump-actions">
                                <Button
                                    className="react-aria-Button quiet"
                                    aria-label={`Move ${fileName(dump.path)} earlier`}
                                    isDisabled={!idle || index === 0}
                                    onPress={() => session.move(index, -1)}
                                >
                                    Earlier
                                </Button>
                                <Button
                                    className="react-aria-Button quiet"
                                    aria-label={`Move ${fileName(dump.path)} later`}
                                    isDisabled={!idle || index === state.dumps.length - 1}
                                    onPress={() => session.move(index, 1)}
                                >
                                    Later
                                </Button>
                                {!dump.own && (
                                    <Button
                                        className="react-aria-Button quiet"
                                        aria-label={`Remove ${fileName(dump.path)}`}
                                        isDisabled={!idle}
                                        onPress={() => session.remove(index)}
                                    >
                                        Remove
                                    </Button>
                                )}
                            </span>
                        </li>
                    ))}
                </ol>
                {outOfOrder !== null && (
                    <p className="small banner">
                        <b>Out of order</b>: {fileName(outOfOrder.writtenFirst.path)} was written before {fileName(outOfOrder.listedFirst.path)}, so it goes
                        first. Compared in the wrong order, growth reads as shrinking.
                    </p>
                )}
                {!allTimed(opened) && sameMoment && (
                    <p className="small mute">
                        The files of these dumps were written at the same moment, as copied files often are, so the file times cannot tell their order either.
                    </p>
                )}
                {outOfOrder === null && againstFiles !== null && timesTell && (
                    <p className="small banner">
                        <b>Check the order</b>: the file {fileName(againstFiles.writtenFirst.path)} was written before {fileName(againstFiles.listedFirst.path)}
                        . Copying a file changes its time, so this is only a hint; if these are the files as the dumps were taken, move{' '}
                        {fileName(againstFiles.writtenFirst.path)} earlier. Compared in the wrong order, growth reads as shrinking.
                    </p>
                )}
                {otherApps.length > 0 && (
                    <p className="small banner">
                        <b>Different apps</b>: these dumps are of {otherApps.join(', ')}. A difference between apps is not growth over time.
                    </p>
                )}
                {state.dumps.length < MAX_DUMPS && beside.length > 0 && folder !== null && (
                    <section aria-labelledby="beside" className="beside">
                        <h3 id="beside">Other dumps in the same folder</h3>
                        <p className="small mute mono">{folder}</p>
                        <ul className="plain beside-list">
                            {beside.map((file) => {
                                const cannot = state.cannotCompare.get(file.path);
                                return (
                                    <li key={file.path}>
                                        <span className="mono">{fileName(file.path)}</span>
                                        <span className="small mute">
                                            {' '}
                                            {timesTell && `· file written ${when(file.modifiedAt)} `}· {bytes(file.bytes)}
                                        </span>{' '}
                                        {cannot === undefined ? (
                                            <Button
                                                className="react-aria-Button quiet"
                                                aria-label={`Add ${fileName(file.path)}`}
                                                isDisabled={!idle}
                                                onPress={() => void session.add(file.path)}
                                            >
                                                Add
                                            </Button>
                                        ) : (
                                            <span className="small">· cannot be compared: {cannot.message}.</span>
                                        )}
                                    </li>
                                );
                            })}
                        </ul>
                        {[...new Set(beside.flatMap((file) => state.cannotCompare.get(file.path)?.hint ?? []))].map((hint) => (
                            <p key={hint} className="small">
                                {hint}
                            </p>
                        ))}
                        {state.beside?.truncated === true && (
                            <p className="small mute">
                                The folder holds more files than DumpMiner reads; these are the dumps written nearest in time to this one.
                            </p>
                        )}
                    </section>
                )}
                {state.dumps.length < MAX_DUMPS && state.beside !== null && beside.length === 0 && (
                    <p className="small mute">
                        {state.beside.dumps.length === 0
                            ? `There are no other dumps in the folder of this dump${folder === null ? '' : `, ${folder}`}.`
                            : `Every other dump in the folder of this dump${folder === null ? '' : `, ${folder},`} is in the list.`}
                    </p>
                )}
                {state.dumps.length < MAX_DUMPS && (
                    <Form
                        className="path"
                        onSubmit={(event) => {
                            event.preventDefault();
                            void session.add(path.trim()).then(() => {
                                if (session.getSnapshot().addError === null) {
                                    setPath('');
                                }
                            });
                        }}
                    >
                        <TextField
                            name="path"
                            value={path}
                            onChange={setPath}
                            isRequired
                            validate={(value) =>
                                value.trim() === '' || isFullPath(value.trim()) ? null : 'Type the full path, such as C:\\dumps\\app-2.dmp or /dumps/app-2.dmp.'
                            }
                        >
                            <Label>{beside.length > 0 ? 'Or another dump, by its full path' : 'Full path of another dump of this process'}</Label>
                            <div className="row">
                                <Input
                                    spellCheck={false}
                                    autoComplete="off"
                                    placeholder={folder === null ? '/dumps/app-2.dmp' : `${folder}${folder.includes('\\') ? '\\' : '/'}…`}
                                />
                                <Button type="submit" isDisabled={!idle}>
                                    Add
                                </Button>
                                {app && (
                                    <Button isDisabled={!idle} onPress={() => void choose()}>
                                        Choose dumps…
                                    </Button>
                                )}
                            </div>
                            <FieldError />
                        </TextField>
                    </Form>
                )}
                {state.addError !== null && <Failure title={`${fileName(state.addError.path)} was not added`} failure={state.addError} />}
                {session.orderToSay && (
                    <div className="setup-actions">
                        <Button className="react-aria-Button quiet" isDisabled={!idle} onPress={() => session.keepOrder()}>
                            They were taken in this order
                        </Button>
                    </div>
                )}
                <div className="memory-status">
                    <Button isDisabled={!session.canCompare} onPress={() => void session.compare()}>
                        Compare {state.dumps.length >= 2 ? plural(state.dumps.length, 'dump') : 'dumps'}
                    </Button>
                    {state.phase === 'comparing' && (
                        <Button className="react-aria-Button quiet" onPress={() => session.stop()}>
                            Stop comparing
                        </Button>
                    )}
                    <p className="status" role="status">
                        {status(state)}
                    </p>
                </div>
                {state.dumps.length < 2 && <p className="small mute">Add at least one more dump to compare.</p>}
                {state.error !== null && <Failure title="The dumps could not be compared" failure={state.error} />}
            </section>
            {state.report !== null && <DiffResult report={state.report} />}
        </div>
    );
}

function Failure({ title, failure }: { title: string; failure: CompareFailure }) {
    return (
        <div className="banner error" role="alert">
            <p>
                <b>{title}.</b> {failure.message}
            </p>
            {failure.hint !== null && <p className="small">{failure.hint}</p>}
        </div>
    );
}

/** What grew between the dumps, and what keeps the growth alive. */
export function DiffResult({ report }: { report: DiffReport }) {
    const { types, owners } = report;
    const expert = useExpert();
    const explorer = useExplorer();
    const place = useCurrentPlace();
    const at = place?.tab === 'compare' ? place : { tab: 'compare' as const };
    // Drawn in the views of a dump, where a type's name lists its objects; listed elsewhere.
    // Objects first: in bytes a few large arrays would flatten every other line, while counts show what grows together.
    const drawn: Drawing | null = explorer === null ? null : { graph: at.changes !== 'table', measure: at.measure ?? 'objects' };
    const show = (graph: boolean, measure: Measure) =>
        explorer?.replace({ tab: 'compare', ...(graph ? {} : { changes: 'table' as const }), ...(measure === 'objects' ? {} : { measure }) });
    return (
        <section aria-labelledby="diff-result" className="diff-result">
            <h2 id="diff-result">What grew</h2>
            {/* Its sizes exact in the expert view, as the tables below and SOS give them. */}
            <Verdict kind={report.verdict.kind} text={expert ? (report.verdict.exactText ?? report.verdict.text) : report.verdict.text} />
            {report.sameProcess === false && (
                <p className="small banner">
                    <b>Different processes</b>: growth between these dumps can be a difference between the processes, not growth over time.
                </p>
            )}
            {report.sameProcess === null && (
                <p className="small mute">A dump does not record its process, so DumpMiner cannot tell whether they are all of one process.</p>
            )}
            <ul className="plain small dump-summary">
                {report.dumps.map((dump, index) => (
                    <DumpLine key={`${dump.dump.path}-${String(index)}`} dump={dump} index={index} />
                ))}
            </ul>
            {drawn !== null && (types.items.some((row) => row.growing) || owners?.items.some((row) => row.growing) === true) && (
                <div className="growth-switches">
                    <ViewSwitch graph={drawn.graph} onChange={(graph) => show(graph, drawn.measure)} label="Show what grew as" />
                    {drawn.graph && <MeasureSwitch measure={drawn.measure} onChange={(measure) => show(true, measure)} />}
                </div>
            )}
            {drawn?.graph === true && (
                <p className="small">
                    Each chart draws one type, or one chain of references from a root to where the objects pile up, each holding the next, in every dump
                    compared. The charts of a list share one scale from zero, so a line&apos;s height compares across them, except a chart that says it has a
                    scale of its own, as its rise would look flat on the shared one. Each gives its value in every dump and what changed, in bytes and in
                    objects. A type&apos;s name lists its objects in the dump of this report.
                </p>
            )}
            {/* What keeps the growth alive first, as the verdict leads with it; then every type that changed. */}
            <h3>What keeps the growth alive</h3>
            {owners === null ? (
                <p className="mute">Owners were not measured in every compared dump, so the growth cannot be followed to what keeps it alive.</p>
            ) : (
                <>
                    <Changes
                        label="owners"
                        rows={owners.items}
                        dumps={report.dumps.length}
                        name={drawn?.graph === true ? ChainChartName : OwnerName}
                        drawn={drawn}
                        types={types.items}
                    />
                    <p className="small mute">
                        <GrowthRule report={report} />
                        {owners.truncated && ` Only the first ${count(owners.items.length)} of ${count(owners.total)} changed owners are listed.`}
                    </p>
                </>
            )}
            <h3>Types whose live objects changed</h3>
            <Changes label="types" rows={types.items} dumps={report.dumps.length} name={drawn?.graph === true ? TypeLinkName : TypeRowName} drawn={drawn} />
            {owners === null && (
                <p className="small mute">
                    <GrowthRule report={report} />
                </p>
            )}
            {types.truncated && (
                <p className="small mute">
                    Only the first {count(types.items.length)} of {count(types.total)} changed types are listed.
                </p>
            )}
            {/* SOS reads one dump at a time, so the comparison is by hand: the live heap by type, then each type that grew. */}
            {expert && (
                <Sos
                    where="on each dump, to compare by hand"
                    note={THREAD_STATIC_LIVE}
                    commands={[
                        'dumpheap -stat -live',
                        ...types.items
                            .filter((row) => row.growing)
                            .slice(0, 4)
                            .map((row) => `dumpheap -stat -live -type ${row.type}`),
                    ]}
                />
            )}
        </section>
    );
}

/**
 * What counts as growing, in the steps from one dump to the next: the engine divides each threshold among the steps,
 * rounding up, so that a rise that stops, as a cache that fills does, is not growth.
 */
function GrowthRule({ report }: { report: DiffReport }) {
    const compared = report.dumps.map((dump, index) => ({ dump, index })).filter(({ dump }) => dump.compared);
    const steps = Math.max(1, compared.length - 1);
    const share = (threshold: number) => Math.ceil(threshold / steps);
    const named = compared.slice(1).map(({ index }, i) => `${letter(compared[i]?.index ?? 0)} to ${letter(index)}`);
    const said = named.length <= 1 ? (named[0] ?? '') : `${named.slice(0, -1).join(', ')} and ${named.at(-1) ?? ''}`;
    return (
        <>
            A type or an owner counts as growing when it gains at least {bytes(share(report.thresholds.minBytes))} or{' '}
            {plural(share(report.thresholds.minCount), 'object')} {steps === 1 ? `from ${said}` : `in each step, ${said}`}: {bytes(report.thresholds.minBytes)}{' '}
            or {plural(report.thresholds.minCount, 'object')} in all. A rise that stops, as a cache that fills, is not growth.
        </>
    );
}

/** The diff's verdict as the engine words it, its first sentence in bold: the rest are long lists of type names. */
function Verdict({ kind, text }: { kind: string; text: string }) {
    // A sentence ends at a period followed by a space and a capital or a digit; type names have periods with no space after.
    const end = text.search(/\. (?=[A-Z0-9])/);
    return (
        <p className={`diff-verdict ${kind}`}>
            {end < 0 ? (
                <span className="lead">
                    <NameBreaks text={text} />
                </span>
            ) : (
                <>
                    <span className="lead">
                        <NameBreaks text={text.slice(0, end + 1)} />
                    </span>
                    <NameBreaks text={text.slice(end + 1)} />
                </>
            )}
        </p>
    );
}

function DumpLine({ dump, index }: { dump: DiffDump; index: number }) {
    const size = useBytes();
    return (
        <li>
            <b>{letter(index)}</b>{' '}
            <span className="mono" title={dump.dump.path}>
                {fileName(dump.dump.path)}
            </span>
            {dump.dump.capturedAt !== null && <span className="mute"> (written {when(dump.dump.capturedAt)})</span>}
            {dump.compared && dump.liveBytes !== null && dump.liveObjects !== null ? (
                <>
                    : {size(dump.liveBytes)} live in {plural(dump.liveObjects, 'object')}.
                </>
            ) : (
                <>: not compared.</>
            )}
            {dump.note !== null && <span className="mute"> {dump.note}</span>}
        </li>
    );
}

/** A type or an owner; an owner drawn as its chain also carries the chain's end and the types on it that grew. */
type Change = TypeChange | (OwnerChange & { depth: number; end?: OwnerChange; grewOnIt?: readonly TypeChange[] });

/** Owners in report order, each with how deep it sits under the owners of the same list that hold it. */
function withDepth(items: readonly OwnerChange[]): (OwnerChange & { depth: number })[] {
    const bySignature = new Map(items.map((owner) => [owner.signature, owner]));
    return items.map((owner) => {
        let depth = 0;
        for (let parent = bySignature.get(owner.parent ?? ''); parent !== undefined && depth < items.length; depth++) {
            parent = bySignature.get(parent.parent ?? '');
        }

        return { ...owner, depth };
    });
}

function TypeRowName({ row }: { row: Change }) {
    const type = (row as TypeChange).type;
    return (
        <span className="mono">
            <TypeName type={type} />
        </span>
    );
}

/**
 * A chain over its chart: its root, then every step down to its end, one per line, each type a link to its objects after the
 * field of the step above that holds it.
 */
function ChainChartName({ row }: { row: Change }) {
    const owner = row as OwnerChange & { end?: OwnerChange; grewOnIt?: readonly TypeChange[] };
    const steps = (owner.end ?? owner).steps;
    const grew = owner.grewOnIt ?? [];
    const name = rootName(owner.root);
    return (
        <div className="chain-name">
            <span className="small">{rootKind(owner.root.kind)}</span>
            {name !== null && (
                <>
                    {' '}
                    <span className="mono">
                        <MemberName name={name} />
                    </span>
                </>
            )}
            <ol className="plain chain-steps" aria-label="Each holding the next">
                {steps.map((step, index) => {
                    const gloss = stepGloss(steps[index - 1]?.type ?? null, step);
                    return (
                        <li key={index}>
                            {step.field !== null && <span className="mute mono">.{step.field} </span>}→{' '}
                            <PlaceLink to={typePlace(step.type)}>
                                <TypeName type={step.type} />
                            </PlaceLink>
                            {gloss !== null && <span className="small mute">: {gloss}</span>}
                        </li>
                    );
                })}
            </ol>
            {grew.length > 0 && (
                <p className="small grew-on-it">
                    {grew.length === 1 ? 'The type on it that grew in the heap: ' : 'The types on it that grew in the heap: '}
                    {grew.map((type, index) => (
                        <span key={type.type}>
                            {index === 0 ? '' : index === grew.length - 1 ? ' and ' : ', '}
                            <span className="mono">
                                <TypeName type={type.type} />
                            </span>{' '}
                            {signed(type.countDelta, count)}
                        </span>
                    ))}{' '}
                    objects.
                </p>
            )}
        </div>
    );
}

/** A type's name as a link to its objects in the dump of the report. */
function TypeLinkName({ row }: { row: Change }) {
    const type = (row as TypeChange).type;
    return (
        <PlaceLink to={typePlace(type)}>
            <TypeName type={type} />
        </PlaceLink>
    );
}

function OwnerName({ row }: { row: Change }) {
    const expert = useExpert();
    const owner = row as OwnerChange & { depth: number };
    const last = owner.steps.at(-1);
    const gloss = last === undefined ? null : stepGloss(owner.steps.at(-2)?.type ?? null, last);
    const name = rootName(owner.root);
    return (
        <span style={{ paddingInlineStart: `${String(owner.depth * 1.25)}rem`, display: 'inline-block' }}>
            {owner.depth === 0 && (
                <span className="mute">
                    <span className="small">{rootKind(owner.root.kind)}</span>{' '}
                    {name !== null && (
                        <span className="mono">
                            <MemberName name={name} />
                        </span>
                    )}{' '}
                    →{' '}
                </span>
            )}
            {owner.depth > 0 && last?.field !== null && last?.field !== undefined && <span className="mute mono">.{last.field} → </span>}
            {last !== undefined && (
                <span className="mono">
                    <TypeName type={last.type} />
                </span>
            )}
            {gloss !== null && <span className="small mute">: {gloss}</span>}
            {expert && <span className="small mute mono"> {owner.signature}</span>}
        </span>
    );
}

/**
 * The rows that grew, then, folded, those that changed without growing: in a leak a few grow and many move a little,
 * and the many would bury the few.
 */
/** Whether the rows that grew are drawn, and which of their values. */
interface Drawing {
    readonly graph: boolean;
    readonly measure: Measure;
}

function Changes({
    label,
    rows,
    dumps,
    name,
    drawn,
    types,
}: {
    label: 'types' | 'owners';
    rows: readonly (TypeChange | OwnerChange)[];
    /** For owners, the types of the diff, so that a chain names those on it that grew. */
    types?: readonly TypeChange[];
    dumps: number;
    name: (props: { row: Change }) => ReactNode;
    drawn: Drawing | null;
}) {
    // An owner sits under the owner that holds it only within one list; one held by a row of the other list names its root.
    const split = (grew: boolean): Change[] => {
        const part = rows.filter((row) => row.growing === grew);
        return label === 'owners' ? withDepth(part as OwnerChange[]) : (part as TypeChange[]);
    };
    const growing = split(true);
    const others = split(false);
    // Drawn, the owners of one chain would be as many charts with nearly one line: one chart per chain, named whole.
    const charted: Change[] =
        label === 'owners'
            ? ownerChains(growing as OwnerChange[]).map(({ top, end }) => ({
                  ...top,
                  depth: 0,
                  end,
                  // In the order of the chain, so that they read as what each step holds.
                  grewOnIt: (types ?? [])
                      .filter((type) => type.growing && end.steps.some((step) => step.type === type.type))
                      .sort((a, b) => end.steps.findIndex((step) => step.type === a.type) - end.steps.findIndex((step) => step.type === b.type)),
              }))
            : growing;
    const title = label === 'types' ? 'Types' : 'Owners';
    return (
        <>
            {growing.length > 0 && drawn?.graph === true ? (
                <GrowthCharts
                    label={`${title} that grew`}
                    rows={charted}
                    keyOf={(row) => ('signature' in row ? row.signature : row.type)}
                    measure={drawn.measure}
                    name={name}
                />
            ) : growing.length > 0 ? (
                <ChangeTable label={`${title} that grew`} heading={title.slice(0, -1)} dumps={dumps} rows={growing} name={name} />
            ) : (
                <p className="mute">No {label.slice(0, -1)} grew from each dump to the next.</p>
            )}
            {others.length > 0 && (
                <details className="others">
                    <summary>{plural(others.length, `more ${label.slice(0, -1)}`, `more ${label}`)} changed without growing from each dump to the next</summary>
                    <ChangeTable label={`${title} that changed without growing`} heading={title.slice(0, -1)} dumps={dumps} rows={others} name={name} />
                </details>
            )}
        </>
    );
}

/** Each changed type or owner with its bytes and count in every compared dump, growing ones marked in words. */
function ChangeTable({
    label,
    heading,
    dumps,
    rows,
    name: Name,
}: {
    label: string;
    heading: string;
    dumps: number;
    rows: Change[];
    name: (props: { row: Change }) => ReactNode;
}) {
    // Each number carries its unit, so that neither the eye nor a screen reader has to work out which is bytes.
    const size = useBytes();
    return (
        <div className="table-wrap" role="region" aria-label={label} tabIndex={0}>
            <table className="changes">
                <thead>
                    <tr>
                        <th scope="col">{heading}</th>
                        {Array.from({ length: dumps }, (_, index) => (
                            <th key={index} scope="col" className="num">
                                {letter(index)}
                            </th>
                        ))}
                        <th scope="col" className="num">
                            Change
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {rows.map((row, i) => (
                        <tr key={'signature' in row ? row.signature : `${row.type}-${String(i)}`} className={row.growing ? 'growing' : undefined}>
                            <th scope="row">
                                <Name row={row} />
                                {row.growing && <span className="tag">Growing</span>}
                            </th>
                            {row.bytes.map((value, j) => (
                                <td key={j} className="num">
                                    {value === null ? (
                                        <span className="mute">not compared</span>
                                    ) : (
                                        <>
                                            {size(value)}
                                            <br />
                                            <span className="small mute">{plural(row.counts[j] ?? 0, 'object')}</span>
                                        </>
                                    )}
                                </td>
                            ))}
                            <td className="num">
                                {signed(row.bytesDelta, size)}
                                <br />
                                <span className="small mute">{signed(row.countDelta, count)} objects</span>
                            </td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}
