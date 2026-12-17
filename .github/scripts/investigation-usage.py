"""Writes a GitHub notice with the tokens a condition's investigations used (dumpminer eval-investigate --json).

usage: investigation-usage.py <title> <report.json>

The sums of the input and output tokens the provider reported over the cases, with how many cases reported them,
so that what a run of a paid model cost can be worked out from the price list.
"""

import json
import sys


def main(title, path):
    with open(path, encoding="utf-8") as file:
        report = json.load(file)
    cases = report.get("cases", [])
    used = [c["usage"] for c in cases if c.get("usage")]
    inputs = sum(u.get("inputTokens") or 0 for u in used)
    outputs = sum(u.get("outputTokens") or 0 for u in used)
    print(f"::notice title=usage {title}::{len(used)} of {len(cases)} cases reported tokens: "
          f"{inputs:,} input, {outputs:,} output")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
