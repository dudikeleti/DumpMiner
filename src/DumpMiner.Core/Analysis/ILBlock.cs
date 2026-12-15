// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>A protected block, filter or handler of a method's IL, as IL assembly (ildasm) opens and closes it.</summary>
/// <param name="Kind">What the block is.</param>
/// <param name="Start">The offset of its first instruction.</param>
/// <param name="End">The offset just past its last instruction.</param>
/// <param name="Open">The line that opens it, as <c>.try {</c> or <c>catch [System.Runtime]System.Exception {</c>.</param>
/// <param name="Close">The line that closes it, as <c>}  // end .try</c>.</param>
internal sealed record ILBlock(ILBlockKind Kind, int Start, int End, string Open, string Close)
{
    /// <summary>
    /// The blocks of a method's clauses by where they start, the outer first where two start at one offset; a protected
    /// block that several clauses share, as one try with two catches, is listed once.
    /// </summary>
    public static ILBlock[] Of(IReadOnlyList<ExceptionClause> clauses)
    {
        List<ILBlock> blocks = [];
        foreach (ExceptionClause clause in clauses)
        {
            int tryEnd = clause.TryOffset + clause.TryLength;
            if (!blocks.Any(b => b.Kind == ILBlockKind.Try && b.Start == clause.TryOffset && b.End == tryEnd))
            {
                blocks.Add(new ILBlock(ILBlockKind.Try, clause.TryOffset, tryEnd, ".try {", "}  // end .try"));
            }

            if (clause is { Kind: ExceptionClauseKind.Filter, FilterOffset: { } filter })
            {
                blocks.Add(new ILBlock(ILBlockKind.Filter, filter, clause.HandlerOffset, "filter {", "}  // end filter"));
            }

            string open = clause.Kind switch
            {
                ExceptionClauseKind.Catch => $"catch {clause.CatchType} {{",
                ExceptionClauseKind.Finally => "finally {",
                ExceptionClauseKind.Fault => "fault {",
                _ => "{  // handler",
            };
            blocks.Add(new ILBlock(ILBlockKind.Handler, clause.HandlerOffset, clause.HandlerOffset + clause.HandlerLength, open, "}  // end handler"));
        }

        return [.. blocks.OrderBy(static b => b.Start).ThenByDescending(static b => b.End - b.Start)];
    }
}

/// <summary>Kinds of <see cref="ILBlock"/>.</summary>
internal enum ILBlockKind
{
    /// <summary>A protected block.</summary>
    Try,

    /// <summary>A filter, which decides whether its handler runs.</summary>
    Filter,

    /// <summary>A handler: catch, finally, fault, or a filter's.</summary>
    Handler,
}
