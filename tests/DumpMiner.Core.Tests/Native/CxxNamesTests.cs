// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Native;

namespace DumpMiner.Tests.Native;

public sealed class CxxNamesTests
{
    [Theory]
    [InlineData(".?AVruntime_error@std@@", "std::runtime_error")]
    [InlineData(".?AVexception@std@@", "std::exception")]
    [InlineData(".?AVOrderError@@", "OrderError")]
    [InlineData(".?AUPoint@Geometry@Shop@@", "Shop::Geometry::Point")]
    [InlineData(".?ATValue@@", "Value")]
    [InlineData(".?AW4Status@Orders@@", "Orders::Status")]
    [InlineData(".H", "int")]
    [InlineData(".K", "unsigned long")]
    [InlineData("._J", "__int64")]
    [InlineData(".PEAD", "char *")]
    [InlineData(".PEBD", "const char *")]
    [InlineData(".PEB_W", "const wchar_t *")]
    public void A_type_s_decorated_name_reads_as_c_plus_plus_writes_it(string decorated, string expected) =>
        Assert.Equal(expected, CxxNames.Undecorate(decorated));

    [Theory]
    [InlineData(".?AV?$basic_string@DU?$char_traits@D@std@@V?$allocator@D@2@@std@@")]
    [InlineData(".?AV@@")]
    [InlineData(".?AVbad name@@")]
    [InlineData("runtime_error")]
    [InlineData(".Z")]
    public void A_name_it_cannot_read_stays_as_decorated(string decorated) =>
        Assert.Equal(decorated, CxxNames.Undecorate(decorated));
}
