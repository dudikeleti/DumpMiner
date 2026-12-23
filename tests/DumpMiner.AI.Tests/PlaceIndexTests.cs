// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.AI;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.AI;

public sealed class PlaceIndexTests
{
    [Fact]
    public void The_objects_a_query_lists_references_and_gives_as_examples_are_places()
    {
        JsonNode result = JsonNode.Parse("""
            {
              "objects": [{"address": "0x7f10", "type": "Shop.Order", "values": [{"kind": "object", "text": "0x7f20", "type": "Shop.Buyer"}, {"kind": "integer", "text": "0x7f30", "type": null}]}],
              "groups": [{"keys": [{"kind": "text", "text": "0x7f40"}], "example": "0x7f50"}]
            }
            """)!;

        IReadOnlyList<Mention> mentions = PlaceIndex.Of([result], static name => name).Find("Shop.Buyer at 0x7f20 is of 0x7f10, not 0x7f30 or 0x7f40; see 0x7f50.");

        Assert.Equal(
            [(PlaceKind.Type, "Shop.Buyer"), (PlaceKind.HeapObject, "0x7f20"), (PlaceKind.HeapObject, "0x7f10"), (PlaceKind.HeapObject, "0x7f50")],
            mentions.Select(static m => (m.Kind, m.Value)));
    }
}
