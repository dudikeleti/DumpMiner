import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import goldenFields from '../../../tests/golden/1.2/field-list-report.json';
import goldenAnswer from '../../../tests/golden/1.2/heap-query-report.json';
import goldenObjects from '../../../tests/golden/1.2/object-list-report.json';
import goldenCatalog from '../../../tests/golden/1.2/query-catalog.json';
import goldenTypes from '../../../tests/golden/1.2/type-report.json';
import { setExpert } from '../app/expert';
import type { HostClient } from '../host/client';
import type { HeapQueryGroup, HeapQueryReport, HeapQueryResult, HeapQueryValue, QueryCatalog, QueryField, ReadyQuery } from '../host/protocol';
import { textOf, wordsOf } from '../testing/text';
import { ExploreContext, type Explorer } from './context';
import { ask, ExploreSession, PAGE, type Query } from './explore-session';
import { HeapView } from './HeapView';
import { lookUpQuery, queryItems } from './palette';
import { describePlace, heapListPlace, Navigation, queryPlace, type QueryPlace } from './places';
import {
    askedFor,
    canList,
    changed,
    choiceOf,
    comparedBy,
    comparisonOf,
    comparisons,
    conditionOn,
    fieldChoices,
    groupFields,
    leadsOn,
    missing,
    needsNothing,
    queryCommand,
    quoted,
    setOf,
    settingsOf,
    startCondition,
    subjectOf,
    unquoted,
    valueForm,
    type FieldChoice,
} from './query-settings';

const catalog = goldenCatalog as unknown as QueryCatalog;
const answer = goldenAnswer as unknown as HeapQueryReport;

const ready = (name: string): ReadyQuery => {
    const found = catalog.queries.find((query) => query.query.name === name);
    if (found === undefined) {
        throw new Error(`There is no query ${name}.`);
    }

    return found;
};

const field = (name: string, kinds: QueryField['kinds'], more: Partial<QueryField> = {}): QueryField => ({
    name,
    kinds,
    type: null,
    declaringType: null,
    nullable: false,
    members: null,
    ...more,
});

const choices = (fields: readonly QueryField[], computedValues: readonly string[] = ['size()', 'type()'], path: string | null = null): FieldChoice[] =>
    fieldChoices({ path, fields, computedValues }, catalog);

const only = (one: QueryField): FieldChoice => {
    const [choice] = choices([one], []);
    if (choice === undefined) {
        throw new Error(`${one.name} cannot be chosen.`);
    }

    return choice;
};

const STATUS = field('Status', ['integer'], { members: ['Draft', 'Paid', 'Shipped', 'Lost'] });
const TENANT = field('TenantId', ['text'], { nullable: true });
const BUYER = field('Buyer', ['object'], { nullable: true });

const byField = ready('objects-by-field');
const [, fieldParameter] = byField.parameters;
const condition = fieldParameter === undefined ? null : conditionOn(byField, fieldParameter);
if (condition === null) {
    throw new Error('objects-by-field compares its field with nothing.');
}

