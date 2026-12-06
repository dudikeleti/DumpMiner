using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Diagnostics.Runtime;

// Temporary probe: prints what a UI-thread sync-over-async dump holds. Not for merge.
foreach (string dir in Directory.GetDirectories(args[0]).Order())
{
    var labels = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "labels.json")))!;
    foreach (string file in new[] { "dump.dmp", "dump.mini.dmp" })
    {
        string path = Path.Combine(dir, file);
        if (!File.Exists(path)) continue;
        Console.WriteLine($"################ {Path.GetFileName(dir)} {file}");
        try { Probe(path, labels); } catch (Exception ex) { Console.WriteLine("PROBE FAILED: " + ex); }
    }
}

static void Probe(string path, JsonNode labels)
{
    var facts = labels["facts"]!;
    Console.WriteLine("facts: " + facts.ToJsonString());
    int uiId = facts["uiThread"]?["managedThreadId"]?.GetValue<int>() ?? 1;
    using var target = DataTarget.LoadDump(path);
    var clr = target.ClrVersions[0];
    Console.WriteLine($"clr {clr.Version} flavor {clr.Flavor}");
    using var runtime = Environment.GetEnvironmentVariable("PROBE_DAC") is { } dac ? clr.CreateRuntime(dac, ignoreMismatch: true) : clr.CreateRuntime();
    var heap = runtime.Heap;
    Console.WriteLine($"canWalk {heap.CanWalkHeap} segments {heap.Segments.Length}");

    foreach (var t in runtime.Threads)
    {
        var frames = t.EnumerateStackTrace(includeContext: false).Take(60).ToList();
        if (t.ManagedThreadId != uiId && frames.Count(f => f.Method is not null) == 0) continue;
        Console.WriteLine($"--- thread m{t.ManagedThreadId} os{t.OSThreadId:x} addr {t.Address:x} state {t.State} alive {t.IsAlive} sp-range {t.StackLimit:x}-{t.StackBase:x}");
        if (t.ManagedThreadId != uiId) { Console.WriteLine("   " + string.Join(" < ", frames.Where(f => f.Method is not null).Take(6).Select(Name))); continue; }
        foreach (var f in frames) Console.WriteLine($"   {f.StackPointer:x} {f.Kind} {Name(f)} {f.FrameName}");
        Console.WriteLine("  stack roots:");
        try
        {
            foreach (var r in t.EnumerateStackRoots().Take(200))
                Console.WriteLine($"   frame {(r.StackFrame is null ? "?" : Name(r.StackFrame))} -> {r.Object.Address:x} {r.Object.Type?.Name} interior={r.IsInterior}");
        }
        catch (Exception ex) { Console.WriteLine("   roots failed: " + ex.Message); }

        Console.WriteLine("  conservative stack words (objects):");
        int n = 0;
        var sps = frames.Where(f => f.StackPointer != 0).Select(f => f.StackPointer).ToList();
        ulong end = t.StackBase != 0 ? t.StackBase : sps.Max() + 0x2000;
        for (ulong sp = sps.Count > 0 ? sps.Min() : t.StackLimit; sp < end && n < 400; sp += (ulong)IntPtr.Size)
        {
            if (!target.DataReader.ReadPointer(sp, out ulong v) || v == 0) continue;
            var o = heap.GetObject(v);
            if (!o.IsValid || o.Type is null) continue;
            string tn = o.Type.Name ?? "";
            if (tn.Contains("Task") || tn.Contains("Context") || tn.Contains("Continuation") || tn.Contains("StateMachine") || tn.Contains("Mres") || tn.Contains("Thread") || tn.Contains("Dispatcher") || tn.Contains("Corpus"))
            {
                Console.WriteLine($"   [{sp:x}] {v:x} {tn}");
                n++;
            }
        }
    }

    Console.WriteLine("  Thread objects via handles:");
    var threadObjects = new List<ClrObject>();
    foreach (var h in runtime.EnumerateHandles())
    {
        if (h.Object.Type?.Name == "System.Threading.Thread")
        {
            threadObjects.Add(h.Object);
            Console.WriteLine($"   handle {h.HandleKind} -> {h.Object.Address:x}");
        }
    }
    foreach (var to in threadObjects.DistinctBy(o => o.Address))
    {
        Console.WriteLine($"   Thread {to.Address:x}:");
        DumpFields(to, "      ");
        foreach (string ecName in new[] { "_executionContext", "m_ExecutionContext" })
        {
            if (to.Type!.GetFieldByName(ecName) is not null && to.TryReadObjectField(ecName, out var ec) && !ec.IsNull)
            {
                Console.WriteLine($"      {ecName} {ec.Address:x} {ec.Type?.Name}");
                DumpFields(ec, "         ");
            }
        }
    }

    if (!heap.CanWalkHeap) return;

    Console.WriteLine("  interesting heap objects:");
    var contexts = new List<ClrObject>();
    int count = 0;
    foreach (var o in heap.EnumerateObjects())
    {
        string tn = o.Type?.Name ?? "";
        bool ctx = tn.EndsWith("SynchronizationContext", StringComparison.Ordinal);
        if (ctx) contexts.Add(o);
        if (ctx || tn.Contains("SynchronizationContextAwaitTaskContinuation") || tn.Contains("SetOnInvokeMres") || tn.Contains("AsyncStateMachineBox") && tn.Contains("Corpus")
            || tn.Contains("ThreadMethodEntry") || tn == "System.Windows.Threading.DispatcherOperation" || tn.Contains("MoveNextRunner") || tn.Contains("AwaitTaskContinuation")
            || tn.Contains("Corpus.Scenarios.Desktop") || tn.Contains("ContinuationWrapper"))
        {
            if (++count > 80) continue;
            Console.WriteLine($"   {o.Address:x} {tn}");
            DumpFields(o, "      ");
        }
    }

    foreach (var c in contexts)
    {
        Console.WriteLine($"  graph from {c.Address:x} {c.Type?.Name}:");
        var seen = new HashSet<ulong>();
        var queue = new Queue<(ClrObject Obj, string Path, int Depth)>();
        queue.Enqueue((c, "ctx", 0));
        int lines = 0;
        while (queue.Count > 0 && lines < 250)
        {
            var (obj, p, d) = queue.Dequeue();
            if (!seen.Add(obj.Address)) continue;
            string tn = obj.Type?.Name ?? "?";
            if (tn == "System.String" || tn.StartsWith("System.Reflection") || tn.StartsWith("System.RuntimeType")) continue;
            Console.WriteLine($"   {new string(' ', d)}{p} = {obj.Address:x} {tn}");
            lines++;
            if (d >= 7) continue;
            if (obj.IsArray)
            {
                var arr = obj.AsArray();
                if (arr.Type.ComponentType?.IsObjectReference == true)
                    for (int i = 0; i < Math.Min(arr.Length, 16); i++)
                    {
                        var e = arr.GetObjectValue(i);
                        if (!e.IsNull && e.IsValid) queue.Enqueue((e, $"[{i}]", d + 1));
                    }
                continue;
            }
            foreach (var f in obj.Type?.Fields ?? [])
            {
                if (!f.IsObjectReference) continue;
                var v = f.ReadObject(obj.Address, interior: false);
                if (!v.IsNull && v.IsValid) queue.Enqueue((v, f.Name ?? "?", d + 1));
            }
        }
    }
}

