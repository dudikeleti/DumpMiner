import { Fragment, useLayoutEffect, useMemo, useRef, useState, type Ref } from 'react';
import { Button, Tab, TabList, TabPanel, Tabs } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { DecompileReport, ILInstruction, ILToNative, MethodReport, NativeInstruction } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { MemberName } from '../report/names';
import { Answered, Incomplete, NOT_FOUND } from './Answered';
import { ilLabel, SHOWN, sourceOf } from './il';
import { IL, type ILMark } from './ILView';
import { JitView } from './JitView';
import { CodeOpen, OtherCode, UsagesOpen } from './CodeOpen';
import { useAnswer, useExplorer, useKept } from './context';
import { lexCSharp, type CSharpKind } from './csharp';
import { ask, type Answer } from './explore-session';
import { MethodLink, PlaceLink } from './links';
import { codePlace, isAddress } from './places';
import { Breakable } from '../report/Breakable';

/** A method's C#, IL and native code, or a type's C#, read from the dump. `at` marks the C# made from that offset in a method's IL. */
export function CodeView({ target, at = null }: { target: string | null; at?: number | null }) {
    return (
        <div className="explore code-view">
            <section aria-labelledby="code">
                {target !== null && <OtherCode />}
                <h2 id="code" tabIndex={-1}>
                    Code
                </h2>
                {target === null ? <CodeStart /> : isAddress(target) ? <MethodCode address={target} /> : <TypeCode type={target} at={at} />}
            </section>
        </div>
    );
}

/** How many methods each list offers before the user asks for the rest. */
const OFFERED = 20;

function CodeStart() {
    const explorer = useExplorer();
    const opened = explorer?.session?.openedMethods() ?? [];
    return (
        <>
            <p>
                The code that ran, as the dump holds it: a method's C#, its IL with its exception handlers and local variables, the native code the JIT made of
                it, and what the runtime keeps of that code. Pick a method below, or press its name in a thread's stack.
            </p>
            {opened.length > 0 && (
                <>
                    <h3>Methods you opened</h3>
                    <ul className="plain">
                        {opened.slice(0, OFFERED).map((method) => (
                            <li key={method.address}>
                                <PlaceLink to={codePlace(method.address)}>{method.name}</PlaceLink>
                            </li>
                        ))}
                    </ul>
                </>
            )}
            <Running />
            <CodeOpen label="Or paste a method's address, or a type's full name for the type's C#" />
            <h3>The code that sets and uses a value</h3>
            <p>
                When a field is null and should not be: which code sets it, which leaves it without a value, and which uses it without a check. For a method,
                which code uses its result without one. The fields of an object and of a type lead there too.
            </p>
            <UsagesOpen label="A field, a property or a method, as Namespace.Type.Member" />
        </>
    );
}

/** After a method or type the dump does not have, the text that named it, to correct it. */
function Correct({ target, failed }: { target: string; failed: Answer<unknown> }) {
    return failed.status === 'failed' && NOT_FOUND.has(failed.code ?? '') ? (
        <CodeOpen key={target} label="Correct the address or the name, or paste another" initial={target} />
    ) : null;
}

/** The method each distinct stack was running, innermost managed frame first, as the threads report groups them. */
function Running() {
    const explorer = useExplorer();
    const query = ask.threads();
    const answer = useAnswer(explorer?.session ?? null, query);
    const [all, setAll] = useState(false);
    return (
        <Answered answer={answer} query={query} doing="Reading the threads">
            {(report) => {
                const running = report.groups.flatMap((group) => {
                    const frame = group.frames.find((f) => f.kind === 'managed');
                    return frame === undefined ? [] : [{ frame, group }];
                });
                if (running.length === 0) {
                    return <p className="mute">No thread was running managed code.</p>;
                }

                return (
                    <>
                        <h3>What the threads were running</h3>
                        <ul className="plain">
                            {(all ? running : running.slice(0, OFFERED)).map(({ frame, group }) => (
                                <li key={`${group.stackSignature} ${frame.instructionPointer}`}>
                                    <PlaceLink to={codePlace(frame.instructionPointer)}>{frame.name}</PlaceLink>{' '}
                                    <span className="small mute">{group.title}</span>
                                </li>
                            ))}
                        </ul>
                        {!all && running.length > OFFERED && <Button onPress={() => setAll(true)}>Show all {count(running.length)}</Button>}
                    </>
                );
            }}
        </Answered>
    );
}

function MethodCode({ address }: { address: string }) {
    const explorer = useExplorer();
    const query = ask.method(address);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <>
            <Answered answer={answer} query={query} doing="Reading the method">
                {(report) => <Method key={address} report={report} address={address} />}
            </Answered>
            <Correct target={address} failed={answer} />
        </>
    );
}

