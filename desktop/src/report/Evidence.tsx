import { useState } from 'react';
import { Breakable, NameBreaks } from './Breakable';
import { Button, Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import type { AnalysisReport, Finding, StackFrame } from '../host/protocol';
import { useExpert } from '../app/expert';
import { bytes, count, csharpNames, duration, exactBytes, hresult, isUserFrame, plural, rootKind, rootName, sourceFile, type Names } from './format';
import { MemberName, MethodName, methodText, TypeName, useNames } from './names';
import { ilLabel } from '../explore/il';
import { stepGloss } from '../explore/chains';
import { MethodLink, ObjectLink, PlaceLink, ThreadLink } from '../explore/links';
import { ILCheckNotes, ILProblems } from '../explore/ILCheckView';
import { codePlace, threadsListPlace, typeCodePlace } from '../explore/places';
import { useAnswer, useExplorer } from '../explore/context';
import { ask } from '../explore/explore-session';
import { symbolFromWords } from '../explore/native-names';
import { Comparison } from './Comparison';
import { CountedObjects, counterSos, leadOf } from './counted';
import { MemberUsageEvidence } from './MemberUsage';
import { MissingValue } from './MissingValue';
import { NativeFaultFacts, nativeLocation } from './NativeFault';

export type Evidence = AnalysisReport['evidence'][string];
type Of<K extends Evidence['kind']> = Extract<Evidence, { kind: K }>;
type Frame = Of<'thread-group'>['frames'][number];
interface ThreadRef {
    managedThreadId: number;
    osThreadId: number;
}

/** What the drawer shows: one piece of evidence, opened from a finding or from a claim in its sentence. */
export interface OpenEvidence {
    readonly evidenceId: string;
    readonly findingId: string | null;
}

/**
 * The title of a piece of evidence in the user's terms. A group of threads is named by the program's own method that
 * the threads are in, rather than by the runtime method at the top of their stack.
 */
export function evidenceTitle(evidence: Evidence, names: Names = csharpNames, expert = false): string {
    if (evidence.kind === 'thread-group') {
        const user = evidence.frames.find(isUserFrame);
        if (user !== undefined) {
            return `${plural(evidence.threads.length, 'thread')} stopped in ${methodText(names, user.name)}`;
        }
    }

    // The expert view gives sizes to the byte, as SOS prints them, wherever it shows the title.
    return expert && evidence.kind === 'counter' ? (evidence.exactTitle ?? evidence.title) : evidence.title;
}

/**
 * Where a group of threads stopped, in the user's terms: their innermost method of the program and the .NET method it
 * called, such as "Thread.Sleep" or "Monitor.Enter". The runtime methods above that, such as a wait inside the runtime,
 * are how every blocking call ends and say nothing about which one it was.
 */
export function whereItStopped(frames: readonly Frame[], title: string, names: Names = csharpNames): string {
    const user = frames.findIndex(isUserFrame);
    if (user < 0) {
        return `The top of the stack: ${title.replace(/^(\d+ threads?|Thread \d+) in /, '')}.`;
    }

    const called = frames.slice(0, user).findLast((frame) => frame.kind === 'managed');
    const method = methodText(names, frames[user]?.name ?? '');
    return called === undefined ? `Your code at the top of the stack: ${method}.` : `Your code: ${method}, in a call to ${names.member(called.name)}.`;
}

/**
 * The program's own frame a group of threads is in, with its source line as the first thread's stack reads it from the
 * module's PDB, or why it has none; undefined while the stack is read and outside a dump's explorer.
 */
export function useYourLine(evidence: Of<'thread-group'> | undefined): { frame: Frame; source: StackFrame['source']; note: string } | undefined {
    const user = evidence?.frames.find(isUserFrame);
    const thread = evidence?.threads[0]?.managedThreadId;
    const explorer = useExplorer();
    // The same query as the thread's own stack, so that opening the thread asks the engine nothing more.
    const answer = useAnswer(user === undefined || thread === undefined ? null : (explorer?.session ?? null), ask.stack(thread ?? 0));
    if (user === undefined || answer.status !== 'done') {
        return undefined;
    }

    const read = answer.result.frames?.items.find((f) => f.instructionPointer === user.instructionPointer && f.name === user.name);
    return { frame: user, source: read?.source ?? null, note: read === undefined ? 'its frame is not on the stack read now' : noLine(read) };
}

/**
 * Why a frame of the program has no source line, so that a line that is not shown does not read as nothing to show,
 * or as a damaged dump.
 */
export function noLine(frame: Pick<StackFrame, 'module' | 'sourceNote'>): string {
    const module = frame.module ?? 'its module';
    switch (frame.sourceNote) {
        case 'no-pdb':
            return `${module} has no PDB, the symbol file that maps code to source lines`;
        case 'pdb-not-found':
            return `the PDB of ${module}, the symbol file that maps code to source lines, was not found where it was built, next to the module or in the symbol cache`;
        case 'windows-pdb':
            return `the PDB of ${module} is a Windows PDB, which DumpMiner does not read`;
        case 'no-sequence-point':
            return 'its PDB gives no line for this instruction, as for code the compiler generated';
        case 'no-il-offset':
            return 'where the method was in its IL is not known';
        default:
            return 'its source line is not known';
    }
}

/** Where a group of threads is in the program's source, with the way to its C#, which marks the line, or why no line is known. */
export function YourLine({ evidence, lead = false }: { evidence: Of<'thread-group'>; lead?: boolean }) {
    const expert = useExpert();
    const line = useYourLine(evidence);
    if (line === undefined) {
        return null;
    }

    const where =
        line.source === null ? null : (
            <>
                line {String(line.source.line)} of{' '}
                <span className="mono">
                    <Breakable text={sourceFile(line.source.file, expert)} />
                </span>
            </>
        );
    return (
        <p className="small your-line">
            {lead ? (
                where === null ? (
                    <>
                        Where in your code: <MethodName name={line.frame.name} />, with no source line: {line.note}.
                    </>
                ) : (
                    <>
                        Where in your code: <MethodName name={line.frame.name} />, {where}.
                    </>
                )
            ) : where === null ? (
                <>No source line: {line.note}.</>
            ) : (
                <>At {where}.</>
            )}{' '}
            <PlaceLink to={codePlace(line.frame.instructionPointer)}>Read its C#</PlaceLink>
        </p>
    );
}

type AwaitPoint = NonNullable<Of<'async-calls'>['calls'][number]['waitsAt']>;

/**
 * The awaits the listed calls of an async method wait at, by source line, most calls first; a call whose await has no
 * line is counted under its line's absence, with why.
 */
export function awaitLines(evidence: Of<'async-calls'>): { source: AwaitPoint['source']; note: string; calls: number }[] {
    const lines = new Map<string, { source: AwaitPoint['source']; note: string; calls: number }>();
    for (const { waitsAt } of evidence.calls) {
        if (waitsAt == null) {
            continue;
        }

        const key = waitsAt.source === null ? `-${waitsAt.sourceNote ?? ''}` : `${waitsAt.source.file}:${String(waitsAt.source.line)}`;
        const line = lines.get(key) ?? {
            source: waitsAt.source,
            note:
                waitsAt.ilOffset === null
                    ? 'the code that waits could not be read, or does not say where the call waits'
                    : noLine({ module: null, sourceNote: waitsAt.sourceNote }),
            calls: 0,
        };
        line.calls++;
        lines.set(key, line);
    }

    return [...lines.values()].sort((a, b) => b.calls - a.calls);
}

/** A method or field of the program a finding names, with the method a delegate on its path calls. */
interface CodeName {
    readonly kind: 'method' | 'field' | 'handler';
    readonly name: string;
    readonly methodDesc: string | null;
}

const isProgramName = (name: string): boolean => !/^(System|Microsoft|Internal|Interop)\./.test(name);

/** The type that declares a method or field, by its full name: the outer type of a lambda's closure, whose own name has no source. */
export function declaringType(member: string): string {
    const closure = member.indexOf('+<');
    if (closure > 0) {
        return member.slice(0, closure);
    }

    let depth = 0;
    for (let i = member.length - 1; i >= 0; i--) {
        const c = member[i];
        if (c === '>') {
            depth++;
        } else if (c === '<') {
            depth--;
        } else if (c === '.' && depth === 0) {
            return member.slice(0, i);
        }
    }

    return member;
}

/**
 * The program's methods and fields a finding names, as its subjects do: the method a timer, a task or a hung async call
 * runs, the method whose calls create HttpClients, the field that holds what is kept alive.
 */
export function codeNames(finding: Finding): CodeName[] {
    return finding.subjects.flatMap((s): CodeName[] =>
        (s.kind === 'method' || s.kind === 'field') && isProgramName(s.id) ? [{ kind: s.kind, name: s.id, methodDesc: null }] : [],
    );
}

/** The method descriptor of the method named `name` whose IL a check of the finding read; null when none did. */
function checkedMethodDesc(report: AnalysisReport, finding: Finding, name: string): string | null {
    for (const id of finding.evidenceIds) {
        const evidence = report.evidence[id];
        if (evidence?.kind === 'il-check' && evidence.method.name === name) {
            return evidence.method.methodDesc;
        }
    }

    return null;
}

/**
 * The methods whose IL a check of the finding found broken where the runtime meets it, each a way to its IL: a finding
 * that causes another names them here, as the verdict names only the lead's code.
 */
export function BrokenIL({ report, finding }: { report: AnalysisReport; finding: Finding }) {
    const checked = finding.evidenceIds.flatMap((id) => {
        const evidence = report.evidence[id];
        return evidence?.kind === 'il-check' && evidence.method.methodDesc !== null && evidence.problems.some((p) => p.effect !== 'unverifiable')
            ? [{ evidence, methodDesc: evidence.method.methodDesc }]
            : [];
    });
    if (checked.length === 0) {
        return null;
    }

    return (
        <p className="small your-line">
            {checked.map(({ evidence, methodDesc }, i) => (
                <span key={`${evidence.method.name} ${String(i)}`}>
                    {i === 0 ? '' : ' · '}
                    <PlaceLink to={codePlace(methodDesc)}>
                        Read the IL {evidence.origin === 'profiler' || evidence.origin === 'rejit' ? 'a profiler gave' : 'of'}{' '}
                        <MemberName name={evidence.method.name} />
                    </PlaceLink>
                </span>
            ))}
        </p>
    );
}

/** The delegate on a path whose next step is its target, as an event's handler is: its method is the subscriber's code. */
export function pathDelegate(path: Of<'object-path'>): string | undefined {
    const at = path.steps.findIndex((step) => step.field === '_target');
    return at > 0 ? path.steps[at - 1]?.address : undefined;
}

function CodeNameLink({ code }: { code: CodeName }) {
    const names = useNames();
    const words = code.kind === 'field' ? names.member(code.name) : methodText(names, code.name);
    const place = code.methodDesc !== null ? codePlace(code.methodDesc) : typeCodePlace(declaringType(code.name));
    const name = place === null ? <span className="mono">{words}</span> : <PlaceLink to={place}>{words}</PlaceLink>;
    return code.kind === 'field' ? <>the field {name}</> : code.kind === 'handler' ? <>the handler {name} it calls</> : name;
}

/** The line of the await the calls wait at, or why it has none. */
function AwaitLine({ line, lead = false }: { line: ReturnType<typeof awaitLines>[number]; lead?: boolean }) {
    const expert = useExpert();
    if (line.source === null) {
        return lead ? <>, with no line for the await it waits at: {line.note}</> : <>no line: {line.note}</>;
    }

    const where = (
        <>
            line {String(line.source.line)} of{' '}
            <span className="mono">
                <Breakable text={sourceFile(line.source.file, expert)} />
            </span>
        </>
    );
    return lead ? <>, waiting at the await on {where}</> : where;
}

/**
 * Where in the program's code a finding that is not about threads is: the methods and fields it names, and the method
 * of a delegate on its path, read from the dump, as an event's handler; each opens its C#. Nothing when it names none,
 * as for memory no .NET code accounts for.
 */
export function YourCode({ report, finding }: { report: AnalysisReport; finding: Finding }) {
    const path = finding.evidenceIds.map((id) => report.evidence[id]).find((e) => e?.kind === 'object-path');
    const hung = finding.evidenceIds.map((id) => report.evidence[id]).find((e) => e?.kind === 'async-calls');
    const awaited = hung?.kind === 'async-calls' ? awaitLines(hung)[0] : undefined;
    const delegate = path?.kind === 'object-path' ? pathDelegate(path) : undefined;
    const explorer = useExplorer();
    const answer = useAnswer(delegate === undefined ? null : (explorer?.session ?? null), ask.object(delegate ?? '0x0'));
    const handler = answer.status === 'done' ? answer.result.delegate?.invocations.items[0]?.method : undefined;
    // A method whose IL a check read opens at its code, not at its type's.
    const names = codeNames(finding).map((code) => (code.kind === 'method' ? { ...code, methodDesc: checkedMethodDesc(report, finding, code.name) } : code));
    if (handler != null && isProgramName(handler.name)) {
        names.push({ kind: 'handler', name: handler.name, methodDesc: handler.methodDesc });
    }

    if (names.length === 0) {
        return null;
    }

    return (
        <p className="small your-line">
            Where in your code:{' '}
            {names.map((code, i) => (
                <span key={`${code.kind} ${code.name}`}>
                    {i === 0 ? '' : i === names.length - 1 ? ' and ' : ', '}
                    <CodeNameLink code={code} />
                </span>
            ))}
            {awaited !== undefined && <AwaitLine line={awaited} lead />}.
        </p>
    );
}

/** The evidence drawer: a dialog over the report that keeps the claim it came from in place for when it closes. */
export function EvidenceDrawer({ report, open, onClose }: { report: AnalysisReport; open: OpenEvidence | null; onClose: () => void }) {
    const evidence = open === null ? undefined : report.evidence[open.evidenceId];
    const finding = open?.findingId == null ? undefined : report.findings.find((f) => f.id === open.findingId);
    const names = useNames();
    const expert = useExpert();
    return (
        <ModalOverlay
            className="drawer-overlay"
            isDismissable
            isOpen={evidence !== undefined}
            onOpenChange={(isOpen) => {
                if (!isOpen) {
                    onClose();
                }
            }}
        >
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    {evidence !== undefined && open !== null && (
                        <>
                            <div className="drawer-head">
                                <div>
                                    {finding !== undefined && <p className="small mute">{ruleTitle(report, finding)}</p>}
                                    <Heading slot="title" aria-label={evidenceTitle(evidence, names, expert)}>
                                        <NameBreaks text={evidenceTitle(evidence, names, expert)} />
                                    </Heading>
                                </div>
                                <Button slot="close" className="react-aria-Button quiet">
                                    Close
                                </Button>
                            </div>
                            <EvidenceBody evidence={evidence} />
                            {finding !== undefined && (
                                <RestOfFinding key={`${finding.id} ${open.evidenceId}`} report={report} finding={finding} current={open.evidenceId} />
                            )}
                        </>
                    )}
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

/** The most pieces of evidence of one kind listed at first, as hundreds of threads can throw the same exception. */
const MOST_ALIKE = 10;

/** The first pieces of each kind, in their order, so that the few of one kind do not come after hundreds of another. */
function firstOfEachKind<T extends { evidence: Evidence }>(pieces: readonly T[]): T[] {
    const seen = new Map<string, number>();
    return pieces.filter(({ evidence }) => {
        const nth = (seen.get(evidence.kind) ?? 0) + 1;
        seen.set(evidence.kind, nth);
        return nth <= MOST_ALIKE;
    });
}

const ruleTitle = (report: AnalysisReport, finding: Finding): string => report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId;

/**
 * The finding's other evidence, below the one opened, so that nothing sends the reader from one drawer to the next: what
 * the rule counted as one line each, and every other piece folded under its title, to open in place.
 */
export function RestOfFinding({ report, finding, current }: { report: AnalysisReport; finding: Finding; current: string }) {
    const names = useNames();
    const expert = useExpert();
    const others = finding.evidenceIds.flatMap((id) => {
        const evidence = id === current ? undefined : report.evidence[id];
        return evidence === undefined ? [] : [{ id, evidence }];
    });
    const [all, setAll] = useState(false);
    if (others.length === 0) {
        return null;
    }

    const folded = others.filter(({ evidence }) => !isLine(evidence));
    const first = firstOfEachKind(folded);

    return (
        <section aria-labelledby="rest-of-finding" className="rest-of-finding">
            <h3 id="rest-of-finding">The rest of this finding's evidence</h3>
            {others.some(({ evidence }) => isLine(evidence)) && (
                <ul>
                    {others.map(({ id, evidence }) => evidence.kind === 'counter' && isLine(evidence) && <li key={id}>{counterFact(evidence, expert)}</li>)}
                </ul>
            )}
            {(all ? folded : first).map(({ id, evidence }) => (
                <details key={id} className="more-evidence">
                    <summary>{evidenceTitle(evidence, names, expert)}</summary>
                    <EvidenceBody evidence={evidence} />
                </details>
            ))}
            {first.length < folded.length && (
                <Button className="react-aria-Button link" onPress={() => setAll((a) => !a)}>
                    {all ? 'Show fewer' : `Show ${count(folded.length - first.length)} more`}
                </Button>
            )}
        </section>
    );
}

/** A counter that is only its value, which the rest of a finding gives as one line. */
const isLine = (evidence: Evidence): boolean =>
    evidence.kind === 'counter' && (evidence.objects?.length ?? 0) === 0 && (evidence.allocations?.length ?? 0) === 0 && leadOf(evidence) === undefined;

/**
 * Whether a piece of evidence has more to show than its title: a counter whose title states its value has not, unless it
 * lists the objects or allocations it counts or the explorer lists them.
 */
export const hasBody = (evidence: Evidence): boolean =>
    evidence.kind !== 'counter' ||
    !statesValue(evidence) ||
    (evidence.objects?.length ?? 0) > 0 ||
    (evidence.allocations?.length ?? 0) > 0 ||
    leadOf(evidence) !== undefined;

/**
 * Whether a counter's title states its value: the value as a whole, not as part of another number, so that "the last
 * 200 changes" does not state a value of 2. The engine joins a number and its unit with a plain space, the app with a
 * no-break space, so any space matches any other. The expert view's title gives sizes to the byte, and so does its value.
 */
export function statesValue(evidence: Of<'counter'>, expert = false): boolean {
    const value = valueText(evidence, expert).replace(/\s/gu, ' ');
    const title = evidenceTitle(evidence, csharpNames, expert).replace(/\s/gu, ' ');
    // A digit, or a separator between digits, joins the text next to the value into a longer number.
    const digit = (at: number) => /\d/u.test(title[at] ?? '');
    const joins = (at: number, step: number) => digit(at) || (/[.,]/u.test(title[at] ?? '') && digit(at + step)) || title[at] === '%';
    for (let at = title.indexOf(value); at !== -1; at = title.indexOf(value, at + 1)) {
        if (!joins(at - 1, -1) && !joins(at + value.length, 1)) {
            return true;
        }
    }

    return false;
}

/** A counter as one line: its title, which states the value, or else the title and the value. */
function counterFact(evidence: Of<'counter'>, expert: boolean): string {
    const title = evidenceTitle(evidence, csharpNames, expert);
    return statesValue(evidence, expert) ? `${title}.` : `${title}: ${valueText(evidence, expert)}.`;
}

/** A counter's value as the view gives it: a size to the byte in the expert view, as SOS prints sizes. */
const valueText = (evidence: Of<'counter'>, expert: boolean): string =>
    expert && evidence.unit === 'bytes' ? exactBytes(evidence.value) : counterValue(evidence);

// The OS thread ID is what a debugger names a thread by; the managed ID is what the program's logs do.
const thread = (t: ThreadRef, expert: boolean): string =>
    expert ? `${String(t.managedThreadId)} (OS 0x${t.osThreadId.toString(16)})` : String(t.managedThreadId);

/** A thread, which goes to its stack among the dump's threads. */
const ThreadName = ({ of, expert }: { of: ThreadRef; expert: boolean }) => <ThreadLink id={of.managedThreadId}>{thread(of, expert)}</ThreadLink>;

/** Threads by ID, each of which goes to its stack, separated by commas. */
function ThreadList({ threads, expert }: { threads: readonly ThreadRef[]; expert: boolean }) {
    return threads.map((t, i) => (
        <span key={t.managedThreadId}>
            {i > 0 && ', '}
            <ThreadName of={t} expert={expert} />
        </span>
    ));
}

/** A stack's signature, and what it is for: the CLI's and MCP's `stackSignature`. */
export function StackSignature({ signature }: { signature: string }) {
    return (
        <p className="small mute">
            Stack signature <code>{signature}</code>: an ID made from the names of this stack's methods, not from addresses. Another dump of the same program
            gives the same stack the same ID, so you can look for this stack in that dump's report.
        </p>
    );
}

/** A path's signature, and what it is for: comparing two dumps matches paths by it. */
export function PathSignature({ signature }: { signature: string }) {
    return (
        <p className="small mute">
            Path signature <code>{signature}</code>: an ID made from the path's root and the types on it, not from addresses. Another dump of the same program
            gives the same path the same ID, which is how comparing two dumps matches what keeps objects alive.
        </p>
    );
}

/**
 * The SOS commands that show the same, for those who know dotnet-dump or WinDbg; `where` says where to run them, such as
 * "on each dump" when the view puts several dumps side by side, and `note` how their numbers can differ from the view's.
 */
export function Sos({ commands, where, note }: { commands: readonly string[]; where?: string; note?: string }) {
    return (
        <div className="sos small">
            <p className="mute">The same in SOS (dotnet-dump analyze, or WinDbg with !){where === undefined ? '' : `, ${where}`}:</p>
            {commands.map((command) => (
                <code key={command}>{command}</code>
            ))}
            {note !== undefined && <p className="mute">{note}</p>}
        </div>
    );
}

/**
 * What SOS's -live and -dead miss: they do not follow thread-static fields, so an object that only a thread-static field
 * keeps alive is live in DumpMiner and dead to SOS.
 */
export const THREAD_STATIC_LIVE =
    "SOS's -live and -dead do not follow thread-static fields: an object that only a thread-static field keeps alive is live here and dead to SOS, so SOS can count fewer live objects and more dead ones.";

/** How the frames of an exception's stack differ from those SOS's pe prints, for wherever the expert view shows them. */
export const EXCEPTION_FRAME_ADDRESSES =
    "Each frame's address is a byte before the one the runtime recorded, which SOS's pe prints, unless the runtime already moved it back: for a call, whose recorded address is where the frame goes on once it returns, that puts it inside the call, in the frame's own method.";

interface Root {
    readonly kind: string;
    readonly name: string | null;
}

/**
 * The SOS commands that show the static or thread-static field at the root of an object, with a note on what gcroot
 * gets wrong there: it does not follow thread-static fields, so it finds no root, and it can print another static
 * field's name for a static field's root. dumpclass on the declaring type's method table, which name2ee prints, shows
 * the field's value. Null for any other root.
 */
export function staticRootSos(root: Root | undefined): { commands: string[]; note: string } | null {
    if ((root?.kind !== 'thread-static' && root?.kind !== 'static-field') || root.name === null) {
        return null;
    }

    // name2ee finds a type by its definition's name, which a generic instantiation's name is not.
    const type = /[<`]/.test(root.name) ? null : declaringType(root.name);
    const dumpclass = type === null ? 'dumpclass on the method table of the type that declares it' : 'dumpclass with the method table that name2ee prints';
    const commands = type === null ? [] : [`name2ee *!${type}`];
    return root.kind === 'thread-static'
        ? {
              commands,
              note: `SOS's gcroot does not follow thread-static fields, so it finds no root for this object, which ${root.name} keeps alive. ${dumpclass} lists that field's value on each thread.`,
          }
        : {
              commands,
              note: `SOS's gcroot may print another static field's name for this root, ${root.name}. ${dumpclass} shows that field's value.`,
          };
}

/** SOS's gcroot for an object, with the commands that show a static or thread-static field among its roots and what gcroot gets wrong there. */
export function gcRootSos(address: string, roots: readonly Root[]): { commands: string[]; note?: string } {
    const field = staticRootSos(roots.find((root) => root.kind === 'thread-static') ?? roots.find((root) => root.kind === 'static-field'));
    return field === null ? { commands: [`gcroot ${address}`] } : { commands: [`gcroot ${address}`, ...field.commands], note: field.note };
}

export function GcRootSos({ address, roots }: { address: string; roots: readonly Root[] }) {
    return <Sos {...gcRootSos(address, roots)} />;
}

/**
 * The SOS commands that say who holds each lock. A lock statement's object keeps its owner in its sync block, which
 * syncblk lists with the owner's OS thread, also on .NET 11, where a System.Threading.Lock is behind it; dumpobj shows no
 * owner there. A System.Threading.Lock used directly has no sync block: its own fields hold the owner.
 */
export function lockSos(locks: readonly { readonly lockObject: { readonly address: string; readonly type: string } }[]): string[] {
    const direct = locks.filter((lock) => lock.lockObject.type === 'System.Threading.Lock').map((lock) => `dumpobj ${lock.lockObject.address}`);
    return locks.length > direct.length ? ['syncblk', ...direct] : direct;
}

/** Whose IL a method runs, in words. */
function ilOrigin(origin: 'module' | 'profiler' | 'rejit' | null, rejitId: number | null): string {
    switch (origin) {
        case 'profiler':
            return 'A profiler gave it, in place of the IL its module defines';
        case 'rejit':
            return `A version a profiler had the runtime compile again (ReJIT version ${String(rejitId)})`;
        case 'module':
            return 'The IL its module defines';
        default:
            return 'The IL its module defines; whether a profiler replaced it is not known';
    }
}

export function EvidenceBody({ evidence }: { evidence: Evidence }) {
    const expert = useExpert();
    const names = useNames();
    switch (evidence.kind) {
        case 'thread-group':
            return (
                <>
                    <p>
                        {evidence.threads.length > 1 ? 'Threads with this exact stack' : 'The thread'}:{' '}
                        <ThreadList threads={evidence.threads.slice(0, 40)} expert={false} />
                        {evidence.threads.length > 40 && `, and ${count(evidence.threads.length - 40)} more`}.
                    </p>
                    <p className="small mute">{whereItStopped(evidence.frames, evidence.title, names)}</p>
                    <YourLine evidence={evidence} />
                    {expert && (
                        <p className="small mute">
                            OS thread IDs:{' '}
                            {evidence.threads
                                .slice(0, 40)
                                .map((t) => `0x${t.osThreadId.toString(16)}`)
                                .join(', ')}
                            {evidence.threads.length > 40 && ', …'}.
                        </p>
                    )}
                    {expert && <StackSignature signature={evidence.stackSignature} />}
                    <Frames frames={evidence.frames} total={evidence.frameCount} lowerBound={evidence.frameCountIsLowerBound} />
                    {expert && <Sos commands={['clrstack -all']} />}
                </>
            );
        case 'exception':
            return (
                <>
                    {evidence.thread !== null && (
                        <p>
                            Thrown on thread <ThreadName of={evidence.thread} expert={expert} />.
                        </p>
                    )}
                    {evidence.caughtBy != null && <Caught by={evidence.caughtBy} />}
                    {evidence.runsFinally != null && <RunsFinally run={evidence.runsFinally} />}
                    <ExceptionChain exception={evidence.exception} />
                    {expert && (
                        <Sos commands={[`pe ${evidence.exception.address}`]} {...(hasFrames(evidence.exception) ? { note: EXCEPTION_FRAME_ADDRESSES } : {})} />
                    )}
                </>
            );
        case 'lock-table':
            return (
                <>
                    <Locks evidence={evidence} />
                    {expert && <Sos commands={lockSos(evidence.locks)} />}
                </>
            );
        case 'object-path':
            return (
                <>
                    <p>
                        What keeps it alive, from the root down. The root is a {rootKind(evidence.root.kind)}
                        {rootName(evidence.root) !== null && (
                            <>
                                : <span className="mono">{rootName(evidence.root)}</span>
                            </>
                        )}
                    </p>
                    <ol className="path-steps">
                        {evidence.steps.map((step, i) => {
                            const gloss = i === 0 ? null : stepGloss(evidence.steps[i - 1]?.type ?? null, step);
                            return (
                                <li key={`${step.address}-${String(i)}`}>
                                    {step.field !== null && <span className="mute">.{step.field} → </span>}
                                    <ObjectLink address={step.address}>
                                        <TypeName type={step.type} />
                                    </ObjectLink>
                                    {expert && <span className="small mute mono"> {step.address}</span>}
                                    {gloss !== null && <span className="small mute">: {gloss}</span>}
                                </li>
                            );
                        })}
                    </ol>
                    {expert && (
                        <>
                            <PathSignature signature={evidence.signature} />
                            {evidence.steps.at(-1) !== undefined && <GcRootSos address={evidence.steps.at(-1)?.address ?? ''} roots={[evidence.root]} />}
                        </>
                    )}
                </>
            );
        case 'counter': {
            const lead = leadOf(evidence);
            const sos = counterSos(evidence);
            return (
                <>
                    {/* The value, unless the title the view shows states it: to the byte in the expert view, as SOS prints sizes. */}
                    {!statesValue(evidence, expert) && <p className="figure">{valueText(evidence, expert)}</p>}
                    <CountedObjects counter={evidence} />
                    {lead !== undefined && (
                        <p>
                            <PlaceLink to={lead.to}>{lead.label}</PlaceLink>
                        </p>
                    )}
                    {expert && sos.length > 0 && <Sos commands={sos} />}
                    {expert && lead?.note !== undefined && <p className="small mute">{lead.note}</p>}
                </>
            );
        }
        case 'async-calls':
            return (
                <>
                    <AsyncCalls evidence={evidence} />
                    <p>
                        <PlaceLink to={threadsListPlace('async')}>Every chain of async calls, with the state of each call and task</PlaceLink>
                    </p>
                    {expert && (
                        <Sos
                            commands={[
                                'dumpasync',
                                ...(evidence.calls[0] === undefined ? [] : [`dumpasync --address ${evidence.calls[0].call.address} --fields`]),
                            ]}
                        />
                    )}
                </>
            );
        case 'gc-state':
            return (
                <>
                    <p>
                        {evidence.isServerGC ? 'Server GC' : 'Workstation GC'}, {plural(evidence.heapCount, 'heap')}.
                    </p>
                    <table className="sizes">
                        <tbody>
                            {evidence.generations.map((g) => (
                                <tr key={g.generation}>
                                    <th scope="row">{g.generation}</th>
                                    {/* Exact in the expert view, as eeheap -gc prints them. */}
                                    <td>{expert ? exactBytes(g.sizeBytes) : bytes(g.sizeBytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                    {expert && <Sos commands={['eeheap -gc']} />}
                </>
            );
        case 'crash': {
            // The title names the signal or the exception code, the address the instruction accessed and the thread. The
            // runtime turns a fault in .NET code into an exception, and ends the process for an unhandled one with SIGABRT,
            // so a process that a fault signal ended threw no .NET exception for it.
            const fault = evidence.signal !== null && FAULT_SIGNALS.has(evidence.signal) && evidence.unhandled === null;
            const thrown = !fault;
            return (
                <>
                    {evidence.recordedIn === 'thread-stack' && (
                        <p>
                            {evidence.exceptionCode === CXX_EXCEPTION
                                ? 'The dump file holds no crash record: this one was read from the thread’s stack, where the code that raised the exception and Windows’ dispatch of it left copies.'
                                : 'The dump file holds no crash record: this one was read from the thread’s stack, where the operating system saved it when it dispatched the fault.'}
                        </p>
                    )}
                    {(evidence.unhandled !== null || evidence.signal !== null) && (
                        <p>
                            {evidence.unhandled === true
                                ? 'The runtime marked the exception unhandled: it ended the process.'
                                : evidence.unhandled === false
                                  ? 'The runtime did not mark it unhandled.'
                                  : fault
                                    ? 'No .NET exception was thrown for it: the signal ended the process.'
                                    : 'The signal ended the process.'}
                        </p>
                    )}
                    {expert && (
                        <>
                            {/* dotnet-dump's setthread takes the OS thread ID in decimal only; pe prints nothing where no .NET exception was thrown. */}
                            <Sos commands={[`setthread -t ${String(evidence.osThreadId)}`, 'clrstack -f', ...(thrown ? ['pe -nested'] : [])]} />
                            {!thrown && (
                                <p className="small mute">No SOS command shows the signal: the stack above shows the native frames from where it was raised.</p>
                            )}
                            <p className="small mute">In WinDbg, select the thread with ~~[0x{evidence.osThreadId.toString(16)}]s.</p>
                        </>
                    )}
                </>
            );
        }
        case 'fatal-error': {
            // A report of an earlier version has none of these.
            const fault = evidence.faultLocation ?? null;
            const abortMessage = evidence.abortMessage ?? null;
            return (
                <dl className="facts">
                    <dt>What ended the process</dt>
                    <dd>{fatalError(evidence.error)}</dd>
                    {fault !== null && (
                        <>
                            <dt>{evidence.fault?.cxxException != null ? 'Where it was thrown' : 'Where it faulted'}</dt>
                            <dd>
                                <span className="mono">{nativeLocation(fault)}</span>
                                {fault.inRuntime && ", in the .NET runtime's own code"}
                                {expert && (fault.symbolFrom ?? null) !== null && (
                                    <span className="small mute">, {symbolFromWords(fault.symbolFrom ?? '')}</span>
                                )}
                                {expert && nativeLocation(fault) !== fault.address && <span className="small mute"> at {fault.address}</span>}
                            </dd>
                        </>
                    )}
                    <dt>Thread</dt>
                    <dd>
                        {evidence.thread !== null ? (
                            <ThreadName of={evidence.thread} expert={expert} />
                        ) : (
                            `OS thread 0x${evidence.osThreadId.toString(16)}, which runs no managed code`
                        )}
                    </dd>
                    {evidence.recursion.length > 0 && (
                        <>
                            <dt>{evidence.recursion.length === 1 ? 'Method that called itself' : 'Methods that called each other, in order'}</dt>
                            <dd>
                                <ol className="path-steps">
                                    {evidence.recursion.map((method) => (
                                        <li key={method} className="mono">
                                            <MemberName name={method} />
                                        </li>
                                    ))}
                                </ol>
                            </dd>
                            {evidence.recursionSource === 'return-addresses' && evidence.returnAddresses !== null && (
                                <>
                                    <dt>Read from</dt>
                                    <dd>
                                        {evidence.returnAddresses.toLocaleString('en-US')} return addresses on the stack: the stack walk stopped before the
                                        recursion
                                    </dd>
                                </>
                            )}
                        </>
                    )}
                    {evidence.caller !== null && (
                        <>
                            <dt>{evidence.error === 'fail-fast' ? 'Called Environment.FailFast' : 'Called native code'}</dt>
                            <dd>
                                <MethodLink method={evidence.caller} />
                            </dd>
                        </>
                    )}
                    {evidence.nativeMethod !== null && (
                        <>
                            <dt>Through</dt>
                            <dd>
                                <MethodLink method={evidence.nativeMethod} />
                            </dd>
                        </>
                    )}
                    {evidence.message !== null && (
                        <>
                            <dt>Message</dt>
                            <dd>
                                <Breakable text={evidence.message} />
                            </dd>
                        </>
                    )}
                    {evidence.duringGarbageCollection === true && (
                        <>
                            <dt>Garbage collection</dt>
                            <dd>In progress when the dump was written</dd>
                        </>
                    )}
                    {abortMessage !== null && (
                        <>
                            <dt>C library message</dt>
                            <dd>
                                <Breakable text={abortMessage} />
                            </dd>
                        </>
                    )}
                    {evidence.fault !== null && <NativeFaultFacts fault={evidence.fault} expert={expert} />}
                </dl>
            );
        }
        case 'il-check':
            return (
                <>
                    <dl className="facts">
                        <dt>Method</dt>
                        <dd>
                            <MethodLink method={evidence.method} />
                        </dd>
                        <dt>Its IL</dt>
                        <dd>{ilOrigin(evidence.origin, evidence.rejitId)}</dd>
                    </dl>
                    {evidence.problems.length === 0 ? (
                        <p>The runtime meets no problem in it.</p>
                    ) : (
                        <ILProblems problems={evidence.problems} module={evidence.method.module} label="The problems of the IL" />
                    )}
                    <ILCheckNotes unverifiable={evidence.unverifiable} limits={evidence.limits} />
                    {/* SOS's dumpil finds a body a profiler gave; for a ReJIT version it prints the module's IL, and dumpmd the version's IL address. */}
                    {expert && evidence.origin === 'profiler' && evidence.method.methodDesc !== null && (
                        <Sos commands={[`dumpil ${evidence.method.methodDesc}`]} />
                    )}
                    {expert && evidence.origin === 'rejit' && evidence.method.methodDesc !== null && (
                        <Sos commands={[`dumpmd ${evidence.method.methodDesc}`]} />
                    )}
                </>
            );
        case 'value-comparison':
            return <Comparison evidence={evidence} />;
        case 'member-usage':
            return <MemberUsageEvidence usage={evidence.usage} />;
        case 'activity':
            return (
                <dl className="facts">
                    <dt>Operation</dt>
                    <dd>{evidence.operationName ?? 'not recorded'}</dd>
                    <dt>Trace</dt>
                    <dd className="mono">{evidence.traceId}</dd>
                    <dt>Span</dt>
                    <dd className="mono">
                        {evidence.spanId}
                        {evidence.parentSpanId !== null && <span className="small mute"> (parent {evidence.parentSpanId})</span>}
                    </dd>
                    {evidence.startTime !== null && (
                        <>
                            <dt>Started</dt>
                            <dd>{evidence.startTime}</dd>
                        </>
                    )}
                    <dt>Thread</dt>
                    <dd>
                        <ThreadName of={evidence.thread} expert />
                    </dd>
                </dl>
            );
        default:
            return <p className="mute">This version of DumpMiner has no view for this kind of evidence; its title is above.</p>;
    }
}

type Awaited = Of<'async-calls'>['calls'][number]['awaits'];

/** SIGILL, SIGBUS, SIGFPE and SIGSEGV: the signals a faulting instruction raises. */
const FAULT_SIGNALS: ReadonlySet<number> = new Set([4, 7, 8, 11]);

/** The exception code that Microsoft's C++ compiler raises for a throw statement. */
const CXX_EXCEPTION = '0xe06d7363';

const FATAL_ERROR: Record<string, string> = {
    'stack-overflow': 'A stack overflow',
    'fail-fast': 'A call to Environment.FailFast',
    'native-crash': 'A crash in native code',
};

/** What ended the process, in words; an error a later version names is said to be unknown here. */
const fatalError = (error: string): string => FATAL_ERROR[error] ?? 'A fatal error this version of DumpMiner does not name';

/**
 * The calls of an async method that wait, each of which opens the object that holds it: its state machine, or what
 * runtime async keeps of it, with the locals it keeps and where it awaits. Calls that all await one task say so once.
 */
/** Where in the source the listed calls wait: one await for all, or each await with how many calls wait at it. */
function AwaitLines({ evidence }: { evidence: Of<'async-calls'> }) {
    const lines = awaitLines(evidence);
    const [first] = lines;
    if (first === undefined) {
        return null;
    }

    const one = evidence.calls.length === 1;
    const unknown = evidence.calls.length - lines.reduce((sum, line) => sum + line.calls, 0);
    if (lines.length === 1 && unknown === 0) {
        return (
            <p>
                {first.source === null ? (
                    <>
                        {one ? 'The await it waits at has ' : 'The await they wait at has '}
                        <AwaitLine line={first} />.
                    </>
                ) : (
                    <>
                        {one ? 'It waits at the await on ' : 'They all wait at the await on '}
                        <AwaitLine line={first} />.
                    </>
                )}
            </p>
        );
    }

    return (
        <p>
            Where the calls wait:{' '}
            {lines.map((line, i) => (
                <span key={line.source === null ? line.note : `${line.source.file}:${String(line.source.line)}`}>
                    {i === 0 ? '' : i === lines.length - 1 && unknown === 0 ? ' and ' : ', '}
                    {plural(line.calls, 'call')} at {line.source === null ? 'an await with ' : 'the await on '}
                    <AwaitLine line={line} />
                </span>
            ))}
            {unknown > 0 && (
                <>
                    {lines.length > 0 ? ', and ' : ''}
                    {plural(unknown, 'call')} at an await whose state could not be read
                </>
            )}
            .
        </p>
    );
}

function AsyncCalls({ evidence }: { evidence: Of<'async-calls'> }) {
    const tasks = new Map<string, { task: Awaited; calls: string[] }>();
    for (const { call, awaits } of evidence.calls) {
        const group = tasks.get(awaits.address) ?? { task: awaits, calls: [] };
        group.calls.push(call.address);
        tasks.set(awaits.address, group);
    }

    const listed = evidence.calls.length;
    const only = tasks.size === 1 ? [...tasks.values()][0] : undefined;
    const which =
        listed === evidence.count
            ? listed === 1
                ? 'The call'
                : `All ${count(listed)} calls`
            : `The first ${count(listed)} of the ${count(evidence.count)} calls, by address,`;
    return (
        <>
            <p>
                {which} of{' '}
                <span className="mono">
                    <MemberName name={evidence.method} />
                </span>
                {only === undefined ? (
                    ', each with the task it awaits.'
                ) : (
                    <>
                        {listed === 1 ? ', which awaits ' : ', which all await '}
                        <AwaitedTask task={only.task} />.
                    </>
                )}{' '}
                Each call opens the object that holds it: the locals it keeps and where it awaits.
            </p>
            <AwaitLines evidence={evidence} />
            {only === undefined ? (
                <div className="table-wrap">
                    <table className="explore-table">
                        <thead>
                            <tr>
                                <th scope="col">Call</th>
                                <th scope="col">Awaits</th>
                            </tr>
                        </thead>
                        <tbody>
                            {evidence.calls.map(({ call, awaits }) => (
                                <tr key={call.address}>
                                    <th scope="row">
                                        <ObjectLink address={call.address} />
                                    </th>
                                    <td>
                                        <AwaitedTask task={awaits} />
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            ) : (
                <ul className="plain value-grid">
                    {only.calls.map((address) => (
                        <li key={address}>
                            <ObjectLink address={address} />
                        </li>
                    ))}
                </ul>
            )}
        </>
    );
}

/** A task that calls await: its type, which opens it, and its address. */
function AwaitedTask({ task }: { task: Awaited }) {
    return (
        <>
            <ObjectLink address={task.address}>
                <TypeName type={task.type} />
            </ObjectLink>{' '}
            <span className="small mute mono">{task.address}</span>
        </>
    );
}

function counterValue(evidence: Of<'counter'>): string {
    switch (evidence.unit) {
        case 'bytes':
            return bytes(evidence.value);
        case 'percent':
            return `${String(evidence.value)}%`;
        case 'milliseconds':
            return duration(evidence.value);
        default:
            return count(evidence.value);
    }
}

function Locks({ evidence }: { evidence: Of<'lock-table'> }) {
    const expert = useExpert();
    const owners = new Set(evidence.locks.map((lock) => lock.owner?.managedThreadId));
    const cycle = evidence.locks.length > 1 && evidence.locks.every((lock) => lock.waiters.some((w) => owners.has(w.managedThreadId)));
    return (
        <>
            {cycle && <p className="cause-text">Each thread holds a lock that another one waits for: a cycle, so none of them can continue.</p>}
            <ul className="plain locks">
                {evidence.locks.map((lock) => (
                    <li key={lock.lockObject.address}>
                        {/* Named with its address and owner, so that the locks of a cycle, often of one type, read apart. */}
                        <p>
                            Lock on{' '}
                            <ObjectLink address={lock.lockObject.address}>
                                <TypeName type={lock.lockObject.type} />
                            </ObjectLink>
                            <span className="small mute mono"> {lock.lockObject.address}</span>
                            {lock.owner === null ? (
                                ', held by no live thread'
                            ) : (
                                <>
                                    , held by thread <ThreadName of={lock.owner} expert={expert} />
                                </>
                            )}
                        </p>
                        <p className="small">
                            {lock.waiters.length === 0 ? (
                                'No thread waits for it.'
                            ) : (
                                <>
                                    {lock.waiters.length === 1 ? 'Thread' : 'Threads'} <ThreadList threads={lock.waiters} expert={expert} />{' '}
                                    {lock.waiters.length === 1 ? 'waits' : 'wait'} for it.
                                </>
                            )}
                        </p>
                    </li>
                ))}
            </ul>
        </>
    );
}

type ExceptionInfo = Of<'exception'>['exception'];

/**
 * The catch clause that caught an exception, which proves it caught: the exception came out of a call inside the
 * clause's try block, and the thread runs the clause's handler, at the source line it runs. The expert view adds the
 * clause's IL ranges and the offsets in them.
 */
export function Caught({ by }: { by: NonNullable<Of<'exception'>['caughtBy']> }) {
    const expert = useExpert();
    return (
        <div className="box caught">
            <h3>Where it was caught</h3>
            <p>
                By the <code>catch</code> for <TypeName type={by.catchType} /> in <MethodName name={by.method} />
                {by.filterOffset != null && (
                    <>
                        , whose <code>when</code> accepted it
                    </>
                )}
                : the exception came out of a call inside its <code>try</code> block, and the thread runs the <code>catch</code> block, <RunsLine at={by} />.
            </p>
            {expert && <ClauseRanges of={by} />}
            {expert && <Sos commands={[`dumpil ${by.methodDesc}`, `ehinfo ${by.methodDesc}`]} where="for the method that caught it" />}
        </div>
    );
}

/** The finally block that a thread runs for an exception, which the runtime does once it has found the catch block that takes it. */
export function RunsFinally({ run }: { run: NonNullable<Of<'exception'>['runsFinally']> }) {
    const expert = useExpert();
    return (
        <div className="box caught">
            <h3>Where it is handled</h3>
            <p>
                A <code>catch</code> block in <MethodName name={run.catchMethod} /> takes the exception. Before that, the thread runs the <code>finally</code>{' '}
                block, or the end of a <code>using</code> statement, in <MethodName name={run.method} />, <RunsLine at={run} />.
            </p>
            {expert && <ClauseRanges of={run} />}
            {expert && <Sos commands={[`dumpil ${run.methodDesc}`, `ehinfo ${run.methodDesc}`]} where="for the method with the finally block" />}
        </div>
    );
}

type Clause = NonNullable<Of<'exception'>['caughtBy']> | NonNullable<Of<'exception'>['runsFinally']>;

function RunsLine({ at }: { at: Clause }) {
    const expert = useExpert();
    return at.source === null ? (
        <>with no source line: {noLine({ module: null, sourceNote: at.sourceNote })}</>
    ) : (
        <>
            at line {String(at.source.line)} of{' '}
            <span className="mono">
                <Breakable text={sourceFile(at.source.file, expert)} />
            </span>
        </>
    );
}

function ClauseRanges({ of }: { of: Clause }) {
    return (
        <p className="small mute">
            The exception passed through <span className="mono">{ilLabel(of.passedAt)}</span>, in the try block from{' '}
            <span className="mono">{ilLabel(of.tryOffset)}</span> up to <span className="mono">{ilLabel(of.tryOffset + of.tryLength)}</span>; the thread runs{' '}
            <span className="mono">{ilLabel(of.runsAt)}</span>, in the handler from <span className="mono">{ilLabel(of.handlerOffset)}</span> up to{' '}
            <span className="mono">{ilLabel(of.handlerOffset + of.handlerLength)}</span>. Both offsets are where the method&apos;s IL-to-native map starts a
            statement, so the call the exception came out of, and the instruction the thread runs, can come a few bytes after them.
        </p>
    );
}

const hasFrames = (exception: ExceptionInfo['innerException']): boolean =>
    exception !== null && (exception.frames.length > 0 || hasFrames(exception.innerException));

function ExceptionChain({ exception }: { exception: ExceptionInfo }) {
    const expert = useExpert();
    const chain: Omit<ExceptionInfo, 'innerException'>[] = [];
    let current: ExceptionInfo['innerException'] | ExceptionInfo = exception;
    while (current !== null && chain.length < 8) {
        chain.push(current);
        current = current.innerException;
    }

    return chain.map((ex, i) => (
        <div key={`${ex.address}-${String(i)}`} className="box">
            <h3>
                {i > 0 && innerLabel(chain[i - 1]?.innerExceptionCount)}
                <ObjectLink address={ex.address}>
                    <TypeName type={ex.type} />
                </ObjectLink>
            </h3>
            <p>{ex.message === null ? <span className="mute">No message.</span> : `“${ex.message}”`}</p>
            {ex.faultingValue != null && <MissingValue value={ex.faultingValue} />}
            <p className="small mute">
                HRESULT {hresult(ex.hResult)}
                {expert && (
                    <>
                        , object <span className="mono">{ex.address}</span>
                    </>
                )}
            </p>
            <ExceptionStack exception={ex} />
        </div>
    ));
}

const innerLabel = (of: number | null | undefined): string => (of == null ? 'Inner exception: ' : `Inner exception, the first of ${count(of)}: `);

/** The stack an exception was thrown through: the part that .NET kept as text, then the frames of the last throw. */
export function ExceptionStack({ exception }: { exception: Omit<ExceptionInfo, 'innerException'> }) {
    const kept = exception.keptStack;
    const frames = <Frames frames={exception.frames} total={exception.frameCount} lowerBound={exception.frameCountIsLowerBound} />;
    if (kept == null) {
        return frames;
    }

    const more = kept.lineCount - kept.lines.length;
    return (
        <>
            <p className="small mute">
                {exception.frameCount === 0 ? 'Its stack' : 'Where it was thrown first'}, as text, which .NET keeps when it throws an exception again:
            </p>
            <pre className="text" tabIndex={0}>
                {[...kept.lines, ...(more > 0 || kept.lineCountIsLowerBound ? [`… ${more > 0 ? `${count(more)} ` : ''}more lines`] : [])].join('\n')}
            </pre>
            {exception.frameCount > 0 && (
                <>
                    <p className="small mute">Then it was thrown again here:</p>
                    {frames}
                </>
            )}
        </>
    );
}

/** A stack, top first, with the program's own frames marked and the runs of other frames, .NET's or native, folded. */
export function Frames({ frames, total, lowerBound }: { frames: readonly Frame[]; total: number; lowerBound: boolean }) {
    const expert = useExpert();
    const [expanded, setExpanded] = useState(expert);
    if (frames.length === 0) {
        return <p className="small mute">The stack has no frames.</p>;
    }

    const runs: { user: boolean; frames: Frame[] }[] = [];
    for (const frame of frames) {
        const user = isUserFrame(frame);
        const last = runs.at(-1);
        if (last?.user === user) {
            last.frames.push(frame);
        } else {
            runs.push({ user, frames: [frame] });
        }
    }

    const hasUser = runs.some((run) => run.user);
    return (
        <>
            <p className="small mute">
                {plural(total, 'frame')}
                {lowerBound && ' or more'}
                {hasUser ? '; your code is marked.' : '; none is your code.'}{' '}
                {runs.some((run) => !run.user) && (
                    <Button className="react-aria-Button link" onPress={() => setExpanded((e) => !e)}>
                        {expanded ? 'Fold the frames outside your code' : 'Show every frame'}
                    </Button>
                )}
            </p>
            <ol className="frames">
                {runs.map((run, i) =>
                    run.user || expanded ? (
                        run.frames.map((frame, j) => (
                            <li key={`${String(i)}-${String(j)}`} className={run.user ? 'user' : undefined}>
                                {frame.kind === 'managed' ? (
                                    <PlaceLink to={codePlace(frame.instructionPointer)} mono>
                                        {frame.name}
                                    </PlaceLink>
                                ) : (
                                    <span className="mono">{frame.name}</span>
                                )}
                                {frame.module !== null && <span className="small mute"> {frame.module}</span>}
                                {expert && <span className="small mute mono"> {frame.instructionPointer}</span>}
                            </li>
                        ))
                    ) : (
                        <li key={String(i)} className="fold small mute">
                            {plural(run.frames.length, 'frame', 'frames')} outside your code
                        </li>
                    ),
                )}
            </ol>
        </>
    );
}
