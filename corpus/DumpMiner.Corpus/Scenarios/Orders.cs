// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Orders;

internal sealed record Customer(string Id, string Tier);

internal sealed record Order(string Id, Customer? Customer);

internal sealed class OrderService
{
    private readonly Dictionary<string, decimal> _discountByTier = new(StringComparer.Ordinal) { ["gold"] = 0.1m };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Apply(Order order)
    {
        // The defect: Customer is optional, but the tier is read unconditionally.
        return _discountByTier.GetValueOrDefault(order.Customer!.Tier);
    }
}
