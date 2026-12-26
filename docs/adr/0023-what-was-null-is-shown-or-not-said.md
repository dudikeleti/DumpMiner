# 0023. What was null is shown by the dump, or not said

- Status: Accepted
- Date: 2026-12-23

## Context

A `NullReferenceException` says that some reference on the statement was null,
and not which one. Most .NET crashes are of this kind, and a reader who has only
the dump guesses from the source line. A tool that guesses for them is worse than
one that is silent: a wrong name sends the reader to code that works, and looks as
certain as a right one.

A dump holds two accounts of the failure. The IL says which expressions the
statement needed, and in optimized code hardly anything about where their values
were. The registers and the native code say which value the failing instruction
used, and nothing about what the source called it. Each account alone fits more
than one expression in ordinary code.

## Decision

- **A value is named only when the accounts agree.** The statement's expressions
  come from the IL and are evaluated on the dump's values; the failing
  instruction's value is traced back through the native code; and an expression
  is named only if it can be what the instruction used, no value in the dump
  contradicts it, and no other expression fits as well. Otherwise the analysis
  names nothing.
- **Wrong is measured apart from silent, and only silence is allowed.** The corpus
  labels what was null in each crash, and `eval` counts right, wrong and silent
  names. The share of right names has a floor in CI. One wrong name fails CI.
- **It says how it knows.** Each result lists what shows it, such as that the dump
  still shows the expression null, so that a reader can weigh it.
- **It is evidence, not a cause.** The sentence says that `order.Customer` was null,
  and where the null came from as far as the dump tells. It does not say who should
  have set it, and it does not raise a finding's confidence.
- **The labels do not come from the analysis.** A test gives the labelled place a
  value and the program must then finish; it gives the other places one and the
  program must still fail. Some programs are held out: what the analysis says of
  them is counted, and never read, while it is built.

## Consequences

- More is silent in optimized code than in a debug build, and more in dumps
  without a heap. A new source of evidence may raise the share of right names, but
  only while no wrong one appears.
- The native code is decoded for x64 only. On other architectures the IL and the
  dump's values must be enough by themselves, so more stays unnamed there.
- A dump can lack most of the code: the heap dumps that .NET 8 and .NET 10 write on
  Windows hold only a few bytes of compiled code to each side of where a thread
  stopped. There the part that is held must be enough.
- Those of .NET 8 also lack which IL the compiled code is of when a method ran often
  enough to be compiled again. The value is then named only when the whole method
  leaves one possible, so more is silent there. A full dump has it.
- A rule's message templates come in more forms, which end with the expression
  and whether it was null or zero. The rule catalog lists them all.
- A held-out program whose result someone has read is no longer held out. A change
  that is made because of one needs new programs to be measured again.
