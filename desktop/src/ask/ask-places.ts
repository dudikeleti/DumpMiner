import type { Investigation, InvestigationPlace } from '../host/protocol';
import { csharpNames, type Names } from '../report/format';
import { memberWords, objectPlace, threadPlace, typePlace, type Place } from '../explore/places';

export type Statement = Investigation['statements'][number];
export type Mention = NonNullable<Statement['mentions']>[number];

/** What a question asked from a view is about: the object, the type's objects, the thread or the module it shows. */
export function askPlace(place: Place): InvestigationPlace | null {
    switch (place.tab) {
        case 'threads':
            return place.thread === null ? null : { kind: 'thread', value: String(place.thread) };
        case 'modules':
            return place.module === null ? null : { kind: 'module', value: place.module };
        case 'heap':
            switch (place.heap.kind) {
                case 'object':
                    return { kind: 'object', value: place.heap.address };
                case 'objects':
                    return { kind: 'type', value: place.heap.type };
                default:
                    return null;
            }
        default:
            return null;
    }
}

/** A place a question is about, in words; null is the whole dump. A finding is named by its check's title where `titleOf` knows it. */
export function placeWords(place: InvestigationPlace | null, names: Names = csharpNames, titleOf?: (findingId: string) => string | undefined): string {
    if (place === null) {
        return 'the whole dump';
    }

    switch (place.kind) {
        case 'object':
            return `the object at ${place.value}`;
        case 'type':
            return `the ${names.type(place.value)} objects`;
        case 'thread':
            return `thread ${place.value}`;
        case 'module':
            return `module ${place.value}`;
        case 'lock':
            return `the lock on ${place.value}`;
        case 'method':
            return `the method at ${place.value}`;
        case 'finding': {
            const title = titleOf?.(place.value);
            return title === undefined ? `finding ${place.value}` : `the ${title} finding`;
        }
        case 'evidence':
            return `evidence ${place.value}`;
    }
}

/** Questions worth asking about each kind of place, so that nobody has to think of the first one. */
export function suggestions(place: InvestigationPlace | null): readonly string[] {
    switch (place?.kind) {
        case undefined:
            return ['What is wrong with this process?', 'What should I look at next, and why?', 'What could the checks have missed?'];
        case 'object':
            return ['Why is this object still alive?', 'What is this object, and what does it hold?', 'Is this object part of the problem?'];
        case 'type':
            return ['Why are there so many of these objects?', 'What keeps these objects alive?', 'Are these objects part of the problem?'];
        case 'thread':
            return ['What is this thread doing?', 'Is this thread waiting, and for what?', 'Is this thread part of the problem?'];
        case 'module':
            return ['Is this module part of the problem?', 'Is this module the program’s own code, a package, or part of .NET?'];
        default:
            return [`Is ${placeWords(place)} part of the problem?`];
    }
}

/** The same place: the same kind and value. */
export const samePlace = (a: InvestigationPlace | null, b: InvestigationPlace | null): boolean =>
    a !== null && b !== null && a.kind === b.kind && a.value === b.value;

/** The most places an answer offers to ask about next, in the order it names them. */
export const MAX_NAMED_PLACES = 6;

/**
 * The places an answer's accepted statements name, the summary's first, each once, to ask about next; the place the
 * question was about is left out, since the next question can be about it already.
 */
export function namedPlaces(investigation: Investigation, about: InvestigationPlace | null): InvestigationPlace[] {
    const summary = investigation.answer?.summary;
    const statements = [...(summary === undefined ? [] : [summary]), ...investigation.statements].filter((s) => s.status === 'accepted');
    const places: InvestigationPlace[] = [];
    for (const mention of statements.flatMap((s) => [...(s.mentions ?? [])].sort((a, b) => a.start - b.start))) {
        const place: InvestigationPlace = { kind: mention.kind, value: mention.value };
        if (!samePlace(place, about) && !places.some((p) => samePlace(p, place))) {
            places.push(place);
        }
    }

    return places.slice(0, MAX_NAMED_PLACES);
}

// Room for the words around a statement in a question, within the host's limit.
const MOST_QUOTED = 1500;

/** A follow-up that asks the model why it said what an accepted statement says, quoting it. */
export function whyQuestion(statementText: string): string {
    const quoted = statementText.length > MOST_QUOTED ? `${statementText.slice(0, MOST_QUOTED)}…` : statementText;
    return `Why do you say “${quoted}”? Show which results support it, and read more of the dump if they do not settle it.`;
}

/** Where a name the answer mentions goes in the views of the dump; null for one no view shows yet, such as a method. */
export function mentionPlace(mention: Mention): Place | null {
    switch (mention.kind) {
        case 'object':
        case 'lock':
            return objectPlace(mention.value);
        case 'type':
            return typePlace(mention.value);
        case 'thread':
            return /^\d+$/.test(mention.value) ? threadPlace(Number(mention.value)) : null;
        case 'module':
            return { tab: 'modules', module: mention.value };
        case 'finding':
            return { tab: 'report' };
        default:
            return null;
    }
}

