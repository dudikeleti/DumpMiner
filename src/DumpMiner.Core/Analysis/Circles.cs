// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the circles of a graph: the largest sets of nodes in which each leads to each other (Tarjan's strongly connected
/// components), without recursion, since a path can be a million nodes long.
/// </summary>
internal static class Circles
{
    private const int CancellationInterval = 4096;

    // The number of a node whose circle, if it is in one, is known.
    private const int Done = int.MaxValue;

    /// <summary>
    /// The circles that <paramref name="nodes"/> are in or lead to, a node that leads to itself among them; a circle that
    /// leads to another comes before it.
    /// </summary>
    /// <param name="nodes">Where to start.</param>
    /// <param name="next">The nodes that a node leads to; asked once for each node.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static List<List<ulong>> Find(IEnumerable<ulong> nodes, Func<ulong, IReadOnlyList<ulong>> next, CancellationToken cancellationToken)
    {
        List<List<ulong>> circles = [];
        Dictionary<ulong, int> numbers = [];
        Stack<ulong> open = [];
        Stack<Step> path = [];
        int number = 0;
        long steps = 0;
        foreach (ulong start in nodes)
        {
            Enter(start);
            while (path.TryPeek(out Step? step))
            {
                if (++steps % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (step.Taken < step.Next.Count)
                {
                    ulong to = step.Next[step.Taken++];
                    step.LeadsToItself |= to == step.Node;
                    if (!Enter(to) && numbers[to] is not Done and var seen)
                    {
                        step.Lowest = Math.Min(step.Lowest, seen);
                    }

                    continue;
                }

                path.Pop();
                if (path.TryPeek(out Step? before))
                {
                    before.Lowest = Math.Min(before.Lowest, step.Lowest);
                }

                if (step.Lowest == numbers[step.Node])
                {
                    Close(step);
                }
            }
        }

        circles.Reverse();
        return circles;

        bool Enter(ulong node)
        {
            if (!numbers.TryAdd(node, number))
            {
                return false;
            }

            // A node that leads nowhere is in no circle.
            if (next(node) is { Count: > 0 } to)
            {
                open.Push(node);
                path.Push(new Step(node, to, number));
            }
            else
            {
                numbers[node] = Done;
            }

            number++;
            return true;
        }

        void Close(Step first)
        {
            List<ulong>? circle = open.Peek() == first.Node && !first.LeadsToItself ? null : [];
            ulong node;
            do
            {
                node = open.Pop();
                numbers[node] = Done;
                circle?.Add(node);
            }
            while (node != first.Node);

            if (circle is not null)
            {
                circle.Reverse();
                circles.Add(circle);
            }
        }
    }

    // A node on the path being followed, how many of the nodes it leads to were taken, and the lowest number they reach.
    private sealed class Step(ulong node, IReadOnlyList<ulong> next, int number)
    {
        public ulong Node { get; } = node;

        public IReadOnlyList<ulong> Next { get; } = next;

        public int Taken { get; set; }

        public int Lowest { get; set; } = number;

        public bool LeadsToItself { get; set; }
    }
}
