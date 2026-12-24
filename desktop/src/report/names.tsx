import { useExpert } from '../app/expert';
import { methodWords } from '../explore/async-words';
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

/** A method in the view's words: in full in the expert view, otherwise as its source names it, a lambda by the method it is in. */
export const methodText = (names: Names, name: string): string => (names === fullNames ? name : methodWords(name));

/** A method's name as the view writes it, as {@link methodText} does, with its full name as its title when shorter. */
export function MethodName({ name }: { name: string }) {
    const names = useNames();
    return names === fullNames ? <MemberName name={name} /> : <span title={name}>{methodText(names, name)}</span>;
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
