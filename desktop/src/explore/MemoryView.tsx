import { Fragment, useState } from 'react';
import { Button, CheckboxButton, CheckboxField, Label, RadioButton, RadioField, RadioGroup, Text } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { MemoryReadReport, MemoryUnit } from '../host/protocol';
import { bytes, count } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { Crumbs } from './HeapParts';
import { PlaceLink } from './links';
import { meaningPlace } from './palette';
import { type MemoryMark, memoryPlace } from './places';
import { FolderChoice, SaveOutcome, useSave } from './SaveToFolder';

/** The bytes the view reads at a time, and how far the previous and next buttons move. */
export const MEMORY_RANGE = 256;

const LAST_ADDRESS = (1n << 64n) - 1n;

/** The units, by their full names, each with the debugger command that prints it. */
const UNITS: readonly (readonly [MemoryUnit, string])[] = [
    ['bytes', 'Bytes (db)'],
    ['words', 'Words, 2 bytes each (dw)'],
    ['dwords', 'Double words, 4 bytes each (dd)'],
    ['qwords', 'Quad words, 8 bytes each (dq)'],
    ['pointers', 'Pointers, each with what it points to (dps)'],
];

/** The dotnet-dump command for each unit; it has no dps, so dp prints pointers without names. */
const SOS_COMMAND: Readonly<Record<MemoryUnit, string>> = { bytes: 'db', words: 'dw', dwords: 'dd', qwords: 'dq', pointers: 'dp' };

/** The address `delta` bytes away, or null past either end of the address space. */
export function addressAt(address: string, delta: number): string | null {
    const next = BigInt(address) + BigInt(delta);
    return next < 0n || next > LAST_ADDRESS ? null : `0x${next.toString(16)}`;
}

/**
 * A range of the process's memory: what is at its first address and its values as a debugger prints them, each pointer
 * with what it points to, and an object's bytes marked when the view was opened from the object; the expert view adds
 * other units, the ranges before and after, the gaps and the SOS command.
 */
export function MemoryView({ address, unit, mark }: { address: string; unit: MemoryUnit; mark?: MemoryMark | undefined }) {
    const explorer = useExplorer();
    const session = explorer?.session ?? null;
    const expert = useExpert();
    const query = ask['read-memory'](address, MEMORY_RANGE, unit);
    const answer = useAnswer(session, query);
    const move = (to: string) => explorer?.replace(memoryPlace(to, unit, mark));
    const previous = BigInt(address) === 0n ? null : (addressAt(address, -MEMORY_RANGE) ?? '0x0');
    const next = addressAt(address, MEMORY_RANGE);
    return (
        <section aria-labelledby="memory" className="memory-view">
            <Crumbs place={{ kind: 'memory', address, unit }} type={null} />
            <h2 id="memory" tabIndex={-1}>
                Memory at <span className="mono">{address}</span>
            </h2>
            {expert && explorer !== null && (
                <RadioGroup className="places" value={unit} onChange={(chosen) => explorer.replace(memoryPlace(address, chosen as MemoryUnit, mark))}>
                    <Label>Show the bytes as</Label>
                    {UNITS.map(([key, name]) => (
                        <RadioField key={key} value={key} className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                {name}
                            </RadioButton>
                        </RadioField>
                    ))}
                </RadioGroup>
            )}
            {expert && (
                <div className="pager">
                    <Button className="react-aria-Button quiet" isDisabled={previous === null} onPress={() => previous !== null && move(previous)}>
                        Previous {count(MEMORY_RANGE)} bytes
                    </Button>
                    <Button className="react-aria-Button quiet" isDisabled={next === null} onPress={() => next !== null && move(next)}>
                        Next {count(MEMORY_RANGE)} bytes
                    </Button>
                </div>
            )}
            <Answered answer={answer} query={query} doing={`Reading the memory at ${address}`}>
                {(report) => (
                    <>
                        <Incomplete status={report.status} reasonCode={report.reasonCode} />
                        <WhatItIs report={report} all={expert} />
                        {mark !== undefined && <MarkNote mark={mark} report={report} />}
                        <Grid report={report} mark={mark} />
                        {expert && <Gaps report={report} />}
                        {expert && report.notes.length > 0 && (
                            <ul className="plain small mute">
                                {report.notes.map((note) => (
                                    <li key={note}>{note}</li>
                                ))}
                            </ul>
                        )}
                        {expert && (
                            <div className="sos small">
                                <p className="mute">The same in dotnet-dump analyze:</p>
                                <code>{`${SOS_COMMAND[report.unit]} -c ${String(report.length / report.unitSize)} ${report.address}`}</code>
                            </div>
                        )}
                        <SaveMemory report={report} />
                    </>
                )}
            </Answered>
        </section>
    );
}

