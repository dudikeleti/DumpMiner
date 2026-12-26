// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

internal static class ClrTypeMethods
{
    extension(ClrType type)
    {
        /// <summary>
        /// The type's name as the runtime gives it. Read it, not <see cref="ClrType.Name"/>, for any name DumpMiner shows or
        /// matches: ClrMD takes the <c>[*]</c> of a one-dimensional array whose index can start at other than 0 for generic
        /// arguments and names a <c>long[*]</c> <c>System.Int64&lt;*&gt;</c>, which the runtime, SOS and C# write
        /// <c>System.Int64[*]</c>. No other name holds <c>&lt;*&gt;</c>, since no generic argument is named <c>*</c>. A type
        /// that the runtime does not name, since a file of the program is missing, gets the name of <see cref="MetadataNames"/>.
        /// </summary>
        public string? DisplayName =>
            type.Name is not { } name ? MetadataNames.Of(type)
            : name.Contains("<T1", StringComparison.Ordinal) || name.Contains('`') || RuntimeNames.IsMisread(name) ? MetadataNames.Of(type) ?? name
            : name.Contains("<*>", StringComparison.Ordinal) && type.IsArray ? name.Replace("<*>", "[*]", StringComparison.Ordinal)
            : name;

        /// <summary>
        /// The method that the type's own definition gives the metadata token <paramref name="token"/>, or null. ClrMD lists
        /// the methods a type inherits as the type's own, each with the token its defining module gives it, so a token alone
        /// can name an inherited method, such as <c>Object.Finalize</c>, whose token in the runtime's library is the same
        /// number. The runtime names the type each method desc belongs to.
        /// </summary>
        public ClrMethod? DefinedMethod(int token) =>
            type.Methods.FirstOrDefault(method => method.MetadataToken == token
                && !(type.Heap.Runtime.GetMethodByHandle(method.MethodDesc)?.Type is { } declaring
                    && (declaring.MetadataToken != type.MetadataToken || declaring.Module.Address != type.Module.Address)));
    }
}
