import type { Generation, HeapQueryGroup, Liveness, MemoryUnit } from '../host/protocol';
import { csharpNames, type Names } from '../report/format';
import type { HeapFilter } from './explore-session';

/**
 * Where in the heap view the user is: a type's objects, one object, what cutting references would free, one of the
 * runtime's lists of heap objects: exceptions, the finalizer queue, GC handles, the heap's segments, duplicate strings,
 * the sync block table, the check of the heap for corruption and the allocations that failed for lack of memory, the
 * heap queries, or a range of the process's memory.
 */
export type HeapPlace =
    | { readonly kind: 'types' }
    | {
          readonly kind: 'objects';
          readonly type: string;
          readonly skip: number;
          /** The objects of one method table of the type, as the types listed by method table lead to them. */
          readonly methodTable?: string;
          /** The dead objects, or all of them, rather than the live ones. */
          readonly liveness?: Exclude<Liveness, 'live'>;
          /** Only the objects of this part of the heap. */
          readonly generation?: Generation;
      }
    /**
     * `graph` true draws the object's references as a graph rather than listing its fields; `layout` true draws its bytes
     * as they lie in memory, and `at` marks the byte, from the object's address, that a reference into the object points to.
     */
    | {
          readonly kind: 'object';
          readonly address: string;
          readonly elementOffset: number;
          readonly graph?: true;
          readonly layout?: true;
          readonly at?: number;
      }
    | { readonly kind: 'whatif'; readonly cuts: readonly string[] }
    | { readonly kind: 'compare'; readonly left: string; readonly right: string; readonly elementOffset: number }
    | { readonly kind: 'exceptions'; readonly skip: number }
    | { readonly kind: 'finalizer'; readonly skip: number }
    | { readonly kind: 'handles'; readonly skip: number }
    | { readonly kind: 'segments' }
    /** `liveness` counts the dead strings, or all of them, rather than the live ones. */
    | { readonly kind: 'strings'; readonly skip: number; readonly liveness?: Exclude<Liveness, 'live'> }
    /** `heldOnly` lists only the entries whose monitor a thread holds. */
    | { readonly kind: 'sync-blocks'; readonly skip: number; readonly heldOnly?: true }
    | { readonly kind: 'heap-check'; readonly skip: number }
    | { readonly kind: 'out-of-memory' }
    /** The heap queries that come with DumpMiner, to pick one from. */
    | { readonly kind: 'queries' }
    | QueryPlace
    /** The memory from an address on, shown as `unit`; `mark` marks an object's bytes in it. */
    | { readonly kind: 'memory'; readonly address: string; readonly unit: MemoryUnit; readonly mark?: MemoryMark };

/**
 * One of the heap queries: `set` is what its form holds, as `name=value`, and `asked` what the answer under it was asked
 * with; without it the query waits for what it needs. `group` lists the objects of one group of that answer.
 */
export interface QueryPlace {
    readonly kind: 'query';
    readonly ready: string;
    readonly set: readonly string[];
    readonly asked?: readonly string[];
    readonly group?: HeapQueryGroup;
    readonly skip: number;
}

/** An object's bytes, which a memory view marks: from its header word in front of it, as many as its size. */
export interface MemoryMark {
    readonly object: string;
    readonly start: string;
    readonly length: number;
}

/** The heap's lists, which the heap view leads to from each of them. */
export type HeapList = Extract<
    HeapPlace['kind'],
    'types' | 'exceptions' | 'finalizer' | 'handles' | 'segments' | 'strings' | 'sync-blocks' | 'heap-check' | 'out-of-memory' | 'queries'
>;

/** Where a list of the heap starts. */
export const heapListPlace = (list: HeapList): Place => ({
    tab: 'heap',
    heap: list === 'types' || list === 'segments' || list === 'out-of-memory' || list === 'queries' ? { kind: list } : { kind: list, skip: 0 },
});

/** One of the heap queries with some of its parameters filled in, asked at once when `ask` says that it needs no more. */
export const queryPlace = (ready: string, set: readonly string[] = [], ask = false): Place => ({
    tab: 'heap',
    heap: { kind: 'query', ready, set, ...(ask ? { asked: set } : {}), skip: 0 },
});

/** What the threads view shows besides the threads' stacks: the thread pool, the timers, and the chains of async calls. */
export type ThreadsList = 'pool' | 'timers' | 'async';

/** Where a list of the threads view starts: its first page, or the threads' stacks for null. */
export const threadsListPlace = (list: ThreadsList | null, skip = 0): Place =>
    list === null
        ? { tab: 'threads', thread: null }
        : skip === 0
          ? { tab: 'threads', thread: null, view: list }
          : { tab: 'threads', thread: null, view: list, skip };

