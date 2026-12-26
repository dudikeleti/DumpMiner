import { useExpert } from '../app/expert';
import type { LocalVariable, WhatIsReport } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { Answered } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { PlaceLink } from './links';
import { metadataPlace, moduleOf, tokenValuePlace, usagesPlace } from './places';

type Meaning = WhatIsReport['meanings'][number];
type Link = NonNullable<Meaning['links']>[number];

/** What each table of the metadata holds, as the token view's heading names it. */
const MEMBER: Record<NonNullable<Meaning['member']>, string> = {
    type: 'A type definition',
    field: 'A field definition',
    method: 'A method definition',
    'type-reference': 'A type reference',
    'type-specification': 'A type specification',
    'member-reference': 'A member reference',
    'method-specification': 'A generic method instantiation',
    'standalone-signature': 'A standalone signature',
    'user-string': 'A string literal',
    parameter: 'A parameter',
    property: 'A property',
    event: 'An event',
    'module-reference': 'A module reference',
    'assembly-reference': 'An assembly reference',
    'exported-type': 'An exported type',
};

/** How a token leads to another, as the token view lists it. */
const ROLE: Record<Link['role'], string> = {
    definition: 'Defined as',
    'forwarded-by': 'Forwarded by',
    scope: 'Points into',
    'declaring-type': 'Declared in',
    method: 'Method',
    type: 'Handlers',
    getter: 'Get',
    setter: 'Set',
    adder: 'Add',
    remover: 'Remove',
    raiser: 'Raise',
};

/** Hexadecimal bytes as the metadata stores them, a space between each: 07 04 12 83 54. */
export const spaced = (hex: string): string => hex.replace(/(..)(?!$)/g, '$1 ');

/**
 * What a metadata token names in a module, as `whatis` reads it: the definition, the reference followed to the module
 * that defines it, the signature decoded, or the string; in Expert view, the bytes as the metadata stores them.
 */
export function TokenView({ value }: { value: string }) {
    const query = ask.whatis(value);
    const answer = useAnswer(useExplorer()?.session ?? null, query);
    const module = value.includes('!') ? moduleOf(value) : null;
    return (
        <section aria-labelledby="token" className="token-view">
            <p className="small">
                <PlaceLink to={{ tab: 'modules', module: null }}>All modules</PlaceLink>
                {module !== null && (
                    <>
                        {' › '}
                        <PlaceLink to={metadataPlace(module)} mono>
                            {module}
                        </PlaceLink>
                    </>
                )}
            </p>
            <h2 id="token" tabIndex={-1}>
                The metadata token <span className="mono">{value.slice(value.indexOf('!') + 1)}</span>
            </h2>
            <Answered answer={answer} query={query} doing="Reading the module's metadata">
                {(report) => <Meanings report={report} />}
            </Answered>
        </section>
    );
}

function Meanings({ report }: { report: WhatIsReport }) {
    const meanings = report.meanings.filter((m) => m.kind === 'metadata-token');
    return (
        <>
            {meanings.length === 0 && <p>{report.notes[0] ?? 'No module of the dump has the token.'}</p>}
            {meanings.map((meaning, i) => (
                <TokenMeaning key={`${meaning.module ?? ''}-${String(i)}`} meaning={meaning} several={meanings.length > 1} />
            ))}
            {meanings.length > 0 &&
                report.notes.map((note) => (
                    <p key={note} className="small mute">
                        {note}
                    </p>
                ))}
        </>
    );
}

function TokenMeaning({ meaning, several }: { meaning: Meaning; several: boolean }) {
    const expert = useExpert();
    const value = `${meaning.module ?? ''}!${meaning.token ?? ''}`;
    return (
        <section className="token-meaning" aria-label={several ? `In ${meaning.module ?? 'a module'}` : undefined}>
            <h3>
                {meaning.member === null ? 'A metadata token' : MEMBER[meaning.member]}
                {several && <span className="mono small"> in {meaning.module}</span>}
            </h3>
            <p>{meaning.description}</p>
            {meaning.member === 'field' && <PlaceLink to={usagesPlace(value)}>Find the code that sets and uses it</PlaceLink>}
            {meaning.member === 'method' && <PlaceLink to={tokenValuePlace(value)}>Open the method&apos;s code</PlaceLink>}
            {meaning.member === 'type' && <PlaceLink to={tokenValuePlace(value)}>Open the type&apos;s members</PlaceLink>}
            {meaning.signature !== null && meaning.locals === null && (
                <p className="mono signature">
                    <Breakable text={meaning.signature} />
                </p>
            )}
            {meaning.locals !== null && <LocalsSignature locals={meaning.locals} initLocals={null} />}
            {meaning.text !== null && <blockquote className="mono string-literal">{meaning.text}</blockquote>}
            {(meaning.links ?? []).length > 0 && (
                <dl className="facts">
                    {(meaning.links ?? []).map((link) => (
                        <Fact key={`${link.role}-${link.value}`} link={link} expert={expert} />
                    ))}
                </dl>
            )}
            {expert && meaning.blob !== null && (
                <p className="small">
                    The signature as the metadata stores it: <span className="mono">{spaced(meaning.blob)}</span>
                </p>
            )}
        </section>
    );
}

function Fact({ link, expert }: { link: Link; expert: boolean }) {
    return (
        <>
            <dt>{ROLE[link.role]}</dt>
            <dd>
                <PlaceLink to={tokenValuePlace(link.value)} mono>
                    {link.name}
                </PlaceLink>
                {expert && <span className="small mute mono"> {link.value}</span>}
            </dd>
        </>
    );
}

/**
 * Local variables as IL assembly declares them, `.locals init (…)`, one to a line; in Expert view, each with its bytes
 * of the signature. `initLocals` is null when the signature is shown apart from a method, whose header says it.
 */
export function LocalsSignature({ locals, initLocals }: { locals: readonly LocalVariable[]; initLocals: boolean | null }) {
    const expert = useExpert();
    return (
        <div className="mono locals-signature">
            <div>.locals{initLocals === true ? ' init' : ''} (</div>
            <ul className="plain locals">
                {locals.map((local, i) => (
                    <li key={local.index}>
                        <span className="code-punct">[{local.index}]</span> <Breakable text={local.type} />
                        {local.pinned && ' pinned'} V_{local.index}
                        {i < locals.length - 1 && ','}
                        {expert && <span className="small mute"> {`// ${spaced(local.bytes)}`}</span>}
                    </li>
                ))}
            </ul>
            <div>)</div>
        </div>
    );
}