/** What the first address is, each thing going to its view, and how much of the range the dump holds. */
function WhatItIs({ report, all }: { report: MemoryReadReport; all: boolean }) {
    const meanings = all ? report.meanings : report.meanings.slice(0, 1);
    const held =
        report.heldBytes === report.length
            ? null
            : report.heldBytes === 0
              ? `The dump holds none of these ${bytes(report.length)}.`
              : `The dump holds ${bytes(report.heldBytes)} of these ${bytes(report.length)}.`;
    if (meanings.length <= 1) {
        const meaning = meanings[0];
        return (
            <p>
                {meaning === undefined ? (
                    'No object, method table, method, code, module, stack, GC handle or loader heap is at this address.'
                ) : (
                    <Meaning meaning={meaning} />
                )}
                {held !== null && ` ${held}`}
            </p>
        );
    }

    return (
        <>
            <ul className="plain">
                {meanings.map((meaning, index) => (
                    <li key={index}>
                        <Meaning meaning={meaning} />
                    </li>
                ))}
            </ul>
            {held !== null && <p>{held}</p>}
        </>
    );
}

function Meaning({ meaning }: { meaning: MemoryReadReport['meanings'][number] }) {
    const [, place] = meaningPlace(meaning);
    return place === null ? meaning.description : <PlaceLink to={place}>{meaning.description}</PlaceLink>;
}

/** Where the marked object's bytes are, from its header word on, and whether the range holds any of them. */
function MarkNote({ mark, report }: { mark: MemoryMark; report: MemoryReadReport }) {
    const start = BigInt(mark.start);
    const last = `0x${(start + BigInt(mark.length) - 1n).toString(16)}`;
    const first = BigInt(report.address);
    const shown = start < first + BigInt(report.length) && start + BigInt(mark.length) > first;
    return (
        <p>
            The object at <span className="mono">{mark.object}</span> is the {bytes(mark.length)} from its header word at{' '}
            <span className="mono">{mark.start}</span> to <span className="mono">{last}</span>
            {shown ? ', marked below.' : ', none of them in this range.'}
        </p>
    );
}

/** The values of a row, with those that hold any of the marked bytes inside a mark. */
function Values({ row, unitSize, mark, missing }: { row: MemoryReadReport['rows'][number]; unitSize: number; mark: MemoryMark | undefined; missing: string }) {
    const values = row.values.map((v) => v ?? missing);
    if (mark === undefined) {
        return values.join(' ');
    }

    const start = BigInt(mark.start);
    const end = start + BigInt(mark.length);
    const first = BigInt(row.address);
    const runs: { marked: boolean; text: string }[] = [];
    values.forEach((value, i) => {
        const at = first + BigInt(i * unitSize);
        const marked = at < end && at + BigInt(unitSize) > start;
        const run = runs.at(-1);
        if (run?.marked === marked) {
            run.text += ` ${value}`;
        } else {
            runs.push({ marked, text: value });
        }
    });
    return runs.map((run, i) => (
        <Fragment key={i}>
            {i > 0 && ' '}
            {run.marked ? <mark className="object-bytes">{run.text}</mark> : run.text}
        </Fragment>
    ));
}

