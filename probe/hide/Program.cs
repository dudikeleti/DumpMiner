// <dump> <copy> <options: code,maps,later,cells,fields>
using System.Buffers.Binary; using System.Runtime.InteropServices; using DumpMiner.Analysis; using DumpMiner.Code; using DumpMiner.Dumps; using Microsoft.Diagnostics.Runtime; using DumpMiner.Tests;
string[] o = args[2].Split(',');
List<(ulong Start, ulong End)> away = [];
using (DumpSession session = DumpSession.Open(args[0], new DumpOpenOptions(), default))
{
    const ulong Kept = 15;
    var m = session.Target.DataReader; var rt = session.Runtime;
    Console.WriteLine($"version {rt.ClrInfo.Version} n={session.Runtime.ClrInfo.ModuleInfo.FileName}"); var frames = rt.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null).ToArray();
    ulong[] stops = [.. frames.Select(static f => f.InstructionPointer).Distinct().Order()];
    // w:<seed>:<most>: each stop keeps its own number of bytes before and after it.
    string[] window = o.FirstOrDefault(static x => x.StartsWith("w:") || x.StartsWith("f:"))?.Split(':');
    ulong Win(ulong stop, int side) => window is null ? Kept : window[0] == "f" ? ulong.Parse(window[side]) : 15 + ((stop * 0x9E3779B97F4A7C15UL + (ulong)(int.Parse(window[1]) * 2 + side) * 0xC2B2AE3D27D4EB4FUL) >> 33) % ulong.Parse(window[2]);
    if (o.Contains("code") || window is not null) foreach ((ulong start, ulong size) in stops.SelectMany(s => NativeCode.Regions(session, s)).Distinct())
    {
        ulong from = start;
        foreach (ulong stop in stops.Where(s => s - start < size)) { ulong b = Win(stop, 1), a = Win(stop, 2); if (stop - b > from) away.Add((from, stop - b)); from = Math.Max(from, stop + a); }
        if (from < start + size) away.Add((from, start + size));
    }
    // A minidump does not tell where the IL and all of the types are: the heap dump of the same process does.
    using DumpSession whole = Path.GetFileName(args[0]) == "dump.mini.dmp" ? DumpSession.Open(Path.Combine(Path.GetDirectoryName(args[0]), "dump.dmp"), new DumpOpenOptions(), default) : null; var ir = whole?.Runtime ?? rt;
    if (o.Contains("il"))
    {
        HashSet<ulong> run = [.. frames.Select(static f => f.Method.MethodDesc)]; HashSet<(ulong, int)> kept = [.. frames.Where(f => f.Method.Type is not null).Select(static f => (f.Method.Type.Module.Address, f.Method.MetadataToken))]; int bodies = 0;
        foreach (var module in ir.EnumerateModules().Where(static x => x.Name is { } name && (name.Contains("DumpMiner.CrashPrograms") || name.Contains("DumpMiner.CrashContract"))))
            foreach (var (table, _) in module.EnumerateTypeDefToMethodTableMap())
                if (ir.GetTypeByMethodTable(table) is { } type) foreach (var method in type.Methods)
                    if (!kept.Contains((module.Address, method.MetadataToken)) && method.GetILInfo() is { Address: not 0, Length: > 0 } il && il.Length < 100000) { away.Add((il.Address, il.Address + (ulong)il.Length)); bodies++; }
        Console.WriteLine($"il {bodies}");
    }
    if (o.Contains("maps")) foreach (var f in frames) if (session.Dac?.CodeHeaderAt(f.InstructionPointer)?.Start is { } start && m.ReadPointer(m.ReadPointer(start - 8)) is var map and not 0) away.Add((map, map + 8));
    if (o.Contains("later")) foreach (var f in frames) if (session.Dac?.CodeHeaderAt(f.InstructionPointer)?.Start is { } at && session.Dac.CodeVersions(f.Method.MethodDesc) is [{ Start: var firstCode }, ..] && at != firstCode && m.ReadPointer(m.ReadPointer(at - 8)) is var laterMap and not 0) away.Add((laterMap, laterMap + 8));
    if (o.Contains("basics"))
    {
        // A minidump of Linux has the table, and not which types are in it: the heap dump of the same process tells.
        using DumpSession full = DumpSession.Open(Path.Combine(Path.GetDirectoryName(args[0]), "dump.dmp"), new DumpOpenOptions(), default); var fr = full.Runtime; var fm = full.Target.DataReader;
        var types = DacProcess.BasicTypesOf(fr).ToArray();
        using DacProcess lacking = DacProcess.TryCreate(new WithoutBasicTypes(fm, fr), DumpModules.Images(fm, fr), DumpModules.FlatImages(fm, fr, full.MemoryMap), full.Files, full.Summary.Runtimes.Single(r => r.RuntimeModulePath == fr.ClrInfo.ModuleInfo.FileName).Dac!.Path, fr.ClrInfo.ModuleInfo.ImageBase, false, out _)!;
        lacking.BasicTypes = () => types;
        var entries = lacking.LackingBasicTypes();
        Console.WriteLine($"basics: {types.Length} types, {entries.Count} entries");
        foreach (ulong entry in entries.Keys) away.Add((entry, entry + 8));
        foreach (var t in types.Where(static t => t.Kind.IsPrimitive)) away.Add((t.MethodTable, t.MethodTable + 64));
    }
    if (o.Contains("segments")) foreach (var g in rt.Heap.Segments) away.Add((g.Address, g.Address + 8));
    if (o.Contains("cells")) foreach (ulong stop in stops)
    {
        byte[] w = new byte[30]; int n = m.Read(stop - 15, w);
        for (int i = 0; i + 6 <= n; i++) if (w[i] == 0xFF && w[i + 1] == 0x15) { ulong t = stop - 15 + (ulong)i + 6 + (ulong)(long)BitConverter.ToInt32(w, i + 2); away.Add((t, t + 8)); }
    }
    if (o.Contains("inner"))
    {
        // What the innermost frame of each exception called last, where no other frame is in a call through the same cell.
        Dictionary<ulong, ClrStackFrame> first = [];
        foreach (var f in rt.Threads.Select(static t => t.LastThrown).Where(static e => e is not null).Select(static e => ExceptionStack.Frames(e).FirstOrDefault(static f => f.Method?.Type is not null)).Where(static f => f is not null)) first.TryAdd(f.InstructionPointer, f);
        ulong? Cell(ClrStackFrame f, bool returns)
        {
            if (NativeCode.At(session, rt, f.Method.Type.Module, f.InstructionPointer, returns) is not { } code) return null;
            int at = Enumerable.Range(0, code.Instructions.Count).LastOrDefault(i => code.Instructions[i].NextIP <= f.InstructionPointer && code.IsCall(i), -1);
            return at >= 0 && code.Target(at)?.Cell is { } cell ? ulong.Parse(cell.AsSpan(2), System.Globalization.NumberStyles.HexNumber) : null;
        }
        HashSet<ulong> failing = [.. first.Values.Select(static f => f.Method.MethodDesc)]; HashSet<ulong> outer = [.. frames.Where(f => !failing.Contains(f.Method.MethodDesc)).DistinctBy(static f => f.InstructionPointer).Select(f => Cell(f, true)).OfType<ulong>()];
        var inner = first.Values.Select(f => Cell(f, false)).OfType<ulong>().Distinct().ToArray(); int kept = inner.Count(outer.Contains);
        foreach (ulong c in inner) if (!outer.Contains(c)) away.Add((c, c + 8));
        Console.WriteLine($"inner {inner.Length}, {kept} kept, of {first.Count}");
    }
    if (o.Contains("odd") || o.Contains("even"))
    {
        SortedSet<ulong> cells = [];
        foreach ((ulong start, ulong size) in stops.SelectMany(s => NativeCode.Regions(session, s)).Distinct())
        {
            byte[] w = new byte[size]; int n = m.Read(start, w);
            for (int i = 0; i + 6 <= n; i++) if (w[i] == 0xFF && w[i + 1] is 0x15 or 0x25) { ulong t = start + (ulong)i + 6 + (ulong)(long)BitConverter.ToInt32(w, i + 2); if (t % 8 == 0 && m.ReadPointer(t, out _)) cells.Add(t); }
        }
        int at = 0, k = o.Contains("odd") ? 1 : 0; foreach (ulong t in cells) if (at++ % 2 == k) away.Add((t, t + 8));
        Console.WriteLine($"cells {cells.Count}");
    }
    if (o.Any(static x => x is "structs" or "todd" or "teven"))
    {
        // The method tables of the program's structs, or of each second type of it that has no method on a stack.
        HashSet<ulong> running = [.. frames.Where(static f => f.Method.Type is not null).Select(static f => f.Method.Type.MethodTable)]; int at = 0, k = o.Contains("todd") ? 1 : 0, types = 0;
        foreach (var module in ir.EnumerateModules().Where(static x => x.Name is { } name && (name.Contains("DumpMiner.CrashPrograms") || name.Contains("DumpMiner.CrashContract"))))
            foreach (var (table, _) in module.EnumerateTypeDefToMethodTableMap())
                if (table != 0 && ir.GetTypeByMethodTable(table) is { } type && (o.Contains("structs") ? type.IsValueType : !running.Contains(table) && at++ % 2 == k)) { away.Add((table, table + 64)); types++; }
        Console.WriteLine($"{types} types");
    }
    if (o.Contains("texts"))
    {
        // All but the first character of each string of the programs' code.
        int texts = 0;
        foreach (var segment in ir.Heap.Segments.Where(static x => x.Kind is GCSegmentKind.Frozen or GCSegmentKind.Pinned)) foreach (var text in segment.EnumerateObjects())
            if (text.Type?.IsString == true && ir.DataTarget.DataReader.Read(text.Address + 8, out int length) && length is > 1 and < 4096) { away.Add((text.Address + 14, text.Address + 12 + 2UL * (ulong)length)); texts++; }
        Console.WriteLine($"{texts} texts");
    }
    if (o.Contains("lengths") || o.Contains("elements") || o.Contains("members") || o.Contains("members2"))
    {
        // Objects that a page of memory ends in: without the length of each array, each second element, or a part of each object.
        int parts = 0;
        foreach (var held in ir.Heap.EnumerateObjects())
        {
            if (parts > 9000 || held.Type is not { IsFree: false, IsString: false, Name: { } called } type) continue;
            if (!called.Contains("DumpMiner.CrashPrograms") && called is not ("System.Int32[]" or "System.String[]" or "System.Int64[]")) continue;
            if (held.IsArray && o.Contains("lengths")) { away.Add((held.Address + 8, held.Address + 16)); parts++; }
            if (held.IsArray && o.Contains("elements") && type.ComponentType?.IsObjectReference == true)
                for (int i = 1, n = Math.Min(held.AsArray().Length, 16); i < n; i += 2) { ulong at = held.Address + type.ElementsOffset + 8UL * (ulong)i; away.Add((at, at + 8)); parts++; }
            if (!held.IsArray && held.Size > 24 && o.Contains("members")) { away.Add((held.Address + 16, held.Address + 24)); parts++; }
            if (!held.IsArray && held.Size >= 24 && o.Contains("members2")) { away.Add((held.Address + 8, held.Address + 16)); parts++; }
        }
        Console.WriteLine($"{parts} parts of objects");
    }
    foreach (string page in o.Where(static x => x.StartsWith("p:"))) { ulong p = Convert.ToUInt64(page[2..], 16); away.Add((p, p + 4096)); }
    if (o.Contains("meta") || o.Contains("metaall")) foreach (var module in rt.EnumerateModules()) if (module.MetadataAddress != 0 && (o.Contains("metaall") || (module.Name is { } name && (name.Contains("DumpMiner.CrashPrograms") || name.Contains("DumpMiner.CrashContract"))))) { away.Add((module.MetadataAddress, module.MetadataAddress + module.MetadataLength)); Console.WriteLine($"{module.MetadataAddress:x} {module.MetadataLength:x} {module.Name}"); }
    if (o.Contains("fields"))
    {
        nint lib = FieldRecords.LibraryOf(ir); int types = 0;
        foreach (var module in ir.EnumerateModules()) foreach (var (table, _) in module.EnumerateTypeDefToMethodTableMap())
        {
            if (table == 0 || ir.GetTypeByMethodTable(table) is not { } type || DacProcess.MethodTableAt(lib, table) is not { FirstField: not 0 and var first }) continue;
            int count = type.Fields.Count(f => f.ContainingType == type) + type.StaticFields.Length + type.ThreadStaticFields.Length;
            if (count > 0) { away.Add((first, first + 16UL * (ulong)count)); types++; }
        }
        Console.WriteLine($"fields of {types} types");
    }
}
Console.WriteLine($"frames? ranges {away.Distinct().Count()} bytes {away.Distinct().Sum(a => (long)(a.End - a.Start))}"); if (args.Length > 3) System.IO.File.WriteAllLines(args[3], away.Distinct().Order().Select(a => $"{a.Start:x} {a.End:x}")); File.Copy(args[0], args[1], true); DumpMemory.Hide(args[1], [.. away.Distinct()]);

    // The table holds the method tables of the types in the order of ECMA-335's numbers for them.
    sealed class WithoutBasicTypes(IDataReader dump, ClrRuntime runtime) : IDataReader
    {
        private readonly Dictionary<ulong, ClrElementType> _types = DacProcess.BasicTypesOf(runtime).ToDictionary(static t => t.MethodTable, static t => t.Kind);

        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => dump.TargetPlatform;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) =>
            dump.Read(address, buffer) is var count && count == sizeof(ulong)
            && _types.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(buffer), out ClrElementType type)
            && Entry(address, type, ClrElementType.Int32) && Entry(address, type, ClrElementType.Double) ? 0 : count;

        private bool Entry(ulong address, ClrElementType type, ClrElementType other) =>
            dump.ReadPointer(address + (ulong)(((long)other - (long)type) * sizeof(ulong)), out ulong entry) && _types.TryGetValue(entry, out ClrElementType found) && found == other;

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            bool read = Read(address, bytes) == bytes.Length;
            value = read ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : 0;
            return read;
        }

        public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
    }
