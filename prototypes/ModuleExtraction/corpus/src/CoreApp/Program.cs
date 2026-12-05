using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;

static class Program
{
    static AssemblyLoadContext live;
    static List<byte[]> ballast = new List<byte[]>();

    static void Main(string[] args)
    {
        Loader.Common(Console.WriteLine);
        Console.WriteLine(LibR2R.Api.Hello());
        live = new AssemblyLoadContext("live", isCollectible: true);
        Console.WriteLine(Loader.Call(live.LoadFromAssemblyPath(Path.Combine(Loader.Plugins, "LibAlcLive.dll")), "LibAlcLive.Api"));
        var wr = LoadAndUnload();
        for (int i = 0; wr.IsAlive && i < 50; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Console.WriteLine("gone ALC collected=" + !wr.IsAlive);
        int a = Array.IndexOf(args, "--alloc-mb");
        if (a >= 0)
        {
            int mb = int.Parse(args[a + 1]);
            for (int i = 0; i < mb / 64; i++) { var b = new byte[64 << 20]; for (int j = 0; j < b.Length; j += 4096) b[j] = (byte)(i + 1); ballast.Add(b); }
            Console.WriteLine("allocated MB=" + ballast.Count * 64);
        }
        Loader.Ready(args);
        Thread.Sleep(Timeout.Infinite);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference LoadAndUnload()
    {
        var alc = new AssemblyLoadContext("gone", isCollectible: true);
        Console.WriteLine(Loader.Call(alc.LoadFromAssemblyPath(Path.Combine(Loader.Plugins, "LibAlcGone.dll")), "LibAlcGone.Api"));
        alc.Unload();
        return new WeakReference(alc);
    }
}
