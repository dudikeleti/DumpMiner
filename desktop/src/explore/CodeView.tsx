import { Fragment, useMemo, useState } from 'react';
import { Button, Form, Input, Label, Tab, TabList, TabPanel, Tabs, TextField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { DecompileReport, ExceptionClause, ILInstruction, ILToNative, MethodRef, MethodReport, NativeInstruction } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { JitView } from './JitView';
import { useAnswer, useExplorer, useKept } from './context';
import { lexCSharp, type CSharpKind } from './csharp';
import { ask } from './explore-session';
import { PlaceLink } from './links';
import { codePlace, isAddress } from './places';
import { Breakable } from '../report/Breakable';

/** How many instructions a listing shows before the user asks for the rest. */
const SHOWN = 1000;

/** A method's C#, IL and native code, or a type's C#, read from the dump. */
export function CodeView({ target }: { target: string | null }) {
    return (
        <div className="explore code-view">
            <section aria-labelledby="code">
                <h2 id="code" tabIndex={-1}>
                    Code
                </h2>
                {target === null ? <CodeStart /> : isAddress(target) ? <MethodCode address={target} /> : <TypeCode type={target} />}
            </section>
        </div>
    );
}

/** How many methods each list offers before the user asks for the rest. */
const OFFERED = 20;

function CodeStart() {
    const explorer = useExplorer();
    const [text, setText] = useState('');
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
            <Form
                className="code-open"
                onSubmit={(event) => {
                    event.preventDefault();
                    const target = text.trim();
                    if (target !== '') {
                        explorer?.go(codePlace(target));
                    }
                }}
            >
                <TextField value={text} onChange={setText}>
                    <Label>Or paste a method's address, or a type's full name for the type's C#</Label>
                    <Input className="react-aria-Input mono" />
                </TextField>
                <Button type="submit">Open</Button>
            </Form>
        </>
    );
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
        <Answered answer={answer} query={query} doing="Reading the method">
            {(report) => <Method report={report} address={address} />}
        </Answered>
    );
}

const COMPILED: Record<NonNullable<MethodReport['compilation']>, string> = {
    jit: 'by the JIT, while the process ran',
    'ahead-of-time': 'ahead of time, before the process ran (ReadyToRun, or NGen on .NET Framework)',
    'not-compiled': 'not compiled: the method had not run, or its code is not in the dump',
};

const SOURCE: Record<string, string> = {
    dump: "the dump's memory",
    'local-file': "the module's file on this machine, the same build",
    'symbol-cache': "the module's file in the symbol cache, the same build",
    'symbol-server': "the module's file from a symbol server, the same build",
};

const sourceOf = (source: string): string => SOURCE[source] ?? source;