/** The values as rows, each row's bytes as ASCII, or for pointers, what each points to. */
function Grid({ report, mark }: { report: MemoryReadReport; mark: MemoryMark | undefined }) {
    const pointers = report.unit === 'pointers';
    const symbols = new Map((report.symbols ?? []).map((symbol) => [symbol.value, symbol]));
    const missing = '??'.repeat(report.unitSize);
    return (
        <div className="table-wrap" role="region" aria-label={`The memory at ${report.address}`} tabIndex={0}>
            <table className="changes explore-table memory-grid">
                <thead>
                    <tr>
                        <th scope="col">Address</th>
                        <th scope="col">{pointers ? 'Value' : 'Values'}</th>
                        <th scope="col">{pointers ? 'Points to' : 'ASCII'}</th>
                    </tr>
                </thead>
                <tbody>
                    {report.rows.map((row) => {
                        const value = row.values[0] ?? null;
                        const symbol = pointers && value !== null ? symbols.get(`0x${BigInt(`0x${value}`).toString(16)}`) : undefined;
                        const place = symbol?.meanings.map((m) => meaningPlace(m)[1]).find((p) => p !== null) ?? null;
                        return (
                            <tr key={row.address}>
                                <th scope="row" className="mono">
                                    {row.address}
                                </th>
                                <td className="mono values">
                                    <Values row={row} unitSize={report.unitSize} mark={mark} missing={missing} />
                                </td>
                                {pointers ? (
                                    <td>
                                        {symbol === undefined ? null : place === null ? (
                                            <span className="mono">{symbol.label}</span>
                                        ) : (
                                            <PlaceLink to={place} mono>
                                                {symbol.label}
                                            </PlaceLink>
                                        )}
                                    </td>
                                ) : (
                                    <td className="mono values">{row.text}</td>
                                )}
                            </tr>
                        );
                    })}
                </tbody>
            </table>
        </div>
    );
}

/** The parts of the range the dump does not hold, each with why. */
function Gaps({ report }: { report: MemoryReadReport }) {
    if (report.unreadable.length === 0) {
        return null;
    }

    return (
        <section aria-labelledby="memory-gaps">
            <h3 id="memory-gaps">Not in the dump</h3>
            <ul className="plain">
                {report.unreadable.map((gap) => (
                    <li key={gap.start}>
                        <span className="mono">{gap.start}</span>, {bytes(gap.length)}: {gap.description}
                    </li>
                ))}
            </ul>
        </section>
    );
}

/** Writes the range's bytes into a new file in a folder the user chooses, with zeros for missing bytes only when asked. */
function SaveMemory({ report }: { report: MemoryReadReport }) {
    const session = useExplorer()?.session ?? null;
    const [fill, setFill] = useState(false);
    const partial = report.heldBytes < report.length;
    const [saving, save] = useSave((folder) =>
        session === null ? Promise.reject(new Error('No dump is open.')) : session.saveMemory(report.address, report.length, folder, partial && fill),
    );
    if (session === null) {
        return null;
    }

    return (
        <section aria-labelledby="save-memory">
            <h3 id="save-memory">Save these bytes to a file</h3>
            <p>
                DumpMiner writes the {bytes(report.length)} from <span className="mono">{report.address}</span> to a new file in a folder for this dump inside
                the folder you choose. It never replaces a file.
            </p>
            {partial && (
                <CheckboxField className="check" isSelected={fill} onChange={setFill}>
                    <CheckboxButton>
                        <span className="mark" aria-hidden="true" />
                        Write zeros for the {bytes(report.length - report.heldBytes)} the dump does not hold
                    </CheckboxButton>
                    <Text slot="description" className="small mute">
                        Without them, DumpMiner does not save the range, so that no file holds zeros the process never had.
                    </Text>
                </CheckboxField>
            )}
            <FolderChoice action="Save them" title="Save the bytes in a folder" isDisabled={saving.status === 'saving'} onFolder={save} />
            <SaveOutcome saving={saving}>
                {(saved) =>
                    saved.saved === null ? (
                        <Incomplete status={saved.status === 'complete' ? 'failed' : saved.status} reasonCode={saved.reasonCode} />
                    ) : (
                        <p>
                            Wrote {bytes(saved.saved.bytes)}
                            {saved.saved.filledBytes > 0 && `, ${bytes(saved.saved.filledBytes)} of them zeros for bytes the dump does not hold,`} to{' '}
                            <span className="mono">{saved.saved.path}</span>.
                        </p>
                    )
                }
            </SaveOutcome>
        </section>
    );
}
