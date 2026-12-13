import { ToggleButton, ToggleButtonGroup } from 'react-aria-components';

/** Whether an answer is drawn as a graph or listed, by default as its table, which says the same with every detail. */
export function ViewSwitch({ graph, onChange, label, list = 'Table' }: { graph: boolean; onChange: (graph: boolean) => void; label: string; list?: string }) {
    return (
        <ToggleButtonGroup
            className="view-switch"
            aria-label={label}
            selectionMode="single"
            disallowEmptySelection
            selectedKeys={[graph ? 'graph' : 'table']}
            onSelectionChange={(keys) => onChange(keys.has('graph'))}
        >
            <ToggleButton id="graph">Graph</ToggleButton>
            <ToggleButton id="table">{list}</ToggleButton>
        </ToggleButtonGroup>
    );
}
