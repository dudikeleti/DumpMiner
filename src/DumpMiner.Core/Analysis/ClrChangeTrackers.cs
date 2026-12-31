// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The change tracker of an Entity Framework Core context and the entities it tracks.</summary>
/// <param name="StateManager">The <c>StateManager</c>, which keeps an entry for each tracked entity.</param>
/// <param name="Context">The <c>DbContext</c> it tracks entities for.</param>
/// <param name="Entities">How many entities it tracks, in every state but detached.</param>
/// <param name="Unchanged">How many of them are as the database has them: loaded or saved, and not changed since that the context knows of.</param>
/// <param name="EntityTypes">The types of the entities read, most first.</param>
/// <param name="EntitiesRead">How many entities <paramref name="EntityTypes"/> counts: all of them unless there are more than were read.</param>
internal sealed record ChangeTracker(ClrObject StateManager, ClrObject Context, long Entities, long Unchanged, IReadOnlyList<(string Type, long Count)> EntityTypes, long EntitiesRead);

/// <summary>
/// Reads the change trackers of Entity Framework Core. A context's <c>StateManager</c> keeps an entry for every entity the
/// context loaded with tracking, or was given to add, attach or update, in a map from the entity to its entry for each
/// state, until the context is disposed or its change tracker cleared, or the entity detached.
/// </summary>
internal static class ClrChangeTrackers
{
    public const string StateManagerType = "Microsoft.EntityFrameworkCore.ChangeTracking.Internal.StateManager";

    public const string DbContextType = "Microsoft.EntityFrameworkCore.DbContext";

    private const string UnchangedMap = "_unchangedReferenceMap";

    // The maps of the tracked states; detached entries are not tracked.
    private static readonly string[] StateMaps = [UnchangedMap, "_addedReferenceMap", "_modifiedReferenceMap", "_deletedReferenceMap"];

    /// <summary>Reads a change tracker; null when it has no context or its maps cannot be read.</summary>
    /// <param name="stateManager">The <c>StateManager</c>.</param>
    /// <param name="sample">At most this many entities are read for <see cref="ChangeTracker.EntityTypes"/>.</param>
    public static ChangeTracker? Read(ClrObject stateManager, int sample)
    {
        if (!(stateManager.TryReadObjectField("<Context>k__BackingField", out ClrObject context) || stateManager.TryReadObjectField("Context", out context))
            || context is not { IsValid: true, Type: { } contextType } || !ClrMapping.DerivesFrom(contextType, DbContextType)
            || !stateManager.TryReadObjectField("_entityReferenceMap", out ClrObject map) || !map.IsValid)
        {
            return null;
        }

        long entities = 0;
        long unchanged = 0;
        long read = 0;
        Dictionary<string, long> types = new(StringComparer.Ordinal);
        foreach (string field in StateMaps)
        {
            if (!map.TryReadObjectField(field, out ClrObject dictionary) || !dictionary.IsValid)
            {
                continue;
            }

            if (dictionary.Type is not { } type || ClrCollections.Layout(type) is not { Kind: CollectionKind.Dictionary } layout)
            {
                return null;
            }

            int count = ClrCollections.ReadHistory(dictionary, layout).Count;
            entities += count;
            unchanged += field == UnchangedMap ? count : 0;
            if (read < sample && layout.Storage.ReadObject(dictionary.Address, interior: false) is { IsValid: true, IsArray: true } storage)
            {
                ClrArray entries = storage.AsArray();
                for (int i = 0; i < entries.Length && read < sample; i++)
                {
                    if (entries.ObjectIn(i, "key") is { IsValid: true, Type.DisplayName: { } entityType })
                    {
                        types[entityType] = types.GetValueOrDefault(entityType) + 1;
                        read++;
                    }
                }
            }
        }

        return new ChangeTracker(
            stateManager,
            context,
            entities,
            unchanged,
            [.. types.OrderByDescending(static t => t.Value).ThenBy(static t => t.Key, StringComparer.Ordinal).Select(static t => (t.Key, t.Value))],
            read);
    }
}
