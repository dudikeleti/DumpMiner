// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Instrumentation;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A CLR profiler replaced the IL of methods, as instrumenting profilers do, and some of its bodies are broken: the JIT
/// rejects them, the type loader cannot resolve what they reference, or the JIT accepts them and they run wrong.
/// </summary>
internal sealed class ProfilerRewrittenIlScenario : Scenario
{
    private const string Methods = "DumpMiner.Corpus.Scenarios.Instrumentation.InstrumentedMethods";

    // What the profiler references but the runtime cannot find: a type that does not exist, and a method String lacks.
    private static readonly HashSet<string> Unresolvable =
        ["DumpMiner.Instrumentation.Tracer", "DumpMiner.Instrumentation.Tracer.Enter", "System.String.get_Count"];

    private readonly bool _crash;

    private ProfilerRewrittenIlScenario(bool crash) => _crash = crash;

    public static ProfilerRewrittenIlScenario Live { get; } = new(crash: false);

    public static ProfilerRewrittenIlScenario Crash { get; } = new(crash: true);

    public override string Name => _crash ? "profiler-rewritten-il-crash" : "profiler-rewritten-il";

    public override string Title => _crash
        ? "Crash on InvalidProgramException from IL a profiler gave a method with ReJIT"
        : "Methods whose IL a profiler replaced, with the mistakes instrumenting profilers make";

    public override string Description => _crash
        ? "A CLR profiler gave the methods of InstrumentedMethods new IL, as the profiler-rewritten-il scenario describes. " +
          "The program runs RejitBroken once, then calls TriggerRejit, whose compilation makes the profiler request a ReJIT " +
          "of Rejitted and RejitBroken; RejitBroken's new body adds with one value on the stack. The InstrumentedWorker " +
          "thread then calls RejitBroken, the JIT rejects the body with InvalidProgramException, nothing catches it, and " +
          "the runtime writes a crash dump. The module's own IL of RejitBroken is valid: only the IL the runtime ran shows " +
          "the cause."
        : "A CLR profiler, plain C loaded with CORECLR_PROFILER, gives the methods of InstrumentedMethods new IL: with " +
          "SetILFunctionBody when the module loads, and for Rejitted and RejitBroken with ReJIT once the program has run " +
          "them. It adds an AssemblyRef to System.Private.CoreLib, TypeRefs, MemberRefs, a local signature, a method and a " +
          "user string to the module's metadata for its bodies. Some bodies are valid and run: Replaced, Rejitted, ValidEH, " +
          "and those that use what it added: NewTokens, NewCatchType, whose only added token is the type its handler " +
          "catches, NewLocals and NewMethod. The JIT rejects the others with InvalidProgramException (stack underflow, " +
          "maximum stack too small, stack not empty at ret, a finally that overlaps its try or ends past the code, a branch " +
          "into an instruction, a branch out of a try whose handler catches an added type), BadImageFormatException (a local " +
          "signature token past its table) or the type loader's " +
          "TypeLoadException and MissingMethodException (references to a type and a method that do not exist). The JIT " +
          "accepts two type errors: WrongArgType passes an int32 as the this of String.get_Length and throws " +
          "NullReferenceException, and WrongReturnType, never called, returns an int32 as an object. The InstrumentedWaiter " +
          "thread waits inside ParkedWrongArgType, whose body passes an int32 as a string once the wait ends. The program " +
          "keeps every exception it caught in CallLog.Failures. The module's IL of every method is valid: only the IL the " +
          "runtime ran shows the causes.";

    public override string Problem => "invalid-il";

    public override DumpTrigger Trigger => _crash ? DumpTrigger.Crash : DumpTrigger.Live;

    public override bool NeedsProfiler => true;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => CorpusProfiler.Environment;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        var methods = facts["methods"]!.AsArray().Select(static m => m!.AsObject()).ToList();

