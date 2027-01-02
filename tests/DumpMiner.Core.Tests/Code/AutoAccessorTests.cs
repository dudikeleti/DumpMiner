// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DumpMiner.Analysis;
using DumpMiner.Code;

namespace DumpMiner.Tests.Code;

public sealed class AutoAccessorTests
{
    [Theory]
    [InlineData(typeof(AutoAccessorTests))]
    [InlineData(typeof(AutoAccessor))]
    public void The_code_of_an_accessor_is_the_one_that_the_compiler_wrote(Type of)
    {
        using var file = new PEReader(File.OpenRead(of.Assembly.Location));
        MetadataReader reader = file.GetMetadataReader();
        List<string> known = [];
        foreach (MethodDefinitionHandle handle in reader.MethodDefinitions)
        {
            if (AutoAccessor.CodeOf(reader, handle) is { } code)
            {
                MethodDefinition method = reader.GetMethodDefinition(handle);
                Assert.Equal(file.GetMethodBody(method.RelativeVirtualAddress).GetILBytes(), code.IL);
                known.Add($"{reader.GetString(reader.GetTypeDefinition(method.GetDeclaringType()).Name)}.{reader.GetString(method.Name)}");
            }
        }

        if (of != typeof(AutoAccessorTests))
        {
            Assert.True(known.Count > 1_000, $"Only {known.Count} accessors were found.");
            return;
        }

        const string OfInterface = $"{nameof(Shelf)}.DumpMiner.Tests.Code.{nameof(AutoAccessorTests)}.{nameof(IShelf)}.get_{nameof(IShelf.Row)}";
        Assert.Equal([OfInterface, "Shelf.get_Count", "Shelf.get_Label", "Shelf.set_Checked", "Shelf.set_Count", "Shelf.set_Label"], Of("Shelf."));
        Assert.Equal(["Rack`2.get_Kept", "Rack`2.get_Size", "Rack`2.set_Kept", "Rack`2.set_Size"], Of("Rack`2."));
        Assert.Equal(["Slot.get_Value", "Slot.set_Value"], Of("Slot."));

        IEnumerable<string> Of(string type) => known.Where(n => n.StartsWith(type, StringComparison.Ordinal)).Order(StringComparer.Ordinal);
    }

    private interface IShelf
    {
        int Row { get; }
    }

    private sealed class Shelf : IShelf
    {
        public static int Count { get; set; }

        public string? Label { get; set; }

        public string Checked { get => field ?? ""; set; }

        public string Written => Label + Count;

        int IShelf.Row { get; } = 1;
    }

    private sealed class Rack<TKept, TValue>
    {
        public static int Size { get; set; }

        public TKept? Kept { get; set; }

        public TKept? First => new Rack<TKept, TKept> { Kept = Kept }.Kept;

        public struct Slot
        {
            public TValue Value { get; set; }
        }
    }
}
