import { Button, Dialog, DialogTrigger, Disclosure, DisclosurePanel, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { DEFAULT_OLLAMA_MODEL, useAiSettings, type AiSettings } from './settings';

/** A count of the corpus's dumps out of those it was asked about. */
export interface Score {
    readonly count: number;
    readonly of: number;
}

/**
 * How well a model did on DumpMiner's labelled corpus, from a run of the `Investigation accuracy` workflow
 * (docs/investigate.md, Measured results). Change it only with the numbers of a run.
 */
export interface Measurement {
    /** The model's name, as the AI help settings name it. */
    readonly model: string;
    /** Where it ran: Ollama, or the OpenAI API. */
    readonly place: 'ollama' | 'openai';
    /** The day of the run, as an ISO date. */
    readonly date: string;
    /** Problem dumps whose problem it found, with what it is about, when it read the checks' results; null when not measured. */
    readonly withChecks: Score | null;
    /** Problem dumps whose problem it found on its own: the checks of that problem did not run, and no check's result was shown. */
    readonly onItsOwn: Score;
    /** Dumps with no problem, or built to be mistaken for one, where on its own it named a problem that is not there. */
    readonly falseAlarms: Score;
}

/** Every model measured, each with its latest run. */
export const MEASURED: readonly Measurement[] = [
    {
        model: 'qwen3.5:9b',
        place: 'ollama',
        date: '2026-12-17',
        withChecks: { count: 24, of: 25 },
        onItsOwn: { count: 7, of: 25 },
        falseAlarms: { count: 2, of: 12 },
    },
    { model: 'gpt-6.2-sol', place: 'openai', date: '2026-12-17', withChecks: null, onItsOwn: { count: 15, of: 25 }, falseAlarms: { count: 2, of: 12 } },
    { model: 'gpt-6-luna', place: 'openai', date: '2026-12-17', withChecks: null, onItsOwn: { count: 14, of: 25 }, falseAlarms: { count: 0, of: 12 } },
    { model: 'gpt-6.1-terra', place: 'openai', date: '2026-12-17', withChecks: null, onItsOwn: { count: 12, of: 25 }, falseAlarms: { count: 0, of: 12 } },
    { model: 'gpt-5.4-nano', place: 'openai', date: '2026-12-17', withChecks: null, onItsOwn: { count: 5, of: 25 }, falseAlarms: { count: 3, of: 12 } },
];

const share = (score: Score): number => (score.of === 0 ? 0 : score.count / score.of);

/**
 * The range that likely holds the model's true rate, from the dumps it was measured on: the 95% Wilson score
 * interval, as the accuracy workflow reports it. With tens of dumps the range is wide, so close scores may not differ.
 */
export function likely(score: Score): readonly [number, number] {
    if (score.of === 0) {
        return [0, 1];
    }

    const z2 = 1.96 * 1.96;
    const n = score.of;
    const p = score.count / n;
    const centre = (p + z2 / (2 * n)) / (1 + z2 / n);
    const half = (1.96 * Math.sqrt((p * (1 - p)) / n + z2 / (4 * n * n))) / (1 + z2 / n);
    return [Math.max(0, centre - half), Math.min(1, centre + half)];
}

const NONE: Score = { count: 0, of: 0 };

/** The measured models, the one that found the most problems on its own first: that measures its own investigation. */
export const byStrength = (measured: readonly Measurement[]): Measurement[] =>
    [...measured].sort(
        (a, b) =>
            share(b.onItsOwn) - share(a.onItsOwn) ||
            share(a.falseAlarms) - share(b.falseAlarms) ||
            share(b.withChecks ?? NONE) - share(a.withChecks ?? NONE) ||
            a.model.localeCompare(b.model),
    );

/** The measurement of the model the settings use; null when that model was not measured. */
export function measurementOf(settings: AiSettings, measured: readonly Measurement[] = MEASURED): Measurement | null {
    if (settings.place === 'local') {
        return null;
    }

    const model = settings.model.trim() === '' && settings.place === 'ollama' ? DEFAULT_OLLAMA_MODEL : settings.model.trim();
    return measured.find((m) => m.place === settings.place && m.model === model) ?? null;
}

const day = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' });

/** A run's day, such as "13 December 2026". */
export const measuredOn = (date: string): string => day.format(new Date(`${date}T00:00:00Z`));

const where = (m: Measurement): string => (m.place === 'ollama' ? 'Ollama, on this machine' : 'OpenAI, a service on the internet');

/** Says that AI help is experimental, and how often a measured model was right and wrong. */
export function Experimental({ measured = MEASURED }: { measured?: readonly Measurement[] }) {
    const settings = useAiSettings();
    const yours = measurementOf(settings, measured);
    const shown = yours ?? measured.find((m) => m.place === 'ollama' && m.model === DEFAULT_OLLAMA_MODEL) ?? measured[0];
    return (
        <Disclosure className="experimental">
            <Button slot="trigger" className="react-aria-Button link small">
                <span className="tag caution">Experimental</span> How often it is right
            </Button>
            <DisclosurePanel>
                <div className="small measured">
                    {shown === undefined ? (
                        <p>A language model can be wrong. No model has been measured yet.</p>
                    ) : (
                        <>
                            <p>
                                A language model can be wrong. How often <span className="mono">{shown.model}</span> was right on DumpMiner&apos;s own test
                                dumps, measured on {measuredOn(shown.date)}:
                            </p>
                            <ul>
                                {shown.withChecks !== null && (
                                    <li>
                                        With the results of DumpMiner&apos;s checks, the rules behind the verdict: it found the problem in{' '}
                                        <b>
                                            {shown.withChecks.count} of {shown.withChecks.of}
                                        </b>{' '}
                                        dumps.
                                    </li>
                                )}
                                <li>
                                    On its own, with the checks for that problem left out: it found it in{' '}
                                    <b>
                                        {shown.onItsOwn.count} of {shown.onItsOwn.of}
                                    </b>
                                    .
                                </li>
                                <li>
                                    On its own, on {shown.falseAlarms.of} dumps with no problem or built to mislead: it named a problem that is not there in{' '}
                                    <b>{shown.falseAlarms.count}</b>.
                                </li>
                            </ul>
                            {yours === null && settings.on && (
                                <p>
                                    The model you chose has not been measured: these are the numbers of <span className="mono">{shown.model}</span>.
                                </p>
                            )}
                            <p>The verdict and the findings always come from the checks, never from the model.</p>
                        </>
                    )}
                    {measured.length > 1 && <Comparison measured={measured} yours={yours} />}
                </div>
            </DisclosurePanel>
        </Disclosure>
    );
}

/** The scores of every measured model side by side, in a drawer. */
function Comparison({ measured, yours }: { measured: readonly Measurement[]; yours: Measurement | null }) {
    return (
        <DialogTrigger>
            <Button className="react-aria-Button quiet">Compare the {measured.length} measured models</Button>
            <ModalOverlay className="drawer-overlay" isDismissable>
                <Modal className="drawer">
                    <Dialog className="drawer-dialog">
                        <div className="drawer-head">
                            <Heading slot="title">How often each model is right</Heading>
                            <Button slot="close" className="react-aria-Button quiet">
                                Close
                            </Button>
                        </div>
                        <ScoreTable measured={measured} yours={yours} />
                    </Dialog>
                </Modal>
            </ModalOverlay>
        </DialogTrigger>
    );
}

/** The table of the comparison, with what each column counts. */
export function ScoreTable({ measured, yours }: { measured: readonly Measurement[]; yours: Measurement | null }) {
    const first = measured[0];
    return (
        <>
            <p>
                Each model investigated the same test dumps of DumpMiner&apos;s corpus with DumpMiner&apos;s tools
                {first === undefined
                    ? ''
                    : `: ${String(first.onItsOwn.of)} dumps with a known problem and ${String(first.falseAlarms.of)} with none or built to mislead`}
                . The strongest comes first: the model that found the most problems on its own.
            </p>
            <div className="table-wrap" role="region" aria-label="The measured models" tabIndex={0}>
                <table className="scores">
                    <thead>
                        <tr>
                            <th scope="col">Model</th>
                            <th scope="col" className="num">
                                With the checks
                            </th>
                            <th scope="col" className="num">
                                On its own
                            </th>
                            <th scope="col" className="num">
                                False alarms
                            </th>
                            <th scope="col">Measured</th>
                        </tr>
                    </thead>
                    <tbody>
                        {byStrength(measured).map((m) => (
                            <tr key={`${m.place} ${m.model}`} className={m === yours ? 'yours' : undefined}>
                                <th scope="row">
                                    <span className="mono nowrap">{m.model}</span>
                                    {m === yours && <span className="tag yours">your choice</span>}
                                    <span className="where">{where(m)}</span>
                                </th>
                                <td className="num">
                                    {m.withChecks === null ? <span className="mute">not measured</span> : <ScoreCell score={m.withChecks} />}
                                </td>
                                <td className="num">
                                    <ScoreCell score={m.onItsOwn} />
                                </td>
                                <td className="num">
                                    <ScoreCell score={m.falseAlarms} />
                                </td>
                                <td className="nowrap">{measuredOn(m.date)}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            <dl className="score-key">
                <dt>With the checks</dt>
                <dd>Dumps with a known problem where it found the problem, and what it is about, after reading the results of DumpMiner&apos;s checks.</dd>
                <dt>On its own</dt>
                <dd>
                    The same dumps, with the checks for each one&apos;s problem left out and no check&apos;s result shown: what its own investigation finds, as
                    for a problem no check covers.
                </dd>
                <dt>False alarms</dt>
                <dd>Dumps with no problem, or built to be mistaken for one, where on its own it named a problem that is not there. Fewer is better.</dd>
                <dt>Likely</dt>
                <dd>
                    The range that holds the model&apos;s true rate, 95 times in 100, given how few dumps it was measured on. Where two models&apos; ranges
                    overlap, the order between them may not hold on other dumps.
                </dd>
            </dl>
        </>
    );
}

function ScoreCell({ score }: { score: Score }) {
    const [low, high] = likely(score);
    return (
        <>
            {score.count} of {score.of} <span className="mute">({Math.round(share(score) * 100)}%)</span>
            <span className="likely mute">
                likely {Math.round(low * 100)}&ndash;{Math.round(high * 100)}%
            </span>
        </>
    );
}