const COMPILED: Record<NonNullable<MethodReport['compilation']>, string> = {
    jit: 'by the JIT, while the process ran',
    'ahead-of-time': 'ahead of time, before the process ran (ReadyToRun, or NGen on .NET Framework)',
    'not-compiled': 'not compiled: the method had not run, or its code is not in the dump',
};

const toBig = (address: string): bigint => BigInt(address);

/** The part of the native code an address is in: the IL offset it was made for, the prolog, an epilog, or none. */
export function mappingAt(map: readonly ILToNative[], address: string): ILToNative | undefined {
    const at = toBig(address);
    return map.find((m) => toBig(m.start) <= at && at < toBig(m.end));
}

/**
 * The call a frame waits in, when its address is where that call returns to, as it is for every frame but a stack's
 * top one: the instruction before the address is a call that ends there. Undefined otherwise.
 */
export function callBefore(instructions: readonly NativeInstruction[], address: string): NativeInstruction | undefined {
    const at = toBig(address);
    return instructions.find((i) => /^call\b/.test(i.text) && toBig(i.address) + BigInt(i.bytes.replace(/\s/g, '').length / 2) === at);
}

/**
 * The IL call a native call was made from: in the IL that the native code at the call was made for (from its offset
 * to the next one the map names), the one call to the same method, or the only call. Undefined when that is not one.
 */
export function ilCallIn(il: readonly ILInstruction[], map: readonly ILToNative[], from: number, callee: string | null): ILInstruction | undefined {
    const next = Math.min(...map.flatMap((m) => (m.kind === 'il' && m.ilOffset !== null && m.ilOffset > from ? [m.ilOffset] : [])));
    const calls = il.filter((i) => i.offset >= from && i.offset < next && /^(call|callvirt|calli|newobj)$/.test(i.opCode));
    const name = callee?.endsWith('.ctor') === true ? '.ctor' : callee?.slice(callee.lastIndexOf('.') + 1);
    const same = name === undefined ? [] : calls.filter((i) => i.operand?.includes(`::${name}(`) === true || i.operand?.includes(`::${name}<`) === true);
    return same.length === 1 ? same[0] : calls.length === 1 ? calls[0] : undefined;
}

