// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The <c>System.Diagnostics.Activity</c> current on each thread, by managed thread ID: the value of
/// <c>Activity.Current</c>, an async local that the thread's execution context holds. Only activities with W3C IDs are
/// kept. A dump without the heap, a program that never loaded <c>System.Diagnostics.DiagnosticSource</c>, and a .NET
/// Framework program, whose threads keep async locals in other fields, have none. On .NET 6 and earlier, a thread with
/// three async locals or fewer keeps them in fields this does not read.
/// </summary>
internal sealed class ThreadTraces
{
    private const string ActivityType = "System.Diagnostics.Activity";
    private const string DiagnosticSource = "System.Diagnostics.DiagnosticSource.dll";

    // The program sets the operation name, so it can be any length.
    private const int MaxOperationName = 256;

    private const ulong TicksMask = 0x3FFF_FFFF_FFFF_FFFF;

    // A dictionary of async locals holds more than 16; more than this many entries is not an execution context's.
    private const int MaxEntries = 1 << 16;

    private readonly IReadOnlyDictionary<int, ActivityEvidence> _byThread;

    /// <summary>The activities by managed thread ID; a test seam, as <see cref="Read"/> finds them in a dump.</summary>
    internal ThreadTraces(IReadOnlyDictionary<int, ActivityEvidence> byThread) => _byThread = byThread;

    /// <summary>Reads the activities of the live threads whose <c>Thread</c> object is in <paramref name="threads"/>.</summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="threads">
    /// Reads the <c>Thread</c> objects, by native thread address (<see cref="ThreadObjects.Read"/>); called only when the
    /// program loaded <c>Activity</c>.
    /// </param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static ThreadTraces Read(ClrRuntime runtime, Func<IReadOnlyDictionary<ulong, ClrObject>> threads, CancellationToken cancellationToken)
    {
        Dictionary<int, ActivityEvidence> byThread = [];
        HashSet<ulong> keys = CurrentActivityKeys(runtime);
        if (keys.Count == 0)
        {
            return new(byThread);
        }

        IReadOnlyDictionary<ulong, ClrObject> objects = threads();
        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive || !objects.TryGetValue(thread.Address, out ClrObject managed))
            {
                continue;
            }

            try
            {
                if (Reference(managed, "_executionContext") is { } context &&
                    Reference(context, "m_localValues") is { } values &&
                    Lookup(values, keys, cancellationToken) is { } activity &&
                    Evidence(activity, thread) is { } evidence)
                {
                    byThread.TryAdd(thread.ManagedThreadId, evidence);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A damaged context or activity costs this thread its trace, not the others theirs.
            }
        }

