# 0024. Other objects are counted, and chance is ruled out before one thing is said to go with another

- Status: Accepted
- Date: 2026-12-23

## Context

What was null at a crash is one value in one object. Whether the same field is
null in every other object of the type, in some or in none decides what to look
for next, and the dump holds the answer. It also holds what the objects without
the value have in common, such as that all of them were imported.

The second question is easy to answer wrongly. A type can have forty fields, each
with many values. Among so many, something nearly always sets three objects apart
from four hundred by chance alone, and a sentence that names it reads like an
explanation.

## Decision

- **Counts are of all the objects, never estimates.** The rule reads the field in
  every live object of the type. Only the search for something in common uses a
  selection when there are many objects, and what it finds is then counted over
  all of them.
- **Something in common is reported only when chance hardly gives it.** At least
  90% of the objects without the value have it and at most 10% of the others, and a
  test with the number of fields and values that were looked at taken into account
  gives it in fewer than one comparison of 200. A single object is compared with how
  unusual the others are, since every object is unusual in something.
- **The threshold is measured on objects that have nothing in common.** Which
  objects count as those without a value is drawn at random, thousands of times, and
  how often the rule still names something has a ceiling in the tests.
- **It says "is the same in", not "because".** The finding is information. It does
  not change the verdict or a finding's confidence, and it names no cause: the same
  objects can lack a value and share another for a reason that is in neither.
- **When it cannot tell which objects to compare, it says nothing.** Optimized code
  often leaves no trace of the object that was used, and a field of a generic type is
  in all of its instantiations.

## Consequences

- The rule goes over the heap once for each dump in which a field was null, and
  not at all for one in which none was.
- With few objects chance is hard to rule out, so a small program gets the counts
  and often nothing in common. That is meant.
- A heap query comes with the evidence, so that a reader can list the objects and
  check both the count and what they share.
