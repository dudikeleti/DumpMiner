import type { AnalysisReport } from '../host/protocol';
import { Breakable } from './Breakable';
import { MethodLink, PlaceLink } from '../explore/links';
import { codePlace, memoryPlace } from '../explore/places';

type Evidence = AnalysisReport['evidence'][string];
type Fault = NonNullable<Extract<Evidence, { kind: 'fatal-error' }>['fault']>;

const ADDRESS_KIND: Record<string, string> = {
    'near-null': 'near 0: null plus an offset',
    'non-canonical': 'an address no process can use: the pointer holds garbage',
    'not-mapped': 'no memory is mapped there',
    reserved: 'reserved, but no memory is committed there',
    'stack-guard': 'past the end of the thread’s stack',
    'read-only': 'memory that may not be written',
    'not-executable': 'data, not code',
    'no-access': 'memory that may not be accessed at all',
    mapped: 'memory the dump shows mapped',
    'not-known': 'the dump does not show what is there',
};

const REGISTERS_FROM: Record<string, string> = {
    'exception-dispatch': 'the exception record and registers Windows saved on the thread’s stack when it dispatched the fault',
    'signal-frame': 'the signal frame the kernel saved on the thread’s stack',
    'crash-record': 'the thread context of the dump’s exception record',
};

const kindWords = (kind: string): string => ADDRESS_KIND[kind] ?? 'a kind of address this version of DumpMiner does not name';

/** An instruction in native code as a native debugger names it: module!function+0x1c, module+0x4a706d, or its address. */
export const nativeLocation = (location: { address: string; module: string | null; function: string | null; offset: number | null }): string =>
    location.module === null || location.offset === null
        ? (location.module ?? location.address)
        : `${location.module}${location.function === null ? '' : `!${location.function}`}+0x${location.offset.toString(16)}`;

/** The thrown type, and for a type of the program's own the first standard library type it derives from, as the report's text names them. */
const thrownType = (types: string[]): string => {
    const [type = '', ...bases] = types;
    const standard = type.startsWith('std::') ? undefined : bases.find((name) => name.startsWith('std::'));
    return standard === undefined ? type : `${type} (a ${standard})`;
};

/**
 * Why native code faulted, as the registers show it, or what happened when code raised an exception that ends the
 * process (a C++ exception no catch clause took, a fail-fast, a damaged heap): the sentences, the C++ exception's type and
 * message, and what could not be read and why. The expert view adds the instruction, the address and what the memory
 * there allows, the managed variable that holds the pointer, the call that went to a bad address, the registers, with what
 * each points to and the debugger commands that show them, and what the record of a raised exception holds.
 */
export function NativeFaultFacts({ fault, expert }: { fault: Fault; expert: boolean }) {
    const { cxxException: cxx } = fault;
    const raised = cxx !== null || fault.failFast !== null || fault.heapFailure !== null;
    return (
        <>
            {cxx !== null && cxx.types.length > 0 && (
                <>
                    <dt>C++ exception</dt>
                    <dd className="mono">{thrownType(cxx.types)}</dd>
                </>
            )}
            {cxx?.message != null && (
                <>
                    <dt>Its message</dt>
                    <dd>
                        <Breakable text={cxx.message} />
                    </dd>
                </>
            )}
            {fault.explanation.length > 0 && (
                <>
                    <dt>{raised ? 'What happened' : 'Why it faulted'}</dt>
                    <dd>
                        {fault.explanation.map((sentence) => (
                            <p key={sentence}>{sentence}</p>
                        ))}
                    </dd>
                </>
            )}
            {fault.limits.length > 0 && (
                <>
                    <dt>Not shown</dt>
                    <dd>
                        {fault.limits.map((limit) => (
                            <p key={limit} className="mute">
                                {limit}
                            </p>
                        ))}
                    </dd>
                </>
            )}
            {expert && <ExpertFacts fault={fault} />}
        </>
    );
}

