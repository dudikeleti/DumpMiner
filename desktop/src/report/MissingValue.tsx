import type { ReactNode } from 'react';
import type { AnalysisReport } from '../host/protocol';
import { useExpert } from '../app/expert';
import { ObjectLink } from '../explore/links';
import { Breakable } from './Breakable';
import { sourceFile } from './format';
import { MemberName, MethodName, TypeName } from './names';

type Exception = Extract<AnalysisReport['evidence'][string], { kind: 'exception' }>['exception'];
type Value = NonNullable<Exception['faultingValue']>;
type Source = Value['sources'][number];

/** What shows that the value was missing, in words that follow "it was null:". */
const BASIS: Readonly<Record<string, (missing: string) => string>> = {
    read: (missing) => `the dump still shows it ${missing}`,
    instruction: (missing) => `the instruction that failed read its ${missing} from there`,
    exception: () => 'the exception says that it was refused',
    'only-candidate': () => 'nothing else in the statement can throw this exception',
};

const joined = (parts: readonly string[]): string => (parts.length < 2 ? parts.join('') : `${parts.slice(0, -1).join(', ')}, and ${parts.at(-1) ?? ''}`);

/**
 * What was null or zero where an exception was thrown: the expression, much as the source writes it, where the source
 * uses it, what shows it, and the places its value came through, back to the last one the dump tells.
 */
export function MissingValue({ value }: { value: Value }) {
    const expert = useExpert();
    const { missing, source } = value;
    return (
        <div className="missing-value">
            <p>
                <code>
                    <Breakable text={value.expression} />
                </code>{' '}
                was <strong>{missing}</strong> in <MethodName name={value.method} />
                {source !== null && (
                    <>
                        , at line {String(source.line)} of{' '}
                        <span className="mono">
                            <Breakable text={sourceFile(source.file, expert)} />
                        </span>
                    </>
                )}
                .
            </p>
            {value.sources.length === 1 && value.sources[0] !== undefined && (
                <p>
                    The {missing} came from <Place held={value.sources[0]} />.
                </p>
            )}
            {value.sources.length > 1 && (
                <>
                    <p>Back to where the {missing} came from:</p>
                    <ol>
                        {value.sources.map((held, i) => (
                            <li key={i}>
                                <Place held={held} />
                            </li>
                        ))}
                    </ol>
                </>
            )}
            {value.from !== null && (
                <p>
                    That is the result of{' '}
                    <code>
                        <Breakable text={value.from} />
                    </code>
                    . The dump does not show which part of it was {missing}.
                </p>
            )}
            <p className="small mute">
                How this is known:{' '}
                {joined(value.basis.map((basis) => BASIS[basis]?.(missing) ?? 'the dump shows it in a way this version of DumpMiner does not name'))}.
                {value.setSince && ' It has a value in the dump, so the program set one after the exception was thrown.'}
            </p>
        </div>
    );
}

/** A place that held the missing value, as part of a list of them. */
function Place({ held }: { held: Source }) {
    const of = held.method !== null && (
        <>
            {' '}
            of <MethodName name={held.method} />
        </>
    );
    const variable = (kind: string): ReactNode => (
        <>
            {kind} <code>{held.name}</code>
            {of}
        </>
    );
    switch (held.kind) {
        case 'field':
        case 'static':
            return (
                <>
                    the {held.kind === 'static' && 'static '}field <MemberName name={held.name} />
                    {held.property !== null && (
                        <>
                            , which the property <code>{held.property}</code> returns
                        </>
                    )}
                    {held.holder !== null && (
                        <>
                            {held.property !== null && ','} of the{' '}
                            <ObjectLink address={held.holder.address}>
                                <TypeName type={held.holder.type} />
                            </ObjectLink>{' '}
                            <span className="small mute mono">{held.holder.address}</span>
                        </>
                    )}
                </>
            );
        case 'element':
            return (
                <>
                    the element <MemberName name={held.name} />
                </>
            );
        case 'argument':
            return variable('the argument');
        case 'local':
            return variable('the local variable');
        case 'captured':
            return variable('the captured variable');
        case 'return':
            return (
                <>
                    what <MethodName name={held.name} /> gave back
                </>
            );
        case 'cast':
            return (
                <>
                    an object that is no <TypeName type={held.name} />
                </>
            );
        default:
            return variable('a place this version of DumpMiner does not name:');
    }
}
