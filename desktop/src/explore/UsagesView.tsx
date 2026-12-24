import type { MemberUsage } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { UsagePlaces } from '../report/MemberUsage';
import { count } from '../report/format';
import { MemberName, TypeName } from '../report/names';
import { Answered, Incomplete, NOT_FOUND } from './Answered';
import { OtherCode, UsagesOpen } from './CodeOpen';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { Pager } from './HeapParts';
import { PlaceLink } from './links';
import { codePlace, metadataPlace, usagesPlace } from './places';

/** The code of the dump's modules that sets a member and uses it, a page of each kind of place at a time. */
export function UsagesView({ target, skip }: { target: string; skip: number }) {
    const explorer = useExplorer();
    const query = ask.usages(target, skip);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <div className="explore usages-view">
            <section aria-labelledby="usages">
                <OtherCode />
                <h2 id="usages" tabIndex={-1}>
                    The code that sets and uses a value
                </h2>
                <Answered answer={answer} query={query} doing="Searching the code of the program’s modules">
                    {(report) => (
                        <>
                            <Incomplete status={report.status} reasonCode={report.reasonCode} />
                            {(report.members ?? []).map((usage) => (
                                <Member key={`${usage.module}!${usage.metadataToken}`} usage={usage} />
                            ))}
                            <Pages members={report.members ?? []} skip={skip} onTurn={(first) => explorer?.replace(usagesPlace(target, first))} />
                        </>
                    )}
                </Answered>
                {answer.status === 'failed' && NOT_FOUND.has(answer.code ?? '') && (
                    <UsagesOpen key={target} label="Correct the name, or give another" initial={target} />
                )}
            </section>
        </div>
    );
}

const KIND: Readonly<Record<string, string>> = {
    field: 'A field of type',
    static: 'A static field of type',
    method: 'A method that returns',
};

/** The type that declares a member, as a module's metadata names it: Cache`1+Entry for Cache<T>+Entry.Next. */
const declaring = (usage: MemberUsage): string | null => {
    const type = usage.member.slice(0, usage.member.lastIndexOf('.'));
    return type === '' || type.includes('<') ? null : type;
};

function Member({ usage }: { usage: MemberUsage }) {
    const id = `${usage.module}!${usage.metadataToken}`;
    const type = declaring(usage);
    const readers =
        usage.kind === 'method' ? (usage.countReaders === 1 ? 'method calls' : 'methods call') : usage.countReaders === 1 ? 'method reads' : 'methods read';
    return (
        <section aria-label={usage.member}>
            <h3 className="mono code-title">
                <MemberName name={usage.member} />
                {usage.parameters !== null && (
                    <span className="small">
                        (
                        <Breakable text={usage.parameters.join(', ')} />)
                    </span>
                )}
            </h3>
            <p>
                {KIND[usage.kind] ?? 'A member of type'} <TypeName type={usage.type} />, defined in <span className="mono">{usage.module}</span>.{' '}
                {count(usage.countReaders)} {readers} it.{' '}
                {usage.kind === 'method' ? (
                    <PlaceLink to={codePlace(id)}>Its code</PlaceLink>
                ) : (
                    type !== null && <PlaceLink to={metadataPlace(`${usage.module}!${type}`)}>The type that has it</PlaceLink>
                )}
            </p>
            <UsagePlaces usage={usage} />
        </section>
    );
}

/** One pager for the places of every kind and of every method of the name, as each page leaves out as many of each. */
function Pages({ members, skip, onTurn }: { members: readonly MemberUsage[]; skip: number; onTurn: (first: number) => void }) {
    const lists = members.flatMap((m) => [m.sets, m.creations, m.uses]).filter((list) => list !== null);
    const total = Math.max(0, ...lists.map((list) => list.total));
    const shown = Math.max(0, ...lists.map((list) => list.items.length));
    return total <= shown ? null : (
        <Pager first={skip} shown={shown} total={total} noun="places of each kind" hasNext={lists.some((list) => list.truncated)} onTurn={onTurn} />
    );
}
