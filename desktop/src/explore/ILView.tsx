import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ExceptionClause, ILInstruction, ILProblem, MethodReport } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { count, plural, type Names } from '../report/format';
import { useNames } from '../report/names';
import { clauseFields, headerFields, headerFlags, ilBlocks, ilLabel, ilLines, inClause, SHOWN, sourceOf, storedHex, type ILLine } from './il';
import { EFFECT, ILCheckSection, meets } from './ILCheckView';
import { PlaceLink } from './links';
import { tokenPlace } from './places';
import { LocalsSignature, spaced } from './TokenView';

type MethodIL = NonNullable<MethodReport['il']>;

/** The clause the user marked, by its index, and the IL offset the listing scrolls to. */
export interface ILMark {
    readonly clause: number;
    readonly at: number;
}

const CLAUSE: Record<ExceptionClause['kind'], string> = {
    catch: 'catch',
    filter: 'filter',
    finally: 'finally',
    fault: 'fault',
};

/** Whose IL the runtime compiles, in a sentence, and what the IL is. */
function originText(il: MethodIL, moduleIL: boolean): string {
    switch (il.origin) {
        case 'profiler':
            return 'A profiler gave the method this IL while the program ran, in place of the IL its module defines: the runtime compiles this IL.';
        case 'rejit':
            // Without the module's IL beside it, the IL's own note says whose IL this is.
            return moduleIL
                ? `A profiler had the runtime compile the method again from this IL (ReJIT version ${String(il.rejitId)}), in place of the IL its module defines.`
                : `A profiler had the runtime compile the method again (ReJIT version ${String(il.rejitId)}).`;
        default:
            return 'IL is what the C# compiler made of the method; .NET compiles it to native code as the program runs.';
    }
}

/**
 * A method's IL: its exception handlers, local variables and instructions, the protected blocks drawn in the listing as
 * IL assembly writes them, and the check of the IL as the runtime makes it, its problems marked in the listing. When a
 * profiler gave the method its IL, the IL its module defines can be shown instead. In Expert view, the method body's
 * header and exception clauses as the module stores them, and each instruction's bytes and its operand's token. `mark`
 * is the clause the user marked, here or from the native code's handlers.
 */
