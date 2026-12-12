import type { ReactNode } from 'react';
import { bytes, count } from '../../report/format';
import { CHART, growthPlot } from './growth';
import { Segmented } from './ViewSwitch';
import './graphs.css';

export type Measure = 'bytes' | 'objects';

/** A row of a diff, a type or an owner, with its bytes and count in each compared dump. */
export interface GrowthRow {
    readonly bytes: readonly (number | null)[];
    readonly counts: readonly (number | null)[];
}

const letter = (index: number): string => String.fromCharCode(65 + index);

/** Which value the charts draw: the bytes or the number of objects, never both on one chart, since their scales differ. */
export function MeasureSwitch({ measure, onChange }: { measure: Measure; onChange: (measure: Measure) => void }) {
    return (
        <Segmented
            label="Draw"
            value={measure}
            options={[
                ['bytes', 'Bytes'],
                ['objects', 'Objects'],
            ]}
            onChange={onChange}
        />
    );
}

/**
 * One small chart per row over the dumps in the order compared, all from zero to the largest value of any of them, so that
 * a line's height compares across the charts; each says its first and last value and the change.
 */
export function GrowthCharts<T extends GrowthRow>({
    label,
    rows,
    keyOf,
    measure,
    name: Name,
}: {
    label: string;
    rows: readonly T[];
    keyOf: (row: T) => string;
    measure: Measure;
    name: (props: { row: T }) => ReactNode;
}) {
    const valuesOf = (row: GrowthRow) => (measure === 'bytes' ? row.bytes : row.counts);
    const scale = Math.max(0, ...rows.flatMap((row) => valuesOf(row).map((v) => v ?? 0)));
    return (
        <ul className="plain growth-charts" aria-label={label}>
            {rows.map((row) => (
                <li key={keyOf(row)}>
                    <GrowthChart row={row} id={keyOf(row)} measure={measure} scale={scale} name={<Name row={row} />} />
                </li>
            ))}
        </ul>
    );
}

function GrowthChart({ row, id, measure, scale, name }: { row: GrowthRow; id: string; measure: Measure; scale: number; name: ReactNode }) {
    const values = measure === 'bytes' ? row.bytes : row.counts;
    const say = (value: number): string => (measure === 'bytes' ? bytes(value) : `${count(value)} ${value === 1 ? 'object' : 'objects'}`);
    const plot = growthPlot(values, scale);
    const [first, last] = [plot.points.at(0), plot.points.at(-1)];
    const change = first === undefined || last === undefined || first === last ? null : last.value - first.value;
    const said = values.map((value, i) => `${letter(i)} ${value === null ? 'not compared' : say(value)}`).join(', ');
    return (
        <figure className="growth-chart" data-row={id} data-values={values.map((v) => (v === null ? '' : String(v))).join(',')}>
            <figcaption>
                <span>{name}</span>
                {change !== null && first !== undefined && last !== undefined && (
                    <span className="change small">
                        {letter(first.dump)} {say(first.value)} to {letter(last.dump)} {say(last.value)}: {change < 0 ? '−' : '+'}
                        {say(Math.abs(change))}
                    </span>
                )}
            </figcaption>
            <svg width={CHART.width} height={CHART.height} viewBox={`0 0 ${String(CHART.width)} ${String(CHART.height)}`} role="img" aria-label={said}>
                <line className="grid" x1={CHART.left} x2={CHART.width - CHART.right} y1={CHART.top} y2={CHART.top} />
                {/* The top of the plot needs its own label only when the last point, which is labelled, is not the largest. */}
                {last?.value !== plot.top && (
                    <text className="axis" x={CHART.left} y={CHART.top - 5}>
                        {say(plot.top)}
                    </text>
                )}
                <line className="baseline" x1={CHART.left} x2={CHART.width - CHART.right} y1={plot.baseline} y2={plot.baseline} />
                <path className="growth-line" d={plot.path} />
                {plot.points.map((point) => (
                    <circle key={point.dump} className="growth-dot" cx={point.x} cy={point.y} r={4}>
                        <title>{`${letter(point.dump)}: ${say(point.value)}`}</title>
                    </circle>
                ))}
                {plot.xs.map((x, i) => (
                    <text key={i} className="axis" x={x} y={CHART.height - 6} textAnchor="middle">
                        {letter(i)}
                        {values[i] === null ? ' –' : ''}
                    </text>
                ))}
                {last !== undefined && (
                    <text className="end" x={last.x + 8} y={last.y + 4}>
                        {say(last.value)}
                    </text>
                )}
            </svg>
        </figure>
    );
}
