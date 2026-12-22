/**
 * The time limits an analysis can be given, as a closed list: the command-line tool's default first, then longer ones
 * for a dump whose checks the default cut off.
 */
export const TIME_LIMITS: readonly { readonly seconds: number; readonly label: string }[] = [
    { seconds: 30 * 60, label: '30 minutes (the default)' },
    { seconds: 60 * 60, label: '1 hour' },
    { seconds: 2 * 60 * 60, label: '2 hours' },
    { seconds: 4 * 60 * 60, label: '4 hours' },
    { seconds: 8 * 60 * 60, label: '8 hours' },
];

export const DEFAULT_TIME_LIMIT_SECONDS = 30 * 60;

/**
 * The longest time limit offered. The host must let one request work this long, so the shell and the development relay
 * start it with `--call-time-limit` at least this high (src-tauri/src/host.rs, dev/host-relay.ts).
 */
export const LONGEST_TIME_LIMIT_SECONDS = 8 * 60 * 60;

/** The next longer time limit than `seconds`, or the longest when none is. */
export const longerThan = (seconds: number): number => TIME_LIMITS.find((limit) => limit.seconds > seconds)?.seconds ?? LONGEST_TIME_LIMIT_SECONDS;

/** How a dump is opened and analysed: the time the analysis may take, the checks it leaves out, and where the program's files are. */
export interface AnalysisOptions {
    readonly timeLimitSeconds: number;
    /**
     * The rules the analysis runs, by ID, or null for every rule; the rules of the catalog that it does not name are
     * the ones `leftOut` names.
     */
    readonly rules: readonly string[] | null;
    /** The checks left out, by rule ID, each because the analysis engine stopped while it ran. */
    readonly leftOut: readonly string[];
    /** The folder with the program's files, for the code the dump leaves to them; null when none was chosen. */
    readonly programFolder: string | null;
}

export const DEFAULT_OPTIONS: AnalysisOptions = { timeLimitSeconds: DEFAULT_TIME_LIMIT_SECONDS, rules: null, leftOut: [], programFolder: null };
