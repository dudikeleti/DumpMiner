// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>The place on the heap that a null or a zero came from, for a reader that looks at the others like it.</summary>
internal abstract record MissingPlace;

/// <summary>A field of an object.</summary>
/// <param name="Path">The field as queries name it: after the structs that hold it inline in the object, joined by dots.</param>
/// <param name="Token">The field's token in the metadata of the module of the type that declares it.</param>
/// <param name="Declaring">The type that declares the first field of the path; null when the runtime does not list it.</param>
/// <param name="Holder">The object's address; null when the dump does not show it.</param>
/// <param name="As">The class that the code declares the object as, by the name the runtime has for it; null when it does not say, or names a type parameter.</param>
internal sealed record MissingField(string Path, int Token, ClrType? Declaring, ulong? Holder, string? As) : MissingPlace;

/// <summary>An element of an array or a list.</summary>
/// <param name="Collection">The address of the array or the list.</param>
internal sealed record MissingElement(ulong Collection) : MissingPlace;