export function IL({ report, here, mark, onMark }: { report: MethodReport; here: number | null; mark: ILMark | null; onMark: (mark: ILMark) => void }) {
    const expert = useExpert();
    const names = useNames();
    const [all, setAll] = useState(false);
    const [moduleShown, setModuleShown] = useState(false);
    const listing = useRef<HTMLTableElement>(null);
    useEffect(() => {
        if (mark !== null) {
            listing.current?.querySelector(`tr[data-offset="${String(mark.at)}"]`)?.scrollIntoView({ block: 'center' });
        }
    }, [mark]);

    const runtimeIL = report.il;
    if (runtimeIL === null) {
        return <p className="mute">{report.ilNote ?? 'The dump does not hold the method’s IL.'}</p>;
    }

    const moduleIL = moduleShown ? report.moduleIL : null;
    const il = moduleIL ?? runtimeIL;
    // The frame and the marked clause are offsets of the IL the runtime compiles.
    const frame = moduleIL === null ? here : null;
    const marking = moduleIL === null ? mark : null;

    const problems = new Map<number, ILProblem>();
    for (const problem of moduleIL === null ? meets(report.ilCheck?.problems ?? []) : []) {
        if (problem.offset !== null && !problems.has(problem.offset)) {
            problems.set(problem.offset, problem);
        }
    }

    const module = report.method?.module ?? '';
    // A clause marked past the instructions shown shows them all, so that the listing reaches it.
    const beyond = marking !== null && il.instructions.findIndex((i) => i.offset >= marking.at) >= SHOWN;
    const shown = all || beyond ? il.instructions.length : Math.min(SHOWN, il.instructions.length);
    const lines = ilLines(il.instructions, ilBlocks(il.exceptionClauses), shown);
    const marked = marking === null ? undefined : il.exceptionClauses[marking.clause];
    return (
        <>
            <p>
                {moduleIL !== null ? 'The IL the method’s module defines, which the runtime does not compile.' : originText(il, report.moduleIL !== null)}{' '}
                {plural(il.sizeBytes, 'byte')} of IL, read from {sourceOf(il.source)}. At most {plural(il.maxStack, 'value')} on the evaluation stack;
                {il.initLocals ? ' local variables start at zero.' : ' local variables are not cleared first.'}
            </p>
            {il.originNote !== null && <p className="small mute">{il.originNote}</p>}
            {il.metadataNote !== null && <p className="small mute">{il.metadataNote}</p>}
            {report.ilNote !== null && <p className="small mute">{report.ilNote}</p>}
            {report.moduleIL !== null && (
                <Button className="react-aria-Button link" onPress={() => setModuleShown(!moduleShown)}>
                    {moduleShown ? 'Show the IL the runtime compiles' : 'Show the IL the module defines'}
                </Button>
            )}
            {moduleIL === null && (
                <ILCheckSection problems={report.ilCheck?.problems ?? null} limits={report.ilCheck?.limits ?? null} note={report.ilCheckNote} module={module} />
            )}
            {expert && <BodyHeader il={il} module={module} />}
            <h4>Exception handlers</h4>
            {il.exceptionClauses.length === 0 ? (
                <p className="small mute">None: the method has no try block.</p>
            ) : (
                <>
                    <p className="small mute">
                        {il.exceptionClauses.length > 1 && 'Numbered as the compiler lists them: innermost first. '}A range shows its clause’s blocks in the
                        instructions below.
                    </p>
                    <ol className="clauses">
                        {il.exceptionClauses.map((clause, i) => (
                            <Clause key={i} clause={clause} index={i} il={il} marked={marking?.clause === i} onMark={onMark} />
                        ))}
                    </ol>
                    {frame !== null && locksAt(il, frame, names) !== null && <p className="small">{locksAt(il, frame, names)}</p>}
                    {expert && <StoredClauses il={il} module={module} />}
                </>
            )}
            <h4>Local variables</h4>
            {il.locals.length === 0 ? (
                <p className="small mute">None.</p>
            ) : (
                <>
                    {il.localSignature !== null && (
                        <p className="small">
                            As the standalone signature{' '}
                            <PlaceLink to={tokenPlace(`${module}!${il.localSignature}`)} mono>
                                {il.localSignature}
                            </PlaceLink>{' '}
                            declares them:
                        </p>
                    )}
                    <LocalsSignature locals={il.locals} initLocals={il.initLocals} />
                    {expert && il.localSignatureBytes !== null && (
                        <p className="small">
                            The signature as the metadata stores it: <span className="mono">{spaced(il.localSignatureBytes)}</span>
                        </p>
                    )}
                </>
            )}
            <h4>Instructions</h4>
            <div className="table-wrap">
                <table className="changes explore-table il" ref={listing}>
                    <thead>
                        <tr>
                            <th scope="col">Offset</th>
                            {expert && <th scope="col">Bytes</th>}
                            <th scope="col">Instruction</th>
                            {expert && <th scope="col">Token</th>}
                        </tr>
                    </thead>
                    <tbody>
                        {lines.map((line, i) => (
                            <ILRow
                                key={line.kind === 'instruction' ? line.instruction.offset : `${line.kind}-${String(i)}`}
                                line={line}
                                here={line.kind === 'instruction' && line.instruction.offset === frame}
                                problem={line.kind === 'instruction' ? problems.get(line.instruction.offset) : undefined}
                                marked={
                                    marked !== undefined &&
                                    (line.kind === 'instruction'
                                        ? inClause(marked, line.instruction.offset)
                                        : line.block.clauses.includes(marking?.clause ?? -1))
                                }
                                module={module}
                                expert={expert}
                            />
                        ))}
                    </tbody>
                </table>
            </div>
            {shown < il.instructions.length && (
                <Button className="react-aria-Button link" onPress={() => setAll(true)}>
                    Show all {count(il.instructions.length)} instructions
                </Button>
            )}
        </>
    );
}

