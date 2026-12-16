import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { FULL_DUMP } from '../report/reasons';
import { OpenScreen, type OpenFailure } from './OpenScreen';

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, '')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&');

const screen = (failure: OpenFailure | null, opening = false) =>
    renderToStaticMarkup(
        <OpenScreen
            path="/dumps/app"
            onPathChange={() => undefined}
            onOpen={() => undefined}
            opening={opening}
            onStopOpening={() => undefined}
            failure={failure}
        />,
    );

describe('The open screen', () => {
    it('promises of a minidump only what one can show, and gives the one instruction to take a full dump', () => {
        const text = textOf(screen(null));
        expect(text).toContain(
            'Minidump or triage dump: threads and the exception, not the heap. A crash can be diagnosed from one; hangs and memory problems need a full dump.',
        );
        expect(text).not.toContain('Hangs and crashes can be diagnosed');
        expect(text).toContain(FULL_DUMP);
        expect(text.split('dotnet-dump collect')).toHaveLength(2);
    });

    it('keeps the path while the dump opens, and offers to stop', () => {
        const markup = screen(null, true);
        expect(markup).toContain('value="/dumps/app"');
        expect(textOf(markup)).toContain("Opening the dump and its runtime's debugging component…Stop");
    });

    it('says under the path why it is no dump, as the host said, and keeps the path', () => {
        const markup = screen({
            path: '/dumps/notes.dmp',
            message: 'This file is not a memory dump: /dumps/notes.dmp',
            hint: 'Pick the .dmp file the dump tool wrote.',
            folder: null,
        });
        expect(markup).toContain('value="/dumps/app"');
        expect(markup).toContain('aria-describedby="open-failure"');
        expect(textOf(/<p class="field-error" role="alert">(.*?)<\/p>/.exec(markup)?.[1] ?? '')).toBe(
            'This file is not a memory dump: /dumps/notes.dmp Pick the .dmp file the dump tool wrote.',
        );
    });

    it('offers the dumps in a folder, the one written last first, each opened with a press', () => {
        const folder = {
            folder: '/dumps/app',
            dumps: [
                { path: '/dumps/app/dump.dmp', bytes: 82_649_088, modifiedAt: '2026-12-15T10:00:00Z' },
                { path: '/dumps/app/dump.mini.dmp', bytes: 1_048_576, modifiedAt: '2026-12-15T09:00:00Z' },
            ],
            truncated: false,
        };
        const failure = { path: '/dumps/app', message: 'This is a folder, not a dump: /dumps/app', hint: 'Name a dump file in it.', folder };
        const text = textOf(screen(failure));
        expect(text).toContain('This is a folder, not a dump: /dumps/app Name a dump file in it.');
        expect(text).toContain('The dumps in this folder, the one written last first:');
        expect(text).toMatch(/dump\.dmp 78\.8 MiB · written .+dump\.mini\.dmp 1\.0 MiB · written /);
        expect(textOf(screen({ ...failure, folder: { ...folder, dumps: [] } }))).toContain('No dump is in this folder.');
        expect(textOf(screen({ ...failure, folder: { ...folder, truncated: true } }))).toContain('The 2 dumps written last in this folder, which holds more:');
    });
});
