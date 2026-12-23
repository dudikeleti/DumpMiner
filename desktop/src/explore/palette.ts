import type { PaletteItem } from '../app/Palette';
import type { WhatIsReport } from '../host/protocol';
import { count, csharpNames, type Names } from '../report/format';
import { ask, type ExploreSession } from './explore-session';
import { groupHeadline } from './threads';
import {
    codePlace,
    comparePlace,
    heapListPlace,
    insidePlace,
    isAddress,
    memoryPlace,
    metadataPlace,
    objectPlace,
    queryPlace,
    runtimeTypePlace,
    tabStart,
    threadPlace,
    threadsListPlace,
    tokenPlace,
    typePlace,
    whatIfPlace,
    type Place,
} from './places';
import { needsNothing } from './query-settings';

/** The explorer's views in the Ctrl K palette. */
export function exploreItems(session: ExploreSession | null, go: (place: Place) => void): PaletteItem[] {
    return session === null
        ? []
        : [
              { id: 'view-threads', label: 'Threads: every stack, and the locks threads wait for', group: 'View', run: () => go(tabStart('threads')) },
              { id: 'view-pool', label: 'Thread pool: its threads and queued work items', group: 'View', run: () => go(threadsListPlace('pool')) },
              { id: 'view-timers', label: 'Timers: what each timer calls, and when', group: 'View', run: () => go(threadsListPlace('timers')) },
              { id: 'view-async', label: 'Async calls: the chains of awaits in progress', group: 'View', run: () => go(threadsListPlace('async')) },
              { id: 'view-heap', label: 'Heap: the objects by type', group: 'View', run: () => go(tabStart('heap')) },
              { id: 'view-modules', label: 'Modules: the loaded assemblies and native modules', group: 'View', run: () => go(tabStart('modules')) },
              { id: 'view-whatif', label: 'What a fix would free', group: 'View', run: () => go(whatIfPlace([])) },
              { id: 'view-code', label: "Code: a method's C#, IL and native code", group: 'View', run: () => go(tabStart('code')) },
          ];
}

/** The heap's lists besides its types, which wait for a letter so that the palette opens short. */
function heapListItems(go: (place: Place) => void): PaletteItem[] {
    return [
        { id: 'list-exceptions', label: 'Exceptions on the heap', group: 'Heap', run: () => go(heapListPlace('exceptions')) },
        { id: 'list-finalizer', label: 'Finalizer queue: objects whose finalizers are still to run', group: 'Heap', run: () => go(heapListPlace('finalizer')) },
        { id: 'list-handles', label: 'GC handles', group: 'Heap', run: () => go(heapListPlace('handles')) },
        { id: 'list-segments', label: "The heap's segments", group: 'Heap', run: () => go(heapListPlace('segments')) },
        { id: 'list-strings', label: 'Duplicate strings: text the heap holds more than once', group: 'Heap', run: () => go(heapListPlace('strings')) },
        { id: 'list-sync-blocks', label: 'The sync block table', group: 'Heap', run: () => go(heapListPlace('sync-blocks')) },
        { id: 'list-heap-check', label: 'Heap check: corruption of the heap', group: 'Heap', run: () => go(heapListPlace('heap-check')) },
        { id: 'list-queries', label: 'Queries: find objects by what they hold, or count them by it', group: 'Heap', run: () => go(heapListPlace('queries')) },
        { id: 'list-out-of-memory', label: 'Out of memory: allocations that failed', group: 'Heap', run: () => go(heapListPlace('out-of-memory')) },
    ];
}

