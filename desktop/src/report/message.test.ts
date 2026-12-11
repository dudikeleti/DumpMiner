import { describe, expect, it } from 'vitest';
import type { Finding } from '../host/protocol';
import { messageSegments, templateParts } from './message';

const finding = (text: string, template: string, ...args: [string, string | null][]): Finding =>
    ({ message: { text, template, arguments: args.map(([t, evidenceId]) => ({ text: t, evidenceId })) } }) as unknown as Finding;

const shape = (f: Finding) => messageSegments(f).map((s) => (s.argument === undefined ? s.text : [s.text, s.argument.evidenceId]));

describe('templateParts', () => {
    it('splits literal text from argument places and reads doubled braces as braces', () => {
        expect(templateParts('{0} holds {{x}} for {1}.')).toEqual([{ index: 0 }, ' holds {x} for ', { index: 1 }, '.']);
    });
});

describe('messageSegments', () => {
    it('places each argument where the template puts it', () => {
        const f = finding(
            'Threads 4 and 5 are deadlocked on two Shop.Account locks.',
            'Threads {0} are deadlocked on two {1} locks.',
            ['4 and 5', 'E1'],
            ['Shop.Account', 'E2'],
        );
        expect(shape(f)).toEqual(['Threads ', ['4 and 5', 'E1'], ' are deadlocked on two ', ['Shop.Account', 'E2'], ' locks.']);
    });

    it('tells two arguments with the same text apart by their places', () => {
        const f = finding('Lock A waits for lock A.', 'Lock {0} waits for lock {1}.', ['A', 'E1'], ['A', 'E2']);
        expect(shape(f)).toEqual(['Lock ', ['A', 'E1'], ' waits for lock ', ['A', 'E2'], '.']);
    });

    it('takes argument text with regular expression characters and braces literally', () => {
        const f = finding(
            'Dictionary<string, (int, int)[]> {0}+ holds 3 items.',
            '{0} holds {1} items.',
            ['Dictionary<string, (int, int)[]> {0}+', 'E1'],
            ['3', null],
        );
        expect(shape(f)).toEqual([['Dictionary<string, (int, int)[]> {0}+', 'E1'], ' holds ', ['3', null], ' items.']);
    });

    it('finds the arguments in order when the template cuts the text in the wrong place', () => {
        // The template's first place matches "x" lazily, which is not the first argument's text.
        const f = finding('x and y and z', '{0} and {1}', ['x and y', 'E1'], ['z', 'E2']);
        expect(shape(f)).toEqual([['x and y', 'E1'], ' and ', ['z', 'E2']]);
    });

    it('finds the arguments in order when the text was made from another template', () => {
        const f = finding('Thread 7 threw IOException.', 'Thread {0} was throwing {1}.', ['7', 'E1'], ['IOException', 'E2']);
        expect(shape(f)).toEqual(['Thread ', ['7', 'E1'], ' threw ', ['IOException', 'E2'], '.']);
    });

    it('keeps every character of the sentence when an argument is missing from it', () => {
        const f = finding('Nothing matches here.', '{0} and {1}', ['absent', 'E1'], ['', 'E2']);
        expect(
            messageSegments(f)
                .map((s) => s.text)
                .join(''),
        ).toBe('Nothing matches here.');
    });
});
