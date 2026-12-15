import { describe, expect, it } from 'vitest';
import { inOrder, type PaletteItem } from './Palette';

const item = (label: string, made = false): PaletteItem => ({ id: label, label, group: 'View', run: () => undefined, made });
const startsWith = (label: string, text: string) => label.toLowerCase().startsWith(text.toLowerCase());

describe('the palette order', () => {
    it('puts what was made from the text first, then the labels that start with it, each as they came', () => {
        const items = [
            item('Out of memory: allocations that failed'),
            item('Memory: where it goes'),
            item('Read the memory at 0x10', true),
            item('Memory view'),
        ];
        expect(inOrder(items, 'memory', startsWith).map((i) => i.label)).toEqual([
            'Read the memory at 0x10',
            'Memory: where it goes',
            'Memory view',
            'Out of memory: allocations that failed',
        ]);
        expect(inOrder(items, '', startsWith).map((i) => i.label)).toEqual([
            'Read the memory at 0x10',
            'Out of memory: allocations that failed',
            'Memory: where it goes',
            'Memory view',
        ]);
    });
});
