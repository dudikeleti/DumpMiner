import type { HeapQueryGroup, HeapQueryValue, QueryCatalog, QueryField, QueryOperator, QueryParameter, ReadyQuery } from '../host/protocol';
import { shellArgument } from '../report/clipboard';
import type { QueryPlace } from './places';

// What the form of a heap query holds, as the `name=value` the host reads, and which choices fit what was chosen before.

/** What a query's form holds: the text of each parameter that is filled in or changed, by the parameter's name. */
export type Settings = Readonly<Record<string, string>>;

export const settingsOf = (set: readonly string[]): Settings =>
    Object.fromEntries(
        set.map((setting) => {
            const equals = setting.indexOf('=');
            return [setting.slice(0, equals), setting.slice(equals + 1)];
        }),
    );

/**
 * What is sent of the settings: each in the order the query lists its parameters, without those left at their default,
 * so that the same question is always written the same.
 */
export const setOf = (query: ReadyQuery, settings: Settings): string[] =>
    query.parameters.flatMap(({ name, default: usual }) => {
        const value = settings[name];
        return value === undefined || (usual !== null && value === String(usual)) ? [] : [`${name}=${value}`];
    });

/** The settings with some changed; null puts one back to its default, or empties one that has none. */
export const changed = (settings: Settings, changes: Readonly<Record<string, string | null>>): Settings =>
    Object.fromEntries(Object.entries({ ...settings, ...changes }).filter((entry): entry is [string, string] => entry[1] !== null));

/** What a parameter is set to: what was filled in, or its default; null for one that has none and waits. */
export const valueOf = (parameter: QueryParameter, settings: Settings): string | null =>
    settings[parameter.name] ?? (parameter.default === null ? null : String(parameter.default));

export const isOn = (parameter: QueryParameter | undefined, settings: Settings): boolean => parameter !== undefined && valueOf(parameter, settings) === 'true';

/** The condition of the query that a parameter fills in a part of, as `where[0]`; null for a parameter of anything else. */
const conditionOf = (parameter: QueryParameter): string | null =>
    parameter.targets.map((target) => /^(where\[\d+\])\./.exec(target)?.[1]).find((condition) => condition !== undefined) ?? null;

/** The parameters that say how a chosen field is compared and with what: those of the condition the field is in. */
export interface Condition {
    readonly op: QueryParameter | undefined;
    readonly value: QueryParameter;
    readonly ignoreCase: QueryParameter | undefined;
}

/** What the field a parameter names is compared with; null when the query asks for no value of it, as one that groups by it. */
export function conditionOn(query: ReadyQuery, field: QueryParameter): Condition | null {
    const condition = conditionOf(field);
    const others = query.parameters.filter((other) => other !== field && conditionOf(other) === condition);
    const value = others.find((other) => other.kind === 'value');
    return condition === null || value === undefined
        ? null
        : { op: others.find((other) => other.kind === 'operator'), value, ignoreCase: others.find((other) => other.kind === 'boolean') };
}

/** The parameter that names the type whose fields the others are of. */
export const typeOf = (query: ReadyQuery): QueryParameter | undefined => query.parameters.find((parameter) => parameter.kind === 'type');

/** The parameter that says whether the types that derive from it are looked at too. */
export const derivedOf = (query: ReadyQuery): QueryParameter | undefined => query.parameters.find((parameter) => parameter.targets.includes('from.derived'));

/** The objects whose fields a query is about: of the type picked, or the one the query itself names; null while there is none. */
export function subjectOf(query: ReadyQuery, settings: Settings): { readonly type: string; readonly derived: boolean } | null {
    const parameter = typeOf(query);
    const derived = derivedOf(query);
    const type = parameter === undefined ? (query.query.from?.type ?? null) : valueOf(parameter, settings);
    return type === null ? null : { type, derived: derived === undefined ? query.query.from?.derived === true : isOn(derived, settings) };
}

/** What to call a field of a query's answer: the title the query has for it, or its name. */
export const fieldWords = (query: ReadyQuery, field: string): string => query.fieldTitles.find((title) => title.field === field)?.title ?? field;

/**
 * The parameters a form can ask for, in the order to ask: whether to look at derived types comes with the type. A field
 * is picked from those of a type, so a query that names no type cannot offer one, and it stays as the query has it.
 */
