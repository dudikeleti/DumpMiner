import type { HeapQueryValue } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { count, plural } from '../report/format';
import { TypeName } from '../report/names';
import { ObjectLink, TypeLink } from './links';
import { valueWords } from './query-settings';

/** A value as the dump holds it: a text in quotes, an enum's by its name with its number, an object as a way to it. */
export function HeldValue({ value }: { value: HeapQueryValue }) {
    const box =
        value.type === null ? null : (
            <span className="small mute">
                {' '}
                <TypeName type={value.type} />
            </span>
        );
    switch (value.kind) {
        case 'null':
        case 'absent':
        case 'unreadable':
            return <span className="mute">{valueWords(value)}</span>;
        case 'text':
            return (
                <>
                    <span className="mono string-value">
                        “<Breakable text={value.text ?? ''} />”
                    </span>
                    {value.length !== null && (
                        <span className="small mute">
                            {' '}
                            (the first {count(value.text?.length ?? 0)} of {plural(value.length, 'character')})
                        </span>
                    )}
                    {box}
                </>
            );
        case 'object':
            return (
                <>
                    <ObjectLink address={value.text ?? ''} />
                    {box}
                </>
            );
        case 'struct':
            return value.type === null ? <span className="mute">a struct</span> : <TypeName type={value.type} />;
        case 'type':
            return <TypeLink type={value.text ?? ''} />;
        default:
            return (
                <>
                    {value.member === null ? (
                        value.text
                    ) : (
                        <>
                            {value.member} <span className="small mute">({value.text})</span>
                        </>
                    )}
                    {box}
                </>
            );
    }
}
