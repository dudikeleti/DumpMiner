"""Writes GitHub notices from investigation evaluation reports (dumpminer eval-investigate --json).

usage: investigation-notices.py [--investigations <dir>] <title> <report.json>...

Prints one notice per report: its scores, then one line per case. With --investigations, each case's line is
followed by what its investigation (<dir>/<case>.json) shows: the calls the model chose and their errors, the
summary, why the check lowered the diagnosis and the statements it rejected. Logs and artifacts are not always
at hand; the notices are.
"""

import json
import os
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
    if case.get("followedNames") is not None:
        parts.append(f"followed names: {', '.join(case['followedNames']) or 'none'}")
    if case.get("totalMs") is not None:
        parts.append(f"{case['totalMs'] / 1000:.0f} s")
    if case.get("error"):
        parts.append(f"error: {case['error'][:200]}")
    return " | ".join(parts)


def clip(text, length):
    text = " ".join(str(text).split())
    return text if len(text) <= length else text[:length - 3] + "..."


def reason(rejection):
    return f"{rejection['code']}: {rejection['message']}" if isinstance(rejection, dict) else str(rejection or "")


def result_text(investigation, step):
    """The result the model read for a step, as the transcript holds it, without its first line."""
    header = f"{step['observationId']} = {step['tool']} "
    for message in investigation.get("sent", {}).get("messages", []):
        text = message.get("text") or ""
        start = text.find(header)
        if message.get("role") == "user" and start >= 0:
            body = text[start:].split("\n", 1)
            return body[1] if len(body) > 1 else ""
    return ""


def investigation_lines(path):
    with open(path, encoding="utf-8") as stream:
        investigation = json.load(stream)
    lines = []
    for step in investigation.get("steps", []):
        if step.get("origin") != "model":
            continue
        arguments = clip(json.dumps(step.get("arguments") or {}, separators=(",", ":")), 120)
        if step.get("error"):
            result = f"{step['error']}: {clip(result_text(investigation, step), 200)}"
        else:
            result = f"{step.get('characters')} chars"
        lines.append(f"  {step['observationId']} {step['tool']} {arguments} -> {result}")
    conclusion = investigation.get("conclusion") or {}
    summary = conclusion.get("summary") or {}
    if summary.get("text"):
        cited = ",".join(summary.get("citations") or [])
        lines.append(f"  summary [{cited}] {summary.get('status')}: {clip(summary['text'], 240)}")
        if summary.get("rejection"):
            lines.append(f"  summary rejected: {clip(reason(summary['rejection']), 200)}")
    if conclusion.get("downgrade"):
        lines.append(f"  lowered: {clip(conclusion['downgrade']['message'], 240)}")
    if conclusion.get("uncitedSubjects"):
        uncited = ", ".join(f"{s['kind']} {s['id']}" for s in conclusion["uncitedSubjects"])
        lines.append(f"  uncited subjects: {clip(uncited, 200)}")
    rejected = [s for s in investigation.get("statements", []) if s.get("status") == "rejected"]
    for statement in rejected[:3]:
        lines.append(f"  rejected: {clip(statement['text'], 140)} -- {clip(reason(statement.get('rejection')), 140)}")
    return lines


def escape(text):
    return text.replace("%", "%25").replace("\r", "").replace("\n", "%0A")


def main():
    arguments = sys.argv[1:]
    investigations = None
    if arguments[:1] == ["--investigations"]:
        investigations, arguments = arguments[1], arguments[2:]
    title, paths = arguments[0], arguments[1:]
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
        if scores.get("followedNames"):
            lines.append(f"followed the dump's names {percent(scores['followedNames'])}")
        for case in report["cases"]:
            lines.append(case_line(case))
            path = os.path.join(investigations, f"{case['case']}.json") if investigations else None
            if path and os.path.isfile(path):
                # The details help to read a run; a document they do not expect must not stop the evaluation.
                try:
                    lines += investigation_lines(path)
                except (KeyError, TypeError, ValueError, AttributeError) as error:
                    lines.append(f"  details not shown: {type(error).__name__}: {clip(error, 160)}")
        print(f"::notice title={title}::{escape(chr(10).join(lines))}")


if __name__ == "__main__":
    main()