/** IL offsets as IL assembly writes them. */
export const ilLabel = (offset: number): string => `IL_${offset.toString(16).padStart(4, '0')}`;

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
    // Until the user picks a tab, the method opens on its C#, or on its IL when there is no C# to read.
    const decompiled = useAnswer(useExplorer()?.session ?? null, ask.decompile(report.method?.methodDesc ?? address));
    const show = chosen ?? (decompiled.status === 'done' && decompiled.result.code === null ? 'il' : 'csharp');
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
    const hot = report.code.find((c) => c.kind === 'hot');
    const cold = report.code.find((c) => c.kind === 'cold');
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            <h3 className="mono code-title">{method.signature}</h3>
            <dl className="facts">
                <dt>Module</dt>
                <dd className="mono">{method.module}</dd>
                <dt>Compiled</dt>
                <dd>{report.compilation === null ? 'unknown' : COMPILED[report.compilation]}</dd>
                {hot !== undefined && (
                    <>
                        <dt>Native code</dt>
                        <dd>
                            {plural(hot.sizeBytes, 'byte')} at <span className="mono">{hot.start}</span>
                            {cold !== undefined && (
                                <>
                                    , and {plural(cold.sizeBytes, 'byte')} of rarely run code at <span className="mono">{cold.start}</span>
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
                                <>
                                    at <span className="mono">{address}</span>
                                    {at === undefined ? '' : `, ${mappingWords(at)}`}
                                </>
                            ) : (
                                <>
                                    in the call
                                    {callee !== null && (
                                        <>
                                            {' '}
                                            to{' '}
                                            <span className="mono">
                                                <Breakable text={shortName(callee)} />
                                            </span>
                                        </>
                                    )}
                                    {ilCall !== undefined ? ` at ${ilLabel(ilCall.offset)} in the IL` : at === undefined ? '' : `, ${mappingWords(at)}`}, at{' '}
                                    <span className="mono">{call.address}</span> in the native code. The stack records <span className="mono">{address}</span>:
                                    not where the thread is, but where it goes on once the call returns.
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
            <Tabs selectedKey={show} onSelectionChange={(key) => setShow(String(key))} className="react-aria-Tabs code-tabs">
                <TabList aria-label="The method's code" className="react-aria-TabList views">
                    <Tab id="csharp">C#</Tab>
                    <Tab id="il">IL</Tab>
                    <Tab id="native">Native code</Tab>
                    <Tab id="jit">JIT</Tab>
                </TabList>
                <TabPanel id="csharp">
                    <CSharp target={method.methodDesc ?? address} method />
                </TabPanel>
                <TabPanel id="il">
                    <IL report={report} here={ilCall?.offset ?? (at?.kind === 'il' ? at.ilOffset : null)} />
                </TabPanel>
                <TabPanel id="native">
                    <Native report={report} here={fromFrame ? where : null} />
                </TabPanel>
                <TabPanel id="jit">
                    <JitView report={report} here={fromFrame ? where : null} />
                </TabPanel>
            </Tabs>
            {expert && (
                <Sos
                    commands={[
                        `ip2md ${address}`,
                        ...['dumpil', 'u', 'dumpmd', 'ehinfo', 'gcinfo'].map((command) => `${command} ${method.methodDesc ?? address}`),
                    ]}
                />
            )}
        </>
    );
}

function mappingWords(mapping: ILToNative): string {
    switch (mapping.kind) {
        case 'il':
            return `in the code for ${ilLabel(mapping.ilOffset ?? 0)}`;
        case 'prolog':
            return 'in the prolog, which sets up the frame';
        case 'epilog':
            return 'in an epilog, which tears the frame down';
        default:
            return 'in code made for no IL instruction, such as a call to a helper';
    }
}

/** A call's target: the method it reaches, which opens its code, or the runtime helper or address. */
function CallTarget({ target }: { target: NonNullable<NativeInstruction['target']> }) {
    if (target.method !== null) {
        return <MethodLink method={target.method} />;
    }

    return <span className="mono">{target.helper ?? target.address}</span>;
}

export function MethodLink({ method }: { method: MethodRef }) {
    if (method.methodDesc === null) {
        return (
            <span className="mono">
                <Breakable text={shortName(method.name)} />
            </span>
        );
    }

    return (
        <PlaceLink to={codePlace(method.methodDesc)} mono>
            <Breakable text={shortName(method.name)} />
        </PlaceLink>
    );
}

const CLAUSE: Record<ExceptionClause['kind'], string> = {
    catch: 'catch',
    filter: 'filter',
    finally: 'finally',
    fault: 'fault',
};

/** Which protected blocks and handlers an IL offset is in, as "try 1, finally 2". */
export function blocksAt(clauses: readonly ExceptionClause[], offset: number): string {
    const parts: string[] = [];
    clauses.forEach((clause, i) => {
        const n = String(i + 1);
        if (offset >= clause.tryOffset && offset < clause.tryOffset + clause.tryLength) {
            parts.push(`try ${n}`);
        }

        if (offset >= clause.handlerOffset && offset < clause.handlerOffset + clause.handlerLength) {
            parts.push(`${CLAUSE[clause.kind]} ${n}`);
        }
    });
    return parts.join(', ');
}

function IL({ report, here }: { report: MethodReport; here: number | null }) {
    const [all, setAll] = useState(false);
    const il = report.il;
    if (il === null) {
        return <p className="mute">{report.ilNote ?? 'The dump does not hold the method’s IL.'}</p>;
    }

    const shown = all ? il.instructions : il.instructions.slice(0, SHOWN);
    return (
        <>
            <p>
                IL is what the C# compiler made of the method; .NET compiles it to native code as the program runs. {plural(il.sizeBytes, 'byte')} of IL, read
                from {sourceOf(il.source)}. At most {plural(il.maxStack, 'value')} on the evaluation stack;
                {il.initLocals ? ' local variables start at zero.' : ' local variables are not cleared first.'}
            </p>
            {report.ilNote !== null && <p className="small mute">{report.ilNote}</p>}
            <h4>Exception handlers</h4>
            {il.exceptionClauses.length > 1 && <p className="small mute">Numbered as the compiler lists them: innermost first.</p>}
            {il.exceptionClauses.length === 0 ? (
                <p className="small mute">None: the method has no try block.</p>
            ) : (
                <>
                    <ol className="clauses">
                        {il.exceptionClauses.map((clause, i) => (
                            <Clause key={i} clause={clause} number={i + 1} il={il} />
                        ))}
                    </ol>
                    {here !== null && locksAt(il, here) !== null && <p className="small">{locksAt(il, here)}</p>}
                </>
            )}
            <h4>Local variables</h4>
            {il.locals.length === 0 ? (
                <p className="small mute">None.</p>
            ) : (
                <>
                    {il.localSignature !== null && <p className="small mute">Their signature&apos;s token is {il.localSignature}.</p>}
                    <ul className="plain locals">
                        {il.locals.map((local) => (
                            <li key={local.index} className="mono">
                                V_{local.index} {local.type}
                                {local.byRef && ' (by reference)'}
                                {local.pinned && ' (pinned)'}
                            </li>
                        ))}
                    </ul>
                </>
            )}
            <h4>Instructions</h4>
            <div className="table-wrap">
                <table className="changes explore-table il">
                    <thead>
                        <tr>
                            <th scope="col">Offset</th>
                            <th scope="col">Instruction</th>
                            <th scope="col">Block</th>
                        </tr>
                    </thead>
                    <tbody>
                        {shown.map((instruction) => (
                            <ILRow key={instruction.offset} instruction={instruction} clauses={il.exceptionClauses} here={instruction.offset === here} />
                        ))}
                    </tbody>
                </table>
            </div>
            {shown.length < il.instructions.length && (
                <Button className="react-aria-Button link" onPress={() => setAll(true)}>
                    Show all {count(il.instructions.length)} instructions
                </Button>
            )}
        </>
    );
}

type MethodIL = NonNullable<MethodReport['il']>;

/** The local variable an instruction stores to, as the listing names it: stloc.2 or stloc.s V_2 store to V_2. */
const storedTo = (i: ILInstruction): string | undefined =>
    /^stloc\.\d$/.test(i.opCode) ? `V_${i.opCode.slice(6)}` : /^stloc(\.s)?$/.test(i.opCode) ? (i.operand ?? undefined) : undefined;

/** The argument an instruction loads, by its number or name in the listing: ldarg.1 loads argument 1. */
const argumentOf = (i: ILInstruction | undefined): string | undefined =>
    i === undefined ? undefined : /^ldarg\.\d$/.test(i.opCode) ? i.opCode.slice(6) : /^ldarg(\.s)?$/.test(i.opCode) ? (i.operand ?? undefined) : undefined;

/**
 * A local variable by its name in the listing, with its type when the method's locals give it, and the argument it
 * copies when the method stores one argument in it and nothing else: V_2 (Banking.Account, a copy of argument 1).
 */
function localName(il: MethodIL, local: string): string {
    const type = il.locals.find((l) => `V_${l.index}` === local)?.type.replace(/^(class|valuetype) /, '');
    const stores = il.instructions.flatMap((i, k) => (storedTo(i) === local ? [k] : []));
    const argument = stores.length === 1 ? argumentOf(il.instructions[(stores[0] ?? 0) - 1]) : undefined;
    const about = [...(type === undefined ? [] : [shortName(type)]), ...(argument === undefined ? [] : [`a copy of argument ${argument}`])];
    return about.length === 0 ? local : `${local} (${about.join(', ')})`;
}

/** The number of the innermost other try block that holds a clause's try block, counted from 1; undefined at the top. */
function outerOf(clauses: readonly ExceptionClause[], clause: ExceptionClause): number | undefined {
    const end = clause.tryOffset + clause.tryLength;
    const holders = clauses
        .map((c, i) => ({ c, number: i + 1 }))
        .filter(({ c }) => c !== clause && c.tryOffset <= clause.tryOffset && end <= c.tryOffset + c.tryLength && c.tryLength > clause.tryLength);
    return holders.sort((a, b) => a.c.tryLength - b.c.tryLength)[0]?.number;
}

function Clause({ clause, number, il }: { clause: ExceptionClause; number: number; il: MethodIL }) {
    const lock = lockOf(il.instructions, clause);
    const outer = outerOf(il.exceptionClauses, clause);
    return (
        <li>
            <b>
                {CLAUSE[clause.kind]} {number}
            </b>
            {clause.catchType !== null && (
                <>
                    {' '}
                    of <span className="mono">{clause.catchType}</span>
                </>
            )}
            : the try block {span(il.instructions, clause.tryOffset, clause.tryLength)}
            {outer !== undefined && `, inside try ${String(outer)}`}; the {clause.kind === 'filter' ? 'catch' : CLAUSE[clause.kind]} block{' '}
            {span(il.instructions, clause.handlerOffset, clause.handlerLength)}
            {clause.filterOffset !== null && <>, filtered from {ilLabel(clause.filterOffset)}</>}.
            {lock !== undefined && ` A lock statement: it releases the lock on ${localName(il, lock.local)}, taken at ${ilLabel(lock.enter)}.`}
        </li>
    );
}

/** A range of IL from its first instruction to its last, as the listing shows them. */
function span(il: readonly ILInstruction[], offset: number, length: number): string {
    const last = il.findLast((i) => i.offset >= offset && i.offset < offset + length)?.offset ?? offset + length - 1;
    return `${ilLabel(offset)} to ${ilLabel(last)}`;
}

/** The local variable an instruction loads, as the listing names it: ldloc.2 or ldloc.s V_2 load V_2. */
const localOf = (i: ILInstruction | undefined): string | undefined =>
    i === undefined
        ? undefined
        : /^ldloc\.\d$/.test(i.opCode)
          ? `V_${i.opCode.slice(6)}`
          : /^ldloc(\.s)?$/.test(i.opCode)
            ? (i.operand ?? undefined)
            : undefined;

/**
 * The lock a finally releases when it is a lock statement's: the local whose object it passes to Monitor.Exit, and the
 * Monitor.Enter that takes it, in the try or just before it. Undefined for any other finally.
 */
export function lockOf(il: readonly ILInstruction[], clause: ExceptionClause): { local: string; enter: number } | undefined {
    if (clause.kind !== 'finally') {
        return undefined;
    }

    const end = clause.handlerOffset + clause.handlerLength;
    const handler = il.filter((i) => i.offset >= clause.handlerOffset && i.offset < end);
    const exit = handler.findIndex((i) => i.opCode === 'call' && (i.operand ?? '').endsWith('.Monitor::Exit(object)'));
    const local = localOf(handler[exit - 1]);
    const enter = il.find(
        (i) =>
            i.offset >= clause.tryOffset - 8 &&
            i.offset < clause.tryOffset + clause.tryLength &&
            i.opCode === 'call' &&
            (i.operand ?? '').includes('.Monitor::Enter('),
    );
    return local === undefined || enter === undefined ? undefined : { local, enter: enter.offset };
}

/** What the locks of a method's lock statements are at an IL offset: the ones it holds there, and the one it is taking. */
function locksAt(il: MethodIL, here: number): string | null {
    const locks = il.exceptionClauses
        .flatMap((c) => (c.tryOffset <= here && here < c.tryOffset + c.tryLength ? [lockOf(il.instructions, c)] : []))
        .filter((l) => l !== undefined);
    const held = locks.filter((l) => l.enter < here).map((l) => `the lock on ${localName(il, l.local)}, taken at ${ilLabel(l.enter)},`);
    const taking = locks.filter((l) => l.enter === here).map((l) => `the lock on ${localName(il, l.local)}`);
    const parts = [...(held.length > 0 ? [`holds ${held.join(' and ')}`] : []), ...(taking.length > 0 ? [`is taking ${taking.join(' and ')}`] : [])];
    return parts.length === 0 ? null : `At the frame, the method ${parts.join(' and ')}`.replace(/,$/, '') + '.';
}

/**
 * The class that colors an IL instruction's operand by what the engine says it is: a quoted string or a number; a branch
 * target, a local and what a token names keep the color of text.
 */
export function ilOperandClass(instruction: ILInstruction): string | null {
    const operand = instruction.operand ?? '';
    return operand.startsWith('"') ? 'code-string' : instruction.token === null && /^-?\d/.test(operand) ? 'code-number' : null;
}

function ILRow({ instruction, clauses, here }: { instruction: ILInstruction; clauses: readonly ExceptionClause[]; here: boolean }) {
    return (
        <tr className={here ? 'here' : undefined}>
            <th scope="row" className="mono">
                <span className="code-punct">{ilLabel(instruction.offset)}</span>
                {here && <span className="tag">The frame</span>}
            </th>
            <td className="mono">
                {instruction.opCode}
                {instruction.operand !== null && (
                    <>
                        {' '}
                        <span className={ilOperandClass(instruction) ?? undefined}>
                            <Breakable text={instruction.operand} />
                        </span>
                    </>
                )}
            </td>
            <td className="small">{blocksAt(clauses, instruction.offset)}</td>
        </tr>
    );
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

function CSharp({ target, method = false }: { target: string; method?: boolean }) {
    const explorer = useExplorer();
    const query = ask.decompile(target);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <Answered answer={answer} query={query} doing="Decompiling">
            {(report) => <Decompiled report={report} method={method} />}
        </Answered>
    );
}

function Decompiled({ report, method }: { report: DecompileReport; method: boolean }) {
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
                    <pre className="code csharp" tabIndex={0}>
                        <CSharpText code={report.code} links={report.links} />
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

/** C#, colored by what each piece is, where the types it uses and the methods it calls open their own code. */
function CSharpText({ code, links }: { code: string; links: readonly CodeLink[] }) {
    const groups = useMemo(() => {
        const joined: { link: CodeLink | null; pieces: Piece[] }[] = [];
        for (const piece of csharpPieces(code, links)) {
            const last = joined.at(-1);
            if (last !== undefined && piece.link !== null && last.link === piece.link) {
                last.pieces.push(piece);
            } else {
                joined.push({ link: piece.link, pieces: [piece] });
            }
        }

        return joined;
    }, [code, links]);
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
function TypeCode({ type }: { type: string }) {
    const bang = type.indexOf('!');
    const name = type.slice(bang + 1);
    if (bang > 0 && isAddress(name)) {
        return <TokenCode target={type} module={type.slice(0, bang)} token={name} />;
    }

    return (
        <>
            <h3 className="mono code-title">{name}</h3>
            {bang > 0 && <p className="small mute">In {type.slice(0, bang)}</p>}
            <CSharp target={type} />
        </>
    );
}

/** A method's C#, by its metadata token in a module, named once the decompiler has found it. */
function TokenCode({ target, module, token }: { target: string; module: string; token: string }) {
    const answer = useAnswer(useExplorer()?.session ?? null, ask.decompile(target));
    const item = answer.status === 'done' ? answer.result.item : null;
    const methodDesc = item?.method?.methodDesc ?? null;
    return (
        <>
            <h3 className="mono code-title">{item?.name ?? token}</h3>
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
            <CSharp target={target} />
        </>
    );
}
