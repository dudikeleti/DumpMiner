import { useRef, useState, type ReactNode } from 'react';
import {
    Button,
    CheckboxButton,
    CheckboxField,
    ComboBox,
    Group,
    I18nProvider,
    Input,
    Label,
    ListBox,
    ListBoxItem,
    NumberField,
    Popover,
    Select,
    SelectValue,
    Text,
    TextField,
} from 'react-aria-components';
import type { QueryCatalog, QueryParameter, ReadyQuery, TypeReport } from '../host/protocol';
import { count, plural } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { useLastDone, useSettled } from './HeapView';
import { PlaceLink } from './links';
import { queryPlace } from './places';
import {
    askedFor,
    changed,
    choiceOf,
    comparedBy,
    comparisonOf,
    comparisons,
    conditionOn,
    derivedOf,
    fieldChoices,
    isOn,
    leadsOn,
    missing,
    quoted,
    startCondition,
    subjectOf,
    typeOf,
    unquoted,
    valueForm,
    valueOf,
    type Comparison,
    type Condition,
    type FieldChoice,
    type Settings,
} from './query-settings';

/**
 * What a query asks to fill in or change, in the order its parameters come. Types, fields and an enum's values are
 * picked from lists that the dump gives, so that no name has to be known or guessed.
 */
export function QueryForm({
    query,
    catalog,
    settings,
    onChange,
    onAsk,
}: {
    query: ReadyQuery;
    catalog: QueryCatalog;
    settings: Settings;
    onChange: (settings: Settings) => void;
    onAsk: () => void;
}) {
    const change = (changes: Readonly<Record<string, string | null>>) => onChange(changed(settings, changes));
    const fields = askedFor(query).filter((parameter) => parameter.kind === 'field');
    // What compares a field is asked for beside it, once it is picked.
    const beside = new Set(fields.flatMap((field) => besides(query, field)));
    const waiting = missing(query, settings);
    return (
        <I18nProvider locale="en-US">
            <form
                className="query-form"
                aria-label="What to look for"
                onSubmit={(event) => {
                    event.preventDefault();
                    if (waiting.length === 0) {
                        onAsk();
                    }
                }}
            >
                {askedFor(query)
                    .filter((parameter) => !beside.has(parameter))
                    .map((parameter) => (
                        <Parameter key={parameter.name} parameter={parameter} query={query} catalog={catalog} settings={settings} change={change} />
                    ))}
                <div className="setup-actions">
                    <Button type="submit" className="react-aria-Button" isDisabled={waiting.length > 0}>
                        Run the query
                    </Button>
                    {waiting.length > 0 && <p className="small mute">Still to fill in: {waiting.join(', ')}.</p>}
                </div>
            </form>
        </I18nProvider>
    );
}

interface Part {
    parameter: QueryParameter;
    query: ReadyQuery;
    catalog: QueryCatalog;
    settings: Settings;
    change: (changes: Readonly<Record<string, string | null>>) => void;
}

function Parameter({ parameter, query, catalog, settings, change }: Part) {
    const { name, title } = parameter;
    const value = valueOf(parameter, settings);
    switch (parameter.kind) {
        case 'type':
            return (
                <TypePicker
                    label={title}
                    value={value}
                    // The fields of one type say nothing of another's.
                    onChange={(type) => {
                        const others = query.parameters.filter((other) => other.kind === 'field').flatMap((field) => [field, ...besides(query, field)]);
                        change({ ...Object.fromEntries(others.map((other) => [other.name, null])), [name]: type });
                    }}
                />
            );
        case 'field': {
            const Field = query.fieldTitles.length > 0 && conditionOn(query, parameter) === null ? TitledFieldParameter : FieldParameter;
            return (
                <Field key={settings[typeOf(query)?.name ?? '']} parameter={parameter} query={query} catalog={catalog} settings={settings} change={change} />
            );
        }
        case 'integer':
            return (
                <NumberField
                    className="field number"
                    value={value === null ? NaN : Number(value)}
                    onChange={(number) => change({ [name]: Number.isNaN(number) ? null : String(number) })}
                    {...(parameter.minimum === null ? {} : { minValue: parameter.minimum })}
                    {...(parameter.maximum === null ? {} : { maxValue: parameter.maximum })}
                    formatOptions={{ maximumFractionDigits: 0 }}
                >
                    <Label>{title}</Label>
                    <Input />
                </NumberField>
            );
        case 'boolean':
            return <Check parameter={parameter} settings={settings} change={change} />;
        case 'text':
        case 'value':
        case 'operator':
            return (
                <TextField className="field" value={value ?? ''} onChange={(text) => change({ [name]: text === '' ? null : text })}>
                    <Label>{title}</Label>
                    <Input spellCheck={false} autoComplete="off" />
                </TextField>
            );
    }
}

