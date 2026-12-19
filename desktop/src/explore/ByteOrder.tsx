import { hexBytes, littleEndian, offsetText } from './layout';
import './header-word.css';

const integer = new Intl.NumberFormat('en-US');

export interface ByteOrderProps {
    /** The bytes as the dump holds them, lowest address first: two hexadecimal digits each. */
    readonly bytes: readonly string[];
    /** The offset of the first byte from the object's address; each byte is named by its own. */
    readonly offset: number;
    /** Offsets in hexadecimal, as SOS prints them: the expert view. */
    readonly hex: boolean;
    /** Says in a sentence why the bytes turn around: for the first number a view reads. */
    readonly explain?: boolean;
    /** Gives the number in decimal too: for a count or a length, not for an address or a set of flags. */
    readonly decimal?: boolean;
    /** Reads the decimal as a signed number, in two's complement: for Int16, Int32 and Int64. */
    readonly signed?: boolean;
    /** Reads the bytes as the bits of a floating-point value (IEEE 754) rather than as a number: for Single and Double. */
    readonly float?: boolean;
    /** The index of a byte to mark in both rows, from 0 at the lowest address. */
    readonly marked?: number | null;
    /** What the bytes are, for a screen reader: "The header word's bytes". */
    readonly label: string;
}

/**
 * A number's bytes as memory holds them and as the number reads, one row above the other. x64, Arm64 and x86 store a
 * number lowest byte first (little-endian): the byte at the lowest address is the number's lowest, so the number reads
 * from the last byte back to the first. Each byte keeps its offset in both rows, so the eye can follow it across.
 */
export function ByteOrder({ bytes, offset, hex, explain = false, decimal = false, signed = false, float = false, marked = null, label }: ByteOrderProps) {
    const number = littleEndian(bytes);
    const whole = signed ? BigInt.asIntN(bytes.length * 8, number) : number;
    const cells = bytes.map((byte, index) => ({ byte, index }));
    const cell = ({ byte, index }: { byte: string; index: number }) => (
        <span key={index} className={index === marked ? 'byte-order-cell marked' : 'byte-order-cell'}>
            <span className="byte-order-at">{offsetText(offset + index, hex)}</span>
            <span className="byte-order-byte mono">{byte}</span>
        </span>
    );
    const first = offsetText(offset, hex);
    const last = offsetText(offset + bytes.length - 1, hex);
    return (
        <figure className="byte-order" aria-label={label}>
            <div className="byte-order-row">
                <span className="byte-order-label">In memory, lowest address first</span>
                <span className="byte-order-cells">{cells.map(cell)}</span>
            </div>
            <div className="byte-order-row">
                <span className="byte-order-label">{float ? 'Its bits, highest byte first' : 'As a number, highest byte first'}</span>
                <span className="byte-order-cells">{cells.toReversed().map(cell)}</span>
                <span className="byte-order-value mono">
                    = {hexBytes(number, bytes.length)}
                    {float ? floatText(number, bytes.length) : decimal && <> = {integer.format(whole)}</>}
                </span>
            </div>
            {explain && (
                <figcaption>
                    x64, Arm64 and x86 store a number lowest byte first, little-endian: the byte at {first} is the number’s lowest, the byte at {last} its
                    highest. To read the number, take the bytes from the last to the first.
                </figcaption>
            )}
        </figure>
    );
}

/** The floating-point value whose IEEE 754 bits are `bits`, for 4 or 8 bytes: ", the bits of 1.5". */
function floatText(bits: bigint, size: number): string {
    if (size !== 4 && size !== 8) {
        return '';
    }

    const view = new DataView(new ArrayBuffer(8));
    if (size === 4) {
        view.setUint32(0, Number(bits));
    } else {
        view.setBigUint64(0, bits);
    }

    return `, the bits of ${String(size === 4 ? view.getFloat32(0) : view.getFloat64(0))}`;
}
