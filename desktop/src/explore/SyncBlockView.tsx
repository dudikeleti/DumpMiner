import type { ReactNode } from 'react';
import { useExpert } from '../app/expert';
import type { ObjectHeader } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';

/** An entry of the sync block table, as an object's header names it or the table lists it. */
export type SyncBlock = NonNullable<ObjectHeader['syncBlock']>;

/** A thread a sync block names: the runtime's Thread object, and the thread when the dump has it. */
type Named = NonNullable<SyncBlock['owner']>;

/** The interop data of an entry, as SOS's COM Flags column names it. */
export const interopWords = (interop: SyncBlock['interop']): string =>
    interop === null
        ? 'not known'
        : [interop.comCallableWrapper && 'CCW', interop.runtimeCallableWrapper && 'RCW', interop.classFactory && 'CF']
              .filter((flag) => flag !== false)
              .join(' ') || 'none';

/** A thread a sync block names, as a link to its stack; a thread that has ended by its runtime object. */
export function NamedThread({ named }: { named: Named }) {
    return named.thread === null ? (
        <span className="mute">a thread that has ended ({named.threadObject})</span>
    ) : (
        <ThreadLink id={named.thread.managedThreadId} />
    );
}

/** Threads named in a sentence: "7", "7 and 9", "7, 9 and 12". */
function threadList(threads: readonly Named[]): ReactNode {
    return threads.map((named, i) => (
        <span key={named.threadObject}>
            {i > 0 && (i === threads.length - 1 ? ' and ' : ', ')}
            <NamedThread named={named} />
        </span>
    ));
}

/** The threads in Monitor.Wait on an entry's object, by name where the sync block lists them, else by count. */
export function PulsedWords({ entry }: { entry: SyncBlock }): ReactNode {
    if (entry.pulsableThreads !== null && entry.pulsableThreads.length > 0) {
        return (
            <>
                {entry.pulsableThreads.length === 1 ? 'thread' : 'threads'} {threadList(entry.pulsableThreads)}
            </>
        );
    }

    return entry.pulsable === null ? 'not known on this runtime' : entry.pulsable === 0 ? 'none' : plural(entry.pulsable, 'thread');
}

/** A list in a sentence: "a", "a and b", "a, b and c". */
const joined = (items: readonly string[]): string =>
    items.length < 2 ? (items[0] ?? '') : `${items.slice(0, -1).join(', ')} and ${items[items.length - 1] ?? ''}`;

/**
 * What an object's entry holds now that its header word could not: the reason the object needs a sync block today, as
 * far as the entry tells. An object keeps its sync block once it has one, so it may hold nothing that needs it now.
 */
function needWords(entry: SyncBlock): string {
    const waiting = entry.waiting ?? 0;
    const needs = [
        entry.held && entry.hashCode !== null ? 'a lock and a hash code, which the header word cannot hold together' : '',
        waiting > 0 ? (waiting === 1 ? 'a thread waiting to take its lock' : 'threads waiting to take its lock') : '',
        (entry.pulsable ?? 0) > 0 || (entry.pulsableThreads?.length ?? 0) > 0 ? 'threads in Monitor.Wait on it, which only a sync block lists' : '',
        entry.held && entry.recursion > 64 ? 'a lock entered more than 64 times' : '',
        entry.interop !== null && interopWords(entry.interop) !== 'none' ? 'COM interop data' : '',
    ].filter((need) => need !== '');
    if (needs.length > 0) {
        return `Here it holds ${joined(needs)}.`;
    }

    return entry.hashCodeKnown
        ? 'Nothing it holds now needs one: the object got it for an earlier need and keeps it until it is collected.'
        : 'Nothing DumpMiner reads in it needs one now: it may hold a hash code, which DumpMiner cannot read on this runtime, or the object got it for an earlier need and keeps it until it is collected.';
}

/** Where an entry is in the table's own view, which lists it first. */
// Only the data access library lists every entry, free ones too, so that entry N is the Nth row; it alone reports a
// sync block's address.
const tablePlace = (index: number) => ({ tab: 'heap', heap: { kind: 'sync-blocks', skip: index - 1 } }) as const;

/**
 * The entry of the sync block table an object's header names: who holds the object's monitor and how often, who waits
 * to take it and who waits in Monitor.Wait, its hash code, its System.Threading.Lock and its interop data. When the
 * entry is free or belongs to another object, the header word is damaged, and the entry says so first.
 */
