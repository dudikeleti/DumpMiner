import { useExplorer } from './context';
import { PlaceLink } from './links';
import { tabStart } from './places';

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