export function askedFor(query: ReadyQuery): readonly QueryParameter[] {
    const type = typeOf(query);
    const derived = derivedOf(query);
    return type === undefined
        ? query.parameters.filter((parameter) => parameter.kind !== 'field' || (query.query.from?.type ?? null) !== null)
        : query.parameters.flatMap((parameter) => (parameter === type && derived !== undefined ? [type, derived] : parameter === derived ? [] : [parameter]));
}

/** Whether a query answers without anything filled in. */
export const needsNothing = (query: ReadyQuery): boolean => query.parameters.every((parameter) => !parameter.required);

/** The operators that look for one text in another, which an empty text has no answer for. */
const SEARCHES: ReadonlySet<string> = new Set<QueryOperator['operator']>(['contains', 'starts-with', 'ends-with']);

/** What is still to fill in before the query can be asked, by the titles of its parameters. */
export function missing(query: ReadyQuery, settings: Settings): string[] {
    const op = query.parameters.find((parameter) => parameter.kind === 'operator');
    const search = op !== undefined && SEARCHES.has(valueOf(op, settings) ?? '');
    return query.parameters
        .filter((parameter) => {
            const value = valueOf(parameter, settings);
            return parameter.required && (value === null || value === '' || (search && parameter.kind === 'value' && value === EMPTY_TEXT));
        })
        .map((parameter) => parameter.title);
}

/** One thing to compare or group by: a field, a computed value, or an object or text that is the field itself. */
export interface FieldChoice {
    /** The name a query has it by, from an object of the type asked about. */
    readonly name: string;
    /** The short name, for a list that is itself about the fields of one object: without that object's own name. */
    readonly label: string;
    /** What it holds, in words. */
    readonly holds: string;
    readonly kinds: QueryField['kinds'];
    readonly nullable: boolean;
    /** The names of an enum's values; null for any other. */
    readonly members: readonly string[] | null;
    /** The type it is declared with, as `System.DateOnly`. */
    readonly type: string | null;
    readonly computed: boolean;
}

type Kind = QueryField['kinds'][number];

const KIND_WORDS: Readonly<Partial<Record<Kind, string>>> = {
    boolean: 'true or false',
    integer: 'whole number',
    number: 'number',
    character: 'character',
    text: 'text',
    guid: 'GUID',
    time: 'time',
    duration: 'duration',
    type: 'type name',
    object: 'object',
    struct: 'struct',
    unreadable: 'not read',
};

const LISTED_MEMBERS = 3;

function holdsWords({ kinds, nullable, members }: Pick<QueryField, 'kinds' | 'nullable' | 'members'>): string {
    if (kinds.length === 0) {
        return 'null in the objects looked at';
    }

    const what =
        members !== null && members.length > 0
            ? `${members.slice(0, LISTED_MEMBERS).join(', ')}${members.length > LISTED_MEMBERS ? ', …' : ''}`
            : kinds.map((kind) => KIND_WORDS[kind] ?? kind).join(' or ');
    return nullable ? `${what}, or null` : what;
}

/**
 * What can be chosen of the objects a field list is about: their fields, and the values computed from them. A field that
 * a query can neither compare nor group by, as a struct whose fields the dump does not name, is left out.
 */
export function fieldChoices(
    report: { readonly path: string | null; readonly fields: readonly QueryField[] | null; readonly computedValues: readonly string[] | null },
    catalog: QueryCatalog,
): FieldChoice[] {
    const prefix = report.path === null ? '' : `${report.path}.`;
    const fields = (report.fields ?? [])
        .filter((field) => field.nullable || field.kinds.some((kind) => kind !== 'struct' && kind !== 'unreadable'))
        .map((field) => ({
            name: field.name,
            label: field.name.slice(prefix.length),
            holds: holdsWords(field),
            kinds: field.kinds,
            nullable: field.nullable,
            members: field.members !== null && field.members.length > 0 ? field.members : null,
            type: field.type,
            computed: false,
        }));
    const computed = catalog.computedValues
        // The text of a string is the field that holds it, which the list this one is under has already.
        .filter((value) => report.computedValues?.includes(value.name) === true && !(value.name === 'value()' && report.path !== null))
        .map((value) => ({
            name: `${prefix}${value.name}`,
            label: value.title,
            holds: value.name,
            kinds: value.kind === null ? [] : [value.kind],
            nullable: false,
            members: null,
            type: null,
            computed: true,
        }));
    return [...fields, ...computed];
}