describe('the settings of a query', () => {
    it('are written the same however they were reached, and leave out what stays at its default', () => {
        const query = ready('objects-by-field');
        const settings = settingsOf(['value="a=b"', 'type=Shop.Order', 'op=eq', 'field=Note', 'derived=true']);
        expect(settings.value).toBe('"a=b"');
        expect(setOf(query, settings)).toEqual(['type=Shop.Order', 'field=Note', 'value="a=b"']);
        expect(setOf(query, changed(settings, { derived: 'false', value: null }))).toEqual(['type=Shop.Order', 'field=Note', 'derived=false']);
        expect(setOf(ready('biggest-collections'), { items: '10000' })).toEqual([]);
        expect(setOf(ready('biggest-collections'), { items: '5' })).toEqual(['items=5']);
    });

    it('name what is still to fill in, and a text to look for that is empty is', () => {
        const query = ready('objects-by-field');
        expect(missing(query, {})).toEqual(['Type', 'Field', 'Value']);
        const settings = { type: 'Shop.Order', field: 'TenantId', value: '""' };
        expect(missing(query, settings)).toEqual([]);
        expect(missing(query, { ...settings, op: 'contains' })).toEqual(['Value']);
        expect(missing(query, { ...settings, op: 'ne', value: 'null' })).toEqual([]);
        expect(missing(ready('text-in-strings'), {})).toEqual(['Text']);
        expect(missing(ready('biggest-collections'), {})).toEqual([]);
    });

    it('ask for the derived types beside the type, and for no field where there is no type to list the fields of', () => {
        expect(askedFor(ready('group-by-field')).map((parameter) => parameter.name)).toEqual(['type', 'derived', 'field', 'minCount']);
        expect(askedFor(ready('disposed-objects'))).toEqual([]);
        expect(catalog.queries.filter(needsNothing).map((query) => query.query.name)).toEqual([
            'biggest-collections',
            'nearly-empty-collections',
            'disposed-objects',
            'event-subscribers',
            'web-requests',
            'web-requests-by-endpoint',
        ]);
    });

    it('ask for a field of the type a query itself names, where it names one', () => {
        const byEndpoint = ready('web-requests-by-endpoint');
        expect(askedFor(byEndpoint).map((parameter) => parameter.name)).toEqual(['by', 'minCount']);
        expect(subjectOf(byEndpoint, {})).toEqual({ type: 'Microsoft.AspNetCore.Http.DefaultHttpContext', derived: true });
        expect(subjectOf(ready('group-by-field'), {})).toBeNull();
        expect(subjectOf(ready('group-by-field'), { type: 'Shop.Order', derived: 'false' })).toEqual({ type: 'Shop.Order', derived: false });
        expect(subjectOf(ready('biggest-collections'), {})).toBeNull();
    });

    it('cover every query there is: the page has a control for each parameter, and shows all that an answer holds', () => {
        for (const query of catalog.queries) {
            const asked = askedFor(query);
            const beside = asked.flatMap((parameter) => {
                const compared = parameter.kind === 'field' ? conditionOn(query, parameter) : null;
                return compared === null ? [] : [compared.op, compared.value, compared.ignoreCase];
            });
            // An operator or a value is asked for beside the field it is about, never as a bare text.
            for (const parameter of asked.filter((p) => p.kind === 'operator' || p.kind === 'value')) {
                expect(beside, `${String(query.query.name)}: ${parameter.name}`).toContain(parameter);
            }

            // A required parameter the form does not ask for could never be filled in.
            expect(query.parameters.filter((parameter) => parameter.required && !asked.includes(parameter))).toEqual([]);
            // The page shows no sums and no liveness of its own: a query that asks for either needs a column first.
            expect([query.query.sum, query.query.from?.liveness ?? 'live']).toEqual([null, 'live']);
        }
    });
});

