// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Marketplace.Drafts;

/// <summary>A type with the simple name and the fields of another one, which a query for that one must leave out.</summary>
internal sealed class Order(int id, string? tenantId)
{
    public int Id { get; } = id;
    public string? TenantId { get; } = tenantId;
    public OrderStatus Status { get; } = OrderStatus.Paid;
}