function Method({ report, address }: { report: MethodReport; address: string }) {
    const expert = useExpert();
    const [chosen, setShow] = useKept<string | null>('code.show', null);
    const [mark, setMark] = useState<ILMark | null>(null);
    // Until the user picks a tab, the method opens on its C#, or on its IL when there is no C# to read or a profiler gave
    // it IL of its own, which its C# does not show.
    const decompiled = useAnswer(useExplorer()?.session ?? null, ask.decompile(report.method?.methodDesc ?? address));
    const profilerIL = profilerGave(report);
    const show = chosen ?? (profilerIL || (decompiled.status === 'done' && decompiled.result.code === null) ? 'il' : 'csharp');
    const method = report.method;
    if (method === null) {
        return <Incomplete status={report.status === 'complete' ? 'failed' : report.status} reasonCode={report.reasonCode} />;
    }

    const fromFrame = report.foundBy === 'instruction-pointer';
    const call = fromFrame && report.disassembly !== null ? callBefore(report.disassembly.instructions, address) : undefined;
    // The instruction the frame is in: the call it waits in, or the one at its address.
    const where = call?.address ?? address;
    const at = fromFrame ? mappingAt(report.ilToNative, where) : undefined;
    const callee = call?.target?.method?.name ?? call?.target?.helper ?? null;
    const ilCall =
        call !== undefined && at?.kind === 'il' && report.il !== null
            ? ilCallIn(report.il.instructions, report.ilToNative, at.ilOffset ?? 0, callee)
            : undefined;
    const ilHere = fromFrame ? (ilCall?.offset ?? (at?.kind === 'il' ? at.ilOffset : null)) : null;
    const hot = report.code.find((c) => c.kind === 'hot');
    const cold = report.code.find((c) => c.kind === 'cold');
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            <h3 className="mono code-title">
                <Breakable text={method.signature ?? ''} />
            </h3>
            <dl className="facts">
                <dt>Module</dt>
                <dd className="mono">{method.module}</dd>
                <dt>Compiled</dt>
                <dd>{report.compilation === null ? 'unknown' : COMPILED[report.compilation]}</dd>
                {hot !== undefined && (
                    <>
                        <dt>Native code</dt>
                        <dd>
                            {plural(hot.sizeBytes, 'byte')}
                            {expert && (
                                <>
                                    {' '}
                                    at <span className="mono">{hot.start}</span>
                                </>
                            )}
                            {cold !== undefined && (
                                <>
                                    , and {plural(cold.sizeBytes, 'byte')} of rarely run code
                                    {expert && (
                                        <>
                                            {' '}
                                            at <span className="mono">{cold.start}</span>
                                        </>
                                    )}
                                </>
                            )}
                        </dd>
                    </>
                )}
                {fromFrame && (
                    <>
                        <dt>The frame</dt>
                        <dd>
                            {call === undefined ? (
                                expert ? (
                                    <>
                                        at <span className="mono">{address}</span>
                                        {at === undefined ? '' : `, ${mappingWords(at, true)}`}
                                    </>
                                ) : (
                                    `${at === undefined ? 'in native code the dump maps to no line of the method' : mappingWords(at, false)}.`
                                )
                            ) : (
                                <>
                                    in {callee === null && !expert ? 'a' : 'the'} call
                                    {callee !== null && (
                                        <>
                                            {' '}
                                            to{' '}
                                            {call.target?.method != null ? (
                                                <MethodLink method={call.target.method} />
                                            ) : (
                                                <span className="mono">
                                                    <MemberName name={callee} />
                                                </span>
                                            )}
                                        </>
                                    )}
                                    {expert ? (
                                        <>
                                            {ilCall !== undefined
                                                ? ` at ${ilLabel(ilCall.offset)} in the IL`
                                                : at === undefined
                                                  ? ''
                                                  : `, ${mappingWords(at, true)}`}
                                            , at <span className="mono nowrap">{call.address}</span> in the native code
                                            {ilCall !== undefined && at?.kind === 'il' && at.ilOffset !== ilCall.offset
                                                ? ` for ${ilLabel(at.ilOffset ?? 0)}`
                                                : ''}
                                            . The stack records <span className="mono nowrap">{`${address}:`}</span> not where the thread is, but where it goes
                                            on once the call returns.
                                        </>
                                    ) : (
                                        '.'
                                    )}
                                </>
                            )}
                        </dd>
                    </>
                )}
                {expert && (
                    <>
                        <dt>Method descriptor</dt>
                        <dd className="mono">{method.methodDesc}</dd>
                        <dt>Metadata token</dt>
                        <dd className="mono">{method.metadataToken}</dd>
                    </>
                )}
            </dl>
            {report.codeNote !== null && <p className="small banner">{report.codeNote}</p>}
            {profilerIL && (
                <p className="small banner">
                    A profiler gave this method IL of its own while the program ran. The C# is the method as it was built, not what the runtime compiles: the IL
                    tab shows that.
                </p>
            )}
            <Tabs selectedKey={show} onSelectionChange={(key) => setShow(String(key))} className="react-aria-Tabs code-tabs">
                <TabList aria-label="The method's code" className="react-aria-TabList views">
                    <Tab id="csharp">C#</Tab>
                    <Tab id="il">IL</Tab>
                    <Tab id="native">Native code</Tab>
                    <Tab id="jit">JIT</Tab>
                </TabList>
                <TabPanel id="csharp">
                    <CSharp
                        target={method.methodDesc ?? address}
                        method
                        frame={
                            fromFrame
                                ? {
                                      method: method.metadataToken,
                                      il: ilHere,
                                      inCall: call !== undefined,
                                      noIL:
                                          report.ilToNative.length === 0
                                              ? 'the dump keeps no map from the method’s native code to its IL'
                                              : `the frame is ${at === undefined ? 'outside the code the map covers' : mappingWords(at, expert)}`,
                                  }
                                : null
                        }
                    />
                </TabPanel>
                <TabPanel id="il">
                    <IL report={report} here={ilHere} mark={mark} onMark={setMark} />
                </TabPanel>
                <TabPanel id="native">
                    <Native report={report} here={fromFrame ? where : null} />
                </TabPanel>
                <TabPanel id="jit">
                    <JitView
                        report={report}
                        here={fromFrame ? where : null}
                        recorded={fromFrame ? address : null}
                        onILClause={(clause) => {
                            const offset = report.il?.exceptionClauses[clause]?.tryOffset;
                            if (offset !== undefined) {
                                setMark({ clause, at: offset });
                                setShow('il');
                            }
                        }}
                    />
                </TabPanel>
            </Tabs>
            {expert && (
                <Sos {...methodSos(method.methodDesc ?? address, fromFrame ? where : null, hot !== undefined, fromFrame && report.disassembly === null)} />
            )}
        </>
    );
}

/**
 * The SOS commands that show a method, each given what it reads: ip2md an address in the method's native code, the
 * others its MethodDesc. ip2md is given the call a frame waits in where that is known, as a return address is in the
 * code for the line after the call. A method with no native code has no EH or GC information and nothing to
 * disassemble, and u runs in WinDbg and cdb only.
 */
