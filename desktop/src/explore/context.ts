import { createContext, useContext, useEffect, useState, useSyncExternalStore } from 'react';
import type { Answer, ExploreSession, Query, ResultOf } from './explore-session';
import type { Place } from './places';

/** The views of the dump on screen: where a link goes, and the requests the explorer makes. */
export interface Explorer {
    /** Goes to a place, which takes focus there unless `focus` is false, as for a form that stays on screen. */
    readonly go: (place: Place, focus?: boolean) => void;
    /** Goes to a place without a step back to the current one, as turning a page of a list does. */
    readonly replace: (place: Place) => void;
    /** Null when the dump cannot be asked any more, as when the host stopped. */
    readonly session: ExploreSession | null;
    /** The dump's full path, which the views quote in the commands of the command-line tool they name. */
    readonly dumpPath: string;
}

export const ExploreContext = createContext<Explorer | null>(null);

/** The explorer of the dump on screen; null outside one, as in a report rendered on its own. */
export const useExplorer = (): Explorer | null => useContext(ExploreContext);

export const PlaceContext = createContext<Place | null>(null);

/** The place on screen in the views of a dump, which changes as the user moves; null outside them. */
export const useCurrentPlace = (): Place | null => useContext(PlaceContext);

const RUNNING = { status: 'running' } as const;
const GONE = {
    status: 'failed',
    message: 'The DumpMiner host stopped, so the dump cannot be read any more.',
    hint: 'Open the dump again.',
    code: null,
} as const;
const nothing = () => () => undefined;

/** Asks a query of the dump on screen once the view shows, and gives its answer so far. */
export function useAnswer<Q extends Query>(session: ExploreSession | null, query: Q): Answer<ResultOf<Q>> {
    const id = JSON.stringify(query);
    const snapshot = () => session?.answer(query);
    const answer = useSyncExternalStore(session?.subscribe ?? nothing, snapshot, snapshot);
    useEffect(() => {
        session?.ask(query);
        // The query is the same as long as its key is.
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [session, id]);
    return session === null ? GONE : (answer ?? RUNNING);
}

/** A view's state that outlives the view, such as a filter's text, kept with the dump's explorer until it closes. */
export function useKept<T>(name: string, initial: T): [T, (value: T) => void] {
    const session = useExplorer()?.session ?? null;
    const [value, setValue] = useState<T>(() => (session?.kept.has(name) === true ? (session.kept.get(name) as T) : initial));
    return [
        value,
        (next: T) => {
            session?.kept.set(name, next);
            setValue(next);
        },
    ];
}
