// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-object-file-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("System.String", null, false, SavedContent.Text)]
    [InlineData("System.String", null, true, SavedContent.Memory)]
    [InlineData("System.Byte[]", "System.Byte", false, SavedContent.Elements)]
    [InlineData("System.Int32[,]", "System.Int32", false, SavedContent.Elements)]
    [InlineData("System.Byte[]", "System.Byte", true, SavedContent.Memory)]
    [InlineData("System.Object[]", "System.Object", false, SavedContent.Memory)]
    [InlineData("Shop.Price[]", "Shop.Price", false, SavedContent.Memory)]
    [InlineData("Shop.Cart", null, false, SavedContent.Memory)]
    public void Strings_and_arrays_of_numbers_are_saved_as_their_contents_and_anything_else_as_memory(string type, string? elementType, bool raw, SavedContent expected)
    {
        Assert.Equal(expected, ObjectFile.ContentOf(type, elementType, raw));
        Assert.Equal(type == "System.String" || expected == SavedContent.Elements || (raw && elementType == "System.Byte"), ObjectFile.HoldsContents(type, elementType));
    }

    [Theory]
    [InlineData("System.String", SavedContent.Text, "0x10-String.txt")]
    [InlineData("System.Byte[]", SavedContent.Elements, "0x10-Byte.bin")]
    [InlineData("System.Collections.Generic.Dictionary<System.String, Shop.Cart>", SavedContent.Memory, "0x10-Dictionary.bin")]
    [InlineData("Shop.Orders+Line", SavedContent.Memory, "0x10-Line.bin")]
    [InlineData("<>f__AnonymousType0`1", SavedContent.Memory, "0x10-object.bin")]
    public void A_saved_object_is_named_after_its_address_and_the_simple_name_of_its_type(string type, SavedContent content, string expected) =>
        Assert.Equal(Path.Combine(_folder, expected), ObjectFile.NewPath(_folder, "0x10", type, content));

    [Fact]
    public void A_name_that_is_taken_gets_a_number()
    {
        File.WriteAllText(Path.Combine(_folder, "0x10-Cart.bin"), "taken");
        Directory.CreateDirectory(Path.Combine(_folder, "0x10-Cart-2.bin"));

        Assert.Equal(Path.Combine(_folder, "0x10-Cart-3.bin"), ObjectFile.NewPath(_folder, "0x10", "Shop.Cart", SavedContent.Memory));
    }
}
