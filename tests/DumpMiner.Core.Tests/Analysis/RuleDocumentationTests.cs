// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class RuleDocumentationTests
{
    [Fact]
    public void A_section_joins_wrapped_lines_and_keeps_one_line_per_list_item()
    {
        const string page = """
            # DM9001: Sample

            Intro that is not in a section.

            ## What to do

            Open the stack and
            read it.

            - First item that
              wraps.
            - Second item.

            ## When it can be wrong

            Rarely.
            """;

        Dictionary<string, string> sections = RuleDocumentation.Parse(page);

        Assert.Equal(["What to do", "When it can be wrong"], sections.Keys);
        Assert.Equal("Open the stack and read it.\n\n- First item that wraps.\n- Second item.", sections["What to do"]);
        Assert.Equal("Rarely.", sections["When it can be wrong"]);
    }

    [Fact]
    public void A_rule_without_a_documentation_page_has_no_sections()
    {
        Assert.Null(RuleDocumentation.Section("DM9999", RuleDocumentation.WhatToDo));
        Assert.Null(RuleDocumentation.Section("DM0001", "No such heading"));
        Assert.NotNull(RuleDocumentation.Section("DM0001", RuleDocumentation.WhatToDo));
    }
}
