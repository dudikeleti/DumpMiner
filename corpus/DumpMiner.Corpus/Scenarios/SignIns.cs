// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace DumpMiner.Corpus.Scenarios.SignIns;

/// <summary>
/// A library that a program uses for its passwords: an assembly of its own with the class <c>KeyStretch.SlowHash</c>, whose
/// method <c>Stretch</c> is slow on purpose, the slower the more rounds it gets.
/// </summary>
internal static class KeyStretchLibrary
{
    public const string AssemblyName = "KeyStretch";
    public const string TypeName = "KeyStretch.SlowHash";
    public const string MethodName = "Stretch";

    public static Func<byte[], long, int> Load()
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(AssemblyName), typeof(object).Assembly);
        TypeBuilder type = assembly.DefineDynamicModule(AssemblyName).DefineType(TypeName, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed);
        WriteStretch(type.DefineMethod(MethodName, MethodAttributes.Public | MethodAttributes.Static, typeof(int), [typeof(byte[]), typeof(long)]).GetILGenerator());
        type.CreateType();
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return Assembly.Load(stream.ToArray()).GetType(TypeName, throwOnError: true)!.GetMethod(MethodName)!.CreateDelegate<Func<byte[], long, int>>();
    }

    // int hash = 17; for (long i = 0; i < rounds; i++) { hash = (hash * 31) + data[i % data.Length]; } return hash;
    private static void WriteStretch(ILGenerator il)
    {
        LocalBuilder hash = il.DeclareLocal(typeof(int));
        LocalBuilder i = il.DeclareLocal(typeof(long));
        System.Reflection.Emit.Label round = il.DefineLabel();
        System.Reflection.Emit.Label next = il.DefineLabel();
        il.Emit(OpCodes.Ldc_I4, 17);
        il.Emit(OpCodes.Stloc, hash);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stloc, i);
        il.Emit(OpCodes.Br, next);
        il.MarkLabel(round);
        il.Emit(OpCodes.Ldloc, hash);
        il.Emit(OpCodes.Ldc_I4, 31);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Rem);
        il.Emit(OpCodes.Conv_I);
        il.Emit(OpCodes.Ldelem_U1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, hash);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, i);
        il.MarkLabel(next);
        il.Emit(OpCodes.Ldloc, i);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Blt, round);
        il.Emit(OpCodes.Ldloc, hash);
        il.Emit(OpCodes.Ret);
    }
}

/// <summary>Checks the password of each request.</summary>
internal sealed class SignInCheck
{
    private readonly Func<byte[], long, int> _stretch = KeyStretchLibrary.Load();
    private int _checking;

    /// <summary>The checks that started.</summary>
    public int Checking => Volatile.Read(ref _checking);

    // The defect: a slow hash for each request, where one for each session would do.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Verify(string password)
    {
        Interlocked.Increment(ref _checking);
        return _stretch(Encoding.UTF8.GetBytes(password), long.MaxValue) != 0;
    }
}

/// <summary>Derives the key of each customer's archive from a pass phrase.</summary>
internal static class ArchiveKeys
{
    private static int _deriving;

    /// <summary>The keys whose derivation started.</summary>
    public static int Deriving => Volatile.Read(ref _deriving);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static byte[] Derive(string passPhrase, byte[] salt)
    {
        Interlocked.Increment(ref _deriving);
        return Rfc2898DeriveBytes.Pbkdf2(passPhrase, salt, int.MaxValue, HashAlgorithmName.SHA512, 64);
    }
}
