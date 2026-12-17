import type { StackFrame } from '../host/protocol';

type NativeSymbolSource = NonNullable<StackFrame['symbolFrom']>;

const SYMBOL_FROM: Record<NativeSymbolSource, string> = {
    exports: 'named by the functions its module exports',
    'symbol-table': 'named by its module’s symbol table',
    'debug-file': 'named by its module’s debug file',
    pdb: 'named by its module’s PDB',
};

/** Where a native function's name comes from, for the expert view; a value from a newer engine gets a plain phrase. */
export function symbolFromWords(source: string): string {
    return Object.hasOwn(SYMBOL_FROM, source) ? SYMBOL_FROM[source as NativeSymbolSource] : 'named by its module’s symbols';
}