function ExpertFacts({ fault }: { fault: Fault }) {
    const { instruction, address, pointerOrigin: origin, call, cxxException: cxx, failFast, heapFailure: heap } = fault;
    return (
        <>
            {cxx !== null && (
                <>
                    {cxx.types.length > 1 && (
                        <>
                            <dt>Types a catch clause can catch it as</dt>
                            <dd>
                                <ol className="path-steps">
                                    {cxx.types.map((type) => (
                                        <li key={type} className="mono">
                                            {type}
                                        </li>
                                    ))}
                                </ol>
                            </dd>
                        </>
                    )}
                    <dt>Thrown object</dt>
                    <dd>
                        <PlaceLink to={memoryPlace(cxx.objectAddress, 'pointers')} mono>
                            {cxx.objectAddress}
                        </PlaceLink>
                        <span className="small mute">, thrown by {cxx.module}</span>
                    </dd>
                    {cxx.thrownAt !== null && (
                        <>
                            <dt>Throw statement</dt>
                            <dd>
                                <PlaceLink to={codePlace(cxx.thrownAt.address)} mono>
                                    {nativeLocation(cxx.thrownAt)}
                                </PlaceLink>
                            </dd>
                        </>
                    )}
                </>
            )}
            {failFast !== null && (
                <>
                    <dt>Fail-fast reason</dt>
                    <dd>
                        <span className="mono">{failFast.code}</span>
                        {failFast.name !== null ? (
                            <span className="mono"> {failFast.name}</span>
                        ) : (
                            <span className="small mute">, a code this version of DumpMiner does not name</span>
                        )}
                    </dd>
                </>
            )}
            {heap !== null && (
                <>
                    <dt>What the heap reported</dt>
                    <dd>
                        <span className="mono">{heap.type}</span>, block{' '}
                        <PlaceLink to={memoryPlace(heap.block, 'pointers')} mono>
                            {heap.block}
                        </PlaceLink>{' '}
                        of heap <span className="mono">{heap.heap}</span>
                        {(heap.blockBefore !== null || heap.blockAfter !== null) && (
                            <p className="small">
                                Nearest blocks it could still read:
                                {heap.blockBefore !== null && (
                                    <>
                                        {' '}
                                        before,{' '}
                                        <PlaceLink to={memoryPlace(heap.blockBefore, 'pointers')} mono>
                                            {heap.blockBefore}
                                        </PlaceLink>
                                        {heap.blockAfter !== null && ';'}
                                    </>
                                )}
                                {heap.blockAfter !== null && (
                                    <>
                                        {' '}
                                        after,{' '}
                                        <PlaceLink to={memoryPlace(heap.blockAfter, 'pointers')} mono>
                                            {heap.blockAfter}
                                        </PlaceLink>
                                    </>
                                )}
                            </p>
                        )}
                        <div className="sos small">
                            <p className="mute">The same in WinDbg:</p>
                            <code>!heap -s</code>
                            <code>dt ntdll!_HEAP_FAILURE_INFORMATION ntdll!RtlpHeapFailureInfo</code>
                        </div>
                    </dd>
                </>
            )}
            {instruction !== null && (
                <>
                    <dt>Instruction</dt>
                    <dd>
                        <PlaceLink to={codePlace(instruction.address)} mono>
                            {instruction.address}
                        </PlaceLink>{' '}
                        <span className="mono">{instruction.text}</span>
                        <span className="small mute">
                            {' '}
                            ({instruction.bytes}
                            {instruction.codeFrom === 'file' ? ', read from the module’s file: the dump does not hold this code' : ''})
                        </span>
                    </dd>
                </>
            )}
            {address !== null && (
                <>
                    <dt>Address</dt>
                    <dd>
                        <PlaceLink to={memoryPlace(address.address, 'pointers')} mono>
                            {address.address}
                        </PlaceLink>
                        : {kindWords(address.kind)}
                        {address.protection !== null && <span className="small mute"> (the dump’s memory map: {address.protection})</span>}
                        {address.from === 'instruction' && (
                            <span className="small mute">. The fault record does not give it: it is the address the instruction computed</span>
                        )}
                        {address.meanings.map((meaning) => (
                            <p key={meaning.description} className="small">
                                {meaning.description}
                            </p>
                        ))}
                    </dd>
                </>
            )}
            {origin !== null && (
                <>
                    <dt>Same value in managed code</dt>
                    <dd>
                        <span className="mono">
                            {origin.register} = {origin.value}
                        </span>
                        , as {origin.isArgument ? 'argument' : 'local variable'} <span className="mono">{origin.name ?? `#${String(origin.index)}`}</span> of{' '}
                        <MethodLink method={origin.method} /> holds it (frame {origin.frame})
                    </dd>
                </>
            )}
            {fault.guardCheckedTarget !== null && (
                <>
                    <dt>Call target that Control Flow Guard refused</dt>
                    <dd className="mono">{fault.guardCheckedTarget}</dd>
                </>
            )}
            {call !== null && (
                <>
                    <dt>{call.text.startsWith('call') ? 'Call' : 'Jump in place of a call'}</dt>
                    <dd>
                        <PlaceLink to={codePlace(call.address)} mono>
                            {call.location}
                        </PlaceLink>{' '}
                        <span className="mono">{call.text}</span>
                        {call.slot !== null && (
                            <span className="small mute">
                                , read from{' '}
                                <PlaceLink to={memoryPlace(call.slot, 'pointers')} mono>
                                    {call.slot}
                                </PlaceLink>
                            </span>
                        )}
                    </dd>
                </>
            )}
            {fault.registers.length > 0 && (
                <>
                    <dt>Registers</dt>
                    <dd>
                        <div className="table-wrap">
                            <table className="explore-table registers">
                                <tbody>
                                    {fault.registers.map((register) => (
                                        <tr key={register.name}>
                                            <th scope="row" className="mono">
                                                {register.name}
                                            </th>
                                            <td className="mono">{register.value}</td>
                                            <td className="small">{register.pointsTo ?? ''}</td>
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                        {fault.registersFrom !== null && (
                            <p className="small mute">
                                Read from {REGISTERS_FROM[fault.registersFrom] ?? 'a place this version of DumpMiner does not name'}
                                {fault.contextAddress !== null && <>, at {fault.contextAddress}</>}.
                            </p>
                        )}
                        <Debugger fault={fault} />
                    </dd>
                </>
            )}
        </>
    );
}

/** The WinDbg commands that show the same registers and record: verified against cdb on the dumps the runtime writes. */
function Debugger({ fault }: { fault: Fault }) {
    const commands =
        fault.registersFrom === 'exception-dispatch' && fault.contextAddress !== null
            ? [`.cxr ${fault.contextAddress}`, `.exr ${fault.contextAddress}+0x4f0`]
            : fault.registersFrom === 'crash-record'
              ? ['.ecxr', '.exr -1']
              : [];
    if (commands.length === 0) {
        return null;
    }

    return (
        <div className="sos small">
            <p className="mute">The same in WinDbg:</p>
            {commands.map((command) => (
                <code key={command}>{command}</code>
            ))}
        </div>
    );
}