/** The parameters that say what a field is compared with. */
function besides(query: ReadyQuery, field: QueryParameter): QueryParameter[] {
    const condition = conditionOn(query, field);
    return condition === null ? [] : [condition.op, condition.value, condition.ignoreCase].filter((parameter) => parameter !== undefined);
}

function Check({ parameter, settings, change }: Pick<Part, 'parameter' | 'settings' | 'change'>) {
    return (
        <CheckboxField className="check" isSelected={isOn(parameter, settings)} onChange={(on) => change({ [parameter.name]: String(on) })}>
            <CheckboxButton>
                <span className="mark" aria-hidden="true" />
                {parameter.title}
            </CheckboxButton>
        </CheckboxField>
    );
}

const Description = ({ text }: { text: string }) => (
    <Text slot="description" className="small mute">
        {text}
    </Text>
);

/** How tall a list to pick from opens, in pixels, so that it does not cover the form it belongs to. */
const LIST_HEIGHT = 340;

/** How many types the list to pick one from holds, the ones with the most bytes first. */
const LISTED_TYPES = 100;

/** Picks one of the types that have live objects: the largest are listed, and a part of a name finds any other. */
function TypePicker({ label, value, onChange }: { label: string; value: string | null; onChange: (type: string) => void }) {
    const session = useExplorer()?.session ?? null;
    const [typed, setTyped] = useState({ text: value ?? '', of: value });
    if (typed.of !== value) {
        // Picked, or another question was gone back to.
        setTyped({ text: value ?? '', of: value });
    }

    const query = ask.types(LISTED_TYPES, useSettled(typed.text, 300));
    const answer = useLastDone(useAnswer(session, query));
    const types = answer.status === 'done' ? answer.result.types : null;
    const listed = (types?.items ?? []).map((item) => ({ type: item.type, objects: item.count }));
    // The one picked stays in the list whatever is typed, so that leaving the field puts its name back.
    const items = value === null || listed.some((item) => item.type === value) ? listed : [...listed, { type: value, objects: null }];
    return (
        <>
            <ComboBox
                className="field pick"
                items={items}
                inputValue={typed.text}
                onInputChange={(text) => setTyped({ text, of: value })}
                value={value}
                onChange={(key) => {
                    if (typeof key === 'string' && key !== value) {
                        onChange(key);
                    }
                }}
                menuTrigger="focus"
                allowsEmptyCollection
            >
                <Label>{label}</Label>
                <PickInput mono />
                <Description text={listedWords(types, typed.text.trim() === value ? '' : typed.text.trim(), value !== null)} />
                <Popover className="select-popover" maxHeight={LIST_HEIGHT}>
                    <ListBox<(typeof items)[number]>
                        renderEmptyState={() => <p className="small mute pick-empty">No type with live objects has this in its name.</p>}
                    >
                        {(item) => (
                            <ListBoxItem id={item.type} textValue={item.type} className="react-aria-ListBoxItem model-item pick-item">
                                <span className="mono">{item.type}</span>{' '}
                                {item.objects !== null && <span className="small mute">{plural(item.objects, 'object')}</span>}
                            </ListBoxItem>
                        )}
                    </ListBox>
                </Popover>
            </ComboBox>
            {answer.status !== 'done' && answer.status !== 'running' && (
                <Answered answer={answer} query={query} doing="Counting the objects by type">
                    {() => null}
                </Answered>
            )}
            {answer.status === 'done' && <Incomplete status={answer.result.status} reasonCode={answer.result.reasonCode} />}
        </>
    );
}

/** Which types the list holds, in words: one picked already is changed by typing another name. */
function listedWords(types: TypeReport['types'], typed: string, picked: boolean): string {
    if (types === null) {
        return 'Counting the objects by type: this walks the heap.';
    }

    if (picked && typed === '') {
        return 'Type a part of a name to pick another type.';
    }

    const named = typed === '' ? '' : ` with “${typed}” in the name`;
    return types.truncated
        ? `Of the ${plural(types.total, 'type')} with live objects${typed === '' ? '' : ' and'}${named}, the list has the ${count(types.items.length)} that take the most memory: type more of the name to find another.`
        : `The list has every type with live objects${typed === '' ? '' : ' and'}${named}.`;
}

/**
 * The text of a choice from a list, with the button that opens the list. A click into it selects the choice's text, as
 * Tab does, so that what is typed next looks for another choice instead of adding to the name of this one.
 */