/** A statement's text cut into plain parts and the mentions in it, in order; a mention that does not match is left out. */
export function splitMentions(text: string, mentions: readonly Mention[] | null): (string | Mention)[] {
    const parts: (string | Mention)[] = [];
    let at = 0;
    for (const mention of [...(mentions ?? [])].sort((a, b) => a.start - b.start)) {
        if (mention.start < at || text.slice(mention.start, mention.start + mention.text.length) !== mention.text || mention.text === '') {
            continue;
        }

        if (mention.start > at) {
            parts.push(text.slice(at, mention.start));
        }

        parts.push(mention);
        at = mention.start + mention.text.length;
    }

    if (at < text.length) {
        parts.push(text.slice(at));
    }

    return parts;
}

const text = (value: unknown): string | null => (typeof value === 'string' && value !== '' ? value : null);

/** What a tool call reads, in words, as the steps of an answer show it. */
export function stepWords(tool: string, args: Readonly<Record<string, unknown>>, names: Names = csharpNames): string {
    switch (tool) {
        case 'analyze_dump':
            return 'Read the analysis';
        case 'get_finding':
            return `Read finding ${text(args.findingId) ?? ''}`.trim();
        case 'get_evidence':
            return Array.isArray(args.evidenceIds) ? `Read evidence ${args.evidenceIds.map(String).join(', ')}` : 'Read evidence';
        case 'list_threads':
            return 'List the threads and their stacks';
        case 'list_locks':
            return 'List the locks and who holds them';
        case 'list_types':
            return 'Count the heap’s objects by type';
        case 'list_objects':
            return text(args.type) !== null
                ? `List the ${names.type(String(args.type))} objects`
                : text(args.methodTable) !== null
                  ? `List the objects of method table ${String(args.methodTable)}`
                  : 'List objects';
        case 'get_object':
            return `Read the object at ${text(args.address) ?? '?'}`;
        case 'find_roots':
            return `Find what keeps ${text(args.address) ?? 'the object'} alive`;
        case 'get_memory':
            return 'Measure where the memory goes';
        case 'get_retained':
            return 'Measure what keeps the most memory';
        case 'what_if':
            return 'Measure what cutting references would free';
        case 'list_modules':
            return 'List the modules';
        case 'list_exceptions':
            return 'List the exceptions on the heap';
        case 'list_handles':
            return 'List the GC handles';
        case 'get_finalizer_queue':
            return 'Read the finalizer queue';
        case 'list_segments':
            return 'List the heap’s segments';
        case 'list_strings':
            return 'Count the duplicate strings';
        case 'list_sync_blocks':
            return 'List the sync block table';
        case 'list_async':
            return text(args.method) !== null ? `List the async calls of ${names.member(String(args.method))}` : 'List the chains of async calls';
        case 'query_heap':
            return `${text(args.ready) === null ? 'Query the heap' : `Ask the query ${String(args.ready).replaceAll('-', ' ')}`}${text(args.type) === null ? '' : ` of the ${names.type(String(args.type))} objects`}`;
        case 'list_fields':
            return text(args.type) === null ? 'List the fields of a type' : `List the fields of the ${names.type(String(args.type))} objects`;
        case 'get_threadpool':
            return 'Read the thread pool and its queued work';
        case 'list_timers':
            return 'List the timers';
        case 'verify_heap':
            return 'Check the heap for corruption';
        case 'get_out_of_memory':
            return 'Read the allocations that failed for lack of memory';
        case 'get_metadata':
            return text(args.target) === null ? 'Read metadata' : `Read the metadata of ${String(args.target)}`;
        case 'get_method':
            return `Read the IL of the method at ${text(args.address) ?? '?'}`;
        case 'decompile':
            return `Decompile ${text(args.target) === null ? 'the method' : `the method at ${String(args.target)}`} into C#`;
        case 'find_usages':
            return text(args.target) === null ? 'Find the code that uses a member' : `Find the code that uses ${memberWords(String(args.target), names)}`;
        case 'get_trace':
            return `Read trace ${text(args.traceId) ?? ''}`.trim();
        default:
            return tool;
    }
}

/** Where the model is, in words: whether what is sent leaves this machine. */
export function destination(model: Investigation['model']): string {
    const host = hostOf(model.endpoint);
    if (model.isLocal) {
        return model.provider === 'ollama' ? 'Ollama on this machine' : `a server on this machine (${host})`;
    }

    return `${host}, a service on the internet`;
}

function hostOf(endpoint: string): string {
    try {
        return new URL(endpoint).host;
    } catch {
        return endpoint;
    }
}
