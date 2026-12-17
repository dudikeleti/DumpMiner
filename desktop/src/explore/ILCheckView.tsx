import type { ILProblem } from '../host/protocol';
import { useExpert } from '../app/expert';
import { Breakable } from '../report/Breakable';
import { count, plural } from '../report/format';
import { ilLabel } from './il';
import { PlaceLink } from './links';
import { tokenPlace } from './places';

type Effect = ILProblem['effect'];

/** What the runtime does with a problem of IL, in words, and the short label that marks its instruction. */
export const EFFECT: Record<Effect, { readonly words: string; readonly label: string }> = {
    rejected: { words: 'Refuses to compile the method', label: 'Rejected' },
    unresolved: { words: 'Cannot find what a token names when it compiles the method', label: 'Unresolved' },
    throws: { words: 'Throws when the instruction runs', label: 'Throws' },
    'type-unsafe': { words: 'Runs it as written, using a value as a type it is not', label: 'Not type-safe' },
    unverifiable: { words: 'Runs it as written; only a verifier objects, as to unsafe code', label: 'Unverifiable' },
};

/** The exception a problem makes the runtime throw, by its short name: InvalidProgramException. */
const shortName = (exception: string): string => exception.slice(exception.lastIndexOf('.') + 1);

/** The problems the runtime meets, the worst first: those it throws for, then IL that runs wrong. */
export const meets = (problems: readonly ILProblem[]): ILProblem[] => problems.filter((p) => p.effect !== 'unverifiable');

/**
 * The problems of a method's IL as a table: where each is, what the runtime does with it and what is wrong; in Expert
 * view also ILVerify's or DumpMiner's code for it, the types found and expected on the stack, and the token.
 */
export function ILProblems({ problems, module, label }: { problems: readonly ILProblem[]; module: string | null; label: string }) {
    const expert = useExpert();
    return (
        <div className="table-wrap" role="region" aria-label={label} tabIndex={0}>
            <table className="changes explore-table il-problems">
                <thead>
                    <tr>
                        <th scope="col">Where</th>
                        <th scope="col">What the runtime does</th>
                        <th scope="col">Problem</th>
                        {expert && <th scope="col">Code</th>}
                        {expert && <th scope="col">Found</th>}
                        {expert && <th scope="col">Expected</th>}
                        {expert && <th scope="col">Token</th>}
                    </tr>
                </thead>
                <tbody>
                    {problems.map((problem, i) => (
                        <tr key={i}>
                            <th scope="row" className="mono nowrap">
                                {problem.offset === null ? 'The body' : ilLabel(problem.offset)}
                            </th>
                            <td>
                                {EFFECT[problem.effect].words}
                                {problem.exception !== null && (
                                    <>
                                        : <span className="mono">{shortName(problem.exception)}</span>
                                    </>
                                )}
                            </td>
                            <td>
                                <Breakable text={problem.message} />
                            </td>
                            {expert && <td className="mono small">{problem.code}</td>}
                            {expert && <td className="mono small">{problem.found ?? ''}</td>}
                            {expert && <td className="mono small">{problem.expected ?? ''}</td>}
                            {expert && (
                                <td className="mono small">
                                    {problem.token !== null &&
                                        (module === null ? (
                                            problem.token
                                        ) : (
                                            <PlaceLink to={tokenPlace(`${module}!${problem.token}`)} mono>
                                                {problem.token}
                                            </PlaceLink>
                                        ))}
                                </td>
                            )}
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}

/** The sentence after the table: how much IL is only unverifiable, and what the check did not cover. */
export function ILCheckNotes({ unverifiable, limits }: { unverifiable: number; limits: string | null }) {
    return (
        <>
            {unverifiable > 0 && (
                <p className="small mute">
                    {plural(unverifiable, 'place')} {unverifiable === 1 ? 'is' : 'are'} only unverifiable, as compilers write unsafe code, pointers and Unsafe
                    calls: the runtime runs {unverifiable === 1 ? 'it' : 'them'} as written.
                </p>
            )}
            {limits !== null && <p className="small mute">Not checked: {limits}</p>}
        </>
    );
}

/** The check of a method's IL in the code view: the problems the runtime meets, or that it meets none. */
export function ILCheckSection({
    problems,
    limits,
    note,
    module,
}: {
    problems: readonly ILProblem[] | null;
    limits: string | null;
    note: string | null;
    module: string;
}) {
    if (problems === null) {
        return (
            <>
                <h4>IL check</h4>
                <p className="small mute">{note ?? 'The IL was not checked.'}</p>
            </>
        );
    }

    const met = meets(problems);
    return (
        <>
            <h4>IL check</h4>
            <p className="small">
                {met.length === 0
                    ? 'Checked as the runtime checks it before and while it compiles the method: the header, the local variables’ signature, every token, the exception clauses, and the evaluation stack and its types at every instruction. The runtime meets no problem in it.'
                    : `Checked as the runtime checks it before and while it compiles the method. The runtime meets ${count(met.length)} problem${met.length === 1 ? '' : 's'}:`}
            </p>
            {met.length > 0 && <ILProblems problems={met} module={module} label="The problems of the IL" />}
            <ILCheckNotes unverifiable={problems.length - met.length} limits={limits} />
        </>
    );
}