const isUnder = (field: string | null, choice: FieldChoice): boolean => !choice.computed && field?.startsWith(`${choice.name}.`) === true;

/** Whether the fields of what a choice holds are offered too: of an object, and of anything else that `field` already is one of. */
export const leadsOn = (choice: FieldChoice, field: string | null): boolean => (!choice.computed && choice.kinds.includes('object')) || isUnder(field, choice);

/** The choice a field's name is under: the field itself, or the one that holds the object it is a field of. */
export const choiceOf = (choices: readonly FieldChoice[], field: string | null): FieldChoice | null =>
    field === null
        ? null
        : choices
              .filter((choice) => choice.name === field || isUnder(field, choice))
              .reduce<FieldChoice | null>((longest, choice) => (longest === null || choice.name.length > longest.name.length ? choice : longest), null);

/** A comparison as the form offers it: an operator of the catalog, or whether the value is null, which needs nothing to compare with. */
export type Comparison = QueryOperator['operator'] | 'null' | 'not-null';

/** The comparisons that have an answer for what a field holds, in words that follow the field's name. */
export function comparisons(choice: FieldChoice, catalog: QueryCatalog): readonly (readonly [Comparison, string])[] {
    const compared: readonly Kind[] = choice.kinds.filter((kind) => kind !== 'object');
    return [
        // An object's address is no value to look for: its fields are, which the next list offers.
        ...catalog.operators
            .filter(({ operator, kinds }) => operator !== 'same-as' && kinds.some((kind) => compared.includes(kind)))
            .map(({ operator, description }) => [operator, description] as const),
        ...(choice.nullable
            ? ([
                  ['null', 'is null'],
                  ['not-null', 'is not null'],
              ] as const)
            : []),
    ];
}

const NULL = 'null';

/** How a parameter's text writes an empty text: in quotes, as every text is, so that a text that reads like a number stays text. */
const EMPTY_TEXT = '""';

/** The comparison the settings hold. */
export function comparisonOf({ op, value }: Condition, settings: Settings): Comparison {
    const operator = (op === undefined ? 'eq' : (valueOf(op, settings) ?? 'eq')) as Comparison;
    return valueOf(value, settings) !== NULL ? operator : operator === 'ne' ? 'not-null' : 'null';
}

/** How a value is asked for: picked from a list, or typed, as a text of its own or as the host reads it. */
export type ValueForm =
    | { readonly form: 'pick'; readonly options: readonly (readonly [string, string])[] }
    | { readonly form: 'text'; readonly hint: string | null; readonly most?: number }
    | { readonly form: 'typed'; readonly hint: string };

const HINTS: Readonly<Partial<Record<Kind, string>>> = {
    character: 'One character.',
    guid: 'As 00000002-04d2-162e-0102-030405060708.',
    duration: 'As 00:30:00 for half an hour, or 1.12:00:00 for a day and a half.',
    type: 'A full name with its namespace, or a part of one to look for.',
};

const TIME_HINTS: Readonly<Record<string, string>> = {
    'System.DateOnly': 'As 2026-03-01.',
    'System.TimeOnly': 'As 09:30:00.',
};

/** How to ask for a value to compare what a field holds with. */
export function valueForm({ kinds, members, type }: FieldChoice): ValueForm {
    const [kind, ...others] = kinds.filter((k) => k !== 'object' && k !== 'struct' && k !== 'unreadable');
    if (members !== null) {
        return { form: 'pick', options: members.map((member) => [quoted(member), member]) };
    }

    if (kind === undefined || others.length > 0) {
        return { form: 'typed', hint: 'The objects hold values of several kinds here: a number is compared as a number, and "1234" in quotes as text.' };
    }

    switch (kind) {
        case 'boolean':
            return {
                form: 'pick',
                options: [
                    ['true', 'true'],
                    ['false', 'false'],
                ],
            };
        case 'integer':
            return { form: 'typed', hint: 'A whole number, or hexadecimal as 0x1F.' };
        case 'number':
            return { form: 'typed', hint: 'A number, as 12.5.' };
        case 'text':
            return { form: 'text', hint: 'Left empty, it stands for a text with no characters.' };
        case 'time':
            return { form: 'text', hint: TIME_HINTS[type?.replace(/^System\.Nullable<(.+)>$/, '$1') ?? ''] ?? 'As 2026-03-01T10:00:00Z.' };
        default:
            return { form: 'text', hint: HINTS[kind] ?? null, ...(kind === 'character' ? { most: 1 } : {}) };
    }
}

