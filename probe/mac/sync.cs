#:package Microsoft.Diagnostics.Runtime@4.2.751201
#:property AllowUnsafeBlocks=true
#:property PublishAot=false
#:property ManagePackageVersionsCentrally=false
#:property TreatWarningsAsErrors=false
#:property EnforceCodeStyleInBuild=false
#:property RunAnalyzers=false
using System.Reflection;
using Microsoft.Diagnostics.Runtime;

unsafe
{
    foreach (string path in args[1..])
    {
        using DataTarget target = DataTarget.LoadDump(path);
        using ClrRuntime runtime = target.ClrVersions[0].CreateRuntime(args[0], ignoreMismatch: true);
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object services = typeof(ClrRuntime).GetField("_services", Hidden)!.GetValue(runtime)!;
        object wrapper = services.GetType().GetField("_sos", Hidden)!.GetValue(services)!;
        nint sos = (nint)wrapper.GetType().GetProperty("Self", Hidden)!.GetValue(wrapper)!;
        Console.WriteLine($"== {path}: ClrMD lists {runtime.Heap.EnumerateSyncBlocks().Count()}");
        for (uint index = 1; index < 5; index++)
        {
            ulong* data = stackalloc ulong[32];
            new Span<ulong>(data, 32).Fill(0xABABABABABABABAB);
            int result = ((delegate* unmanaged<nint, uint, ulong*, int>)(*(nint**)sos)[59])(sos, index, data);
            Console.WriteLine($"SYNC index {index}: 0x{result:x8} {string.Join(' ', new ReadOnlySpan<ulong>(data, 10).ToArray().Select(static w => w.ToString("x")))}");
        }
    }
}
