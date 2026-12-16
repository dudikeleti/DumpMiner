import { useExpert } from '../app/expert';
import { Breakable } from './Breakable';
import { csharpNames, fullNames, type Names } from './format';

/** How the views write names: in full in the expert view, as SOS prints them, otherwise as C# writes them. */
export const useNames = (): Names => (useExpert() ? fullNames : csharpNames);

// A name as the view writes it, which breaks at its dots; written shorter, it keeps the full name as its title.
function Name({ full, shown }: { full: string; shown: string }) {
    return shown === full ? (
        <Breakable text={full} />
    ) : (
        <span title={full}>
            <Breakable text={shown} />
        </span>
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
