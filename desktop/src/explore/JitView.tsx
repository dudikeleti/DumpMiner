import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { MethodReport } from '../host/protocol';
import { plural } from '../report/format';
import { tierName } from './reproduce-words';

type NativeClause = NonNullable<MethodReport['nativeExceptionClauses']>[number];
type CodeVersion = NonNullable<MethodReport['codeVersions']>[number];

const toBig = (address: string): bigint => BigInt(address);

const within = (address: string | null, start: string, end: string): boolean =>
    address !== null && toBig(start) <= toBig(address) && toBig(address) < toBig(end);

const HANDLER: Record<NativeClause['kind'], string> = {
    catch: 'catch',
    filter: 'filter',
    finally: 'finally',
    fault: 'fault',
};

/**
 * What the runtime keeps about the native code the JIT compiler made of a method, as SOS's dumpmd, gcinfo and ehinfo
 * print it: each version of the code and its tier, where the prolog, epilogs and GC information are, and the exception
 * handlers as compiled. `here` is the instruction a frame is in, when the method was opened from one: the call it waits
 * in, or the instruction the thread runs. `recorded` is the address the stack records for the frame: where the call
 * returns, or the same instruction. `onILClause` shows the IL clause a native clause was compiled from, by its index.
 */
export function JitView({
    report,
    here,
    recorded,
    onILClause,
}: {
    report: MethodReport;
    here: string | null;
    recorded: string | null;
    onILClause: (clause: number) => void;
}) {
    return (
        <>
            <p>
                What the runtime keeps about the native code it made of the method: each version of the code, where its parts are, and its exception handlers as
                compiled.
            </p>
            <h4>Versions of the code</h4>
            <Versions report={report} />
            <h4>Parts of the code</h4>
            <Parts report={report} recorded={recorded} waits={recorded !== here} />
            <h4>Exception handlers in the native code</h4>
            <NativeClauses report={report} here={here} onILClause={onILClause} />
            <p className="small mute">The local variables, with their types and their signature’s token, are in the IL tab.</p>
        </>
    );
}

function Versions({ report }: { report: MethodReport }) {
    const versions = report.codeVersions;
    if (versions === null) {
        return <p className="small mute">{report.codeVersionsNote}</p>;
    }

    if (versions.length === 0) {
        return <p className="small mute">None: the runtime keeps no native code of the method.</p>;
    }

    return (
        <>
            <p className="small">
                Tiered compilation first compiles a method quickly (tier 0), then once it has run often, again with full optimization (tier 1); a loop that runs
                long moves to optimized code while it runs (on-stack replacement). The runtime keeps each version a thread may still run; they are listed oldest
                first.
            </p>
            <div className="table-wrap">
                <table className="changes explore-table versions">
                    <thead>
                        <tr>
                            <th scope="col">Compiled as</th>
                            <th scope="col">Starts at</th>
                            <th scope="col">Size</th>
                            <th scope="col">In use</th>
                        </tr>
                    </thead>
                    <tbody>
                        {versions.map((version) => (
                            <VersionRow key={version.start} version={version} />
                        ))}
                    </tbody>
                </table>
            </div>
        </>
    );
}

function VersionRow({ version }: { version: CodeVersion }) {
    const use = [...(version.current ? ['the runtime calls this version now'] : []), ...(version.holdsAddress ? ['the frame runs this version'] : [])];
    return (
        <tr className={version.holdsAddress ? 'here' : undefined}>
            <th scope="row">{version.tier === null ? 'a tier the runtime does not name' : tierName(version.tier)}</th>
            <td className="mono">{version.start}</td>
            <td>{version.sizeBytes === null ? 'not in the dump' : plural(version.sizeBytes, 'byte')}</td>
            <td>{use.length === 0 ? 'an earlier version' : use.join('; ')}</td>
        </tr>
    );
}

/**
 * The prolog, the epilogs and the rarely run part of the code, in address order. A handler runs as a small function of
 * its own (a funclet), with its own prolog and epilog: those are named by the handler that holds them.
 */
