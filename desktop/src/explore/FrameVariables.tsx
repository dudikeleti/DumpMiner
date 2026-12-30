import { useState } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { FrameVariable, ObjectField, StackFrame } from '../host/protocol';
import { plural } from '../report/format';
import { TypeName } from '../report/names';
import { PlaceLink } from './links';
import { Value } from './ObjectView';
import { memoryPlace } from './places';
import { fieldRows, knownElement } from './known-structs';

const FRAME_NOTES: Record<NonNullable<StackFrame['variablesNote']>, string> = {
    'not-walked': 'Its arguments and locals are not read: the runtime’s data access library, which reads them, walked no frame here.',
    'signature-not-read':
        'Its arguments and locals are not read: the runtime’s data access library could not read the method’s signature, which says what its arguments are, from its module’s metadata.',
    'locals-not-read': 'Its locals are not read: the dump lacks the method’s IL header, which lists them.',
    'variables-not-read': 'Its arguments and locals are not read: the runtime’s data access library failed to read them from the dump.',
    'async-wrapper':
        'Its locals are not shown: this frame is the wrapper the runtime writes around an async method, and its locals are its own, not the method’s.',
};

/** Why a frame's arguments or locals were not read; a note from a newer engine gets a plain sentence. */
export function frameVariablesNoteWords(note: string): string {
    return Object.hasOwn(FRAME_NOTES, note) ? FRAME_NOTES[note as keyof typeof FRAME_NOTES] : 'Its arguments and locals are not read.';
}

const PDB_NOT_READ: readonly StackFrame['sourceNote'][] = ['no-pdb', 'pdb-not-found', 'windows-pdb'];

/** A frame's arguments and local variables with their values where it stands, or why they were not read. */
export function FrameVariables({ frame, open: initiallyOpen }: { frame: StackFrame; open: boolean }) {
    const [open, setOpen] = useState(initiallyOpen);
    if (frame.kind !== 'managed') {
        return null;
    }

    const note = frame.variablesNote;
    // Null with no note of its own: the stack says once why no frame's variables were read.
    if (frame.arguments === null) {
        return note === null ? null : <div className="small mute">{frameVariablesNoteWords(note)}</div>;
    }

    const args = frame.arguments;
    const locals = frame.locals ?? [];
    const notRead = note === null ? null : frameVariablesNoteWords(note);
    if (args.length === 0 && locals.length === 0) {
        return <div className="small mute">{notRead === null ? 'No arguments and no locals.' : `No arguments. ${notRead}`}</div>;
    }

    const counted = [args.length > 0 ? plural(args.length, 'argument') : '', locals.length > 0 ? plural(locals.length, 'local') : '']
        .filter((words) => words !== '')
        .join(' and ');
    const unnamedArgs = unnamedArgumentWords(args);
    const unnamed = unnamedWords(frame, locals);
    const unrecorded = [...args, ...locals].some((v) => !v.available);
    return (
        <div className="frame-variables small">
            <Button className="react-aria-Button link" aria-expanded={open} onPress={() => setOpen((o) => !o)}>
                {open ? `Hide its ${counted}` : `Show its ${counted}`}
            </Button>
            {open && (
                <>
                    <VariableTable frame={frame} args={args} locals={locals} />
                    {unrecorded && (
                        <p className="mute">
                            No location recorded: the JIT compiler did not record where the variable is at this point. Optimized code may no longer need it, or
                            may keep the parts of a struct in several registers.
                        </p>
                    )}
                    {notRead !== null && <p className="mute">{notRead}</p>}
                    {unnamedArgs !== null && <p className="mute">{unnamedArgs}</p>}
                    {unnamed !== null && <p className="mute">{unnamed}</p>}
                </>
            )}
        </div>
    );
}

/** Why some arguments go by their position rather than a name; null when every argument has a name. */
export function unnamedArgumentWords(args: readonly FrameVariable[]): string | null {
    const unnamed = args.filter((v) => v.name === null).map((v) => `argument ${String(v.index)}`);
    if (unnamed.length === 0) {
        return null;
    }

    const one = unnamed.length === 1;
    return `${listed(unnamed)} ${one ? 'has' : 'have'} no name: the runtime’s data access library names arguments from their method’s metadata, and has no name for ${one ? 'it' : 'them'} in this dump.`;
}

/** Why some locals go by their IL slot, V_n, rather than a name; null when every local has a name. */
export function unnamedWords(frame: StackFrame, locals: readonly FrameVariable[]): string | null {
    const unnamed = locals.filter((v) => v.name === null).map((v) => `V_${String(v.index)}`);
    if (unnamed.length === 0) {
        return null;
    }

    // Why a module's PDB was not read, and so names no local, is said once for the stack, under sourceNotes.
    if (PDB_NOT_READ.includes(frame.sourceNote)) {
        return null;
    }

    const which = `${listed(unnamed)} ${unnamed.length === 1 ? 'has' : 'have'} no name`;
    return frame.ilOffset === null
        ? `${which} here: the PDB names a slot for the IL a variable is in scope for, and where this frame is in its IL is not known; a slot the compiler uses for itself has no name at all.`
        : `${which}: the compiler made ${unnamed.length === 1 ? 'it' : 'them'} for itself, and the PDB names only the source’s variables.`;
}

