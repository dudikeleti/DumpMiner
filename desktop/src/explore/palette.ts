import type { PaletteItem } from '../app/Palette';
import { shortName } from '../report/format';
import { ask, type ExploreSession } from './explore-session';
import { groupHeadline } from './threads';
import { codePlace, comparePlace, heapListPlace, objectPlace, tabStart, threadPlace, typePlace, whatIfPlace, type Place } from './places';

/** The explorer's views in the Ctrl K palette. */
export function exploreItems(session: ExploreSession | null, go: (place: Place) => void): PaletteItem[] {
    return session === null
        ? []
        : [
              { id: 'view-threads', label: 'Threads: every stack, and the locks threads wait for', group: 'View', run: () => go(tabStart('threads')) },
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
    ];
}

/** The threads, types and modules the views have read, so that a few letters of a name go there. */
function namedItems(session: ExploreSession, go: (place: Place) => void): PaletteItem[] {
    const items: PaletteItem[] = [];
    const threads = session.answer(ask.threads());
    if (threads?.status === 'done') {
        for (const group of threads.result.groups) {
            for (const thread of group.threads) {
                items.push({
                    id: `thread-${String(thread.managedThreadId)}`,
                    label: `Thread ${String(thread.managedThreadId)}: ${groupHeadline(group).headline}`,
                    group: 'Thread',
                    run: () => go(threadPlace(thread.managedThreadId)),
                });
            }
        }
    }

    const types = session.answer(ask.types(100, ''));
    if (types?.status === 'done') {
        for (const item of types.result.types?.items ?? []) {
            items.push({ id: `type-${item.type}`, label: `${shortName(item.type)} objects`, group: item.type, run: () => go(typePlace(item.type)) });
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
 * Entries made from what the user typed: an address opens the object or the method there, two addresses compare their
 * objects, a number shows that thread, and any text looks among the heap's lists and the threads, types and modules
 * read so far. Those wait for a letter, so that the palette opens short.
 */
export function queryItems(session: ExploreSession | null, query: string, go: (place: Place) => void): PaletteItem[] {
    const text = query.trim();
    if (session === null || text === '') {
        return [];
    }

    const pair = /^(0x[0-9a-f]+)[\s,]+(0x[0-9a-f]+)$/i.exec(text);
    if (pair?.[1] !== undefined && pair[2] !== undefined) {
        const [left, right] = [pair[1].toLowerCase(), pair[2].toLowerCase()];
        return [
            { id: `compare-${left}-${right}`, label: `Compare the objects at ${left} and ${right}`, group: 'Object', run: () => go(comparePlace(left, right)) },
        ];
    }

    if (/^0x[0-9a-f]+$/i.test(text)) {
        const address = text.toLowerCase();
        return [
            { id: `object-${address}`, label: `Open the object at ${address}`, group: 'Object', run: () => go(objectPlace(address)) },
            { id: `code-${address}`, label: `Open the method whose code is at ${address}`, group: 'Code', run: () => go(codePlace(address)) },
        ];
    }

    const named = [...heapListItems(go), ...namedItems(session, go)];
    if (/^\d+$/.test(text) && session.answer(ask.threads())?.status !== 'done') {
        const id = Number(text);
        return [{ id: `thread-${text}`, label: `Thread ${text}`, group: 'Thread', run: () => go(threadPlace(id)) }, ...named];
    }

    return named;
}
