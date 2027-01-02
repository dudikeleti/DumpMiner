// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

/// <summary>Which method DM0008 counts a thread for.</summary>
public sealed class ExcessiveThreadsRuleTests
{
    [Fact]
    public void The_outermost_method_of_the_program_names_the_threads()
    {
        Frame[] frames =
        [
            Managed("System.Threading.Monitor.Wait", "System.Private.CoreLib.dll"),
            Managed("Shop.Protocol.ReadFrame", "Shop.dll"),
            Managed("Shop.Server.Serve", "Shop.dll"),
            Managed("System.Threading.Thread.StartCallback", "System.Private.CoreLib.dll"),
        ];

        Assert.Equal("Shop.Server.Serve", ExcessiveThreadsRule.StartedIn(frames));
    }

    [Theory]
    [InlineData("Shop.Handler<System.__Canon>.Run", false)]
    [InlineData("Shop.Pump<Shop.Server+<RunAsync>d__4>.Drain", false)]
    [InlineData("Shop.Pump<<>f__AnonymousType0<System.Int32>>.Drain", false)]
    [InlineData("Shop.Pump<System.__Canon>.<Drain>b__0", true)]
    [InlineData("Shop.Listener+<>c.<Accept>b__2_0", true)]
    [InlineData("Shop.Listener.<Accept>g__Run|2_0", true)]
    [InlineData("<Module>.Start", true)]
    public void A_method_of_a_generic_type_is_the_programs_own_whatever_its_type_arguments(string method, bool generated) =>
        Assert.Equal(generated, ExcessiveThreadsRule.IsGenerated(method));

    [Fact]
    public void A_lambda_or_local_function_that_starts_a_thread_names_the_method_it_calls()
    {
        Frame[] lambda = [Managed("Shop.Server.Serve", "Shop.dll"), Managed("Shop.Listener+<>c__DisplayClass2_0.<Accept>b__0", "Shop.dll")];
        Frame[] local = [Managed("Shop.Server.Serve", "Shop.dll"), Managed("Shop.Listener.<Accept>g__Run|2_0", "Shop.dll")];
        Frame[] generic = [Managed("Shop.Protocol.ReadFrame", "Shop.dll"), Managed("Shop.Handler<System.__Canon>.Run", "Shop.dll")];

        Assert.Equal("Shop.Server.Serve", ExcessiveThreadsRule.StartedIn(lambda));
        Assert.Equal("Shop.Server.Serve", ExcessiveThreadsRule.StartedIn(local));
        Assert.Equal("Shop.Handler<System.__Canon>.Run", ExcessiveThreadsRule.StartedIn(generic));
    }

    [Fact]
    public void A_local_function_that_a_lambda_starts_names_the_threads_as_top_level_statements_make()
    {
        // new Thread(() => Serve(client)) in top-level statements, Serve being a local function of them.
        Frame[] topLevel =
        [
            Managed("Program.<<Main>$>g__Serve|0_0", "Shop.dll"),
            Managed("Program+<>c__DisplayClass0_0.<<Main>$>b__0", "Shop.dll"),
            Managed("System.Threading.Thread.StartCallback", "System.Private.CoreLib.dll"),
        ];

        Assert.Equal("Program.<<Main>$>g__Serve|0_0", ExcessiveThreadsRule.StartedIn(topLevel));
    }

    [Fact]
    public void Threads_whose_only_methods_of_the_program_are_lambdas_are_named_after_the_outermost()
    {
        Frame[] frames = [Managed("Shop.Listener+<>c.<Accept>b__2_1", "Shop.dll"), Managed("Shop.Listener+<>c.<Accept>b__2_0", "Shop.dll")];

        Assert.Equal("Shop.Listener+<>c.<Accept>b__2_0", ExcessiveThreadsRule.StartedIn(frames));
    }

    [Fact]
    public void Methods_of_dotnets_own_modules_outside_its_namespaces_are_not_the_programs()
    {
        // The runtime's socket threads wait in System.Net.Sockets' Interop+Sys, which has no namespace.
        Frame[] frames =
        [
            Runtime("InlinedCallFrame"),
            Managed("Interop+Sys.WaitForSocketEvents", "System.Net.Sockets.dll"),
            Managed("System.Net.Sockets.SocketAsyncEngine.EventLoop", "System.Net.Sockets.dll"),
            Managed("Netstandard.Shim.Start", "NETSTANDARD.DLL"),
            Managed("Legacy.Start", "mscorlib.dll"),
        ];

        Assert.Null(ExcessiveThreadsRule.StartedIn(frames));
        Assert.Equal("Shop.Server.Serve", ExcessiveThreadsRule.StartedIn([Managed("Interop+Sys.ReceiveMessage", "System.Net.Sockets.dll"), Managed("Shop.Server.Serve", "Shop.dll")]));
    }

    [Fact]
    public void Threads_with_no_method_of_the_program_are_named_after_the_librarys_outermost_method()
    {
        // Rx's threads for observers on the task pool.
        Frame[] rx =
        [
            Managed("System.Threading.Monitor.Wait", "System.Private.CoreLib.dll"),
            Managed("System.Reactive.ObserveOnObserverLongRunning<Shop.Price>.Drain", "System.Reactive.dll"),
            Managed("System.Reactive.ObserveOnObserverLongRunning<Shop.Price>+<>c.<.cctor>b__17_0", "System.Reactive.dll"),
            Managed("System.Threading.Thread.StartCallback", "System.Private.CoreLib.dll"),
        ];
        Frame[] coreLibraryOnly = [Managed("System.Threading.TimerQueue.TimerThread", "System.Private.CoreLib.dll"), Managed("Legacy.Start", "mscorlib.dll")];
        Frame[] unnamed = [Managed("?.?", "Rx.dll"), Managed("System.Reactive.Observer.?", "System.Reactive.dll")];

        Assert.Null(ExcessiveThreadsRule.StartedIn(rx));
        Assert.Equal("System.Reactive.ObserveOnObserverLongRunning<Shop.Price>.Drain", ExcessiveThreadsRule.StartedInLibrary(rx));
        Assert.Null(ExcessiveThreadsRule.StartedInLibrary(coreLibraryOnly));
        Assert.Null(ExcessiveThreadsRule.StartedInLibrary(unnamed));
    }

    [Fact]
    public void Methods_the_dump_cannot_name_are_not_the_programs()
    {
        Frame[] frames = [Managed("?.?", "Shop.dll"), Managed("Shop.Server.?", "Shop.dll"), Managed("?.Serve", "Shop.dll")];

        Assert.Null(ExcessiveThreadsRule.StartedIn(frames));
        Assert.Equal("Shop.Server.Serve", ExcessiveThreadsRule.StartedIn([Managed("Shop.Server.Serve", "Shop.dll"), .. frames]));
    }

    private static Frame Managed(string name, string module) => new() { Kind = FrameKind.Managed, Name = name, Module = module, InstructionPointer = "0x1000" };

    private static Frame Runtime(string name) => new() { Kind = FrameKind.Runtime, Name = name, InstructionPointer = "0x1000" };
}
