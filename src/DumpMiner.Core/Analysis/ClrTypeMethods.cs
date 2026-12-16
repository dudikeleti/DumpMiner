// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

internal static class ClrTypeMethods
{
    extension(ClrType type)
    {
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