export function SyncBlockEntryView({
    entry,
    object,
    waiters,
    level = 5,
}: {
    entry: SyncBlock;
    object: string;
    waiters?: readonly number[];
    /** The level of its heading, one below the heading of the section it is in. */
    level?: 4 | 5;
}) {
    const Heading = level === 4 ? 'h4' : 'h5';
    const expert = useExpert();
    const own = !entry.free && entry.target?.address === object;
    const pulsed = entry.pulsable !== null && entry.pulsable > 0;
    // MonitorHeld as the runtime counts it up to .NET 10: 1 while held, and 2 for each waiting thread.
    const formula =
        entry.monitorHeld !== null && entry.waiting !== null && entry.monitorHeld === (entry.held ? 1 : 0) + 2 * entry.waiting && entry.monitorHeld > 1
            ? ` = ${entry.held ? '1 for the holder + ' : ''}2 × ${plural(entry.waiting, 'waiting thread')}`
            : '';
    return (
        <section className="sync-block" aria-labelledby={`sync-block-${String(entry.index)}`}>
            <Heading id={`sync-block-${String(entry.index)}`}>Sync block {entry.index}</Heading>
            {own ? (
                <>
                    <p className="small">
                        The header word holds only this index and its flag bits. Entry {entry.index} of the runtime’s sync block table points to the object’s
                        sync block, which holds its lock, its hash code and any interop data. {needWords(entry)}
                    </p>
                    <details className="small sync-block-why">
                        <summary>When the runtime gives an object a sync block</summary>
                        <p>
                            When the header word cannot hold what the object needs: a thread had to wait for its lock or called Monitor.Wait on it, it was
                            locked while it had a hash code (or hashed while locked), the owner’s managed thread ID was above 65,535 (1,023 before .NET 7.0.11),
                            the lock was entered more than 64 times, or native code needs data about it, such as a COM wrapper or a delegate passed to it. The
                            object keeps its sync block until it is collected.
                        </p>
                    </details>
                </>
            ) : (
                <p className="sync-block-damaged">
                    {entry.free ? (
                        <>Entry {entry.index} of the sync block table is free: no object uses it. </>
                    ) : entry.target === null ? (
                        <>The table does not say which object entry {entry.index} belongs to. </>
                    ) : (
                        <>
                            Entry {entry.index} of the sync block table belongs to another object, <ObjectLink address={entry.target.address} />{' '}
                            <TypeLink type={entry.target.type} />.{' '}
                        </>
                    )}
                    {entry.target !== null || entry.free ? 'This header word is damaged: something overwrote it.' : ''}
                </p>
            )}
            <dl className="sync-block-fields">
                <dt>Lock</dt>
                <dd>
                    {entry.held ? (
                        <>
                            held by{' '}
                            {entry.owner === null ? (
                                'a thread the dump does not name'
                            ) : entry.owner.thread === null ? (
                                <NamedThread named={entry.owner} />
                            ) : (
                                <>
                                    thread <NamedThread named={entry.owner} />
                                </>
                            )}
                            {entry.recursion > 1 && `, entered ${count(entry.recursion)} times without leaving`}
                        </>
                    ) : (
                        'not held'
                    )}
                </dd>
                <dt>Waiting to take it</dt>
                <dd>
                    {entry.waiting === null ? 'not known' : entry.waiting === 0 ? 'none' : plural(entry.waiting, 'thread')}
                    {waiters !== undefined && waiters.length > 0 && (
                        <>
                            : {waiters.length === 1 ? 'thread' : 'threads'}{' '}
                            {waiters.map((id, i) => (
                                <span key={id}>
                                    {i > 0 && (i === waiters.length - 1 ? ' and ' : ', ')}
                                    <ThreadLink id={id} />
                                </span>
                            ))}
                        </>
                    )}
                </dd>
                <dt>In Monitor.Wait, waiting for a Pulse</dt>
                <dd>
                    <PulsedWords entry={entry} />
                    {pulsed && '. Monitor.Wait lets go of the lock while it waits, and takes it again once pulsed.'}
                </dd>
                <dt>Hash code</dt>
                <dd>
                    {entry.hashCode !== null
                        ? `${String(entry.hashCode)}, as RuntimeHelpers.GetHashCode returns it`
                        : entry.hashCodeKnown
                          ? 'none'
                          : 'not known: DumpMiner reads a sync block’s hash code on .NET 11, and on 64-bit .NET 8 to 10'}
                </dd>
                {entry.lock !== null && (
                    <>
                        <dt>System.Threading.Lock</dt>
                        <dd>
                            <ObjectLink address={entry.lock} />, which .NET 11 makes for a monitor that needs more than the header: it keeps the lock’s state
                            and its waiting threads
                        </dd>
                    </>
                )}
                {(expert || (entry.interop !== null && interopWords(entry.interop) !== 'none')) && (
                    <>
                        <dt>COM interop</dt>
                        <dd>{interopWords(entry.interop)}</dd>
                    </>
                )}
                {expert && (
                    <>
                        <dt>SyncBlock</dt>
                        <dd className="mono">{entry.syncBlock ?? 'not read'}</dd>
                        <dt>MonitorHeld</dt>
                        <dd>
                            {entry.monitorHeld === null ? (
                                'not read'
                            ) : (
                                <>
                                    <span className="mono">{count(entry.monitorHeld)}</span>
                                    {formula}
                                </>
                            )}
                        </dd>
                        <dt>Owner Thread object</dt>
                        <dd className="mono">{entry.owner?.threadObject ?? 'none'}</dd>
                        <dt>Owner OS thread ID</dt>
                        <dd className="mono">{entry.owner?.thread == null ? 'none' : `0x${entry.owner.thread.osThreadId.toString(16)}`}</dd>
                    </>
                )}
            </dl>
            {expert && entry.syncBlock !== null && (
                <p className="small">
                    <PlaceLink to={tablePlace(entry.index)}>Entry {entry.index} in the sync block table</PlaceLink>
                </p>
            )}
            {expert && <Sos commands={[`syncblk ${String(entry.index)}`]} />}
        </section>
    );
}
