// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class ValueComparisonTextTests
{
    private const string List =
        """
        To list them:

        ```text
        dumpminer query "/dumps/shop.dmp" --type "Shop.Account" --where "Owner = null"
        ```
        """;

    private static readonly ValueComparisonEvidence Plain = SampleReport.Comparison with { Traits = [], Query = SampleReport.Comparison.Query! with { Show = null } };

    [Fact]
    public void It_shows_what_the_objects_share_beside_the_others_and_the_command_that_lists_them() => Assert.Equal(
        """
        The code used Shop.Account at 0x7f1000.

        | | 3 with null | 417 others | The one used |
        |---|---:|---:|---|
        | Source is "import of 14 March" | 3 | 5 | yes |
        | State is Frozen (4) | 3 | 12 | yes |
        | Entries is empty | 3 | 31 | no |

        To list them:

        ```text
        dumpminer query "/dumps/shop.dmp" --type "Shop.Account" --where "Owner = null" --show Source --show State --show Entries
        ```
        """,
        Written(SampleReport.Comparison));

    [Fact]
    public void Without_the_object_that_the_code_used_it_shows_the_objects_of_every_type_with_the_field()
    {
        string text = Written(SampleReport.Comparison with
        {
            Compared = ComparedGroup.DerivedTypes,
            Missing = MissingValue.Zero,
            CountNotRead = 1,
            Used = [],
            Traits = [new SharedTrait { Kind = TraitKind.Type, Field = "Bank", Value = new HeapQueryValue { Kind = QueryValueKind.Type, Text = "Shop.Bank<T>" }, Count = 3, CountOfOthers = 0, Used = null }],
            Query = Plain.Query! with { From = new HeapQuerySource { Type = "Shop.Account", Derived = true } },
        });

        Assert.Equal(
            """
            The dump lacks the field of 1 of the objects.

            | | 3 with 0 | 416 others |
            |---|---:|---:|
            | Bank is an object of Shop.Bank\<T\> | 3 | 0 |

            To list them:

            ```text
            dumpminer query "/dumps/shop.dmp" --type "Shop.Account" --derived --where "Owner = null"
            ```
            """,
            text);
    }

    [Fact]
    public void Without_anything_shared_it_says_why()
    {
        const string Used = "The code used Shop.Account at 0x7f1000.";

        Assert.Equal($"{Used}\n\nNothing in their other fields sets them apart from the others.\n\n{List}", Written(Plain));
        Assert.Equal($"{Used}\n\nThere are too few objects to tell what sets these apart from chance.\n\n{List}", Written(Plain with { NoTraits = NoTraitsReason.TooFewObjects }));
        Assert.Equal($"{Used}\n\n{List}", Written(Plain with { NoTraits = NoTraitsReason.AllMissing }));
        Assert.Equal($"{Used} It has a value in the dump, so the program set one after the exception was thrown.\n\n{List}", Written(Plain with { NoTraits = NoTraitsReason.SetSince }));
        Assert.Equal(Used, Written(Plain with { Compared = ComparedGroup.Elements, NoTraits = NoTraitsReason.Elements, Query = null }));
    }

    private static string Written(ValueComparisonEvidence comparison)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        ValueComparisonText.Write(comparison, "/dumps/shop.dmp", writer);
        return writer.ToString().Trim();
    }
}
