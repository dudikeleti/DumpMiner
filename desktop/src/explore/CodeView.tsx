import { useState } from 'react';
import { Button, Form, Input, Label, Tab, TabList, TabPanel, Tabs, TextField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { DecompileReport, ExceptionClause, ILInstruction, ILToNative, MethodRef, MethodReport, NativeInstruction } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { PlaceLink } from './links';
import { codePlace, isAddress } from './places';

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

function CodeStart() {
    const explorer = useExplorer();
    const [text, setText] = useState('');
    return (
        <>
            <p>
                The code that ran, as the dump holds it: a method's C#, its IL with its exception handlers and local variables, and the native code the JIT made
                of it. To read a method, press its name in a thread's stack, or give its address here. A type's full name gives the type's C#.
            </p>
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
                    <Label>A method's address, or a type's full name</Label>
                    <Input className="react-aria-Input mono" placeholder="0x7f3a80586868 or Shop.Pricing.PriceWidget" />
                </TextField>
                <Button type="submit">Open</Button>
            </Form>
        </>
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

function Method({ report, address }: { report: MethodReport; address: string }) {
    const expert = useExpert();
    const [show, setShow] = useKept<string>('code.show', 'csharp');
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
                                </>
                            ) : (
                                <>
                                    in the call at <span className="mono">{call.address}</span>
                                    {callee !== null && (
                                        <>
                                            {' '}
                                            to <span className="mono">{shortName(callee)}</span>
                                        </>
                                    )}
                                    , which returns to <span className="mono">{address}</span>
                                </>
                            )}
                            {at === undefined ? '' : `, ${mappingWords(at)}`}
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
                </TabList>
                <TabPanel id="csharp">
                    <CSharp target={method.methodDesc ?? address} />
                </TabPanel>
                <TabPanel id="il">
                    <IL report={report} here={at?.kind === 'il' ? at.ilOffset : null} />
                </TabPanel>
                <TabPanel id="native">
                    <Native report={report} here={fromFrame ? where : null} />
                </TabPanel>
            </Tabs>
            {expert && <Sos commands={[`ip2md ${address}`, `dumpil ${method.methodDesc ?? address}`, `u ${method.methodDesc ?? address}`]} />}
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
        return <span className="mono">{shortName(method.name)}</span>;
    }

    return (
        <PlaceLink to={codePlace(method.methodDesc)} mono>
            {shortName(method.name)}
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
                {plural(il.sizeBytes, 'byte')} of IL, read from {sourceOf(il.source)}. At most {plural(il.maxStack, 'value')} on the evaluation stack;
                {il.initLocals ? ' local variables start at zero.' : ' local variables are not cleared first.'}
            </p>
            {report.ilNote !== null && <p className="small mute">{report.ilNote}</p>}
            <h4>Exception handlers</h4>
            {il.exceptionClauses.length === 0 ? (
                <p className="small mute">None: the method has no try block.</p>
            ) : (
                <ol className="clauses">
                    {il.exceptionClauses.map((clause, i) => (
                        <li key={i}>
                            <b>
                                {CLAUSE[clause.kind]} {i + 1}
                            </b>
                            {clause.catchType !== null && (
                                <>
                                    {' '}
                                    of <span className="mono">{clause.catchType}</span>
                                </>
                            )}
                            : protects {range(clause.tryOffset, clause.tryLength)}, handled at {range(clause.handlerOffset, clause.handlerLength)}
                            {clause.filterOffset !== null && <>, filtered from {ilLabel(clause.filterOffset)}</>}.
                        </li>
                    ))}
                </ol>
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

const range = (offset: number, length: number): string => `${ilLabel(offset)} to ${ilLabel(offset + length - 1)}`;

function ILRow({ instruction, clauses, here }: { instruction: ILInstruction; clauses: readonly ExceptionClause[]; here: boolean }) {
    return (
        <tr className={here ? 'here' : undefined}>
            <th scope="row" className="mono">
                {ilLabel(instruction.offset)}
                {here && <span className="tag">The frame</span>}
            </th>
            <td className="mono">
                {instruction.opCode}
                {instruction.operand !== null && ` ${instruction.operand}`}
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
                {instruction.address}
                {at && <span className="tag">The frame</span>}
            </th>
            {expert && <td className="mono small">{instruction.bytes}</td>}
            <td className="mono">{instruction.text}</td>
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

function CSharp({ target }: { target: string }) {
    const explorer = useExplorer();
    const query = ask.decompile(target);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <Answered answer={answer} query={query} doing="Decompiling">
            {(report) => <Decompiled report={report} />}
        </Answered>
    );
}

function Decompiled({ report }: { report: DecompileReport }) {
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.code !== null && (
                <>
                    <p className="small mute">
                        Made by {report.decompiler.name} {report.decompiler.version}
                        {report.source !== null && <> from {sourceOf(report.source)}</>}. Decompiled code reads like the source but is not it: names of local
                        variables and the shape of loops can differ. The IL is what ran.
                    </p>
                    <pre className="code csharp" tabIndex={0}>
                        {report.code}
                    </pre>
                </>
            )}
            {report.notes.length > 0 && (
                <ul className="small mute">
                    {report.notes.map((note) => (
                        <li key={note}>{note}</li>
                    ))}
                </ul>
            )}
        </>
    );
}

/** A type's C#, by its full name, after the file name of the module that defines it and a ! when the target gives one. */
function TypeCode({ type }: { type: string }) {
    const bang = type.indexOf('!');
    return (
        <>
            <h3 className="mono code-title">{type.slice(bang + 1)}</h3>
            {bang > 0 && <p className="small mute">In {type.slice(0, bang)}</p>}
            <CSharp target={type} />
        </>
    );
}