/** Whether the runtime compiles IL a profiler gave the method, rather than the IL its module defines, which its C# shows. */
export function profilerGave(report: MethodReport): boolean {
    return report.il?.origin === 'profiler' || (report.il?.origin === 'rejit' && report.moduleIL !== null);
}

export function methodSos(
    methodDesc: string,
    instructionPointer: string | null,
    compiled: boolean,
    mayReturnTo = false,
): { commands: string[]; note?: string } {
    const commands = [
        ...(instructionPointer === null ? [] : [`ip2md ${instructionPointer}`]),
        `dumpmd ${methodDesc}`,
        `dumpil ${methodDesc}`,
        ...(compiled ? [`ehinfo ${methodDesc}`, `gcinfo ${methodDesc}`, `u ${methodDesc}`] : []),
    ];
    const notes = [
        ...(mayReturnTo && instructionPointer !== null
            ? ['If the frame waits in a call, its address is where the call returns to, and ip2md can give the source line after the call.']
            : []),
        ...(compiled ? ['u runs in WinDbg and cdb, not in dotnet-dump.'] : []),
    ];
    return notes.length === 0 ? { commands } : { commands, note: notes.join(' ') };
}

/** Where in a method's code a frame is; outside the expert view, without IL offsets or the names of the code's parts. */
function mappingWords(mapping: ILToNative, expert: boolean): string {
    switch (mapping.kind) {
        case 'il':
            return expert ? `in the code for ${ilLabel(mapping.ilOffset ?? 0)}` : 'at the place marked in its code below';
        case 'prolog':
            return expert ? 'in the prolog, which sets up the frame' : 'at the method’s start, before its first line runs';
        case 'epilog':
            return expert ? 'in an epilog, which tears the frame down' : 'at the method’s end, as it returns';
        default:
            return expert
                ? 'in code made for no IL instruction, such as a call to a helper'
                : 'in code made for no line of the method, such as a call into the runtime';
    }
}

/** A call's target: the method it reaches, which opens its code, or the runtime helper or address. */
function CallTarget({ target }: { target: NonNullable<NativeInstruction['target']> }) {
    if (target.method !== null) {
        return <MethodLink method={target.method} />;
    }

    return <span className="mono">{target.helper ?? target.address}</span>;
}

function Native({ report, here }: { report: MethodReport; here: string | null }) {
    const expert = useExpert();
    const [all, setAll] = useState(false);
    const code = report.disassembly;
    if (code === null) {
        return <p className="mute">{report.disassemblyNote ?? 'The dump does not hold the method’s native code.'}</p>;
    }

    const shown = withParts(all ? code.instructions : code.instructions.slice(0, SHOWN), report.ilToNative);
    return (
        <>
            <p>
                Native code is what the processor ran: .NET compiled it from the IL while the process ran.{' '}
                {plural(code.instructions.length, `${code.architecture} instruction`)}, read from {sourceOf(code.source)}.
                {report.ilToNative.length > 0 && ' Each part is marked with the IL it was made for.'} A call names the method it reaches.
            </p>
            {report.ilToNativeNote !== null && <p className="small mute">{report.ilToNativeNote}</p>}
            {report.disassemblyNote !== null && <p className="small mute">{report.disassemblyNote}</p>}
            <div className="table-wrap">
                <table className="changes explore-table native">
                    <thead>
                        <tr>
                            <th scope="col">Address</th>
                            {expert && <th scope="col">Bytes</th>}
                            <th scope="col">Instruction</th>
                            <th scope="col">Calls</th>
                        </tr>
                    </thead>
                    <tbody>
                        {shown.flatMap(({ instruction, part }) => [
                            ...(part === undefined
                                ? []
                                : [
                                      <tr key={`part-${instruction.address}`} className="part">
                                          <th scope="rowgroup" colSpan={expert ? 4 : 3} className="small">
                                              {partName(part)}
                                          </th>
                                      </tr>,
                                  ]),
                            <NativeRow key={instruction.address} instruction={instruction} expert={expert} here={here} />,
                        ])}
                    </tbody>
                </table>
            </div>
            {shown.length < code.instructions.length && (
                <Button className="react-aria-Button link" onPress={() => setAll(true)}>
                    Show all {count(code.instructions.length)} instructions
                </Button>
            )}
        </>
    );
}

/** Each instruction, with the part of the native code it starts: the IL it was made for, the prolog, an epilog. */
export function withParts(instructions: readonly NativeInstruction[], map: readonly ILToNative[]) {
    return instructions.map((instruction, i) => {
        const mapping = mappingAt(map, instruction.address);
        const before = i === 0 ? undefined : mappingAt(map, instructions[i - 1]?.address ?? instruction.address);
        return { instruction, part: mapping !== undefined && mapping !== before ? mapping : undefined };
    });
}

