using System.Reflection;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
foreach (string path in args)
{
    Console.WriteLine($"===== {Path.GetFileName(Path.GetDirectoryName(path))}");
    using DumpSession session = DumpSession.Open(path, new DumpOpenOptions());
    foreach (string note in session.Summary.SymbolNotes) Console.WriteLine($"note {note}");
    foreach (string note in session.Summary.Runtimes[0].DacNotes) Console.WriteLine($"dac note {note}");
    string dac = session.Summary.Runtimes[0].Dac!.Path;
    Console.WriteLine($"dac {dac} {session.Summary.Runtimes[0].Dac!.Verification}");

    using DataTarget target = DataTarget.LoadDump(path, new DataTargetOptions { FileLocator = session.Files });
    var logging = new LoggingReader(target.DataReader);
    FieldInfo reader = typeof(DataTarget).GetFields(Any).First(f => typeof(IDataReader).IsAssignableFrom(f.FieldType));
    reader.SetValue(target, logging);
    using ClrRuntime runtime = target.ClrVersions[0].CreateRuntime(dac, ignoreMismatch: true);
    ModuleInfo[] modules = [.. target.EnumerateModules().OrderBy(m => m.ImageBase)];
    runtime.GetMethodByHandle(0);
    _ = runtime.GetMethodByInstructionPointer(runtime.Threads[0].EnumerateStackTrace().First().InstructionPointer);
    object locator = typeof(ClrRuntime).GetField("_methodLocator", Any)!.GetValue(runtime)!;
    object sos = locator.GetType().GetField("_sos", Any)!.GetValue(locator)!;
    object properties = locator.GetType().GetField("_target", Any)!.GetValue(locator)!;
    Type address = sos.GetType().GetMethod("GetMethodDescPtrFromIP", Any)!.GetParameters()[0].ParameterType;
    object Address(ulong value) => address.GetMethod("FromTargetAddress", Any)!.Invoke(null, [value, properties])!;
    ulong Value(object value) => (ulong)address.GetMethod("ToAddress", Any)!.Invoke(value, [properties])!;
    string Show(object? o) => o is null ? "null" : o.GetType().IsPrimitive ? o.ToString()! : o.GetType() == address ? $"0x{Value(o):x}"
        : string.Join(" ", o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => $"{f.Name}={(f.FieldType == address ? Show(f.GetValue(o)) : f.GetValue(o))}"));

    (string, object?[]) Call(string name, params object?[] arguments)
    {
        logging.Failed = [];
        object? result = sos.GetType().GetMethods(Any).First(m => m.Name == name && m.GetParameters().Length == arguments.Length).Invoke(sos, arguments);
        string failed = string.Join(", ", logging.Failed.Distinct().Take(12).Select(f => Where(modules, f.Address) + $"[{f.Size}]"));
        logging.Failed = null;
        return ($"{Show(result)}{(failed.Length > 0 ? $" unread: {failed}" : "")}", arguments);
    }

    void MethodDesc(ulong methodDesc)
    {
        var (hr, output) = Call("GetMethodDescData", Address(methodDesc), Address(0), null);
        Console.WriteLine($"    GetMethodDescData(0x{methodDesc:x}): {hr} | {Show(output[2])}");
        Console.WriteLine($"    GetMethodDescName: {Call("GetMethodDescName", Address(methodDesc)).Item1}");
        Console.WriteLine($"    bytes: {Convert.ToHexString(Read(logging, methodDesc - 8, 48))}");
        Console.WriteLine($"    ClrMD: {runtime.GetMethodByHandle(methodDesc)?.Signature ?? "null"}");
    }

    void Code(ulong ip)
    {
        Console.WriteLine($"    GetMethodDescPtrFromIP(0x{ip:x}) {Where(modules, ip)}: {Call("GetMethodDescPtrFromIP", Address(ip)).Item1}");
        var (hr, output) = Call("GetCodeHeaderData", Address(ip), null);
        Console.WriteLine($"    GetCodeHeaderData: {hr} | {Show(output[1])}");
        Console.WriteLine($"    code bytes: {Convert.ToHexString(Read(logging, ip, 24))} data at +0x4000: {Convert.ToHexString(Read(logging, ip + 0x4000, 24))}");
    }

    int shown = 0;
    var seen = new HashSet<ulong>();
    foreach (ClrObject obj in runtime.Heap.EnumerateObjects().Where(o => o.Type?.Name == "System.Net.Http.HttpRequestException"))
    {
        ClrObject trace = obj.ReadObjectField("_stackTrace");
        if (!trace.IsValid || shown > 12) continue;
        if (trace.Type!.ComponentType?.IsPrimitive != true) trace = trace.AsArray().GetObjectValue(0);
        ulong data = trace.Address + 16;
        ulong count = logging.ReadPointer(data);
        for (ulong i = 0; i < Math.Min(count, 12); i++)
        {
            ulong element = data + 16 + (i * 32);
            ulong ip = logging.ReadPointer(element), md = logging.ReadPointer(element + 16);
            if (md == 0 || !seen.Add(md)) continue;
            shown++;
            Console.WriteLine($"  frame {i} of 0x{obj.Address:x} ip 0x{ip:x} md 0x{md:x}");
            MethodDesc(md);
            Code(ip);
        }
    }

    shown = 0;
    foreach (ClrObject obj in runtime.Heap.EnumerateObjects().Where(o => o.Type?.Name?.StartsWith("System.Runtime.CompilerServices.AsyncHelpers+RuntimeAsyncTask", StringComparison.Ordinal) == true && o.Type.GetFieldByName("m_action") is not null))
    {
        ClrObject action = obj.ReadObjectField("m_action");
        if (!action.IsValid || shown > 3) continue;
        ClrMethod? named = ClrDelegates.Method(action);
        foreach (string field in new[] { "_methodPtrAux", "_methodPtr" })
        {
            ulong code = logging.ReadPointer(action.Type!.GetFieldByName(field)!.GetAddress(action.Address));
            if (code == 0 || !seen.Add(code)) continue;
            shown++;
            Console.WriteLine($"  {obj.Type!.Name} action 0x{action.Address:x} {field} 0x{code:x} named {named?.Signature ?? "null"} stub heap {ClrCode.InStubHeap(runtime, code)} precode heap {ClrCode.InPrecodeHeap(runtime, code)}");
            Code(code);
            if (ClrCode.StubMethodDesc(logging, Architecture.X64, code) is { } md) { Console.WriteLine($"    stub's method desc 0x{md:x}"); MethodDesc(md); }
            ulong fixup = logging.ReadPointer(code + 0x4000 + 8);
            Console.WriteLine($"    fixup's method desc 0x{fixup:x}"); MethodDesc(fixup);
        }
    }

    foreach (string note in session.Files.Notes) Console.WriteLine($"note {note}");
}