/** The method body's header as the module stores it, field by field, as ECMA-335 names them. */
function BodyHeader({ il, module }: { il: MethodIL; module: string }) {
    const fields = headerFields(il.header);
    const flags = fields.find((f) => f.name === 'Flags')?.value ?? 0;
    return (
        <>
            <h4>Method body header</h4>
            <dl className="facts body-header">
                <dt>Format</dt>
                <dd>
                    {il.header.format === 'fat' ? 'Fat, 12 bytes' : 'Tiny, 1 byte: no local variables, at most 8 values on the stack, no exception clauses'}:{' '}
                    <span className="mono">{spaced(il.header.bytes)}</span>
                </dd>
                {fields.map((field) => (
                    <HeaderField key={field.name} name={field.name} value={field.value} hex={storedHex(field)} flags={flags} module={module} />
                ))}
            </dl>
        </>
    );
}

function HeaderField({ name, value, hex, flags, module }: { name: string; value: number; hex: string; flags: number; module: string }) {
    return (
        <>
            <dt className="mono">{name}</dt>
            <dd>
                {name === 'LocalVarSigTok' && value !== 0 ? (
                    <PlaceLink to={tokenPlace(`${module}!${hex}`)} mono>
                        {hex}
                    </PlaceLink>
                ) : (
                    <span className="mono">{hex}</span>
                )}
                {name === 'Flags' && <>: {headerFlags(flags).join(', ')}</>}
                {name === 'Size' && `: ${plural(value * 4, 'byte')} of header`}
                {name === 'CodeSize' && `: ${plural(value, 'byte')} of IL`}
                {name === 'LocalVarSigTok' && value === 0 && ': no local variables'}
            </dd>
        </>
    );
}