export function partsOf(report: MethodReport): { name: string; start: string; end: string }[] {
    const clauses = report.nativeExceptionClauses ?? [];
    const owner = (start: string): string => {
        const i = clauses.findIndex((c) => !c.duplicate && within(start, c.handlerStart, c.handlerEnd));
        const clause = clauses[i];
        return clause === undefined ? '' : ` of ${HANDLER[clause.kind]} ${String(i + 1)}`;
    };
    const parts = report.ilToNative.flatMap((m) =>
        m.kind === 'prolog' || m.kind === 'epilog'
            ? [{ name: `${m.kind === 'prolog' ? 'Prolog' : 'Epilog'}${owner(m.start)}`, start: m.start, end: m.end }]
            : [],
    );
    const cold = report.code.find((c) => c.kind === 'cold');
    if (cold !== undefined) {
        parts.push({ name: 'Rarely run code', start: cold.start, end: `0x${(toBig(cold.start) + BigInt(cold.sizeBytes)).toString(16)}` });
    }

    return parts.sort((a, b) => (toBig(a.start) < toBig(b.start) ? -1 : 1));
}

function Parts({ report, recorded, waits }: { report: MethodReport; recorded: string | null; waits: boolean }) {
    const parts = partsOf(report);
    // Where the GC information is, and where the runtime can stop the code, matter to someone reading gcinfo: expert only.
    const expert = useExpert();
    const header = report.codeHeader;
    return (
        <>
            {parts.length > 0 && (
                <>
                    <p className="small">
                        The prolog sets up the frame, saving registers and making room for locals; an epilog tears it down before a return. A handler runs as a
                        small function of its own, with its own prolog and epilog.
                    </p>
                    <div className="table-wrap">
                        <table className="changes explore-table parts">
                            <thead>
                                <tr>
                                    <th scope="col">Part</th>
                                    <th scope="col">Starts at</th>
                                    <th scope="col">Ends before</th>
                                    <th scope="col">Size</th>
                                </tr>
                            </thead>
                            <tbody>
                                {parts.map((part) => (
                                    <tr key={part.start}>
                                        <th scope="row">{part.name}</th>
                                        <td className="mono">{part.start}</td>
                                        <td className="mono">{part.end}</td>
                                        <td>{plural(Number(toBig(part.end) - toBig(part.start)), 'byte')}</td>
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                </>
            )}
            {parts.length === 0 && report.ilToNativeNote !== null && (
                <p className="small mute">Where the prolog and epilogs are comes from the IL-to-native map. {report.ilToNativeNote}</p>
            )}
            {!expert ? null : header === null ? (
                report.codeHeaderNote !== null && <p className="small mute">{report.codeHeaderNote}</p>
            ) : (
                <>
                    <p className="small">
                        {header.madeBy === 'interpreter' && 'The runtime’s interpreter made this code. '}
                        The GC information is at <span className="mono">{header.gcInfo}</span>: it tells the garbage collector which stack slots and registers
                        hold references where the runtime can stop the code for a collection, at a safe point, the return address of a call, or anywhere in a
                        range compiled to be interruptible. It never stops the code elsewhere, as in the prolog and the epilogs.
                    </p>
                    {header.stopPoints === null ? (
                        header.stopPointsNote !== null && <p className="small mute">Where it can stop the code is not read: {header.stopPointsNote}</p>
                    ) : (
                        <StopPoints stops={header.stopPoints} recorded={recorded} waits={waits} />
                    )}
                </>
            )}
        </>
    );
}

type Stops = NonNullable<NonNullable<MethodReport['codeHeader']>['stopPoints']>;

/**
 * Whether the runtime can stop the code for a garbage collection at the address the stack records for a frame, in
 * words: where the thread is for the frame it runs, where a call returns to for a frame that `waits` in the call; empty
 * without a frame.
 */
export function stopWords(stops: Stops, recorded: string | null, waits: boolean): string {
    if (recorded === null) {
        return '';
    }

    const address = `The address the stack records for the frame, ${recorded},`;
    if (stops.safePoints.some((p) => toBig(p) === toBig(recorded))) {
        return `${address} is a safe point.`;
    }

    if (stops.interruptibleRanges.some((r) => within(recorded, r.start, r.end))) {
        return `${address} is in a range compiled to be interruptible.`;
    }

    if (waits) {
        return stops.interruptibleRanges.length === 0
            ? `${address} where the call it waits in returns, is no safe point: the compiler lists only the calls across which a register or a slot it tracks holds a reference, and for the others the runtime reports the slots it does not track.`
            : `${address} where the call it waits in returns, is neither a safe point nor in an interruptible range.`;
    }

    return `${address} is neither a safe point nor in an interruptible range: a garbage collection never stops the code there, and what the runtime reports this frame holds may be wrong.`;
}

function StopPoints({ stops, recorded, waits }: { stops: Stops; recorded: string | null; waits: boolean }) {
    const where = stopWords(stops, recorded, waits);
    return (
        <>
            {where !== '' && <p className="small">{where}</p>}
            <details className="small">
                <summary>
                    {plural(stops.safePoints.length, 'safe point')} and {plural(stops.interruptibleRanges.length, 'interruptible range')}
                </summary>
                {stops.safePoints.length > 0 && (
                    <p>
                        Safe points: <span className="mono">{stops.safePoints.join(', ')}</span>
                    </p>
                )}
                {stops.interruptibleRanges.length > 0 && (
                    <ul className="plain" aria-label="Interruptible ranges">
                        {stops.interruptibleRanges.map((r) => (
                            <li key={r.start}>
                                From <span className="mono">{r.start}</span> up to <span className="mono">{r.end}</span>
                            </li>
                        ))}
                    </ul>
                )}
            </details>
        </>
    );
}

function NativeClauses({ report, here, onILClause }: { report: MethodReport; here: string | null; onILClause: (clause: number) => void }) {
    const clauses = report.nativeExceptionClauses;
    if (clauses === null) {
        return <p className="small mute">{report.nativeExceptionClausesNote}</p>;
    }

    return (
        <>
            {clauses.length === 0 ? (
                <p className="small mute">None: the native code has no try block.</p>
            ) : (
                <>
                    <p className="small">
                        Numbered as the runtime lists them. They can differ from the IL’s: the JIT compiler drops handlers of code it removed, and since .NET 10
                        it also inlines methods with handlers.
                    </p>
                    <ol className="clauses">
                        {clauses.map((clause, i) => (
                            <NativeClauseItem key={i} clause={clause} number={i + 1} here={here} il={ilClauseOf(report, clause)} onILClause={onILClause} />
                        ))}
                    </ol>
                </>
            )}
            {report.nativeExceptionClausesNote !== null && <p className="small mute">{report.nativeExceptionClausesNote}</p>}
        </>
    );
}

interface ILSource {
    name: string;
    kind: NativeClause['kind'];
}

/** The IL clause a native clause was compiled from, named as the IL tab names it: finally 2. */
function ilClauseOf(report: MethodReport, clause: NativeClause): ILSource | null {
    const il = clause.ilClause === null ? undefined : report.il?.exceptionClauses[clause.ilClause];
    return il === undefined || clause.ilClause === null ? null : { name: `${HANDLER[il.kind]} ${String(clause.ilClause + 1)}`, kind: il.kind };
}

function NativeClauseItem({
    clause,
    number,
    here,
    il,
    onILClause,
}: {
    clause: NativeClause;
    number: number;
    here: string | null;
    il: ILSource | null;
    onILClause: (clause: number) => void;
}) {
    const caught = clause.catchesAll
        ? ' of every exception'
        : clause.catchType === null
          ? ''
          : clause.catchType.startsWith('0x')
            ? ` of the type whose token is ${clause.catchType}, which the runtime had not loaded`
            : ` of ${clause.catchType}`;
    const inTry = within(here, clause.tryStart, clause.tryEnd);
    const inHandler = within(here, clause.handlerStart, clause.handlerEnd);
    return (
        <li>
            <b>
                {HANDLER[clause.kind]} {number}
            </b>
            {caught}: protects the code from <span className="mono">{clause.tryStart}</span> up to <span className="mono">{clause.tryEnd}</span>; its{' '}
            {clause.kind === 'filter' ? 'catch' : HANDLER[clause.kind]} block runs from <span className="mono">{clause.handlerStart}</span> up to{' '}
            <span className="mono">{clause.handlerEnd}</span>
            {clause.filterStart !== null && (
                <>
                    , when the filter at <span className="mono">{clause.filterStart}</span> accepts the exception
                </>
            )}
            .{clause.duplicate && ' A copy: the runtime lists the clause again for code compiled apart.'}
            {il !== null && clause.ilClause !== null && (
                <>
                    {' '}
                    Compiled from the IL’s{' '}
                    <Button className="react-aria-Button link" onPress={() => onILClause(clause.ilClause ?? 0)}>
                        {il.name}
                    </Button>
                    .
                    {clause.kind === 'fault' &&
                        il.kind === 'finally' &&
                        ' The JIT compiler copied that finally into every way out of the protected code, so this clause runs it for an exception only.'}
                </>
            )}
            {inTry && <span className="tag">The frame is in its protected code</span>}
            {inHandler && <span className="tag">The frame is in its handler</span>}
        </li>
    );
}