static byte[] Read(IDataReader reader, ulong address, int size)
{
    var bytes = new byte[size];
    return bytes[..Math.Max(reader.Read(address, bytes), 0)];
}

static string Where(ModuleInfo[] modules, ulong address)
{
    ModuleInfo? module = modules.LastOrDefault(m => m.ImageBase <= address && address - m.ImageBase < (ulong)Math.Max(m.ImageSize, 0));
    return module is null ? $"0x{address:x}" : $"{Path.GetFileName(module.FileName)}+0x{address - module.ImageBase:x}";
}

internal sealed class LoggingReader(IDataReader inner) : IDataReader
{
    public List<(ulong Address, int Size)>? Failed;

    public string DisplayName => inner.DisplayName;
    public bool IsThreadSafe => inner.IsThreadSafe;
    public OSPlatform TargetPlatform => inner.TargetPlatform;
    public Architecture Architecture => inner.Architecture;
    public int ProcessId => inner.ProcessId;
    public int PointerSize => inner.PointerSize;
    public IEnumerable<ModuleInfo> EnumerateModules() => inner.EnumerateModules();
    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => inner.GetThreadContext(threadID, contextFlags, context);
    public void FlushCachedData() => inner.FlushCachedData();

    public int Read(ulong address, Span<byte> buffer)
    {
        int read = inner.Read(address, buffer);
        if (read < buffer.Length) Failed?.Add((address, buffer.Length));
        return read;
    }

    public bool Read<T>(ulong address, out T value) where T : unmanaged => inner.Read(address, out value);
    public T Read<T>(ulong address) where T : unmanaged => inner.Read<T>(address);
    public bool ReadPointer(ulong address, out ulong value) => inner.ReadPointer(address, out value);
    public ulong ReadPointer(ulong address) => inner.ReadPointer(address);
}
