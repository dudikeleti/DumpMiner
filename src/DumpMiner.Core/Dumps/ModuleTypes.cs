// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The types of a module by their tokens. The lists that ClrMD gives of them end at the first type whose method table the dump
/// lacks, and a minidump lacks many; the runtime's library finds each type alone.
/// </summary>
internal static class ModuleTypes
{
    private const int TypeReference = 0x01;

    /// <summary>
    /// The method table that the runtime made for a type that a module defines or refers to, for a generic one that of the
    /// definition itself; 0 when it has not loaded the type, or when the dump lacks its method table.
    /// </summary>
    public static ulong MethodTableOf(ClrModule module, int token) =>
        FieldRecords.LibraryOf(module.AppDomain.Runtime) is not 0 and var library
            ? DacProcess.Mapped(library, module.Address, (uint)token)
            : (token >> 24 == TypeReference ? module.EnumerateTypeRefToMethodTableMap() : module.EnumerateTypeDefToMethodTableMap()).FirstOrDefault(t => t.Token == token).MethodTable;

    /// <summary>The type that a module defines or refers to by a token; null when the runtime has not loaded it, or when the dump lacks it.</summary>
    public static ClrType? TypeOf(ClrModule module, int token) =>
        MethodTableOf(module, token) is not 0 and var methodTable ? module.AppDomain.Runtime.GetTypeByMethodTable(methodTable) : null;
}