/**
 * A place in the views of one dump, which back and forward return to. Every address, type, thread and module the page
 * shows is a way to one of these.
 */
export type Place =
    | { readonly tab: 'report' }
    /** `owners` 'list' lists what keeps the objects alive rather than drawing it as a treemap. */
    | { readonly tab: 'memory'; readonly owners?: 'list' }
    /** `changes` 'table' lists what grew rather than drawing it; `measure` 'bytes' draws the bytes rather than the number of objects. */
    | { readonly tab: 'compare'; readonly changes?: 'table'; readonly measure?: 'bytes' }
    /**
     * `locks` 'table' lists the locks threads wait for as a table rather than drawing them. `view` shows, in place of the
     * threads' stacks, the thread pool, the timers or the chains of async calls, from the item `skip`.
     */
    | { readonly tab: 'threads'; readonly thread: number | null; readonly locks?: 'table'; readonly view?: ThreadsList; readonly skip?: number }
    | { readonly tab: 'heap'; readonly heap: HeapPlace }
    /**
     * A module, or with `metadata`, what a module defines or one type's members, by the module's file name or
     * `Module.dll!Type`; with `runtime`, what the runtime keeps of a type, by its method table; with `token`, what a
     * metadata token names, as `Module.dll!0x11000002`.
     */
    | { readonly tab: 'modules'; readonly module: string | null; readonly metadata?: string; readonly runtime?: string; readonly token?: string }
    /**
     * A method, by its descriptor, an address in its native code or `Module.dll!0x06…`, or a type by its full name; null
     * before one is opened. `at` marks the C# made from that offset in the method's IL. With `usages`, the code that sets
     * and uses a member: `Module.dll!0x04000012`, or its name; `skip` leaves out the first places of each kind.
     */
    | { readonly tab: 'code'; readonly target: string | null; readonly at?: number; readonly usages?: undefined }
    | { readonly tab: 'code'; readonly target: string; readonly usages: true; readonly skip?: number };

export type Tab = Place['tab'];

export const TABS: readonly Tab[] = ['report', 'memory', 'compare', 'threads', 'heap', 'modules', 'code'];

export const isTab = (key: unknown): key is Tab => TABS.includes(key as Tab);

/** Where a tab opens the first time. */
export function tabStart(tab: Tab): Place {
    switch (tab) {
        case 'threads':
            return { tab, thread: null };
        case 'heap':
            return { tab, heap: { kind: 'types' } };
        case 'modules':
            return { tab, module: null };
        case 'code':
            return { tab, target: null };
        default:
            return { tab };
    }
}

export const objectPlace = (address: string): Place => ({ tab: 'heap', heap: { kind: 'object', address, elementOffset: 0 } });

/**
 * The memory layout of an object with the byte marked that an address inside it points to, as a ref, a ref return or a
 * span does: `at` bytes from the object's address, negative in its header.
 */
export const insidePlace = (object: string, at: number): Place => ({
    tab: 'heap',
    heap: { kind: 'object', address: object, elementOffset: 0, layout: true, at },
});

/** How far an address is from an object's address. */
export const offsetFrom = (object: string, address: string): number => Number(BigInt(address) - BigInt(object));

export const typePlace = (type: string): Place => ({ tab: 'heap', heap: { kind: 'objects', type, skip: 0 } });

/** The objects of a type, or of one of its method tables, that a filter counts, from the first page. */
export const objectsPlace = (type: string, { liveness, generation }: HeapFilter, methodTable: string | null = null): Place => ({
    tab: 'heap',
    heap: {
        kind: 'objects',
        type,
        skip: 0,
        ...(methodTable === null ? {} : { methodTable: methodTable.toLowerCase() }),
        ...(liveness === 'live' ? {} : { liveness }),
        ...(generation === null ? {} : { generation }),
    },
});

/** The filter of a place of a type's objects. */
export const filterOf = (place: Extract<HeapPlace, { kind: 'objects' }>): HeapFilter => ({
    liveness: place.liveness ?? 'live',
    generation: place.generation ?? null,
});

/** A part of the heap, as a place names it after "in". */
export const PART_WORDS: Readonly<Record<Generation, string>> = {
    gen0: 'generation 0',
    gen1: 'generation 1',
    gen2: 'generation 2',
    large: 'the large object heap',
    pinned: 'the pinned object heap',
    frozen: 'the frozen object heap',
};

export const threadPlace = (thread: number): Place => ({ tab: 'threads', thread });

/** The process's memory from an address on, as bytes unless another unit is given, with an object's bytes marked. */
export const memoryPlace = (address: string, unit: MemoryUnit = 'bytes', mark?: MemoryMark): Place => ({
    tab: 'heap',
    heap: { kind: 'memory', address: address.toLowerCase(), unit, ...(mark === undefined ? {} : { mark }) },
});

