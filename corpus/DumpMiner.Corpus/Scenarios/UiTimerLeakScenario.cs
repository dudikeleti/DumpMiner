// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#if !NETFRAMEWORK
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Desktop;

namespace DumpMiner.Corpus.Scenarios
{
    /// <summary>Parts of closed screens that only the running timers of their user interface keep alive.</summary>
    internal sealed class UiTimerLeakScenario : Scenario
    {
        private const int Closed = 140;
        private const int Open = 110;

        public override string Name => "ui-timer-leak";

        public override string Title => "Parts of closed screens stay alive because their DispatcherTimer or Windows Forms timer runs";

        public override string Description =>
            $"A WPF thread opened {Closed + Open} AlarmClocks, each with a DispatcherTimer that runs until something stops it, and closed " +
            $"{Closed} without stopping it: the dispatcher's list of timers holds them. A Windows Forms thread did the same with " +
            $"QueueSigns, whose System.Windows.Forms.Timer holds itself with a handle while it runs. The {Open} of each that are " +
            "still open are in the list of their screen.";

        public override string Problem => "timer-leak";

        public override bool NeedsDesktop => true;

        public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => TimerLeakScenario.Leaks(facts);

        public override JsonObject Arrange(ScenarioContext context)
        {
#if WINDOWS
            UiThread.Run(UiFramework.Wpf, static () => Show(ControlRoom.Clocks, static name => new AlarmClock(name)));
            UiThread.Run(UiFramework.WindowsForms, static () => Show(ControlRoom.Signs, static name => new QueueSign(name)));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return new JsonObject
            {
                ["clockType"] = typeof(AlarmClock).FullName,
                ["clockCallback"] = TimerLeakScenario.MethodName(typeof(AlarmClock), "AlarmClock.OnTick"),
                ["clocks"] = Closed,
                ["signType"] = typeof(QueueSign).FullName,
                ["signCallback"] = TimerLeakScenario.MethodName(typeof(QueueSign), "QueueSign.OnNext"),
                ["signs"] = Closed,
                ["openOfEach"] = Open,
            };
#else
            throw new PlatformNotSupportedException("The user interfaces need a build for Windows.");
#endif
        }

#if WINDOWS
        private static void Show<T>(List<T> open, Func<string, T> create)
        {
            for (int i = 0; i < Closed + Open; i++)
            {
                T part = create($"screen-{i}");
                if (i < Open)
                {
                    open.Add(part);
                }
            }
        }
#endif
    }
}

#if WINDOWS
namespace DumpMiner.Corpus.Scenarios.Desktop
{
    /// <summary>What is on screen now.</summary>
    internal static class ControlRoom
    {
        public static readonly List<AlarmClock> Clocks = [];

        public static readonly List<QueueSign> Signs = [];
    }

    /// <summary>Shows on a WPF screen for how long an alarm has been on.</summary>
    internal sealed class AlarmClock
    {
        private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMinutes(10) };

        public AlarmClock(string alarm)
        {
            Alarm = alarm;
            _tick.Tick += OnTick;
            _tick.Start();
        }

        public string Alarm { get; }

        public int Ticks { get; private set; }

        private void OnTick(object? sender, EventArgs e) => Ticks++;
    }

    /// <summary>Shows on a Windows Forms screen whose turn it is.</summary>
    internal sealed class QueueSign
    {
        private readonly System.Windows.Forms.Timer _next = new() { Interval = 600_000 };

        public QueueSign(string desk)
        {
            Desk = desk;
            _next.Tick += OnNext;
            _next.Start();
        }

        public string Desk { get; }

        public int Number { get; private set; }

        private void OnNext(object? sender, EventArgs e) => Number++;
    }
}
#endif
#endif