/** A text as a parameter takes it, so that the host reads it as text whatever it looks like. */
export const quoted = (text: string): string => JSON.stringify(text);

/** The text a parameter holds, as it was typed. */
export function unquoted(value: string | null): string {
    if (value?.startsWith('"') !== true) {
        return value ?? '';
    }

    try {
        const text: unknown = JSON.parse(value);
        return typeof text === 'string' ? text : value;
    } catch {
        return value;
    }
}

/** What the comparison of a field starts with once the field is picked: its first one, with nothing to compare with yet. */
export function startCondition(condition: Condition, choice: FieldChoice, catalog: QueryCatalog): Record<string, string | null> {
    const first = comparisons(choice, catalog)[0]?.[0] ?? 'eq';
    return comparedBy(condition, first, choice, null);
}

/** The settings that ask for a comparison, keeping the value typed for the one before. */
export function comparedBy(
    { op, value, ignoreCase }: Condition,
    comparison: Comparison,
    choice: FieldChoice,
    typed: string | null,
): Record<string, string | null> {
    const isNull = comparison === 'null' || comparison === 'not-null';
    const text = choice.kinds.length === 1 && choice.kinds[0] === 'text';
    return {
        ...(op === undefined ? {} : { [op.name]: comparison === 'null' ? 'eq' : comparison === 'not-null' ? 'ne' : comparison }),
        [value.name]: isNull ? NULL : typed === null || typed === NULL ? (text ? EMPTY_TEXT : null) : typed,
        ...(ignoreCase === undefined || (text && !isNull) ? {} : { [ignoreCase.name]: null }),
    };
}

/** The fields a query with these settings groups by. */
export const groupFields = (query: ReadyQuery, settings: Settings): string[] =>
    (query.query.groupBy ?? []).map((field, i) => {
        const parameter = query.parameters.find((p) => p.targets.includes(`groupBy[${String(i)}]`));
        return (parameter === undefined ? null : valueOf(parameter, settings)) ?? field;
    });

/** Whether the objects of a group can be listed: a value that is missing or was not read finds no object by itself. */
export const canList = (group: HeapQueryGroup): boolean => !group.keys.some((key) => ['absent', 'unreadable', 'struct'].includes(key.kind));

/** A value in words, for a heading or a label; the views show it in more detail. */
export function valueWords(value: HeapQueryValue): string {
    switch (value.kind) {
        case 'null':
            return 'null';
        case 'absent':
            return 'no such field';
        case 'unreadable':
            return 'not read';
        case 'text':
            return value.text === null ? 'a text' : `“${value.text}${value.length === null ? '' : '…'}”`;
        case 'struct':
            return value.type ?? 'a struct';
        default:
            return value.member ?? value.text ?? '';
    }
}

/** The place of a query whose answer is of what its form holds now, from its first page. */
export const askedPlace = ({ ready, set }: QueryPlace): QueryPlace => ({ kind: 'query', ready, set, asked: set, skip: 0 });

/**
 * The command that asks the same, of the command-line tool on a Windows machine or another, as the dump's path tells;
 * null when a value has characters that Windows' shells do not read alike.
 */
export function queryCommand(dumpPath: string, ready: string, set: readonly string[]): string | null {
    const dump = shellArgument(dumpPath);
    const windows = /^[A-Za-z]:[\\/]/.test(dumpPath) || dumpPath.startsWith('\\\\');
    const settings: string[] = [];
    for (const setting of set) {
        const plain = plainSetting(setting);
        if (windows && /["%$`!\\]/.test(plain)) {
            return null;
        }

        settings.push(`--set ${/^[\w@%+=:,./-]+$/.test(plain) ? plain : windows ? `"${plain}"` : `'${plain.replaceAll("'", `'\\''`)}'`}`);
    }

    return ['dumpminer query', dump, `--ready ${ready}`, ...settings].join(' ');
}

/** A setting without the quotes of its text where the tool reads it as text without them, as anything that is no other JSON value. */
function plainSetting(setting: string): string {
    const equals = setting.indexOf('=') + 1;
    const value = setting.slice(equals);
    const text = unquoted(value);
    try {
        JSON.parse(text);
        return setting;
    } catch {
        return `${setting.slice(0, equals)}${text}`;
    }
}