export const whatIfPlace = (cuts: readonly string[]): Place => ({ tab: 'heap', heap: { kind: 'whatif', cuts } });

/**
 * What a module defines and references, by its file name, or one type's members, as `Module.dll!Namespace.Type` or
 * `Module.dll!0x02…`.
 */
export const metadataPlace = (target: string): Place => ({ tab: 'modules', module: moduleOf(target), metadata: target });

/** What the runtime keeps of a type: its method table's slots, interface map and static fields, by its method table. */
export const runtimeTypePlace = (methodTable: string): Place => ({ tab: 'modules', module: null, runtime: methodTable.toLowerCase() });

/** What a metadata token names, by the module's file name and the token: `Module.dll!0x11000002`. */
export const tokenPlace = (value: string): Place => ({ tab: 'modules', module: null, token: value });

/**
 * The place that shows what a `Module.dll!0x…` value names best: a method's code, a type's members, or what the token
 * names.
 */
export function tokenValuePlace(value: string): Place {
    const table = /!0x([0-9a-f]{2})/i.exec(value)?.[1]?.toLowerCase();
    return table === '06' ? codePlace(value) : table === '02' ? metadataPlace(value) : tokenPlace(value);
}

/** The module a metadata target names: the part before `!`, or the whole of a module's file name. */
export const moduleOf = (target: string): string => (target.includes('!') ? target.slice(0, target.indexOf('!')) : target);

/** Two objects side by side, what sets them apart first. */
export const comparePlace = (left: string, right: string): Place => ({
    tab: 'heap',
    heap: { kind: 'compare', left: left.toLowerCase(), right: right.toLowerCase(), elementOffset: 0 },
});

/**
 * A method's code, by its descriptor, an address in its native code or its token in a module, or a type's C#, by its full
 * name; `at` marks the C# made from an offset in the method's IL.
 */
export const codePlace = (target: string, at?: number): Place => ({
    tab: 'code',
    target: isAddress(target) ? target.toLowerCase() : target,
    ...(at === undefined ? {} : { at }),
});

/** The code that sets and uses a member, from a page of its places on: by its token in a module, or as the user typed it. */
export const usagesPlace = (target: string, skip = 0): Place => ({ tab: 'code', target, usages: true, ...(skip === 0 ? {} : { skip }) });

export const isAddress = (text: string): boolean => /^0x[0-9a-f]+$/i.test(text);

/** A type's code by its name as the view writes it; a method's by its metadata token, which names it only with the dump open. */
function codeName(target: string, names: Names): string {
    const bang = target.indexOf('!');
    const name = target.slice(bang + 1);
    return isAddress(name) ? `the method ${name} of ${target.slice(0, bang)}` : `the code of ${names.type(name)}`;
}

/** A member by its name as the view writes it; one named by its metadata token by that. */
export function memberWords(target: string, names: Names): string {
    const bang = target.indexOf('!');
    const name = target.slice(bang + 1);
    return isAddress(name) ? (bang < 0 ? `the method ${name}` : `${name} of ${target.slice(0, bang)}`) : names.member(name);
}

/**
 * A type's definition as the decompiler names it, from its name as the dump does: `Cache<System.String>+Entry<Item>`
 * is `Cache`1+Entry`1`. Null for an array, whose type has no source.
 */
export function typeDefinition(type: string): string | null {
    let name = '';
    let depth = 0;
    let args = 0;
    for (const c of type) {
        if (c === '<') {
            depth++;
            if (depth === 1) {
                args = 1;
            }
        } else if (c === '>') {
            depth--;
            if (depth === 0) {
                name += `\`${String(args)}`;
            }
        } else if (depth === 0) {
            if (c === '[') {
                return null;
            }

            name += c;
        } else if (depth === 1 && c === ',') {
            args++;
        }
    }

    return depth === 0 && name !== '' ? name : null;
}

/** The C# of a type, by its name as the dump writes it; null for a type without source, such as an array. */
export function typeCodePlace(type: string): Place | null {
    const definition = typeDefinition(type);
    return definition === null ? null : codePlace(definition);
}

const samePlace = (a: Place, b: Place): boolean => JSON.stringify(a) === JSON.stringify(b);

