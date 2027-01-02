import type { AnalysisReport } from '../host/protocol';
import { useExpert } from '../app/expert';
import { heapListPlace, memoryPlace, threadsListPlace, type Place } from '../explore/places';
import { ObjectLink, PlaceLink } from '../explore/links';
import { bytes, count, exactBytes } from './format';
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

const MODULES: CounterLead = {
    to: { tab: 'modules', module: null },
    label: 'The assemblies that the process has loaded, each with its file and size',
    sos: ['clrmodules'],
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
    'assembly-copies': MODULES,
    'unused-assembly-copies': MODULES,
    'unused-assembly-bytes': MODULES,
};

const ALLOCATIONS_NOTE =
    "dotnet-dump runs db and dq as written; WinDbg and cdb take db <address> L40 and dq <start> L2. glibc's header records the chunk's size with 2 added, the flag of a chunk it mapped by itself; a Windows heap's large block records the bytes committed for it at +0x20.";

/**
 * Where the explorer lists what a counter counts; undefined for a counter it has no list for. A counter of native
 * allocations leads to the process's memory, and its SOS commands read the first allocation, which maddress does not list.
 */
export const leadOf = (counter: Counter): CounterLead | undefined =>
    (counter.allocations?.length ?? 0) > 0 ? { ...NATIVE, sos: [], note: ALLOCATIONS_NOTE } : LEADS[counter.name];

/**
 * The SOS commands that show what a counter counts: its list's command, then the first object it names; for allocations
 * of native memory, which maddress does not list, the bytes of the first one and the allocator's header in front of it.
 */
export function counterSos(counter: Counter): string[] {
    const allocation = counter.allocations?.[0];
    if (allocation !== undefined) {
        return [`db -c 64 ${allocation.address}`, ...(allocation.start === allocation.address ? [] : [`dq -c 2 ${allocation.start}`])];
    }

    const first = counter.objects?.[0];
    return [...(leadOf(counter)?.sos ?? []), ...(first === undefined ? [] : [`dumpobj ${first.address}`])];
}

/** The most allocations a counter lists, as the engine keeps them. */
const MAX_ALLOCATIONS = 20;

/**
 * The allocations of native memory a counter counts, the first ones by address: each the address the program got from
 * the allocator, which opens the memory from the allocator's header in front of it.
 */
function CountedAllocations({ counter }: { counter: Counter }) {
    const expert = useExpert();
    const allocations = counter.allocations ?? [];
    if (allocations.length === 0) {
        return null;
    }

    // A counter of allocations counts them; another, such as one of bytes, lists at most the first ones.
    const total = counter.unit === 'count' ? counter.value : undefined;
    const which =
        total !== undefined && allocations.length < total
            ? `The first ${count(allocations.length)} of the ${count(total)} by address`
            : total === undefined && allocations.length >= MAX_ALLOCATIONS
              ? `The first ${count(allocations.length)} by address`
              : allocations.length === 1
                ? 'The allocation'
                : `All ${count(allocations.length)}`;
    return (
        <>
            <p>{which}, each at the address the program got from the allocator. Each opens the memory from the allocator's header in front of it.</p>
            <ul className="plain value-grid">
                {allocations.map((a) => (
                    <li key={a.start}>
                        <PlaceLink to={memoryPlace(a.start)}>{a.address}</PlaceLink>
                        <span className="small mute">
                            {' '}
                            {expert ? exactBytes(a.sizeBytes) : bytes(a.sizeBytes)}
                            {expert && a.start !== a.address ? `, from ${a.start}` : ''}
                        </span>
                    </li>
                ))}
            </ul>
        </>
    );
}

/** What a counter counts, the first ones by address: its objects, each a link to its object, or its native allocations. */
export const CountedObjects = ({ counter }: { counter: Counter }) => (
    <>
        <Objects counter={counter} />
        <CountedAllocations counter={counter} />
    </>
);

function Objects({ counter }: { counter: Counter }) {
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