        // A broken body that no call reached shows no failure, but the dump says where the runtime keeps it. Only .NET 11's
        // data contracts describe the metadata the profiler changed, so before that nothing shows a mistake in what one of
        // the body's tokens names.
        bool tokensRead = Version.Parse(facts["runtimeVersion"]!.GetValue<string>()).Major >= 11;
        IEnumerable<ExpectedFinding> uncalled = methods
            .Where(m => !m["valid"]!.GetValue<bool>() && m["outcome"]!.GetValue<string>() == "never-called"
                && (tokensRead || !m["brokenByToken"]!.GetValue<bool>()))
            .Select(m => new ExpectedFinding(Problem, [Subject.Method(m["name"]!.GetValue<string>())]));
        if (_crash)
        {
            Subject[] crash = [ThreadOf(facts["thread"]!), Subject.Type(facts["exceptionType"]!.GetValue<string>()), Subject.Method(facts["throwingMethod"]!.GetValue<string>())];
            return [new("unhandled-exception", crash), new(Problem, crash), .. uncalled];
        }

        // Each method whose body the JIT or the type loader rejected, or that the JIT accepted and that threw for its type
        // error, with what it threw, and the thread that waits inside a body that runs wrong once the wait ends.
        return
        [
            .. methods.Where(static m => !m["valid"]!.GetValue<bool>() && m["exception"] is not null).Select(m => new ExpectedFinding(Problem, [
                Subject.Method(m["name"]!.GetValue<string>()), Subject.Type(m["exception"]!["type"]!.GetValue<string>())])),
            new(Problem, [ThreadOf(facts["waiter"]!), Subject.Method(facts["waiter"]!["method"]!.GetValue<string>())]),
            .. uncalled,
        ];
    }

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        _crash ? [new("exception-in-flight", [ThreadOf(facts["thread"]!), Subject.Type(facts["exceptionType"]!.GetValue<string>())])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var calls = new Dictionary<string, Call>(StringComparer.Ordinal);
        CallLog.Failures = new Exception?[MethodOrder.Length];

        // The ReJIT methods run once with the module's IL; their new IL applies from the next call.
        Expect(calls, "Rejitted", static () => InstrumentedMethods.Rejitted(1), 3);
        Expect(calls, "RejitBroken", static () => InstrumentedMethods.RejitBroken(1), 4);
        InstrumentedMethods.TriggerRejit();
        Expect(calls, "Rejitted", static () => InstrumentedMethods.Rejitted(1), 201);
        return _crash ? ArrangeCrash(context, calls) : ArrangeLive(calls);
    }

    private static JsonObject ArrangeLive(Dictionary<string, Call> calls)
    {
        Expect(calls, "Replaced", static () => InstrumentedMethods.Replaced(1), 101);
        Reject<InvalidProgramException>(calls, "RejitBroken", static () => InstrumentedMethods.RejitBroken(1));
        Reject<InvalidProgramException>(calls, "StackUnderflow", static () => InstrumentedMethods.StackUnderflow(1));
        Reject<InvalidProgramException>(calls, "MaxStackTooSmall", static () => InstrumentedMethods.MaxStackTooSmall(1));
        Reject<InvalidProgramException>(calls, "StackNotEmptyAtRet", static () => InstrumentedMethods.StackNotEmptyAtRet(1));

        // The JIT accepts an int32 as a string's this; reading its length at address 1 + 8 throws.
        Throw<NullReferenceException>(calls, "WrongArgType", static () => InstrumentedMethods.WrongArgType(1));
        Expect(calls, "ValidEH", static () => InstrumentedMethods.ValidEH(1), 1);
        Reject<InvalidProgramException>(calls, "BadEHOverlap", static () => InstrumentedMethods.BadEHOverlap(1));
        Reject<InvalidProgramException>(calls, "BadEHBounds", static () => InstrumentedMethods.BadEHBounds(1));
        Reject<BadImageFormatException>(calls, "BadLocalSig", static () => InstrumentedMethods.BadLocalSig(1));
        Reject<InvalidProgramException>(calls, "BranchIntoInstruction", static () => InstrumentedMethods.BranchIntoInstruction(1));

        // The length of the profiler's string, 20, plus 1. The string is not written here: the module would then hold it,
        // and the profiler would get the module's token for it instead of a new one.
        Expect(calls, "NewTokens", static () => InstrumentedMethods.NewTokens(1), 21);
        Reject<TypeLoadException>(calls, "MissingType", static () => InstrumentedMethods.MissingType(1));
        Reject<MissingMethodException>(calls, "MissingMethod", static () => InstrumentedMethods.MissingMethod(1));

        // NewCatchType throws and catches before it returns: the runtime resolves the type its clause names.
        Expect(calls, "NewCatchType", static () => InstrumentedMethods.NewCatchType(1), 31);
        Expect(calls, "NewLocals", static () => InstrumentedMethods.NewLocals(1), 41);
        Expect(calls, "NewMethod", static () => InstrumentedMethods.NewMethod(1), 51);
        Reject<InvalidProgramException>(calls, "BranchOutOfTry", static () => InstrumentedMethods.BranchOutOfTry(1));

        var never = new ManualResetEventSlim();
        int waiterId = 0;
        Thread waiter = ScenarioContext.StartThread("InstrumentedWaiter", () =>
        {
            waiterId = Environment.CurrentManagedThreadId;
            InstrumentedMethods.ParkedWrongArgType(1, never);
        });
        ScenarioContext.WaitUntil(() => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0, "the InstrumentedWaiter thread waits");
        calls["ParkedWrongArgType"] = new Call("waiting", null, null, null);

        JsonObject facts = Facts(calls, crash: false);
        facts["waiter"] = new JsonObject
        {
            ["name"] = "InstrumentedWaiter",
            ["managedThreadId"] = waiterId,
            ["method"] = $"{Methods}.ParkedWrongArgType",
        };
        facts["failuresField"] = $"{typeof(CallLog).FullName}.{nameof(CallLog.Failures)}";
        return facts;
    }

    private static JsonObject ArrangeCrash(ScenarioContext context, Dictionary<string, Call> calls)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        ScenarioContext.StartThread("InstrumentedWorker", () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            started.Set();
            proceed.Wait();
            InstrumentedMethods.RejitBroken(1);
        });

        started.Wait();
        calls["RejitBroken"] = new Call("rejected", null, typeof(InvalidProgramException), calls["RejitBroken"].Value);
        JsonObject facts = Facts(calls, crash: true);
        facts["thread"] = new JsonObject { ["name"] = "InstrumentedWorker", ["managedThreadId"] = threadId };
        facts["exceptionType"] = typeof(InvalidProgramException).FullName;
        facts["throwingMethod"] = $"{Methods}.RejitBroken";
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }

    /// <summary>What a call of an instrumented method did: its outcome, the value it returned, or what it threw.</summary>
    private sealed record Call(string Outcome, int? Value, Type? Exception, int? ValueBeforeReJit, string? Message = null);

    private static void Expect(Dictionary<string, Call> calls, string method, Func<int> call, int value)
    {
        int returned = call();
        if (returned != value)
        {
            throw new InvalidOperationException($"{method} returned {returned}, not {value}: the profiler did not give it the expected body.");
        }

        // A ReJIT method keeps the value it returned with the module's IL.
        int? before = calls.TryGetValue(method, out Call? earlier) ? earlier.Value : null;
        calls[method] = new Call("returned", value, null, before);
    }

    // The JIT, or the type loader while the JIT resolves a token, refused the body: the method never ran.
    private static void Reject<T>(Dictionary<string, Call> calls, string method, Func<int> call)
        where T : Exception => Catch<T>(calls, method, call, "rejected");

    // The JIT compiled the body, and running it threw.
    private static void Throw<T>(Dictionary<string, Call> calls, string method, Func<int> call)
        where T : Exception => Catch<T>(calls, method, call, "threw");

    private static void Catch<T>(Dictionary<string, Call> calls, string method, Func<int> call, string outcome)
        where T : Exception
    {
        int index = Array.IndexOf(MethodOrder, method);
        try
        {
            int value = call();
            throw new InvalidOperationException($"{method} returned {value} instead of throwing {typeof(T).Name}: the profiler did not give it the expected body.");
        }
        catch (Exception ex) when (ex.GetType() == typeof(T))
        {
            CallLog.Failures[index] = ex;
            int? before = calls.TryGetValue(method, out Call? earlier) ? earlier.Value : null;
            calls[method] = new Call(outcome, null, typeof(T), before, ex.Message);
        }
    }

    /// <summary>The methods in the order of the profiler's report, which <see cref="CallLog.Failures"/> follows.</summary>
    private static string[] MethodOrder { get; } =
    [
        "Replaced", "Rejitted", "RejitBroken", "TriggerRejit", "StackUnderflow", "MaxStackTooSmall", "StackNotEmptyAtRet",
        "WrongReturnType", "WrongArgType", "ValidEH", "BadEHOverlap", "BadEHBounds", "BadLocalSig", "BranchIntoInstruction",
        "NewTokens", "MissingType", "MissingMethod", "NewCatchType", "NewLocals", "NewMethod", "BranchOutOfTry", "ParkedWrongArgType",
    ];

    // The bodies that are valid IL: the JIT accepts them and they do what they say.
    private static readonly HashSet<string> ValidBodies = ["Replaced", "Rejitted", "TriggerRejit", "ValidEH", "NewTokens", "NewCatchType", "NewLocals", "NewMethod"];

    // The broken bodies whose mistake is in what one of their tokens names, or in how the code uses it.
    private static readonly HashSet<string> BrokenByToken = ["WrongArgType", "BadLocalSig", "MissingType", "MissingMethod", "ParkedWrongArgType"];

    /// <summary>
    /// The labels' facts: what the profiler added to the metadata, what it did to each method and what each call did, and
    /// the size of the module's own tables, past which the profiler's tokens lie.
    /// </summary>
    private static JsonObject Facts(Dictionary<string, Call> calls, bool crash)
    {
        JsonObject report = CorpusProfiler.Report();
        if (report["rejitRequested"]?.GetValue<int>() != 0)
        {
            throw new InvalidOperationException($"The profiler's ReJIT request did not succeed: {report["rejitRequested"]}.");
        }

        using var image = new PEReader(File.OpenRead(typeof(InstrumentedMethods).Assembly.Location));
        MetadataReader metadata = image.GetMetadataReader();
        var tables = new JsonObject
        {
            ["AssemblyRef"] = metadata.GetTableRowCount(TableIndex.AssemblyRef),
            ["TypeRef"] = metadata.GetTableRowCount(TableIndex.TypeRef),
            ["MethodDef"] = metadata.GetTableRowCount(TableIndex.MethodDef),
            ["MemberRef"] = metadata.GetTableRowCount(TableIndex.MemberRef),
            ["StandAloneSig"] = metadata.GetTableRowCount(TableIndex.StandAloneSig),
            ["UserStringHeapBytes"] = metadata.GetHeapSize(HeapIndex.UserString),
        };

        var profilerReferences = report["references"]!.AsArray().Select(static r => r!.AsObject()).ToList();
        string NameOf(long token) => Qualified(profilerReferences.Single(r => r["token"]!.GetValue<long>() == token));
        string Qualified(JsonObject reference) => reference["table"]!.GetValue<string>() switch
        {
            "MemberRef" => $"{NameOf(reference["parent"]!.GetValue<long>())}.{reference["name"]!.GetValue<string>()}",
            "MethodDef" => $"{Methods}.{reference["name"]!.GetValue<string>()}",
            _ => reference["name"]!.GetValue<string>(),
        };

        var references = new JsonArray();
        foreach (JsonObject reference in profilerReferences)
        {
            string table = reference["table"]!.GetValue<string>();
            long token = reference["token"]!.GetValue<long>();
            string name = Qualified(reference);

            // Every token is new: past the end of the module's own table, or of its user string heap.
            long index = token & 0xFFFFFF;
            bool isNew = table == "UserString" ? index >= tables["UserStringHeapBytes"]!.GetValue<int>() : index > tables[table]!.GetValue<int>();
            if (!isNew)
            {
                throw new InvalidOperationException($"The profiler's {table} {name} has token 0x{token:x8}, which the module already had.");
            }

            var entry = new JsonObject { ["table"] = table, ["token"] = token, [table == "UserString" ? "value" : "name"] = name };
            if (table == "TypeRef")
            {
                entry["scope"] = NameOf(reference["parent"]!.GetValue<long>());
            }
            else if (table is "MemberRef" or "MethodDef" or "StandAloneSig")
            {
                entry["signature"] = reference["signature"]!.GetValue<string>();
            }

            if (table is not ("UserString" or "StandAloneSig"))
            {
                entry["resolves"] = !Unresolvable.Contains(name);
            }

            references.Add(entry);
        }

        var methods = new JsonArray();
        foreach (JsonObject method in report["methods"]!.AsArray().Select(static m => m!.AsObject()))
        {
            string name = method["name"]!.GetValue<string>();
            string replacement = method["replacement"]!.GetValue<string>();
            // The runtime asks for a ReJIT body when the method is next called: in the crash, RejitBroken gets its body
            // on the thread that crashes.
            bool pending = replacement == "rejit" && method["replaced"] is null && calls.GetValueOrDefault(name)?.Outcome == "rejected" && crash;
            if (replacement != "none" && method["replaced"]?.GetValue<int>() != 0 && !pending)
            {
                throw new InvalidOperationException($"The profiler did not replace the IL of {name}: {method["replaced"]}.");
            }

            Call call = calls.GetValueOrDefault(name) ?? new Call(name == "TriggerRejit" ? "returned" : "never-called", null, null, null);
            int index = Array.IndexOf(MethodOrder, name);
            methods.Add(new JsonObject
            {
                ["name"] = $"{Methods}.{name}",
                ["token"] = method["token"]!.GetValue<long>(),
                ["replacement"] = replacement,
                ["il"] = replacement == "none" ? null : method["il"]!.GetValue<string>(),

                // Where the runtime keeps the body set at load: the profiler's allocation. A ReJIT body is copied by the
                // runtime, and the profiler does not learn where.
                ["ilAddress"] = replacement == "set-il-function-body" ? method["ilAddress"]!.GetValue<ulong>() : null,
                ["rejitId"] = method["rejitId"]!.GetValue<ulong>() is > 0 and var rejitId ? rejitId : null,
                ["valid"] = ValidBodies.Contains(name),
                ["brokenByToken"] = BrokenByToken.Contains(name),
                ["outcome"] = call.Outcome,
                ["value"] = call.Value,
                ["valueBeforeReJit"] = call.ValueBeforeReJit,
                ["exception"] = call.Exception is null ? null : new JsonObject
                {
                    ["type"] = call.Exception.FullName,
                    ["message"] = call.Message,
                    ["failureIndex"] = CallLog.Failures[index] is null ? null : index,
                },
            });
        }

        return new JsonObject
        {
            ["type"] = Methods,
            ["runtimeVersion"] = Environment.Version.ToString(),
            ["module"] = Path.GetFileName(typeof(InstrumentedMethods).Assembly.Location),
            ["profiler"] = new JsonObject { ["file"] = CorpusProfiler.FileName, ["classId"] = CorpusProfiler.ClassId },
            ["imageTables"] = tables,
            ["references"] = references,
            ["methods"] = methods,
        };
    }

    private static Subject ThreadOf(JsonNode thread) => Subject.Thread(thread["managedThreadId"]!.GetValue<int>());
}