/** The queries, and the threads, types and modules the views have read, so that a few letters of a name go there. */
function namedItems(session: ExploreSession, go: (place: Place) => void, names: Names): PaletteItem[] {
    const items: PaletteItem[] = [];
    const threads = session.answer(ask.threads());
    if (threads?.status === 'done') {
        for (const group of threads.result.groups) {
            // The group's headline counts its threads ("2 threads in …"); for one thread of it, its fellows say so.
            const { headline } = groupHeadline(group, names);
            const where = /^(?:\d+ threads?|Thread \d+) (.+)$/u.exec(headline)?.[1];
            for (const thread of group.threads) {
                const others = group.threads.filter((other) => other !== thread).map((other) => String(other.managedThreadId));
                const fellows =
                    others.length === 0
                        ? ''
                        : others.length <= 3
                          ? ` (with ${others.length === 1 ? 'thread' : 'threads'} ${others.join(', ')})`
                          : ` (with ${count(others.length)} other threads)`;
                items.push({
                    id: `thread-${String(thread.managedThreadId)}`,
                    label:
                        where === undefined
                            ? `Thread ${String(thread.managedThreadId)}: ${headline}`
                            : `Thread ${String(thread.managedThreadId)}${fellows} ${where}`,
                    group: 'Thread',
                    run: () => go(threadPlace(thread.managedThreadId)),
                });
            }
        }
    }

    const queries = session.answer(ask.queries());
    if (queries?.status === 'done') {
        for (const ready of queries.result.queries) {
            const name = ready.query.name ?? '';
            items.push({ id: `query-${name}`, label: ready.title, group: 'Query', run: () => go(queryPlace(name, [], needsNothing(ready))) });
        }
    }

    const types = session.answer(ask.types(100, ''));
    if (types?.status === 'done') {
        for (const item of types.result.types?.items ?? []) {
            items.push({ id: `type-${item.type}`, label: `${names.type(item.type)} objects`, group: item.type, run: () => go(typePlace(item.type)) });
        }
    }

    const modules = session.answer(ask.modules());
    if (modules?.status === 'done') {
        for (const module of modules.result.modules) {
            items.push({ id: `module-${module.imageBase}`, label: module.name, group: 'Module', run: () => go({ tab: 'modules', module: module.name }) });
        }
    }

    return items;
}

/**
 * The value the palette looks up with `whatis`: an address or a metadata token (`0x` and at least 4 hexadecimal digits),
 * or a token after a module's file name (`App.dll!0x06000002`); null for other text.
 */
export function whatIsValue(query: string): string | null {
    const text = query.trim();
    return /^(?:[^\s!]+\.(?:dll|exe)!)?0x[0-9a-f]{4,16}$/i.test(text) ? text.replace(/0x[0-9a-f]+$/i, (hex) => hex.toLowerCase()) : null;
}

/** Looks up what the typed value is, once the user stops typing, or which queries there are; the palette shows the answer when it comes. */
export function lookUpQuery(session: ExploreSession | null, query: string): void {
    const value = whatIsValue(query);
    if (session !== null && query.trim() !== '') {
        session.ask(value === null ? ask.queries() : ask.whatis(value));
    }
}

/**
 * Entries made from what the user typed: an address or a metadata token says what it is in the dump and goes there, two
 * addresses compare their objects, a number shows that thread, and any text looks among the heap's lists, the
 * queries, and the threads, types and modules read so far. Those wait for a letter, so that the palette opens short.
 */
export function queryItems(session: ExploreSession | null, query: string, go: (place: Place) => void, names: Names = csharpNames): PaletteItem[] {
    const text = query.trim();
    if (session === null || text === '') {
        return [];
    }

    const pair = /^(0x[0-9a-f]+)[\s,]+(0x[0-9a-f]+)$/i.exec(text);
    if (pair?.[1] !== undefined && pair[2] !== undefined) {
        const [left, right] = [pair[1].toLowerCase(), pair[2].toLowerCase()];
        return [
            {
                id: `compare-${left}-${right}`,
                label: `Compare the objects at ${left} and ${right}`,
                group: 'Object',
                made: true,
                run: () => go(comparePlace(left, right)),
            },
        ];
    }

    const value = whatIsValue(text);
    const answer = value === null ? undefined : session.answer(ask.whatis(value));
    if (value !== null && answer?.status === 'done') {
        return whatIsItems(answer.result, go);
    }

    if (/^0x[0-9a-f]+$/i.test(text) || value !== null) {
        const address = text.toLowerCase();
        // Until the lookup answers, or when it fails: what an address usually is.
        const guesses: PaletteItem[] = value?.includes('!')
            ? [{ id: `code-${value}`, label: `Open the method or type ${value}`, group: 'Code', made: true, run: () => go(codePlace(value)) }]
            : [
                  { id: `object-${address}`, label: `Open the object at ${address}`, group: 'Object', made: true, run: () => go(objectPlace(address)) },
                  { id: `code-${address}`, label: `Open the method whose code is at ${address}`, group: 'Code', made: true, run: () => go(codePlace(address)) },
                  readMemoryItem(address, go),
              ];
        const looking =
            answer?.status === 'running' || (value !== null && answer === undefined)
                ? [{ id: `whatis-${value ?? address}`, label: `Finding what ${value ?? address} is…`, group: 'Looking up', made: true, run: () => undefined }]
                : answer?.status === 'failed'
                  ? [
                        {
                            id: `whatis-${value ?? address}`,
                            label: `Could not find what ${value ?? address} is: ${answer.message}`,
                            group: 'Looking up',
                            made: true,
                            run: () => undefined,
                        },
                    ]
                  : [];
        return [...guesses, ...looking];
    }

    const named = [...heapListItems(go), ...namedItems(session, go, names)];
    if (/^\d+$/.test(text) && session.answer(ask.threads())?.status !== 'done') {
        const id = Number(text);
        return [{ id: `thread-${text}`, label: `Thread ${text}`, group: 'Thread', made: true, run: () => go(threadPlace(id)) }, ...named];
    }

    return named;
}

