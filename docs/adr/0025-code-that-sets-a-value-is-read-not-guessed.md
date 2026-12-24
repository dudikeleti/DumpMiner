# 0025. The code that sets and uses a value is read from the IL, and only what every reading allows is said

- Status: Accepted
- Date: 2026-12-23

## Context

What was null at a crash leads to two questions: which code left it null, and which
other code will fail the same way. The IL that ran answers both, and the dump holds it,
or the program's folder does. A search for the field's name in the source gives neither: it finds
readers that check, misses setters behind a property, an object initializer or a
constructor's parameter, and reads a version that may not be the one that ran.

A list of places is only useful when it can be trusted. One place that turns out to
have a check makes the reader check all the others.

## Decision

- **Every way through a method is followed.** The IL is run symbolically from the
  method's start to each use. What the ways learn of a value, by a comparison, by a use
  that would have failed or by a call that checks, stays with them, and ways that know
  the same are joined.
- **What the code leaves open is not reported.** A value that a delegate may have
  checked, that another thread may have set or that went through code that is not there is
  no use without a check. So the list can miss a place, and does not name a wrong one.
- **The claim is about one method.** "Without a check in the same method" can be read off
  the source. Whether a caller made sure of the value is another question, and the text
  says that it was not asked.
- **It says what the code does and never what happened.** Which of the places ran is not
  in the dump. The finding is information: it does not change the verdict.
- **What was not searched is part of the answer**: modules without code, and methods with
  too many ways through them, by name.
- **The living program is the judge.** Each program of the corpus runs every one of its
  methods without the value, and the labels are what then failed. Another disassembler has
  to see the same stores to every field, and the uses that the compiler's own analysis of
  nullable references warns of were compared with those found in DumpMiner's own code.

## Consequences

- The same search answers for any field, property or method, so it is a command and a tool
  of its own, and the rule is one of its callers.
- It works on a dump without a heap, because it needs only the code.
- A member that thousands of methods read takes seconds.
- The flow of a value from one method to another, such as a null that a caller passes to
  `Assign`, is left out. The method that stores the parameter is listed. A constructor is
  followed from the method that makes the object, so a null passed to one is found.
