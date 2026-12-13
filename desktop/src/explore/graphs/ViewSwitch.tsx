import { RadioButton, RadioField, RadioGroup } from 'react-aria-components';

/**
 * One choice of a few, as joined buttons: a group of radio buttons, so that Tab reaches the one chosen and the arrows
 * the others.
 */
export function Segmented<K extends string>({
    label,
    value,
    options,
    onChange,
}: {
    label: string;
    value: K;
    options: readonly (readonly [K, string])[];
    onChange: (value: K) => void;
}) {
    return (
        <RadioGroup className="view-switch" aria-label={label} orientation="horizontal" value={value} onChange={(chosen) => onChange(chosen as K)}>
            {options.map(([key, text]) => (
                <RadioField key={key} value={key}>
                    <RadioButton>{text}</RadioButton>
                </RadioField>
            ))}
        </RadioGroup>
    );
}

/** Whether an answer is drawn as a graph or listed, by default as its table, which says the same with every detail. */
export function ViewSwitch({ graph, onChange, label, list = 'Table' }: { graph: boolean; onChange: (graph: boolean) => void; label: string; list?: string }) {
    return (
        <Segmented
            label={label}
            value={graph ? 'graph' : 'table'}
            options={[
                ['graph', 'Graph'],
                ['table', list],
            ]}
            onChange={(chosen) => onChange(chosen === 'graph')}
        />
    );
}