function PickInput({ mono = false }: { mono?: boolean }) {
    const entered = useRef(false);
    return (
        <Group className="pick-input">
            <Input
                className={`react-aria-Input${mono ? ' mono' : ''}`}
                spellCheck={false}
                onPointerDown={(e) => {
                    entered.current = document.activeElement !== e.currentTarget;
                }}
                onClick={(e) => {
                    if (entered.current) {
                        e.currentTarget.select();
                    }
                }}
            />
            <Button className="react-aria-Button quiet pick-open" aria-label="Show the list">
                <span aria-hidden="true">▾</span>
            </Button>
        </Group>
    );
}

/** The choice that opens the list of every field, beside the ones a query has titles for. */
const ANOTHER = 'Another field…';

/** Picks one of the fields a query has titles for, or any other from the list the dump gives. */
function TitledFieldParameter(part: Part) {
    const { parameter, query, settings, change } = part;
    const value = valueOf(parameter, settings);
    const isTitled = query.fieldTitles.some((title) => title.field === value);
    const [another, setAnother] = useState(!isTitled);
    return (
        <>
            <Pick
                label={parameter.title}
                options={[...query.fieldTitles.map(({ field, title }) => [field, title] as const), [ANOTHER, ANOTHER] as const]}
                value={another ? ANOTHER : value}
                onChange={(field) => {
                    setAnother(field === ANOTHER);
                    if (field !== ANOTHER) {
                        change({ [parameter.name]: field });
                    }
                }}
            />
            {another && <FieldParameter {...part} parameter={{ ...parameter, title: 'Which field' }} />}
        </>
    );
}

/** Picks a field of the type picked, and what to compare it with where the query compares it. */
function FieldParameter({ parameter, query, catalog, settings, change }: Part) {
    const subject = subjectOf(query, settings);
    const condition = conditionOn(query, parameter);
    if (subject === null) {
        return null;
    }

    return (
        <FieldPicker
            label={parameter.title}
            description={parameter.description}
            type={subject.type}
            derived={subject.derived}
            path={null}
            itself={null}
            value={valueOf(parameter, settings)}
            catalog={catalog}
            onChange={(choice) => change({ ...(condition === null ? {} : startCondition(condition, choice, catalog)), [parameter.name]: choice.name })}
        >
            {(choice) =>
                condition !== null && (
                    <ConditionFields condition={condition} choice={choice} query={query} catalog={catalog} settings={settings} change={change} />
                )
            }
        </FieldPicker>
    );
}

/**
 * Picks a field, or a value computed from the object. Under one that holds an object, a second list offers the fields
 * of that object, and so on down, for as long as the user goes on.
 */
function FieldPicker({
    label,
    description,
    type,
    derived,
    path,
    itself,
    value,
    catalog,
    onChange,
    children,
}: {
    label: string;
    description: string;
    type: string;
    derived: boolean;
    /** The field that holds the objects whose fields these are; null for the objects of the type. */
    path: string | null;
    /** The choice of that field itself, rather than of one of its object's. */
    itself: FieldChoice | null;
    value: string | null;
    catalog: QueryCatalog;
    onChange: (choice: FieldChoice) => void;
    /** What follows the choice made, at the end of the lists. */
    children: (choice: FieldChoice) => ReactNode;
}) {
    const session = useExplorer()?.session ?? null;
    const query = ask.fields(type, derived, path);
    const answer = useAnswer(session, query);
    if (answer.status !== 'done') {
        return (
            <Answered
                answer={answer}
                query={query}
                doing={path === null ? 'Reading which fields the objects have' : `Reading which fields the objects in ${path} have`}
            >
                {() => null}
            </Answered>
        );
    }

    const choices = [...(itself === null ? [] : [itself]), ...fieldChoices(answer.result, catalog)];
    const chosen = itself !== null && value === itself.name ? itself : choiceOf(choices, value);
    // Under a field whose objects are all null there is nothing to go on to.
    const alone = itself !== null && choices.length === 1;
    const further = chosen !== null && chosen !== itself && leadsOn(chosen, value);
    const after = chosen === null ? null : children(chosen);
    return (
        <>
            <Incomplete status={answer.result.status} reasonCode={answer.result.reasonCode} />
            {!alone && (
                <ComboBox
                    className="field pick"
                    defaultItems={choices}
                    value={chosen?.name ?? null}
                    onChange={(key) => {
                        const choice = choices.find((c) => c.name === key);
                        if (choice !== undefined && choice.name !== value) {
                            onChange(choice);
                        }
                    }}
                    menuTrigger="focus"
                >
                    <Label>{label}</Label>
                    <PickInput />
                    <Description text={description} />
                    <Popover className="select-popover" maxHeight={LIST_HEIGHT}>
                        <ListBox<FieldChoice>>
                            {(choice) => (
                                <ListBoxItem
                                    id={choice.name}
                                    textValue={choice === itself ? itselfWords(choice) : choice.label}
                                    className="react-aria-ListBoxItem model-item pick-item"
                                >
                                    <span className={choice.computed || choice === itself ? undefined : 'mono'}>
                                        {choice === itself ? itselfWords(choice) : choice.label}
                                    </span>{' '}
                                    <span className={`small mute${choice.computed ? ' mono' : ''}`}>{choice.holds}</span>
                                </ListBoxItem>
                            )}
                        </ListBox>
                    </Popover>
                </ComboBox>
            )}
            {further ? (
                <FieldPicker
                    key={chosen.name}
                    label={`${chosen.kinds.includes('object') ? 'Field' : 'What'} of ${chosen.label}`}
                    description={
                        chosen.kinds.includes('object')
                            ? `${chosen.label} holds an object: pick one of its fields, or leave it at the object itself.`
                            : 'The text itself, or what can be computed from it, such as its length.'
                    }
                    type={type}
                    derived={derived}
                    path={chosen.name}
                    itself={chosen}
                    value={value}
                    catalog={catalog}
                    onChange={onChange}
                >
                    {children}
                </FieldPicker>
            ) : (
                after
            )}
        </>
    );
}

