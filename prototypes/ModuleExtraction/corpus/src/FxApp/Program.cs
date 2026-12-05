using System;
using System.Threading;
static class Program
{
    static void Main(string[] args)
    {
        Loader.Common(Console.WriteLine);
        Console.WriteLine("is64=" + Environment.Is64BitProcess);
        var mixed = System.IO.Path.Combine(Loader.Plugins, "MixedLib.dll");
        if (System.IO.File.Exists(mixed)) Console.WriteLine(Loader.Call(System.Reflection.Assembly.LoadFrom(mixed), "MixedLib.Api"));
        Loader.Ready(args);
        Thread.Sleep(Timeout.Infinite);
    }
}
