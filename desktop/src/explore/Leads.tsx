import { useExplorer } from './context';
import { PlaceLink } from './links';
import { tabStart, threadsListPlace } from './places';

/**
 * Where to look when the checks found nothing, or could not decide: they find only the problems they know, and the dump
 * holds more. Nothing outside the views of a dump, which have the explorer.
 */
export function ExploreLeads() {
    const explorer = useExplorer();
    if (explorer?.session == null) {
        return null;
    }

    return (
        <section aria-labelledby="look" className="leads">
            <h2 id="look">Look for yourself</h2>
            <p>The checks find only the problems they know. The dump holds more:</p>
            <ul>
                <li>
                    <PlaceLink to={tabStart('threads')}>Every thread's stack</PlaceLink>, and the locks threads wait for.
                </li>
                <li>
                    <PlaceLink to={threadsListPlace('async')}>The async calls in progress</PlaceLink>, which no thread's stack shows,{' '}
                    <PlaceLink to={threadsListPlace('pool')}>the work that waits for the thread pool</PlaceLink>, and{' '}
                    <PlaceLink to={threadsListPlace('timers')}>the timers</PlaceLink>.
                </li>
                <li>
                    <PlaceLink to={tabStart('heap')}>The objects on the heap</PlaceLink> by type, each object's fields, and what keeps it alive.
                </li>
                <li>
                    <PlaceLink to={{ tab: 'memory' }}>Where the memory goes</PlaceLink>, and what keeps the most alive.
                </li>
                <li>
                    <PlaceLink to={tabStart('modules')}>The loaded modules</PlaceLink>: .NET assemblies, and native DLLs on Windows.
                </li>
                <li>
                    <PlaceLink to={{ tab: 'compare' }}>What grows over time</PlaceLink>, which one dump cannot show: compare this dump with later dumps of the
                    same process.
                </li>
            </ul>
        </section>
    );
}

/** Checks that find memory held on to, which one dump shows at one moment: whether it grows takes later dumps. */
const GROWTH_RULES = new Set(['DM0100', 'DM0101', 'DM0102', 'DM0105', 'DM0107', 'DM0108']);

/** Under a verdict on memory held on to, where to see whether it grows; nothing outside the views of a dump. */
export function CompareLead({ ruleId }: { ruleId: string | undefined }) {
    const explorer = useExplorer();
    return explorer?.session == null || ruleId === undefined || !GROWTH_RULES.has(ruleId) ? null : (
        <p className="compare-lead">
            Whether it keeps growing, one dump cannot show:{' '}
            <PlaceLink to={{ tab: 'compare' }}>compare this dump with later dumps of the same process</PlaceLink>.
        </p>
    );
}