/** What the dump says a value is, each meaning going to the view that shows it; a meaning no view shows says so and stays. */
export function whatIsItems(report: WhatIsReport, go: (place: Place) => void): PaletteItem[] {
    // A metadata token is not an address, though it is written as one.
    const memory = isAddress(report.value) && !report.meanings.some((m) => m.kind === 'metadata-token') ? [readMemoryItem(report.value, go)] : [];
    if (report.meanings.length === 0) {
        const nothing = report.notes[0] ?? 'no object, method table, method, code, module, stack, GC handle or loader heap is at it.';
        return [
            {
                id: `whatis-${report.value}`,
                label: `Nothing of the dump is at ${report.value}: ${nothing}`,
                group: 'Not in the dump',
                made: true,
                run: () => undefined,
            },
            ...memory,
        ];
    }

    return [
        ...report.meanings.map((meaning, index) => {
            const [group, place] = meaningPlace(meaning);
            return {
                id: `whatis-${report.value}-${String(index)}`,
                label: `${report.value}: ${meaning.description}`,
                group,
                made: true,
                run: () => (place === null ? undefined : go(place)),
            };
        }),
        ...memory,
    ];
}

function readMemoryItem(address: string, go: (place: Place) => void): PaletteItem {
    return { id: `memory-${address}`, label: `Read the memory at ${address}`, group: 'Memory', made: true, run: () => go(memoryPlace(address)) };
}

type Meaning = WhatIsReport['meanings'][number];

/** The view that shows what a value is, and the palette's group for it; null when no view shows it. */
export function meaningPlace(meaning: Meaning): [string, Place | null] {
    switch (meaning.kind) {
        case 'inside-object':
            // An address inside an object opens its memory layout at the byte it points to.
            return [
                'Object',
                meaning.objectAddress === null
                    ? null
                    : meaning.offset === null
                      ? objectPlace(meaning.objectAddress)
                      : insidePlace(meaning.objectAddress, meaning.offset),
            ];
        case 'object-start':
        case 'handle':
            return ['Object', meaning.objectAddress === null ? null : objectPlace(meaning.objectAddress)];
        case 'method-table':
            return ['Runtime', meaning.methodTable === null ? null : runtimeTypePlace(meaning.methodTable)];
        case 'method-desc':
        case 'native-code':
            return ['Code', meaning.method?.methodDesc == null ? null : codePlace(meaning.method.methodDesc)];
        case 'metadata-token':
            return meaning.module === null || meaning.token === null
                ? ['Metadata', null]
                : meaning.member === 'method'
                  ? ['Code', codePlace(`${meaning.module}!${meaning.token}`)]
                  : meaning.member === 'type'
                    ? ['Metadata', metadataPlace(`${meaning.module}!${meaning.token}`)]
                    : ['Metadata', tokenPlace(`${meaning.module}!${meaning.token}`)];
        case 'module-image':
        case 'runtime-module':
            return ['Module', { tab: 'modules', module: meaning.module }];
        case 'thread':
        case 'stack':
            return ['Thread', meaning.thread === null ? null : threadPlace(meaning.thread)];
        case 'free':
        case 'heap-segment':
            return ['Heap', heapListPlace('segments')];
        case 'domain':
        case 'loader-heap':
            return ['Runtime', { tab: 'modules', module: null }];
        default:
            return ['Found', null];
    }
}