describe('what a field can be compared with', () => {
    it('follows from what it holds: its values are picked where they are known, and typed with how they are written elsewhere', () => {
        const words = (one: QueryField) => comparisons(only(one), catalog).map(([, text]) => text);
        expect(words(field('Gift', ['boolean']))).toEqual(['is', 'is not']);
        expect(words(TENANT)).toEqual(['is', 'is not', 'contains', 'starts with', 'ends with', 'is null', 'is not null']);
        expect(words(field('Units', ['integer']))).toEqual(['is', 'is not', 'is less than', 'is at most', 'is more than', 'is at least']);
        // An object has no value to type, and what is null in every object looked at is only null or not.
        expect(words(BUYER)).toEqual(['is null', 'is not null']);
        expect(words(field('Line', [], { nullable: true }))).toEqual(['is null', 'is not null']);

        expect(valueForm(only(STATUS))).toEqual({
            form: 'pick',
            options: [
                ['"Draft"', 'Draft'],
                ['"Paid"', 'Paid'],
                ['"Shipped"', 'Shipped'],
                ['"Lost"', 'Lost'],
            ],
        });
        expect(valueForm(only(field('Gift', ['boolean'])))).toMatchObject({ form: 'pick' });
        expect(valueForm(only(field('Units', ['integer'])))).toMatchObject({ form: 'typed' });
        expect(valueForm(only(field('Lane', ['character'])))).toEqual({ form: 'text', hint: 'One character.', most: 1 });
        expect(valueForm(only(field('At', ['time'], { type: 'System.DateTime' })))).toEqual({ form: 'text', hint: 'As 2026-03-01T10:00:00Z.' });
        expect(valueForm(only(field('On', ['time'], { type: 'System.Nullable<System.DateOnly>', nullable: true })))).toEqual({
            form: 'text',
            hint: 'As 2026-03-01.',
        });
        expect(valueForm(only(field('Key', ['integer', 'text'])))).toMatchObject({ form: 'typed' });
    });

    it('is listed with what it holds in words, without what no query can compare', () => {
        const listed = choices([STATUS, TENANT, field('Blob', ['struct']), field('Gone', ['unreadable'])], ['value()', 'length()']);
        expect(listed.map(({ name, label, holds }) => [name, label, holds])).toEqual([
            ['Status', 'Status', 'Draft, Paid, Shipped, …'],
            ['TenantId', 'TenantId', 'text, or null'],
            ['value()', 'The value itself', 'value()'],
            ['length()', 'Length', 'length()'],
        ]);
        // Under a field, names are of its object, and the text of a string is the field itself.
        expect(choices([field('Buyer.City', ['text'])], ['value()', 'length()'], 'Buyer').map(({ name, label }) => [name, label])).toEqual([
            ['Buyer.City', 'City'],
            ['Buyer.length()', 'Length'],
        ]);
    });

    it('goes on into the object a field holds, by the longest name that fits', () => {
        const listed = choices([field('Total.Amount', ['number']), BUYER, field('BuyerNote', ['text']), field('Buyer.Tag', ['object'])]);
        expect(choiceOf(listed, 'Buyer.City')?.name).toBe('Buyer');
        expect(choiceOf(listed, 'Buyer.Tag.Name')?.name).toBe('Buyer.Tag');
        expect(choiceOf(listed, 'BuyerNote')?.name).toBe('BuyerNote');
        expect(choiceOf(listed, 'Seller')).toBeNull();
        expect(choiceOf(listed, null)).toBeNull();
        expect(leadsOn(only(BUYER), 'Buyer')).toBe(true);
        // A text goes on only when what was asked is of it already, as its length: the list stays short otherwise.
        expect(leadsOn(only(TENANT), 'TenantId')).toBe(false);
        expect(leadsOn(only(TENANT), 'TenantId.length()')).toBe(true);
    });

    it('starts over with another field, keeps the value typed for another comparison, and drops what no longer applies', () => {
        expect(startCondition(condition, only(STATUS), catalog)).toEqual({ op: 'eq', value: null, ignoreCase: null });
        // An empty text is a value to look for; an object is asked about by whether it is null.
        expect(startCondition(condition, only(TENANT), catalog)).toEqual({ op: 'eq', value: '""' });
        expect(startCondition(condition, only(BUYER), catalog)).toEqual({ op: 'eq', value: 'null', ignoreCase: null });

        expect(comparedBy(condition, 'contains', only(TENANT), '"acme"')).toEqual({ op: 'contains', value: '"acme"' });
        expect(comparedBy(condition, 'not-null', only(TENANT), '"acme"')).toEqual({ op: 'ne', value: 'null', ignoreCase: null });
        expect(comparisonOf(condition, { op: 'ne', value: 'null' })).toBe('not-null');
        expect(comparisonOf(condition, { value: 'null' })).toBe('null');
        // The text "null" is a text.
        expect(comparisonOf(condition, { value: quoted('null') })).toBe('eq');
    });

    it('is sent as text in quotes, so that the host reads a text that looks like a number as text', () => {
        for (const text of ['', '42', 'null', 'say "hi"', 'C:\\temp', ' spaced ', 'naïve']) {
            expect(unquoted(quoted(text))).toBe(text);
        }

        expect(unquoted('Paid')).toBe('Paid');
        expect(unquoted('"torn')).toBe('"torn');
        expect(unquoted(null)).toBe('');
    });
});

describe('the command that asks the same', () => {
    it('quotes a value only where the shell or the tool would read it as something else', () => {
        const command = (dump: string, set: readonly string[]) => queryCommand(dump, 'objects-by-field', set);
        expect(command('/dumps/shop.dmp', ['type=Shop.Order', 'field=Status', 'value="Paid"'])).toBe(
            'dumpminer query /dumps/shop.dmp --ready objects-by-field --set type=Shop.Order --set field=Status --set value=Paid',
        );
        expect(command('/dumps/shop.dmp', ['type=Shop.Box<System.Int32>', 'value="42"', 'value="it\'s"'])).toBe(
            `dumpminer query /dumps/shop.dmp --ready objects-by-field --set 'type=Shop.Box<System.Int32>' --set 'value="42"' --set 'value=it'\\''s'`,
        );
        expect(command('/dumps/shop.dmp', ['value=null'])).toMatch(/--set value=null$/);
        expect(command('/dumps/shop.dmp', ['value="null"'])).toMatch(/--set 'value="null"'$/);
        expect(command('C:\\dumps\\my shop.dmp', ['type=Shop.Box<System.Int32>', 'value="New York"'])).toBe(
            'dumpminer query "C:\\dumps\\my shop.dmp" --ready objects-by-field --set "type=Shop.Box<System.Int32>" --set "value=New York"',
        );
        // No quoting of these reads the same in cmd and in PowerShell, so no command is better than a wrong one.
        for (const value of ['"42"', '"100%"', '"$home"', '"a\\\\b"']) {
            expect(command('C:\\dumps\\shop.dmp', [`value=${value}`]), value).toBeNull();
        }
    });
});

