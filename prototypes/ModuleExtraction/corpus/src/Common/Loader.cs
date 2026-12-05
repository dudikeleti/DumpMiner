using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

public static class Loader
{
    public static string Call(Assembly a, string type) { return (string)a.GetType(type).GetMethod("Hello").Invoke(null, null); }
    public static string Plugins { get { return Path.Combine(AppContext.BaseDirectory, "plugins"); } }

    public static void Common(Action<string> log)
    {
        log(LibRef.Api.Hello());
        log(Call(Assembly.LoadFrom(Path.Combine(Plugins, "LibFrom.dll")), "LibFrom.Api"));
        log(Call(Assembly.Load(File.ReadAllBytes(Path.Combine(Plugins, "LibBytes.dll"))), "LibBytes.Api"));
#if NETFRAMEWORK
        var ab = AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("DynAsm"), AssemblyBuilderAccess.Run);
#else
        var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("DynAsm"), AssemblyBuilderAccess.Run);
#endif
        var mb = ab.DefineDynamicModule("DynAsm");
        var tb = mb.DefineType("Dyn.T", TypeAttributes.Public);
        var m = tb.DefineMethod("Answer", MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes);
        var il = m.GetILGenerator(); il.Emit(OpCodes.Ldc_I4, 42); il.Emit(OpCodes.Ret);
        log("dyn=" + tb.CreateType().GetMethod("Answer").Invoke(null, null));
    }

    public static void Ready(string[] args)
    {
        int i = Array.IndexOf(args, "--ready");
        string pid = System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
        if (i >= 0 && i + 1 < args.Length) File.WriteAllText(args[i + 1], pid);
        Console.WriteLine("PID=" + pid);
    }
}