function NativeRow({ instruction, expert, here }: { instruction: NativeInstruction; expert: boolean; here: string | null }) {
    const at = here !== null && toBig(instruction.address) === toBig(here);
    return (
        <tr className={at ? 'here' : undefined}>
            <th scope="row" className="mono">
                <span className="code-punct">{instruction.address}</span>
                {at && <span className="tag">The frame</span>}
            </th>
            {expert && <td className="mono small code-punct">{instruction.bytes}</td>}
            <td className="mono">
                <Breakable text={instruction.text} />
            </td>
            <td>{instruction.target !== null && <CallTarget target={instruction.target} />}</td>
        </tr>
    );
}

function partName(mapping: ILToNative): string {
    switch (mapping.kind) {
        case 'il':
            return ilLabel(mapping.ilOffset ?? 0);
        case 'prolog':
            return 'Prolog: sets up the frame';
        case 'epilog':
            return 'Epilog: tears the frame down';
        default:
            return 'For no IL instruction';
    }
}

/** The frame a method's code is read for, or a place in the code that a list leads to. */
export interface FrameAt {
    /** Whether it is a place of a list and no frame. */
    place?: true;
    /** The method's metadata token. */
    method: string | null;
    /** The IL offset of the place, or of the frame: the call it waits in, or the instruction it is at; null when its native code maps to none. */
    il: number | null;
    /** Whether the frame waits in a call. */
    inCall: boolean;
    /** Why the frame has no IL offset, in words that follow "No line is marked:". */
    noIL: string;
}

function CSharp({ target, method = false, frame = null }: { target: string; method?: boolean; frame?: FrameAt | null }) {
    const explorer = useExplorer();
    const query = ask.decompile(target);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <>
            <Answered answer={answer} query={query} doing="Decompiling">
                {(report) => <Decompiled report={report} method={method} frame={frame} />}
            </Answered>
            {!method && <Correct target={target} failed={answer} />}
        </>
    );
}

type SequencePoint = DecompileReport['sequencePoints'][number];

/**
 * The range of a method's IL that holds the offset, or, where the offset is in IL the compiler added that no line holds,
 * the nearest range before it; undefined when no range of that method starts at or before it.
 */
export function pointAt(points: readonly SequencePoint[], method: string, il: number): SequencePoint | undefined {
    const own = points.filter((p) => p.method === method && p.ilOffset <= il);
    return (
        own.find((p) => il < p.endIlOffset) ??
        own.reduce<SequencePoint | undefined>((best, p) => (best === undefined || p.ilOffset > best.ilOffset ? p : best), undefined)
    );
}

/** Where lines line to endLine, counted from 1, start and end in code, the end after the last one's line break. */
export function linesSpan(code: string, line: number, endLine: number): { start: number; end: number } | null {
    let start = 0;
    for (let n = 1; n < line; n++) {
        const next = code.indexOf('\n', start);
        if (next < 0) {
            return null;
        }

        start = next + 1;
    }

    let end = start;
    for (let n = line; n <= endLine; n++) {
        const next = code.indexOf('\n', end);
        end = next < 0 ? code.length : next + 1;
    }

    return { start, end };
}

/** What the marked lines of a frame's method are, and in the expert view the IL they were made from. */
export function markedWords(point: SequencePoint, frame: FrameAt, expert: boolean): string {
    const many = point.endLine > point.line;
    const what =
        frame.place === true
            ? `${many ? 'are' : 'is'} the place you opened`
            : frame.inCall
              ? `make${many ? '' : 's'} the call the frame waits in`
              : `${many ? 'are' : 'is'} where the frame is`;
    const from =
        expert && frame.il !== null
            ? `: the decompiler made ${many ? 'them' : 'it'} from ${ilLabel(point.ilOffset)} to the instruction before ${ilLabel(point.endIlOffset)}, and the ${frame.place === true ? 'place' : frame.inCall ? 'call' : 'frame'} is at ${ilLabel(frame.il)}`
            : '';
    return `The marked line${many ? 's' : ''} ${what}${from}.`;
}