/** The host's answers, by its client's method names, as the golden documents have them. */
const GOLDEN: Record<string, unknown> = { queries: goldenCatalog, readyQuery: goldenAnswer, fields: goldenFields, types: goldenTypes, objects: goldenObjects };

/** An explorer whose session already holds the answers to the queries given, as a view finds them after its first render. */
async function explorer(queries: readonly Query[], answers: Record<string, unknown> = GOLDEN) {
    const client = Object.fromEntries(Object.entries(answers).map(([method, result]) => [method, vi.fn(() => Promise.resolve(structuredClone(result)))]));
    const session = new ExploreSession(client as unknown as HostClient, 'h-1');
    for (const query of queries) {
        session.ask(query);
    }

    await new Promise((resolve) => setTimeout(resolve, 0));
    const value: Explorer = { go: vi.fn(), replace: vi.fn(), session, dumpPath: '/dumps/shop.dmp' };
    const render = (node: ReactNode) => renderToStaticMarkup(<ExploreContext value={value}>{node}</ExploreContext>);
    return { client, session, render, text: (node: ReactNode) => textOf(render(node)), words: (node: ReactNode) => wordsOf(render(node)) };
}

const place = (name: string, set: readonly string[], more: Partial<QueryPlace> = {}): QueryPlace => ({
    kind: 'query',
    ready: name,
    set,
    asked: set,
    skip: 0,
    ...more,
});

/** The answer of the golden document with a part of its query and its result changed. */
const answered = (result: Partial<HeapQueryResult>, query: Partial<HeapQueryReport['query']> = {}): HeapQueryReport => {
    if (answer.result === null) {
        throw new Error('The golden answer has no result.');
    }

    return { ...answer, query: { ...answer.query, ...query }, result: { ...answer.result, ...result } };
};

const value = (kind: HeapQueryValue['kind'], text: string | null = null, more: Partial<HeapQueryValue> = {}): HeapQueryValue => ({
    kind,
    text,
    member: null,
    type: null,
    length: null,
    ...more,
});

afterEach(() => setExpert(false));

