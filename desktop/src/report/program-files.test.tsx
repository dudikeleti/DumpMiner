import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { AnalysisReport } from '../host/protocol';
import { DEFAULT_OPTIONS } from '../app/analysis-options';
import golden from '../../../tests/golden/1.3/analysis-report.json';
import { ProgramFiles } from './ProgramFiles';
import { textOf } from '../testing/text';

type Files = AnalysisReport['dump']['programFiles'];

const shown = (programFiles: Files, onAgain: (() => void) | undefined = () => undefined) => {
    const report = structuredClone(golden) as unknown as AnalysisReport;
    report.dump.programFiles = programFiles;
    return textOf(renderToStaticMarkup(<ProgramFiles report={report} options={DEFAULT_OPTIONS} onAgain={onAgain} />));
};

const missing = (...names: string[]) => names.map((name) => ({ name, otherBuildInFolder: false }));

describe('ProgramFiles', () => {
    it('says nothing when there is nothing to know', () => {
        expect(shown(null)).toBe('');
        expect(shown({ folder: null, modules: 3, readable: 3, notFound: [] })).toBe('');
    });

    it('names the files that are missing and offers to choose their folder', () => {
        const text = shown({ folder: null, modules: 3, readable: 1, notFound: missing('Shop.dll', 'Shop.Mail.dll') });

        expect(text).toContain("Program files not found: neither the dump nor this computer has the code of 2 of the program's 3 assemblies.");
        expect(text).toContain('Shop.dllShop.Mail.dll');
        expect(text).toContain('Choose the folder with the files the program ran from, such as its publish folder.');
        expect(text).not.toContain('Looked in');
    });

    it('tells a folder that holds another build from one that lacks the file', () => {
        const text = shown({
            folder: '/srv/shop',
            modules: 2,
            readable: 0,
            notFound: [{ name: 'Shop.dll', otherBuildInFolder: true }, ...missing('Shop.Mail.dll')],
        });

        expect(text).toContain("neither the dump nor the folder you chose has the code of any of the program's 2 assemblies.");
        expect(text).toContain('Shop.dll: the folder holds another build of it, not the one in the dumpShop.Mail.dll');
        expect(text).toContain('Looked in /srv/shop and its subfolders.');
    });

    it('counts the files beyond those listed', () => {
        expect(shown({ folder: null, modules: 1500, readable: 0, notFound: missing('Shop.dll') })).toContain('Shop.dlland 1,499 more');
        expect(shown({ folder: null, modules: 1, readable: 0, notFound: missing('Shop.dll') })).toContain("has the code of the program's assembly.");
    });

    it('confirms a folder that holds everything', () => {
        expect(shown({ folder: '/srv/shop', modules: 3, readable: 3, notFound: [] })).toBe(
            "Every one of the program's 3 assemblies can be read, with the files in /srv/shop.",
        );
        expect(shown({ folder: '/srv/shop', modules: 1, readable: 1, notFound: [] })).toBe("The program's assembly can be read, with the files in /srv/shop.");
    });

    it('offers no folder where the dump cannot be opened again', () => {
        const report = structuredClone(golden) as unknown as AnalysisReport;

        expect(textOf(renderToStaticMarkup(<ProgramFiles report={report} options={DEFAULT_OPTIONS} />))).not.toContain('Choose the folder');
    });
});