function Decompiled({ report, method, frame }: { report: DecompileReport; method: boolean; frame: FrameAt | null }) {
    const expert = useExpert();
    const listing = useRef<HTMLPreElement>(null);
    const marked = useRef<HTMLElement>(null);
    const point = frame?.method != null && frame.il !== null ? pointAt(report.sequencePoints, frame.method, frame.il) : undefined;
    const span = useMemo(() => (point !== undefined && report.code !== null ? linesSpan(report.code, point.line, point.endLine) : null), [point, report.code]);
    // The listing scrolls to the marked lines by itself; the page stays where it is.
    useLayoutEffect(() => {
        const pre = listing.current;
        const mark = marked.current;
        if (pre !== null && mark !== null) {
            pre.scrollTop += mark.getBoundingClientRect().top - pre.getBoundingClientRect().top - pre.clientHeight / 3;
        }
    }, [span?.start]);
    // With no code, the engine's notes say why more exactly than the reason's general text, so they take its place.
    const why = report.code === null ? report.notes : [];
    // A module made at run time has no file to put anywhere.
    const fileHelps = report.reasonCode === 'image-not-found' && !why.some((note) => note.includes('Reflection.Emit'));
    return (
        <>
            {why.length === 0 ? (
                <Incomplete status={report.status} reasonCode={report.reasonCode} />
            ) : (
                <div className="banner">
                    <p>
                        <b>No C# on this machine.</b>
                        {method && ' The IL and Native code tabs show the method as the dump holds it.'}
                    </p>
                    <p className="small">{why.join(' ')}</p>
                    {fileHelps && report.item !== null && <FileAdvice module={report.item.module} />}
                </div>
            )}
            {report.code !== null && (
                <>
                    <p className="small mute">
                        Made by {report.decompiler.name} {report.decompiler.version}
                        {report.source !== null && <> from {sourceOf(report.source)}</>}. Decompiled code reads like the source but is not it: names of local
                        variables and the shape of loops can differ. The IL is what ran.
                    </p>
                    {frame !== null &&
                        (span === null || point === undefined ? (
                            <p className="small mute">
                                No line is marked:{' '}
                                {frame.il === null
                                    ? frame.noIL
                                    : `the decompiler placed none of the IL before the ${frame.place === true ? 'place' : 'frame'}’s`}
                                .
                            </p>
                        ) : (
                            <p className="small">{markedWords(point, frame, expert)}</p>
                        ))}
                    <pre ref={listing} className="code csharp" tabIndex={0}>
                        <CSharpText code={report.code} links={report.links} marked={span} markRef={marked} />
                    </pre>
                </>
            )}
            {report.code !== null && report.notes.length > 0 && (
                <ul className="small mute">
                    {report.notes.map((note) => (
                        <li key={note}>{note}</li>
                    ))}
                </ul>
            )}
            {report.code !== null && report.readOnThisMachine.length > 0 && <ReadOnThisMachine assemblies={report.readOnThisMachine} />}
        </>
    );
}

type LocalAssembly = DecompileReport['readOnThisMachine'][number];

const REFERRERS_SHOWN = 3;