describe('the queries view', () => {
    it('lists every query with what it is for, among the lists of the heap', async () => {
        const { render } = await explorer([ask.queries()]);
        const markup = render(<HeapView place={{ kind: 'queries' }} />);
        expect(markup).toContain('<li aria-current="page"><b>Queries</b></li>');
        for (const { title, description } of catalog.queries) {
            expect(textOf(markup)).toContain(`${title}${description}`);
        }
    });

    it('waits for what a query needs, and says what that is', async () => {
        const { render, client } = await explorer([ask.queries(), ask.types(100, '')]);
        const markup = render(<HeapView place={{ kind: 'query', ready: 'objects-by-field', set: [], skip: 0 }} />);
        expect(textOf(markup)).toContain('Still to fill in: Type, Field, Value.');
        expect(markup).toMatch(/<button[^>]*type="submit"[^>]*disabled=""/);
        expect(markup).toMatch(/role="combobox"/);
        // No field is asked for before there is a type to list the fields of.
        expect(textOf(markup)).not.toContain('How to compare');
        // The list of the queries is a click away from each of them.
        expect(markup).toMatch(/<li aria-current="true"><span [^>]*role="link"[^>]*>Queries<\/span><\/li>/);
        expect(client.readyQuery).not.toHaveBeenCalled();
    });

    it('offers the comparison and the value once the field is picked, each from a list where the dump has one', async () => {
        const set = ['type=Shop.Order', 'field=Status', 'value="Paid"'];
        const queries = [ask.queries(), ask.types(100, 'Shop.Order'), ask.fields('Shop.Order', true)];
        const { render } = await explorer(queries);
        const status = render(<HeapView place={{ kind: 'query', ready: 'objects-by-field', set, skip: 0 }} />);
        expect(textOf(status)).toContain('How to compare');
        expect(status).toMatch(/<option[^>]*>Draft<\/option><option[^>]*>Paid<\/option>/);
        expect(textOf(status)).toContain('See every value of Status and how many objects have it');
        expect(textOf(status)).not.toContain('Still to fill in');
        // Upper and lower case matter to a text alone.
        expect(textOf(status)).not.toContain('Ignore upper and lower case');
    });

    it('asks a page of the answer with the settings as text, and a group with its values', async () => {
        const [group] = answer.result?.groups?.items ?? [];
        const set = ['type=Shop.Order', 'field=TenantId'];
        const { client } = await explorer([ask.readyQuery('group-by-field', set, PAGE), ask.readyQuery('group-by-field', set, 0, group)]);
        expect(client.readyQuery).toHaveBeenNthCalledWith(1, { handle: 'h-1', ready: 'group-by-field', set, skip: PAGE, top: PAGE }, expect.anything());
        expect(client.readyQuery).toHaveBeenNthCalledWith(2, { handle: 'h-1', ready: 'group-by-field', set, group, skip: 0, top: PAGE }, expect.anything());
    });

    it('states how many objects match, what was not looked at and what is not known', async () => {
        const set = ['type=Shop.Order', 'field=Status', 'value="Paid"', 'derived=false'];
        const { words } = await explorer([ask.queries(), ask.readyQuery('objects-by-field', set)]);
        const shown = words(<HeapView place={place('objects-by-field', set)} />);
        expect(shown).toContain('42 of the 96 objects looked at match, 2.0 KiB by themselves.');
        expect(shown).toContain('12 live objects of types that derive from Order were not looked at. Look at them too');
        expect(shown).toContain('1 more object may match: the dump lacks the memory of a value the query compares.');
        expect(shown).not.toContain('was asked before the change');
        const old = words(<HeapView place={place('objects-by-field', [...set, 'ignoreCase=true'], { asked: set })} />);
        expect(old).toContain('The answer below is to what was asked before the change.');
    });

    it('says so when nothing matches, and names types like one that no object is of', async () => {
        const none = { matched: { count: 0, bytes: 0, sum: null, summed: null }, derivedNotExamined: null, notRead: 0 };
        const asked = [ask.queries(), ask.readyQuery('biggest-collections', [])];
        const one = await explorer(asked, { ...GOLDEN, readyQuery: answered(none) });
        const nothing = one.text(<HeapView place={place('biggest-collections', [])} />);
        expect(nothing).toContain('None of the 96 objects looked at matches.');
        expect(nothing).not.toContain('What holds them');

        const other = await explorer(asked, { ...GOLDEN, readyQuery: answered({ ...none, examined: 0, similarTypes: ['Shop.Orders', 'Shop.OnlineOrder'] }) });
        expect(other.text(<HeapView place={place('biggest-collections', [])} />)).toContain(
            'There are no live objects of Order.Types with similar names: Orders, OnlineOrder.',
        );
    });

    it('shows each value as the dump holds it, and what holds the objects where a holder has several', async () => {
        const show = ['Status', 'Note', 'Key', 'Buyer', 'Line', 'count()', 'unusedBytes()', 'Id', 'Slot', 'Kind'];
        const values = [
            ...(answer.result?.objects?.items[0]?.values ?? []),
            value('integer', '12000'),
            value('integer', '202056'),
            value('integer', '9007199254740993'),
            value('absent'),
            value('type', 'Shop.Kind'),
        ];
        const objects = { total: 250, skip: 0, truncated: true, items: (answer.result?.objects?.items ?? []).map((item) => ({ ...item, values })) };
        const report = answered({ objects, groups: null, derivedNotExamined: null, notRead: 0 }, { show, groupBy: null });
        const { words, render } = await explorer([ask.queries(), ask.readyQuery('biggest-collections', [])], { ...GOLDEN, readyQuery: report });
        const shown = words(<HeapView place={place('biggest-collections', [])} />);
        expect(shown).toContain('Paid (5)');
        expect(shown).toContain('“a long note” (the first 11 of 512 characters)');
        expect(shown).toContain('7 long');
        expect(shown).toContain('0x7f3a1c02d718 Buyer');
        expect(shown).toMatch(/ null 12,000 197\.3 KiB 9007199254740993 no such field Kind /);
        // A computed value is headed in words, a field by its name.
        expect(shown).toMatch(/ Line Items Unused bytes Id Slot Kind Own size Type Held by /);
        expect(shown).toContain('What holds them');
        expect(shown).toContain('Archive.Orders 42');
        expect(shown).toContain('Cache.s_last static field 1');
        expect(shown).toContain('Objects 1 to 1 of 250.');

        setExpert(true);
        const expert = wordsOf(render(<HeapView place={place('biggest-collections', [])} />));
        expect(expert).toMatch(/ Line count\(\) unusedBytes\(\) Id /);
        expect(expert).toContain('12,000 202,056');
        expect(expert).toContain('dumpminer query /dumps/shop.dmp --ready biggest-collections Copy the command');
    });

    it('leaves out a table of holders or types that only repeats the rows of the objects', async () => {
        const each = (names: readonly string[]) => names.map((name) => ({ name, root: null, count: 1, bytes: 48 }));
        const report = answered(
            {
                groups: null,
                holders: { total: 2, skip: 0, truncated: false, items: each(['Shop.A.One', 'Shop.B.Two']) },
                types: { total: 2, skip: 0, truncated: false, items: each(['Shop.A', 'Shop.B']) },
            },
            { groupBy: null },
        );
        const { text } = await explorer([ask.queries(), ask.readyQuery('biggest-collections', [])], { ...GOLDEN, readyQuery: report });
        const shown = text(<HeapView place={place('biggest-collections', [])} />);
        expect(shown).not.toContain('What holds them');
        expect(shown).not.toContain('Their types');
    });

    it('lists the groups with a way to the objects of each, but for one whose value was not read', async () => {
        const set = ['type=Shop.Order', 'field=TenantId'];
        const group = (key: HeapQueryValue, count: number, example: string): HeapQueryGroup => ({
            keys: [key],
            objects: { count, bytes: count * 48, sum: null, summed: null },
            example,
        });
        const groups = {
            distinct: 5,
            total: 3,
            skip: 0,
            truncated: false,
            items: [group(value('text', 'north'), 30, '0x10'), group(value('unreadable'), 4, '0x20'), group(value('null'), 1, '0x30')],
        };
        const report = answered({ groups, objects: null, holders: null }, { where: null, minCount: 2, groupBy: ['TenantId'] });
        const { words, render } = await explorer([ask.queries(), ask.readyQuery('group-by-field', set)], { ...GOLDEN, readyQuery: report });
        const shown = words(<HeapView place={place('group-by-field', set)} />);
        expect(shown).toContain('They have 5 different values; 3 of them have at least 2 objects.');
        expect(shown).toContain('“north” 30 1.4 KiB List them');
        expect(shown).toContain('not read 4 192 bytes One of them: 0x20');
        // The one object of a group is its own list.
        expect(shown).toContain('null 1 48 bytes 0x30');
        expect(render(<HeapView place={place('group-by-field', set)} />)).toContain('aria-label="List them: the objects whose TenantId is “north”"');
        expect(canList(group(value('null'), 2, '0x30'))).toBe(true);
    });

    it('names a group by its values, with the way back to the answer it is of', async () => {
        const set = ['type=Shop.Order', 'key=Id'];
        const group: HeapQueryGroup = { keys: [value('text', 'north')], objects: { count: 30, bytes: 1440, sum: null, summed: null }, example: '0x10' };
        expect(groupFields(ready('repeated-keys'), settingsOf(set))).toEqual(['Id']);
        const { text } = await explorer([ask.queries(), ask.readyQuery('repeated-keys', set, 0, group)]);
        const shown = text(<HeapView place={place('repeated-keys', set, { group })} />);
        expect(shown).toContain('The same key loaded more than onceone group of it');
        expect(shown).toContain('Order objects whose Id is “north”');
        expect(shown).not.toContain('Run the query');
    });

    it('heads the values of a web request with a title, and in the expert view as the query names them', async () => {
        const { show } = ready('web-requests').query;
        const values = [value('text', 'GET'), value('text', '/seats/7'), value('text', ''), value('null'), value('boolean', 'false')];
        const objects = { total: 1, skip: 0, truncated: false, items: (answer.result?.objects?.items ?? []).slice(0, 1).map((item) => ({ ...item, values })) };
        const report = answered({ objects, groups: null }, { show, groupBy: null, holders: false });
        const { words, render } = await explorer([ask.queries(), ask.readyQuery('web-requests', [])], { ...GOLDEN, readyQuery: report });
        const shown = words(<HeapView place={place('web-requests', [])} />);
        expect(shown).toContain(' Address Method Path Query string Endpoint Client is gone Own size ');
        expect(shown).toContain(' “GET” “/seats/7” “” null false ');
        // It has nothing to change, so its answer needs no form.
        expect(shown).not.toContain('Run the query');

        setExpert(true);
        expect(wordsOf(render(<HeapView place={place('web-requests', [])} />))).toContain('_features.Collection._endpoint.DisplayName');
    });

    it('counts web requests by a field picked by its title, or by any other from the list of all', async () => {
        const [method, connection] = ['by=_features.Collection.Method', 'by=_features.Collection.ConnectionIdFeature'];
        const type = ask.fields('Microsoft.AspNetCore.Http.DefaultHttpContext', true);
        const { text } = await explorer([ask.queries(), type]);
        const form = (set: readonly string[]) => text(<HeapView place={{ kind: 'query', ready: 'web-requests-by-endpoint', set, skip: 0 }} />);
        expect(form([])).toContain('Field to count byEndpoint');
        expect(form([method])).toContain('Field to count byMethod');
        expect(form([method])).not.toContain('Which field');
        expect(form([connection])).toContain('Field to count byAnother field…');
        expect(form([connection])).toContain('Which field');
    });

    it('names a group of web requests by the title of what they have in common', async () => {
        const group: HeapQueryGroup = { keys: [value('text', 'GET')], objects: { count: 30, bytes: 1440, sum: null, summed: null }, example: '0x10' };
        const set = ['by=_features.Collection.Method'];
        const { text } = await explorer([ask.queries(), ask.readyQuery('web-requests-by-endpoint', set, 0, group)]);
        expect(text(<HeapView place={place('web-requests-by-endpoint', set, { group })} />)).toContain('DefaultHttpContext objects whose Method is “GET”');
    });

    it("is offered on the page of a type's objects, with the type filled in", async () => {
        const { text } = await explorer([ask.queries(), ask.objects('Shop.Order', 0)]);
        expect(text(<HeapView place={{ kind: 'objects', type: 'Shop.Order', skip: 0 }} />)).toContain(
            'Ask about the live ones:Objects by the value of a fieldHow many objects have each valueThe same key loaded more than once',
        );
    });
});