const itselfWords = (choice: FieldChoice): string => (choice.kinds.includes('object') ? 'The object itself' : 'The text itself');

/** How to compare the field picked, and with what. */
function ConditionFields({ condition, choice, query, catalog, settings, change }: Omit<Part, 'parameter'> & { condition: Condition; choice: FieldChoice }) {
    const offered = comparisons(choice, catalog);
    const comparison = comparisonOf(condition, settings);
    const { op, value, ignoreCase } = condition;
    const typed = valueOf(value, settings);
    const isNull = comparison === 'null' || comparison === 'not-null';
    const set = (text: string | null) => change({ [value.name]: text });
    const type = typeOf(query);
    const groups = catalog.queries.find((other) => other.query.name === 'group-by-field');
    return (
        <>
            {op !== undefined && (
                <Pick
                    label={op.title}
                    options={offered}
                    value={comparison}
                    onChange={(key) => change(comparedBy(condition, key as Comparison, choice, typed))}
                />
            )}
            {!isNull && <ValueField label={value.title} choice={choice} value={typed} onChange={set} />}
            {ignoreCase !== undefined && !isNull && choice.kinds.length === 1 && choice.kinds[0] === 'text' && (
                <Check parameter={ignoreCase} settings={settings} change={change} />
            )}
            {groups !== undefined && type !== undefined && (
                <p className="small">
                    Not sure which values there are?{' '}
                    <PlaceLink
                        to={queryPlace(
                            'group-by-field',
                            [`type=${valueOf(type, settings) ?? ''}`, `field=${choice.name}`, ...(isOn(derivedOf(query), settings) ? [] : ['derived=false'])],
                            true,
                        )}
                    >
                        See every value of {choice.name} and how many objects have it
                    </PlaceLink>
                </p>
            )}
        </>
    );
}

/** What to compare with: picked where the values are known, as an enum's, and typed otherwise, with how it is written. */
function ValueField({
    label,
    choice,
    value,
    onChange,
}: {
    label: string;
    choice: FieldChoice;
    value: string | null;
    onChange: (value: string | null) => void;
}) {
    const form = valueForm(choice);
    if (form.form === 'pick') {
        return <Pick label={label} options={form.options} value={value} onChange={onChange} />;
    }

    const text = form.form === 'text';
    const whole = choice.kinds.includes('text');
    return (
        <TextField
            className="field"
            value={text ? unquoted(value) : (value ?? '')}
            onChange={(typed) =>
                onChange(text ? (typed === '' && !whole ? null : quoted(whole ? typed : typed.trimStart())) : typed.trim() === '' ? null : typed.trim())
            }
            {...(text && form.most !== undefined ? { maxLength: form.most } : {})}
        >
            <Label>{label}</Label>
            <Input spellCheck={false} autoComplete="off" />
            {form.hint !== null && <Description text={form.hint} />}
        </TextField>
    );
}

/** One of a few, from a list that opens. */
function Pick({
    label,
    options,
    value,
    onChange,
}: {
    label: string;
    options: readonly (readonly [string, string])[];
    value: string | null;
    onChange: (value: string) => void;
}) {
    return (
        <Select className="field part-select" value={value} onChange={(key) => key !== null && onChange(String(key))} placeholder="Pick one">
            <Label>{label}</Label>
            <Button className="react-aria-Button select-button">
                <SelectValue />
                <span aria-hidden="true">▾</span>
            </Button>
            <Popover className="select-popover">
                <ListBox>
                    {options.map(([key, text]) => (
                        <ListBoxItem key={key} id={key} className="react-aria-ListBoxItem model-item part-item">
                            {text}
                        </ListBoxItem>
                    ))}
                </ListBox>
            </Popover>
        </Select>
    );
}