static string Name(ClrStackFrame f) => f.Method is null ? $"[{f.FrameName}]" : $"{f.Method.Type?.Name}.{f.Method.Name}";

static void DumpFields(ClrObject o, string indent)
{
    if (o.Type is null) return;
    foreach (var f in o.Type.Fields)
    {
        string value;
        try
        {
            if (f.IsObjectReference)
            {
                var v = f.ReadObject(o.Address, interior: false);
                value = v.IsNull ? "null" : $"{v.Address:x} {v.Type?.Name}" + (v.Type?.Name == "System.String" ? $" \"{v.AsString(80)}\"" : "");
                if (!v.IsNull && v.Type?.GetFieldByName("_target") is not null && v.TryReadObjectField("_target", out var tgt))
                    value += $" target={tgt.Address:x} {tgt.Type?.Name}";
            }
            else if (f.ElementType == ClrElementType.Struct) value = $"struct {f.Type?.Name}";
            else value = f.ElementType switch
            {
                ClrElementType.Int32 => f.Read<int>(o.Address, false).ToString(),
                ClrElementType.UInt32 => f.Read<uint>(o.Address, false).ToString(),
                ClrElementType.Boolean => f.Read<bool>(o.Address, false).ToString(),
                ClrElementType.Int64 => f.Read<long>(o.Address, false).ToString(),
                ClrElementType.NativeInt or ClrElementType.Pointer or ClrElementType.UInt64 or ClrElementType.NativeUInt => $"0x{f.Read<ulong>(o.Address, false):x}",
                _ => f.ElementType.ToString(),
            };
        }
        catch (Exception ex) { value = "ERR " + ex.Message; }
        Console.WriteLine($"{indent}{f.Name} : {value}");
    }
}
