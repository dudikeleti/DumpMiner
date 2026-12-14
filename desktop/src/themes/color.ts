/** A color in OKLCH: lightness from 0 to 1, chroma, and hue in degrees. */
export type Oklch = readonly [number, number, number];

/** Linear sRGB, each channel from 0 to 1 when the color is inside sRGB. */
function linear([l, c, h]: Oklch): [number, number, number] {
    const a = c * Math.cos((h * Math.PI) / 180);
    const b = c * Math.sin((h * Math.PI) / 180);
    const long = (l + 0.3963377774 * a + 0.2158037573 * b) ** 3;
    const medium = (l - 0.1055613458 * a - 0.0638541728 * b) ** 3;
    const short = (l - 0.0894841775 * a - 1.291485548 * b) ** 3;
    return [
        4.0767416621 * long - 3.3077115913 * medium + 0.2309699292 * short,
        -1.2684380046 * long + 2.6097574011 * medium - 0.3413193965 * short,
        -0.0041960863 * long - 0.7034186147 * medium + 1.707614701 * short,
    ];
}

const clamp = (value: number): number => Math.min(1, Math.max(0, value));

/** Whether sRGB holds the color, to the rounding of its channels. */
export const inSrgb = (color: Oklch): boolean => linear(color).every((channel) => channel > -1e-4 && channel < 1 + 1e-4);

/** The color's red, green and blue, from 0 to 255. */
export const srgbBytes = (color: Oklch): [number, number, number] => {
    const [r, g, b] = linear(color).map((channel) => {
        const v = clamp(channel);
        return Math.round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055));
    });
    return [r ?? 0, g ?? 0, b ?? 0];
};

/** The contrast ratio of two colors, as WCAG defines it. */
export function contrast(one: Oklch, other: Oklch): number {
    const luminance = (color: Oklch) => {
        const [r = 0, g = 0, b = 0] = linear(color).map(clamp);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    };
    const [x, y] = [luminance(one), luminance(other)];
    return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
}
