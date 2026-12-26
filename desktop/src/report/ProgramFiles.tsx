import type { AnalysisOptions } from '../app/analysis-options';
import { FolderChoice } from '../explore/SaveToFolder';
import type { AnalysisReport } from '../host/protocol';
import { Breakable } from './Breakable';
import { count } from './format';
import { FULL_DUMP } from './reasons';

type Missing = NonNullable<AnalysisReport['dump']['programFiles']>['notFound'][number];

/**
 * Whether the code of the program's own assemblies could be read, when that is not a matter of course: on a machine
 * that did not write the dump, whose files the dump leaves the code to, it takes the folder with the program's files,
 * chosen here. Choosing one opens the dump again with it. What the process loaded from memory is in no folder: a dump that
 * lacks it is taken again in full.
 */
export function ProgramFiles({
    report,
    options,
    onAgain,
}: {
    report: AnalysisReport;
    options: AnalysisOptions;
    onAgain?: ((options: AnalysisOptions) => void) | undefined;
}) {
    const files = report.dump.programFiles;
    if (files === null || (files.folder === null && files.notFound.length === 0)) {
        return null;
    }

    const unread = files.modules - files.readable;
    const other = files.notFound.filter((file) => file.otherBuildInFolder);
    const rest = files.notFound.filter((file) => !file.otherBuildInFolder);
    const more = unread - files.notFound.reduce((sum, file) => sum + (file.count ?? 1), 0);
    // No folder holds what the process loaded from memory, so with nothing else missing there is none to choose.
    const memoryOnly = more === 0 && files.notFound.every((file) => file.loadedFromMemory === true);
    if (unread === 0) {
        return (
            <p className="small mute">
                {files.modules === 1 ? "The program's assembly" : `Every one of the program's ${count(files.modules)} assemblies`} can be read, with the files
                in <Breakable text={files.folder ?? ''} />.
            </p>
        );
    }

    return (
        <div className="banner" role="note">
            <p>
                <b>{memoryOnly ? 'Assemblies missing from the dump' : 'Program files not found'}</b>: neither the dump nor{' '}
                {files.folder === null ? 'this computer' : 'the folder you chose'} has the code of{' '}
                {unread === files.modules
                    ? files.modules === 1
                        ? "the program's assembly"
                        : `any of the program's ${count(files.modules)} assemblies`
                    : `${count(unread)} of the program's ${count(files.modules)} assemblies`}
                . The checks that read code say less without it, and the code views cannot show it.
            </p>
            <ul className="small">
                {other.map(({ name }) => (
                    <li key={name}>
                        <Breakable text={name} />: the folder holds another build of it, not the one in the dump
                    </li>
                ))}
                {rest.map((file) => (
                    <li key={`${file.name} ${String(file.loadedFromMemory)}`}>
                        <Breakable text={file.name} />
                        {how(file)}
                    </li>
                ))}
                {more > 0 && <li>and {count(more)} more</li>}
            </ul>
            {files.notFound.some((file) => file.loadedFromMemory === true) && (
                <p className="small">An assembly loaded from memory has no file to look for; a full dump holds its code. {FULL_DUMP}</p>
            )}
            {files.folder !== null && !memoryOnly && (
                <p className="small mute">
                    Looked in <Breakable text={files.folder} /> and its subfolders.
                </p>
            )}
            {onAgain !== undefined && !memoryOnly && (
                <>
                    <p className="small">
                        Choose the folder with the files the program ran from, such as its publish folder. Only files of the builds in the dump are used, and
                        they stay on this computer.
                    </p>
                    <FolderChoice
                        action={files.folder === null ? "Choose the program's folder" : 'Choose another folder'}
                        title="The folder with the program's files"
                        isDisabled={false}
                        quiet
                        onFolder={(programFolder) => onAgain({ ...options, programFolder })}
                    />
                </>
            )}
        </div>
    );
}

/** How the process loaded a missing assembly, when that says more than its name; the numbers read a document before 1.3 too. */
function how({ loadedFromMemory, count: times }: Missing): string {
    const often = times !== null && times > 1 ? ` ${count(times)} times` : '';
    return loadedFromMemory === true ? `, loaded${often} from memory` : often === '' ? '' : `, loaded${often}`;
}