/** The assemblies the decompiler read on this machine: where each came from, why the module needs it, and what it forwards. */
function ReadOnThisMachine({ assemblies }: { assemblies: readonly LocalAssembly[] }) {
    const ordered = [...assemblies].sort((a, b) => Number(b.direct) - Number(a.direct) || a.name.localeCompare(b.name));
    return (
        <details className="read-here">
            <summary>
                {assemblies.length === 1 ? 'The assembly' : `The ${count(assemblies.length)} assemblies`} read on this machine: where each came from and why the
                module needs it
            </summary>
            {/* A narrow window scrolls the table rather than the page: paths and versions do not break. */}
            <div className="table-wrap" role="region" aria-label="The assemblies read on this machine" tabIndex={0}>
                <table className="changes explore-table read-here">
                    <thead>
                        <tr>
                            <th scope="col">Assembly</th>
                            <th scope="col">Version</th>
                            <th scope="col">Why the module needs it</th>
                            <th scope="col">Types it forwards</th>
                            <th scope="col">Read from</th>
                        </tr>
                    </thead>
                    <tbody>
                        {ordered.map((assembly) => (
                            <tr key={assembly.name}>
                                <th scope="row" className="mono">
                                    <Breakable text={assembly.name} />
                                </th>
                                <td>
                                    <span className="mono nowrap">{assembly.version ?? 'unknown'}</span>
                                    {assembly.requestedVersion !== null && assembly.version !== null && assembly.requestedVersion !== assembly.version && (
                                        <span className="small mute"> {requested(assembly.requestedVersion, assembly.version)}</span>
                                    )}
                                </td>
                                <td>
                                    <Breakable text={why(assembly)} />
                                </td>
                                <td>
                                    <Forwards assembly={assembly} />
                                </td>
                                <td>
                                    <span className="mono small">
                                        <Breakable text={assembly.path} />
                                    </span>
                                    <span className="small mute">
                                        {' '}
                                        {assembly.folder === 'runtime'
                                            ? "(the runtime's folder, the same build as the dump's runtime)"
                                            : "(the folder of the module's file)"}
                                    </span>
                                </td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
        </details>
    );
}

/** The version a reference asks for, next to the version read: the runtime takes a later version for an earlier one. */
function requested(asked: string, read: string): string {
    const order = compareVersions(read, asked);
    return order > 0
        ? `(the reference asks for ${asked}; the runtime takes this later version for it)`
        : `(the reference asks for ${asked}, which is later than this file)`;
}

function compareVersions(a: string, b: string): number {
    const [x, y] = [a.split('.').map(Number), b.split('.').map(Number)];
    for (let i = 0; i < Math.max(x.length, y.length); i++) {
        const d = (x[i] ?? 0) - (y[i] ?? 0);
        if (d !== 0) {
            return d;
        }
    }

    return 0;
}

function why(assembly: LocalAssembly): string {
    const others = assembly.referencedBy;
    if (assembly.direct) {
        return 'The module references it.';
    }

    if (others.length === 0) {
        return 'The decompiler followed a reference to it from another assembly it read.';
    }

    const shown = others.slice(0, REFERRERS_SHOWN).join(', ');
    return others.length > REFERRERS_SHOWN ? `Referenced by ${shown} and ${plural(others.length - REFERRERS_SHOWN, 'other')}.` : `Referenced by ${shown}.`;
}

function Forwards({ assembly }: { assembly: LocalAssembly }) {
    if (assembly.forwardedTypes === 0) {
        return <span className="mute">None</span>;
    }

    const to = assembly.forwardsTo.join(', ');
    return (
        <>
            {plural(assembly.forwardedTypes, 'type')}, to{' '}
            <span className="mono">
                <Breakable text={to} />
            </span>
            {assembly.forwardedTypesUsed.length > 0 && (
                <details>
                    <summary>{count(assembly.forwardedTypesUsed.length)} of them the module names</summary>
                    <ul className="small">
                        {assembly.forwardedTypesUsed.map((type) => (
                            <li key={type.type}>
                                <span className="mono">
                                    <Breakable text={type.type} />
                                </span>{' '}
                                lives in{' '}
                                <span className="mono">
                                    <Breakable text={type.to} />
                                </span>
                            </li>
                        ))}
                    </ul>
                </details>
            )}
        </>
    );
}

/** The class that colors a piece of C#; null for a piece that keeps the color of text. */
export function codeClass(kind: CSharpKind): string | null {
    switch (kind) {
        case 'string':
            return 'code-string';
        case 'number':
            return 'code-number';
        case 'definition':
            return 'code-def';
        case 'punctuation':
            return 'code-punct';
        case 'comment':
        case 'preprocessor':
            return 'code-comment';
        case 'keyword':
        case 'identifier':
        case 'operator':
        case 'space':
            return null;
        default:
            return kind satisfies never;
    }
}

type CodeLink = DecompileReport['links'][number];

/** A piece of C# in one color, inside one link or none. */
interface Piece {
    className: string | null;
    text: string;
    link: CodeLink | null;
}

/**
 * C# cut into pieces by color and by the names that open their own code, with the pieces of one color in one link joined.
 * A link that does not fit the code is left out, so the code shows as it is whatever the links say.
 */
export function csharpPieces(code: string, links: readonly CodeLink[]): Piece[] {
    const fitting: CodeLink[] = [];
    let free = 0;
    for (const link of [...links].sort((a, b) => a.start - b.start)) {
        if (link.length > 0 && link.start >= free && link.start + link.length <= code.length) {
            fitting.push(link);
            free = link.start + link.length;
        }
    }

    const pieces: Piece[] = [];
    let at = 0;
    let next = 0;
    for (const token of lexCSharp(code)) {
        const className = codeClass(token.kind);
        let text = token.text;
        while (text !== '') {
            let upcoming = fitting[next];
            while (upcoming !== undefined && upcoming.start + upcoming.length <= at) {
                next += 1;
                upcoming = fitting[next];
            }

            const link = upcoming !== undefined && upcoming.start <= at ? upcoming : null;
            const end = link === null ? (upcoming?.start ?? code.length) : link.start + link.length;
            const size = Math.min(text.length, end - at);
            const last = pieces.at(-1);
            if (last?.className === className && last.link === link) {
                last.text += text.slice(0, size);
            } else {
                pieces.push({ className, text: text.slice(0, size), link });
            }

            text = text.slice(size);
            at += size;
        }
    }

    return pieces;
}

/** Cuts the pieces of some code at an offset in it: the pieces before it, and those from it on. */
export function cutPieces(pieces: readonly Piece[], offset: number): [Piece[], Piece[]] {
    const before: Piece[] = [];
    const after: Piece[] = [];
    let at = 0;
    for (const piece of pieces) {
        const end = at + piece.text.length;
        if (end <= offset) {
            before.push(piece);
        } else if (at >= offset) {
            after.push(piece);
        } else {
            before.push({ ...piece, text: piece.text.slice(0, offset - at) });
            after.push({ ...piece, text: piece.text.slice(offset - at) });
        }

        at = end;
    }

    return [before, after];
}

/**
 * C#, colored by what each piece is, where the types it uses and the methods it calls open their own code, with the
 * lines from marked.start to marked.end marked as the frame's.
 */
function CSharpText({
    code,
    links,
    marked = null,
    markRef,
}: {
    code: string;
    links: readonly CodeLink[];
    marked?: { start: number; end: number } | null;
    markRef?: Ref<HTMLElement>;
}) {
    const parts = useMemo(() => {
        const pieces = csharpPieces(code, links);
        if (marked === null) {
            return { before: pieces, inside: [], after: [] };
        }

        const [before, rest] = cutPieces(pieces, marked.start);
        const [inside, after] = cutPieces(rest, marked.end - marked.start);
        return { before, inside, after };
    }, [code, links, marked]);
    return (
        <>
            <CSharpPieces pieces={parts.before} />
            {parts.inside.length > 0 && (
                <mark ref={markRef} className="code-here">
                    <CSharpPieces pieces={parts.inside} />
                </mark>
            )}
            <CSharpPieces pieces={parts.after} />
        </>
    );
}

function CSharpPieces({ pieces }: { pieces: readonly Piece[] }) {
    const groups = useMemo(() => {
        const joined: { link: CodeLink | null; pieces: Piece[] }[] = [];
        for (const piece of pieces) {
            const last = joined.at(-1);
            if (last !== undefined && piece.link !== null && last.link === piece.link) {
                last.pieces.push(piece);
            } else {
                joined.push({ link: piece.link, pieces: [piece] });
            }
        }

        return joined;
    }, [pieces]);
    return groups.map((group, i) => {
        const colored = group.pieces.map((piece, j) =>
            piece.className === null ? (
                piece.text
            ) : (
                <span key={j} className={piece.className}>
                    {piece.text}
                </span>
            ),
        );
        return group.link === null ? (
            <Fragment key={i}>{colored}</Fragment>
        ) : (
            <PlaceLink key={i} to={codePlace(group.link.target)}>
                {colored}
            </PlaceLink>
        );
    });
}

/** Where to put a module's file for its C#: the path the dump says it was loaded from, once the modules are read. */
function FileAdvice({ module }: { module: string }) {
    const answer = useAnswer(useExplorer()?.session ?? null, ask.modules());
    const path = answer.status === 'done' ? answer.result.modules.find((m) => m.name === module)?.path : undefined;
    return (
        <p className="small">
            To see the C#, put the same build of <span className="mono">{module}</span>
            {path == null ? (
                ' where the dump says it was loaded from'
            ) : (
                <>
                    {' '}
                    at <span className="mono">{path}</span>
                </>
            )}
            , or in DumpMiner&apos;s symbol cache, and open the dump again.
        </p>
    );
}

/** A type's C#, by its full name, after the file or assembly name of the module that defines it and a ! when the target gives one. */
function TypeCode({ type, at }: { type: string; at: number | null }) {
    const bang = type.indexOf('!');
    const name = type.slice(bang + 1);
    if (bang > 0 && isAddress(name)) {
        return <TokenCode target={type} module={type.slice(0, bang)} token={name} at={at} />;
    }

    return (
        <>
            <h3 className="mono code-title">
                <Breakable text={name} />
            </h3>
            {bang > 0 && <p className="small mute">In {type.slice(0, bang)}</p>}
            <CSharp target={type} />
        </>
    );
}

/** A method's C#, by its metadata token in a module, named once the decompiler has found it. */
function TokenCode({ target, module, token, at }: { target: string; module: string; token: string; at: number | null }) {
    const answer = useAnswer(useExplorer()?.session ?? null, ask.decompile(target));
    const item = answer.status === 'done' ? answer.result.item : null;
    const methodDesc = item?.method?.methodDesc ?? null;
    return (
        <>
            <h3 className="mono code-title">
                <Breakable text={item?.name ?? token} />
            </h3>
            <p className="small mute">
                In {module}, by its metadata token <span className="mono">{token}</span>.
                {methodDesc !== null ? (
                    <>
                        {' '}
                        Its IL and native code: <PlaceLink to={codePlace(methodDesc)}>the method at {methodDesc}</PlaceLink>.
                    </>
                ) : (
                    item?.kind === 'method' && ' The runtime in the dump lists no method for it, so there is its C# only, without IL or native code.'
                )}
            </p>
            <CSharp target={target} frame={at === null ? null : { place: true, method: token.toLowerCase(), il: at, inCall: false, noIL: '' }} />
        </>
    );
}