const listed = (names: readonly string[]): string => (names.length === 1 ? names.join('') : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`);

function VariableTable({ frame, args, locals }: { frame: StackFrame; args: readonly FrameVariable[]; locals: readonly FrameVariable[] }) {
    const expert = useExpert();
    const columns = expert ? 4 : 3;
    const groups = [
        { name: 'Arguments', variables: args, unnamed: (v: FrameVariable) => `argument ${String(v.index)}` },
        { name: 'Locals', variables: locals, unnamed: (v: FrameVariable) => `V_${String(v.index)}` },
    ].filter((group) => group.variables.length > 0);
    return (
        <div className="table-wrap">
            <table className="changes explore-table frame-variable-table" aria-label={`Arguments and locals of frame ${String(frame.index)}`}>
                <thead>
                    <tr>
                        <th scope="col">Name</th>
                        <th scope="col">Declared type</th>
                        <th scope="col">Value</th>
                        {expert && <th scope="col">Where it lives</th>}
                    </tr>
                </thead>
                {groups.map((group) => (
                    <tbody key={group.name}>
                        <tr className="group">
                            <th scope="colgroup" colSpan={columns}>
                                {group.name}
                            </th>
                        </tr>
                        {group.variables.map((variable) => (
                            <tr key={variable.index} className="variable">
                                <th scope="row" className="mono">
                                    {variable.name ?? <span className="mute">{group.unnamed(variable)}</span>}
                                </th>
                                <td className="mono">{variable.type === null ? <span className="mute">not known</span> : <TypeName type={variable.type} />}</td>
                                <td>
                                    <VariableValue variable={variable} />
                                </td>
                                {expert && (
                                    <td className="mono">
                                        {variable.available && variable.home !== null ? (
                                            <PlaceLink to={memoryPlace(variable.home, 'pointers')}>{variable.home}</PlaceLink>
                                        ) : (
                                            whereItLives(variable)
                                        )}
                                    </td>
                                )}
                            </tr>
                        ))}
                    </tbody>
                ))}
            </table>
        </div>
    );
}

/** Where a variable lives where the frame stands: a stack address, a register, or more than one place. */
export function whereItLives(variable: FrameVariable): string {
    if (!variable.available) {
        return 'not recorded';
    }

    return variable.home ?? (variable.inRegister ? 'a register' : 'more than one place');
}

function VariableValue({ variable }: { variable: FrameVariable }) {
    if (!variable.available) {
        return <span className="mute">no location recorded</span>;
    }

    switch (variable.kind) {
        case 'reference':
            return (
                <>
                    <Value item={variable} quote />
                    {variable.address !== null && variable.objectType === null && <span className="mute">, where no object starts</span>}
                </>
            );
        case 'value':
            return <Value item={variable} />;
        case 'struct':
            return <StructValue variable={variable} />;
    }
}

function StructValue({ variable }: { variable: FrameVariable }) {
    const expert = useExpert();
    // For the this of a struct's method, value is the address of the struct it refers to.
    const at =
        variable.value === null ? null : (
            <span className="mute">
                the struct at <span className="mono">{variable.value}</span>
            </span>
        );
    if (variable.fields === null) {
        const why = variable.inRegister
            ? 'a struct the code keeps in registers; its fields are not read from them'
            : variable.home === null && variable.value === null
              ? 'a struct the code keeps in more than one place; its fields are not read'
              : 'its fields are not read: the dump does not describe its type, as for a generic struct';
        return (
            <>
                {at}
                {at !== null && ', '}
                <span className="mute">{why}</span>
            </>
        );
    }

    if (variable.fields.length === 0) {
        return (
            <>
                {at}
                {at !== null && ', '}
                <span className="mute">a struct with no fields</span>
            </>
        );
    }

    // A struct of the base library, such as a decimal, reads as one value; Expert also lists its fields as stored.
    const known = knownElement(variable.fields);
    return (
        <>
            {at}
            {known !== null && (
                <>
                    {at !== null && ', '}
                    <span className="mono">{known.value}</span>
                </>
            )}
            {(known === null || expert) && <StructFields fields={variable.fields} />}
        </>
    );
}

function StructFields({ fields }: { fields: readonly ObjectField[] }) {
    const expert = useExpert();
    return (
        <ul className="plain struct-fields" aria-label="Its fields">
            {fieldRows(fields).flatMap((row) =>
                row.kind === 'field'
                    ? [<FieldItem key={`${row.field.declaringType ?? ''}.${row.field.name}`} field={row.field} />]
                    : [
                          <li key={row.struct.name}>
                              <span className="mono">{row.struct.name}</span> = <span className="mono">{row.struct.value}</span>
                          </li>,
                          ...(expert ? row.struct.parts.map((part) => <FieldItem key={part.name} field={part} />) : []),
                      ],
            )}
        </ul>
    );
}

function FieldItem({ field }: { field: ObjectField }) {
    return (
        <li>
            <span className="mono">{field.name}</span> = <Value item={field} quote />
        </li>
    );
}
