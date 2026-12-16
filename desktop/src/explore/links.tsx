import type { ReactNode } from 'react';
import { Link } from 'react-aria-components';
import type { MethodRef } from '../host/protocol';
import { useExplorer } from './context';
import { codePlace, objectPlace, threadPlace, typePlace, type Place } from './places';
import { Breakable } from '../report/Breakable';
import { ClampedTypeName, MemberName, TypeName } from '../report/names';

/**
 * A name from the dump that goes to its own view: an object, a type's objects, a thread's stack. Outside the views of a
 * dump, as in a report rendered on its own, it is plain text.
 */
export function PlaceLink({ to, mono = false, children }: { to: Place; mono?: boolean; children: ReactNode }) {
    const explorer = useExplorer();
    // A name breaks at its dots, not inside a word.
    const text = typeof children === 'string' ? <Breakable text={children} /> : children;
    if (explorer === null) {
        return <span className={mono ? 'mono' : undefined}>{text}</span>;
    }

    return (
        <Link className={mono ? 'go mono' : 'go'} onPress={() => explorer.go(to)}>
            {text}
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

/** A type, named as the view writes it, in full, or short for a graph's label, which lists its live objects. */
export function TypeLink({ type, full = false, clamped = false }: { type: string; full?: boolean; clamped?: boolean }) {
    return (
        <PlaceLink to={typePlace(type)} mono>
            {full ? type : clamped ? <ClampedTypeName type={type} /> : <TypeName type={type} />}
        </PlaceLink>
    );
}

/** A managed thread, which shows its stack among the dump's threads. */
export function ThreadLink({ id, children }: { id: number; children?: ReactNode }) {
    return <PlaceLink to={threadPlace(id)}>{children ?? String(id)}</PlaceLink>;
}

/** A method, named as the view writes it, which opens its code when the runtime names its method descriptor. */
export function MethodLink({ method }: { method: MethodRef }) {
    if (method.methodDesc === null) {
        return (
            <span className="mono">
                <MemberName name={method.name} />
            </span>
        );
    }

    return (
        <PlaceLink to={codePlace(method.methodDesc)} mono>
            <MemberName name={method.name} />
        </PlaceLink>
    );
}
