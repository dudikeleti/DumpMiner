import { useExpert } from '../app/expert';
import { Breakable } from './Breakable';
import { csharpMember, csharpName, csharpNames, fullNames, storedShortMember, storedShortName, type Names } from './format';

/** How the views write names: in full in the expert view, as SOS prints them, otherwise as C# writes them. */
export const useNames = (): Names => (useExpert() ? fullNames : csharpNames);

// A name as the view writes it, which breaks at its dots; written shorter, or where a label may cut it, it keeps the full name as its title.
function Name({ full, shown, titled = shown !== full }: { full: string; shown: string; titled?: boolean }) {
    return titled ? (
        <span title={full}>
            <Breakable text={shown} />
        </span>
    ) : (
        <Breakable text={full} />
    );
}

/** A type's name as the view writes it. */
export function TypeName({ type }: { type: string }) {
    return <Name full={type} shown={useNames().type(type)} />;
}

/** A method's or a field's name as the view writes it. */
export function MemberName({ name }: { name: string }) {
    return <Name full={name} shown={useNames().member(name)} />;
}

/**
 * A type's name in a graph's label, which keeps to one or two lines, where a full name would show only its namespace:
 * without namespaces, as C# writes it, or in the expert view as the runtime stores it (Delegate+Wrapper[], Byte[]), with
 * the full name always as its title.
 */
export function ClampedTypeName({ type }: { type: string }) {
    return <Name full={type} shown={useExpert() ? storedShortName(type) : csharpName(type)} titled />;
}

/** A method's or a field's name in a graph's label, as a type's name there. */
export function ClampedMemberName({ name }: { name: string }) {
    return <Name full={name} shown={useExpert() ? storedShortMember(name) : csharpMember(name)} titled />;
}
