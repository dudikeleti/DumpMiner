import type { AnalysisOptions } from '../app/analysis-options';
import { FolderChoice } from '../explore/SaveToFolder';
import type { AnalysisReport } from '../host/protocol';
import { Breakable } from './Breakable';
import { count } from './format';

/**
 * Whether the code of the program's own assemblies could be read, when that is not a matter of course: on a machine
 * that did not write the dump, whose files the dump leaves the code to, it takes the folder with the program's files,
 * chosen here. Choosing one opens the dump again with it.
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
    const other = files.notFound.filter((file) => file.otherBuildInFolder).map((file) => file.name);
    const absent = files.notFound.filter((file) => !file.otherBuildInFolder).map((file) => file.name);
    const more = unread - files.notFound.length;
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
                <b>Program files not found</b>: neither the dump nor {files.folder === null ? 'this computer' : 'the folder you chose'} has the code of{' '}
                {unread === files.modules
                    ? files.modules === 1
                        ? "the program's assembly"
                        : `any of the program's ${count(files.modules)} assemblies`
                    : `${count(unread)} of the program's ${count(files.modules)} assemblies`}
                . The checks that read code say less without it, and the code views cannot show it.
            </p>
            <ul className="small">
                {other.map((name) => (
                    <li key={name}>
                        <Breakable text={name} />: the folder holds another build of it, not the one in the dump
                    </li>
                ))}
                {absent.map((name) => (
                    <li key={name}>
                        <Breakable text={name} />
                    </li>
                ))}
                {more > 0 && <li>and {count(more)} more</li>}
            </ul>
            {files.folder !== null && (
                <p className="small mute">
                    Looked in <Breakable text={files.folder} /> and its subfolders.
                </p>
            )}
            {onAgain !== undefined && (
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
