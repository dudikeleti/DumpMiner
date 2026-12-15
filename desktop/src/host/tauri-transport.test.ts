import { describe, expect, it } from 'vitest';
import { hostEnded } from './tauri-transport';

describe('the reason the host is gone', () => {
    it('names the exit code, or none when a signal ended the host', () => {
        expect(hostEnded(3, null)).toBe('The DumpMiner host ended with exit code 3.');
        expect(hostEnded(null, null)).toBe('The DumpMiner host ended.');
    });

    it('names the log that holds what the host wrote before it ended, to attach to a report', () => {
        expect(hostEnded(3, 'C:\\Users\\a\\AppData\\Local\\io.github.dudikeleti.dumpminer\\logs\\host-1.log')).toBe(
            'The DumpMiner host ended with exit code 3. What it wrote before it ended is in C:\\Users\\a\\AppData\\Local\\io.github.dudikeleti.dumpminer\\logs\\host-1.log. Attach that file when you report this at https://github.com/dudikeleti/DumpMiner/issues.',
        );
    });
});
