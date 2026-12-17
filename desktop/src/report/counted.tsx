import type { AnalysisReport } from '../host/protocol';
import { heapListPlace, threadsListPlace, type Place } from '../explore/places';
import { ObjectLink } from '../explore/links';
import { count } from './format';
import { TypeName } from './names';

type Counter = Extract<AnalysisReport['evidence'][string], { kind: 'counter' }>;

/** Where the explorer lists every instance behind a counter with its raw state, and the SOS command that prints the same. */
export interface CounterLead {
    readonly to: Place;
    readonly label: string;
    readonly sos: readonly string[];
    /** Where SOS's numbers or the command's reach differ from the view's. */
    readonly note?: string;
}

const POOL: CounterLead = {
    to: threadsListPlace('pool'),
    label: 'The thread pool: its counters, its threads and every queued work item',
    sos: ['threadpool -wi'],
};
// What the thread pool's hill climbing changed, which only its log keeps.
const POOL_LOG: CounterLead = { ...POOL, sos: ['threadpool -hc'] };
const TIMERS: CounterLead = { to: threadsListPlace('timers'), label: 'The timers: what each one calls, when it is due and how often', sos: ['timerinfo'] };
const ASYNC: CounterLead = { to: threadsListPlace('async'), label: 'The async calls: each chain of awaits and the task it waits for', sos: ['dumpasync'] };
const FINALIZER: CounterLead = { to: heapListPlace('finalizer'), label: 'The objects ready for finalization', sos: ['finalizequeue'] };
const EXCEPTIONS = {
    to: heapListPlace('exceptions'),
    label: 'The exceptions on the heap: those that threads are throwing first, then the live ones, then garbage',
} as const;
const STACKS: CounterLead = { to: threadsListPlace(null), label: 'The threads, grouped by identical stacks', sos: ['pstacks'] };
const LOH: CounterLead = {
    to: heapListPlace('types'),
    label: 'The heap by type: count all objects of the large object heap to see its free space',
    sos: ['dumpheap -stat -gen loh'],
    note: 'SOS counts the free space as objects of the type Free.',
};
const NATIVE: CounterLead = {
    to: { tab: 'memory' },
    label: "The process's memory, by what holds it",
    sos: ['maddress -summary'],
    note: 'maddress runs in WinDbg and cdb, not in dotnet-dump.',
};

/** The counters a rule writes that the explorer lists one by one, by the counter's name. */
const LEADS: Readonly<Partial<Record<string, CounterLead>>> = {
    'queued-work-items': POOL,
    'thread-pool-threads': POOL,
    'running-thread-pool-threads': POOL,
    'thread-pool-minimum-threads': POOL,
    'thread-pool-maximum-threads': POOL,
    'thread-pool-cpu-utilization': POOL,
    'thread-pool-starvation-adjustments': { ...POOL_LOG, note: 'They are the Starvation entries that threadpool -hc lists.' },
    'thread-pool-blocking-adjustments': {
        ...POOL_LOG,
        note: 'They are the CooperativeBlocking entries that threadpool -hc lists, those that raise the thread count.',
    },
    'objects-kept-alive-by-timers': TIMERS,
    'bytes-kept-alive-by-timers': TIMERS,
    'sleeps-read-outside-the-dump': ASYNC,
    'sleeps-not-checked': ASYNC,
    'runtime-async-waits-not-followed': ASYNC,
    'waits-past-the-limit': ASYNC,
    'threads-throwing': { ...EXCEPTIONS, sos: ['clrthreads'], note: 'clrthreads names the exception each thread throws in its last column.' },
    'live-exceptions': { ...EXCEPTIONS, sos: ['dumpexceptions -live'] },
    'dropped-exceptions': { ...EXCEPTIONS, sos: ['dumpexceptions -dead'] },
    'threads-with-one-stack': STACKS,
    'threads-waiting-for-the-lock': STACKS,
    'finalization-queue-length': FINALIZER,
    'finalization-queue-objects': FINALIZER,
    'loh-free-bytes': LOH,
    'loh-free-percent': LOH,
    'share-of-managed-heap': LOH,
    'loh-holes': LOH,
    'largest-loh-hole-bytes': LOH,
    'objects-between-holes': LOH,
    'pinned-objects-between-holes': LOH,
    'unclaimed-native-bytes': NATIVE,
    'share-of-private-memory': NATIVE,
    'managed-heap-bytes': NATIVE,
    'largest-unclaimed-block-bytes': NATIVE,
    'native-allocations-of-one-size': NATIVE,
    'unreferenced-native-bytes': NATIVE,
    'native-memory-held-by-type': NATIVE,
};

/** Where the explorer lists what a counter counts; undefined for a counter it has no list for. */
export const leadOf = (counter: Counter): CounterLead | undefined => LEADS[counter.name];

/** The SOS commands that show what a counter counts: its list's command, then the first object it names. */
export function counterSos(counter: Counter): string[] {
    const first = counter.objects?.[0];
    return [...(leadOf(counter)?.sos ?? []), ...(first === undefined ? [] : [`dumpobj ${first.address}`])];
}

/** The objects a counter counts, the first ones by address, each a link to its object. */
export function CountedObjects({ counter }: { counter: Counter }) {
    const objects = counter.objects ?? [];
    if (objects.length === 0) {
        return null;
    }

    const types = new Set(objects.map((o) => o.type));
    const only = types.size === 1 ? objects[0]?.type : undefined;
    const which =
        objects.length < counter.value
            ? `The first ${count(objects.length)} of the ${count(counter.value)} by address`
            : objects.length === 1
              ? 'The object'
              : `All ${count(objects.length)}`;
    return (
        <>
            <p>
                {which}
                {only !== undefined && (
                    <>
                        , {objects.length === 1 ? 'a' : 'each a'}{' '}
                        <span className="mono">
                            <TypeName type={only} />
                        </span>
                    </>
                )}
                . Each opens its object: its fields and what keeps it alive.
            </p>
            <ul className="plain value-grid">
                {objects.map((o) => (
                    <li key={o.address}>
                        <ObjectLink address={o.address} />
                        {only === undefined && (
                            <span className="small mute">
                                {' '}
                                <TypeName type={o.type} />
                            </span>
                        )}
                    </li>
                ))}
            </ul>
        </>
    );
}
