import { Label, RadioButton, RadioField, RadioGroup } from 'react-aria-components';

/**
 * One choice of a few, as joined buttons: a group of radio buttons, so that Tab reaches the one chosen and the arrows
 * the others. Its label is shown before the buttons, so that no one has to guess what the choice changes.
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
        <RadioGroup className="view-switch" orientation="horizontal" value={value} onChange={(chosen) => onChange(chosen as K)}>
            <Label className="view-switch-label">{label}</Label>
            <span className="view-switch-options">
                {options.map(([key, text]) => (
                    <RadioField key={key} value={key}>
                        <RadioButton>{text}</RadioButton>
                    </RadioField>
                ))}
            </span>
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