        return new(byThread);
    }

    /// <summary>The activity current on the thread with the managed ID, or null when it has none with W3C IDs.</summary>
    public ActivityEvidence? Of(int managedThreadId) => _byThread.GetValueOrDefault(managedThreadId);

    /// <summary>The <c>AsyncLocal</c> behind <c>Activity.Current</c>, one per app domain.</summary>
    private static HashSet<ulong> CurrentActivityKeys(ClrRuntime runtime)
    {
        HashSet<ulong> keys = [];
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            if (module.Name?.EndsWith(DiagnosticSource, StringComparison.OrdinalIgnoreCase) != true ||
                module.GetTypeByName(ActivityType)?.GetStaticFieldByName("s_current") is not { IsObjectReference: true } field)
            {
                continue;
            }

            foreach (ClrAppDomain domain in runtime.AppDomains)
            {
                if (field.ReadObject(domain) is { IsValid: true } key)
                {
                    keys.Add(key.Address);
                }
            }
        }

        return keys;
    }

    /// <summary>
    /// The value of one of <paramref name="keys"/> in an execution context's map of async locals, whose type depends on
    /// how many it holds: up to four in fields, up to sixteen in an array, more in a dictionary.
    /// </summary>
    private static ClrObject? Lookup(ClrObject map, HashSet<ulong> keys, CancellationToken cancellationToken)
    {
        switch (map.Type?.DisplayName)
        {
            case "System.Threading.AsyncLocalValueMap+MultiElementAsyncLocalValueMap":
                return Reference(map, "_keyValues") is { IsArray: true } pairs ? LookupIn(pairs.AsArray(), keys, cancellationToken) : null;
            case "System.Threading.AsyncLocalValueMap+ManyElementAsyncLocalValueMap":
                return Reference(map, "_entries") is { IsArray: true } entries ? LookupIn(entries.AsArray(), keys, cancellationToken) : null;
            case { } name when name.StartsWith("System.Threading.AsyncLocalValueMap+", StringComparison.Ordinal):
                foreach (string field in (ReadOnlySpan<string>)["_item0", "_item1", "_item2", "_item3"])
                {
                    if (map.Type.GetFieldByName(field) is not { IsValueType: true } pairField)
                    {
                        break;
                    }

                    if (ValueOf(map.ReadValueTypeField(pairField), keys) is { } value)
                    {
                        return value;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>The value of one of <paramref name="keys"/> in an array of key-value pairs or of dictionary entries.</summary>
    private static ClrObject? LookupIn(ClrArray pairs, HashSet<ulong> keys, CancellationToken cancellationToken)
    {
        for (int i = 0; i < Math.Min(pairs.Length, MaxEntries); i++)
        {
            if (i % 1024 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (pairs.ObjectIn(i, "key") is { IsValid: true } key && keys.Contains(key.Address) && pairs.ObjectIn(i, "value") is { IsValid: true } value)
            {
                return value;
            }
        }

        return null;
    }

    private static ClrObject? ValueOf(ClrValueType pair, HashSet<ulong> keys) =>
        pair.Type?.GetFieldByName("key") is { IsObjectReference: true } && pair.Type.GetFieldByName("value") is { IsObjectReference: true } &&
        pair.ReadObjectField("key") is { IsValid: true } key && keys.Contains(key.Address) &&
        pair.ReadObjectField("value") is { IsValid: true } value
            ? value
            : null;

    /// <summary>The evidence for an activity with W3C IDs; null for another kind of object or of IDs.</summary>
    private static ActivityEvidence? Evidence(ClrObject activity, ClrThread thread)
    {
        if (activity.Type is not { } type || !IsActivity(type) ||
            Text(activity, "_traceId") is not { } traceId || !IsW3CId(traceId, 32) ||
            Text(activity, "_spanId") is not { } spanId || !IsW3CId(spanId, 16))
        {
            return null;
        }

        return new ActivityEvidence
        {
            Title = $"Trace {traceId}: the activity current on thread {thread.ManagedThreadId}",
            TraceId = traceId,
            SpanId = spanId,
            ParentSpanId = ParentSpanId(activity),
            OperationName = Text(activity, "<OperationName>k__BackingField", MaxOperationName),
            StartTime = StartTime(activity),
            Thread = ClrMapping.Thread(thread),
        };
    }

    private static bool IsActivity(ClrType type)
    {
        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            if (current.DisplayName == ActivityType)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The parent's span ID: the activity's own field, which holds it once the program sets a parent context or reads
    /// the property, else the span of its parent activity, else the span in the W3C parent ID it was given as text.
    /// </summary>
    private static string? ParentSpanId(ClrObject activity)
    {
        if (Text(activity, "_parentSpanId") is { } own)
        {
            return IsW3CId(own, 16) ? own : null;
        }

        if (Reference(activity, "<Parent>k__BackingField") is { } parent)
        {
            return Text(parent, "_spanId") is { } span && IsW3CId(span, 16) ? span : null;
        }

        // A W3C ID: version-traceid-spanid-flags, 2-32-16-2 hex digits.
        return Text(activity, "_parentId") is { Length: 55 } id && id[2] == '-' && id[35] == '-' && id[52] == '-' && id.Substring(36, 16) is var fromId && IsW3CId(fromId, 16)
            ? fromId
            : null;
    }

    private static DateTimeOffset? StartTime(ClrObject activity)
    {
        // A DateTime is a ulong: its ticks, and its kind in the two top bits.
        if (activity.Type?.GetFieldByName("<StartTimeUtc>k__BackingField") is not { IsValueType: true } field)
        {
            return null;
        }

        long ticks = (long)(field.Read<ulong>(activity.Address, interior: false) & TicksMask);
        return ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    /// <summary>Whether <paramref name="text"/> is a W3C ID: <paramref name="length"/> lowercase hex digits, not all zero.</summary>
    internal static bool IsW3CId(string text, int length)
    {
        if (text.Length != length)
        {
            return false;
        }

        bool nonZero = false;
        foreach (char c in text)
        {
            if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
            {
                return false;
            }

            nonZero |= c != '0';
        }

        return nonZero;
    }

    private static ClrObject? Reference(ClrObject obj, string field) =>
        obj.Type?.GetFieldByName(field) is { IsObjectReference: true } && obj.TryReadObjectField(field, out ClrObject value) && value.IsValid
            ? value
            : null;

    private static string? Text(ClrObject obj, string field, int maxLength = 64) =>
        Reference(obj, field) is { } text && text.Type?.IsString == true ? text.AsString(maxLength) : null;
}