/** A place in words, as back and forward name where they go. */
export function describePlace(place: Place, names: Names = csharpNames): string {
    switch (place.tab) {
        case 'report':
            return 'the report';
        case 'memory':
            return 'the memory view';
        case 'compare':
            return 'the comparison';
        case 'threads':
            return place.view === 'pool'
                ? 'the thread pool'
                : place.view === 'timers'
                  ? 'the timers'
                  : place.view === 'async'
                    ? 'the async calls'
                    : place.thread === null
                      ? 'the threads'
                      : `thread ${String(place.thread)}`;
        case 'modules':
            return place.token !== undefined
                ? `the metadata token ${place.token}`
                : place.runtime !== undefined
                  ? `the method table ${place.runtime}`
                  : place.metadata !== undefined
                    ? place.metadata.includes('!')
                        ? `the members of ${names.type(place.metadata.slice(place.metadata.indexOf('!') + 1))}`
                        : `the types of ${place.metadata}`
                    : place.module === null
                      ? 'the modules'
                      : `module ${place.module}`;
        case 'code':
            return place.usages === true
                ? `the code that uses ${memberWords(place.target, names)}`
                : place.target === null
                  ? 'the code view'
                  : isAddress(place.target)
                    ? `the method at ${place.target}`
                    : codeName(place.target, names);
        case 'heap':
            switch (place.heap.kind) {
                case 'types':
                    return 'the heap by type';
                case 'objects':
                    return [
                        `the ${place.heap.liveness === 'dead' ? 'dead ' : ''}${names.type(place.heap.type)} objects`,
                        place.heap.methodTable === undefined ? '' : ` of method table ${place.heap.methodTable}`,
                        place.heap.generation === undefined ? '' : ` in ${PART_WORDS[place.heap.generation]}`,
                        place.heap.liveness === 'all' ? ', live and dead' : '',
                    ].join('');
                case 'object':
                    return `the object at ${place.heap.address}`;
                case 'whatif':
                    return 'what a fix would free';
                case 'compare':
                    return `the objects at ${place.heap.left} and ${place.heap.right}`;
                case 'exceptions':
                    return 'the exceptions on the heap';
                case 'finalizer':
                    return 'the finalizer queue';
                case 'handles':
                    return 'the GC handles';
                case 'segments':
                    return "the heap's segments";
                case 'strings':
                    return 'the duplicate strings';
                case 'sync-blocks':
                    return 'the sync block table';
                case 'heap-check':
                    return 'the check of the heap for corruption';
                case 'out-of-memory':
                    return 'the allocations that failed for lack of memory';
                case 'queries':
                    return 'the queries';
                case 'query':
                    return `${place.heap.group === undefined ? '' : 'a group of '}the query ${place.heap.ready.replaceAll('-', ' ')}`;
                case 'memory':
                    return `the memory at ${place.heap.address}`;
            }
    }
}

export interface NavigationState {
    readonly current: Place;
    /** Whether the move here takes focus to the view, as a link does; a tab keeps focus on itself. */
    readonly focus: boolean;
    /** Where back goes; null when there is nowhere to go back to. */
    readonly back: Place | null;
    readonly forward: Place | null;
}

const LIMIT = 200;

/**
 * The places the user went to in the views of one dump, in order, so that back and forward work as in a browser. A
 * tab opens where the user last was in it.
 */
export class Navigation {
    readonly #listeners = new Set<() => void>();
    #places: Place[];
    #index = 0;
    readonly #lastInTab = new Map<Tab, Place>();
    #focus = false;
    #state: NavigationState;

    constructor(start: Place = { tab: 'report' }) {
        this.#places = [start];
        this.#state = this.#snapshot();
        this.#lastInTab.set(start.tab, start);
    }

    get current(): Place {
        return this.#state.current;
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    readonly getSnapshot = (): NavigationState => this.#state;

    /**
     * Goes to a place; the places after the current one are forgotten, as in a browser. `focus` false keeps focus where
     * it is, as on a tab the user picked.
     */
    go(place: Place, focus = true): void {
        if (samePlace(place, this.current)) {
            return;
        }

        this.#places = [...this.#places.slice(0, this.#index + 1), place].slice(-LIMIT);
        this.#index = this.#places.length - 1;
        this.#changed(focus);
    }

    /** Changes the current place without a step back to the one before, as turning a page of a list does. */
    replace(place: Place): void {
        if (samePlace(place, this.current)) {
            return;
        }

        this.#places[this.#index] = place;
        this.#changed(false);
    }

    /** Where a tab opens: where the user last was in it. */
    placeInTab(tab: Tab): Place {
        return this.#lastInTab.get(tab) ?? tabStart(tab);
    }

    back(): void {
        if (this.#index > 0) {
            this.#index--;
            this.#changed(true);
        }
    }

    forward(): void {
        if (this.#index < this.#places.length - 1) {
            this.#index++;
            this.#changed(true);
        }
    }

    #snapshot(): NavigationState {
        const current = this.#places[this.#index] ?? { tab: 'report' };
        return { current, focus: this.#focus, back: this.#places[this.#index - 1] ?? null, forward: this.#places[this.#index + 1] ?? null };
    }

    #changed(focus: boolean): void {
        this.#focus = focus;
        this.#state = this.#snapshot();
        this.#lastInTab.set(this.#state.current.tab, this.#state.current);
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