describe('the way to a query', () => {
    it('is named in back and forward, and the palette finds each query by its title once a letter is typed', async () => {
        expect(describePlace(heapListPlace('queries'))).toBe('the queries');
        expect(describePlace(queryPlace('biggest-collections'))).toBe('the query biggest collections');

        const { session, client } = await explorer([]);
        const go = vi.fn();
        lookUpQuery(session, '');
        expect(client.queries).not.toHaveBeenCalled();
        lookUpQuery(session, 'coll');
        await new Promise((resolve) => setTimeout(resolve, 0));
        const items = queryItems(session, 'coll', go);
        expect(items.filter((item) => item.group === 'Query').map((item) => item.label)).toEqual(catalog.queries.map((query) => query.title));
        items.find((item) => item.id === 'query-biggest-collections')?.run();
        // It needs nothing, so it is asked at once; one that needs a type waits.
        expect(go).toHaveBeenLastCalledWith(queryPlace('biggest-collections', [], true));
        items.find((item) => item.id === 'query-objects-by-field')?.run();
        expect(go).toHaveBeenLastCalledWith(queryPlace('objects-by-field'));
    });

    it('keeps what was filled in and asked as one step, which back returns to', () => {
        const navigation = new Navigation();
        navigation.go(queryPlace('objects-by-field'));
        navigation.replace({ tab: 'heap', heap: place('objects-by-field', ['type=Shop.Order'], { asked: ['type=Shop.Order'] }) });
        navigation.go({ tab: 'heap', heap: place('objects-by-field', ['type=Shop.Buyer']) }, false);
        expect(navigation.getSnapshot().focus).toBe(false);
        navigation.back();
        expect(navigation.current).toEqual({ tab: 'heap', heap: place('objects-by-field', ['type=Shop.Order']) });
    });
});