/** The exception clauses as the method body stores them after its code, small (12 bytes each) or fat (24). */
function StoredClauses({ il, module }: { il: MethodIL; module: string }) {
    const fat = il.exceptionClauses.some((c) => c.fat);
    return (
        <>
            <p className="small">
                As the method body stores them, in the {fat ? 'fat form, 24 bytes' : 'small form, 12 bytes'} each, after the code and aligned to 4 bytes:
            </p>
            <div className="table-wrap" role="region" aria-label="The exception clauses as stored" tabIndex={0}>
                <table className="changes explore-table stored-clauses">
                    <thead>
                        <tr>
                            <th scope="col">Clause</th>
                            <th scope="col">Flags</th>
                            <th scope="col">TryOffset</th>
                            <th scope="col">TryLength</th>
                            <th scope="col">HandlerOffset</th>
                            <th scope="col">HandlerLength</th>
                            <th scope="col">ClassToken or FilterOffset</th>
                            <th scope="col">Bytes</th>
                        </tr>
                    </thead>
                    <tbody>
                        {il.exceptionClauses.map((clause, i) => {
                            const fields = clauseFields(clause);
                            const last = fields.at(-1);
                            return (
                                <tr key={i}>
                                    <th scope="row" className="nowrap">
                                        {CLAUSE[clause.kind]} {i + 1}
                                    </th>
                                    {fields.slice(0, -1).map((field) => (
                                        <td key={field.name} className="mono">
                                            {storedHex(field)}
                                        </td>
                                    ))}
                                    <td className="mono">
                                        {clause.classToken !== null ? (
                                            <PlaceLink to={tokenPlace(`${module}!${clause.classToken}`)} mono>
                                                {clause.classToken}
                                            </PlaceLink>
                                        ) : (
                                            last !== undefined && storedHex(last)
                                        )}
                                    </td>
                                    <td className="mono small code-punct">{spaced(clause.bytes)}</td>
                                </tr>
                            );
                        })}
                    </tbody>
                </table>
            </div>
        </>
    );
}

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
function localName(il: MethodIL, local: string, names: Names): string {
    const type = il.locals.find((l) => `V_${l.index}` === local)?.type.replace(/^(class|valuetype) /, '');
    const stores = il.instructions.flatMap((i, k) => (storedTo(i) === local ? [k] : []));
    const argument = stores.length === 1 ? argumentOf(il.instructions[(stores[0] ?? 0) - 1]) : undefined;
    const about = [...(type === undefined ? [] : [names.type(type)]), ...(argument === undefined ? [] : [`a copy of argument ${argument}`])];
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

function Clause({
    clause,
    index,
    il,
    marked,
    onMark,
}: {
    clause: ExceptionClause;
    index: number;
    il: MethodIL;
    marked: boolean;
    onMark: (mark: ILMark) => void;
}) {
    const names = useNames();
    const lock = lockOf(il.instructions, clause);
    const outer = outerOf(il.exceptionClauses, clause);
    const range = (offset: number, length: number) => (
        <Button className="react-aria-Button link mono" onPress={() => onMark({ clause: index, at: offset })}>
            {span(il.instructions, offset, length)}
        </Button>
    );
    return (
        <li className={marked ? 'marked' : undefined}>
            <b>
                {CLAUSE[clause.kind]} {index + 1}
            </b>
            {clause.catchType !== null && (
                <>
                    {' '}
                    of <span className="mono">{clause.catchType}</span>
                </>
            )}
            : the try block {range(clause.tryOffset, clause.tryLength)}
            {outer !== undefined && `, inside try ${String(outer)}`}; the {clause.kind === 'filter' ? 'catch' : CLAUSE[clause.kind]} block{' '}
            {range(clause.handlerOffset, clause.handlerLength)}
            {clause.filterOffset !== null && <>, filtered by {range(clause.filterOffset, clause.handlerOffset - clause.filterOffset)}</>}.
            {lock !== undefined && ` A lock statement: it releases the lock on ${localName(il, lock.local, names)}, taken at ${ilLabel(lock.enter)}.`}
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
function locksAt(il: MethodIL, here: number, names: Names): string | null {
    const locks = il.exceptionClauses
        .flatMap((c) => (c.tryOffset <= here && here < c.tryOffset + c.tryLength ? [lockOf(il.instructions, c)] : []))
        .filter((l) => l !== undefined);
    const held = locks.filter((l) => l.enter < here).map((l) => `the lock on ${localName(il, l.local, names)}, taken at ${ilLabel(l.enter)},`);
    const taking = locks.filter((l) => l.enter === here).map((l) => `the lock on ${localName(il, l.local, names)}`);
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

/** The indentation of a line of the listing: a level for each block it is in, each with its guide. */
const depthStyle = (depth: number): CSSProperties => ({ '--depth': depth }) as CSSProperties;

function ILRow({
    line,
    here,
    problem,
    marked,
    module,
    expert,
}: {
    line: ILLine;
    here: boolean;
    problem: ILProblem | undefined;
    marked: boolean;
    module: string;
    expert: boolean;
}) {
    const classes = [...(here ? ['here'] : []), ...(marked ? ['marked'] : []), ...(line.kind === 'instruction' ? [] : ['il-block'])].join(' ');
    if (line.kind !== 'instruction') {
        return (
            <tr className={classes}>
                <td />
                {expert && <td />}
                <td className="mono">
                    <span className="il-line code-punct" style={depthStyle(line.depth)}>
                        {line.kind === 'open' ? line.block.open : line.block.close}
                    </span>
                </td>
                {expert && <td />}
            </tr>
        );
    }

    const { instruction } = line;
    return (
        <tr className={classes === '' ? undefined : classes} data-offset={instruction.offset}>
            <th scope="row" className="mono">
                <span className="code-punct">{ilLabel(instruction.offset)}</span>
                {here && <span className="tag">The frame</span>}
                {problem !== undefined && (
                    <span className="tag" title={problem.message}>
                        {EFFECT[problem.effect].label}
                    </span>
                )}
            </th>
            {expert && <td className="mono small code-punct">{spaced(instruction.bytes)}</td>}
            <td className="mono">
                <span className="il-line" style={depthStyle(line.depth)}>
                    {instruction.opCode}
                    {instruction.operand !== null && (
                        <>
                            {' '}
                            <span className={ilOperandClass(instruction) ?? undefined}>
                                <Breakable text={instruction.operand} />
                            </span>
                        </>
                    )}
                </span>
            </td>
            {expert && (
                <td className="mono small">
                    {instruction.token !== null && (
                        <PlaceLink to={tokenPlace(`${module}!${instruction.token}`)} mono>
                            {instruction.token}
                        </PlaceLink>
                    )}
                </td>
            )}
        </tr>
    );
}
