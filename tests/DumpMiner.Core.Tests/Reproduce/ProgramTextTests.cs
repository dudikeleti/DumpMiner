// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Reproduce;

namespace DumpMiner.Tests.Reproduce;

public sealed class ProgramTextTests
{
    [Fact]
    public void An_exception_message_at_the_end_is_withheld_with_its_class_kept()
    {
        string note = $"A Dictionary rebuilt from the dump could not be filled again{ProgramText.Failure(new ArgumentException("An item with the same key has already been added. Key: (alice, 42)"))}";

        string kept = ProgramText.Withhold(note, out bool withheld);

        Assert.True(withheld);
        Assert.Equal("A Dictionary rebuilt from the dump could not be filled again (ArgumentException: (withheld))", kept);
    }

    [Fact]
    public void What_a_rerun_wrote_is_withheld()
    {
        string reason = $"The rerun process ended with exit code 134 and no result.{ProgramText.Output("Unhandled exception. System.Exception: card 4111 1111 1111 1111 declined")}";

        Assert.Equal("The rerun process ended with exit code 134 and no result. It wrote: (withheld)", ProgramText.Withhold(reason, out bool withheld));
        Assert.True(withheld);
    }

    [Fact]
    public void A_sentence_without_the_programs_text_is_kept()
    {
        const string note = "Class Shop.Cache has no field _hits in this build.";

        Assert.Equal(note, ProgramText.Withhold(note, out bool withheld));
        Assert.False(withheld);
    }
}
