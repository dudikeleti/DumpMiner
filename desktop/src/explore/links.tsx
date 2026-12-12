import type { ReactNode } from 'react';
import { Link } from 'react-aria-components';
import { shortName } from '../report/format';
import { useExplorer } from './context';
import { objectPlace, threadPlace, typePlace, type Place } from './places';

/**
 * A name from the dump that goes to its own view: an object, a type's objects, a thread's stack. Outside the views of a
 * dump, as in a report rendered on its own, it is plain text.
 */
export function PlaceLink({ to, mono = false, children }: { to: Place; mono?: boolean; children: ReactNode }) {
    const explorer = useExplorer();
    if (explorer === null) {
        return <span className={mono ? 'mono' : undefined}>{children}</span>;
    }

    return (
        <Link className={mono ? 'go mono' : 'go'} onPress={() => explorer.go(to)}>
            {children}
        </Link>
    );
}

/** An object, named by its address or by the text given, which opens its fields and what keeps it alive. */
export function ObjectLink({ address, children }: { address: string; children?: ReactNode }) {
    return (
        <PlaceLink to={objectPlace(address)} mono>
            {children ?? address}
        </PlaceLink>
    );
}

/** A type, named without its namespace unless asked, which lists its live objects. */
export function TypeLink({ type, full = false }: { type: string; full?: boolean }) {
    return (
        <PlaceLink to={typePlace(type)} mono>
            {full ? type : shortName(type)}
        </PlaceLink>
    );
}

/** A managed thread, which shows its stack among the dump's threads. */
export function ThreadLink({ id, children }: { id: number; children?: ReactNode }) {
    return <PlaceLink to={threadPlace(id)}>{children ?? String(id)}</PlaceLink>;
}
