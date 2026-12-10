"""Writes GitHub notices from investigation evaluation reports (dumpminer eval-investigate --json).

usage: investigation-notices.py <title> <report.json>...

Prints one notice per report: its scores, then one line per case.
"""

import json
import sys


def percent(ratio):
    if not ratio["denominator"]:
        return "n/a"
    return (f"{ratio['value'] * 100:.0f}% ({ratio['numerator']}/{ratio['denominator']}; "
            f"{ratio['low'] * 100:.0f}-{ratio['high'] * 100:.0f}%)")


def case_line(case):
    parts = [case["case"], case["outcome"]]
    if case.get("concluded"):
        parts.append(case["concluded"])
    subjects = ", ".join(s["id"] for s in case.get("subjects", []))
    if subjects:
        parts.append(f"[{subjects}]")
    if case.get("downgrade"):
        parts.append(f"lowered: {case['downgrade']}")
    parts.append(f"calls: {' '.join(case['calls']) or '-'}")
    parts.append(f"rejected: {case['statementsRejected']}")
    if case.get("totalMs") is not None:
        parts.append(f"{case['totalMs'] / 1000:.0f} s")
    if case.get("error"):
        parts.append(f"error: {case['error'][:200]}")
    return " | ".join(parts)


def escape(text):
    return text.replace("%", "%25").replace("\r", "").replace("\n", "%0A")


def main():
    title, paths = sys.argv[1], sys.argv[2:]
    for path in paths:
        with open(path, encoding="utf-8") as stream:
            report = json.load(stream)
        scores = report["scores"]
        condition = report["condition"]
        lines = [
            f"{report['model']['name']}, {'rules held out' if condition['rulesHeldOut'] else 'all rules'}, "
            f"at most {condition['maxToolCalls']} calls, {report['corpus']['cases']} cases, {report['corpus']['failed']} failed",
            f"diagnosed {percent(scores['diagnosed'])}",
            f"right problem {percent(scores['rightProblem'])}",
            f"top three {percent(scores['topThree'])}",
            f"wrong diagnosis {percent(scores['wrongDiagnosis'])}",
            f"overclaim {percent(scores['overclaim'])}",
            f"inconclusive {percent(scores['inconclusive'])}",
            f"lowered {percent(scores['lowered'])}",
            f"statements rejected {percent(scores['statementsRejected'])}",
        ]
        lines += [case_line(c) for c in report["cases"]]
        print(f"::notice title={title}::{escape(chr(10).join(lines))}")


if __name__ == "__main__":
    main()
