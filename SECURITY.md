# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 2.2, the latest release, and `master` | Yes |
| 2.0 and 2.1 | No |
| 1.x (`legacy/wpf`) | No |

## Reporting a vulnerability

Please do not report security vulnerabilities through public issues, pull requests
or discussions.

Report them privately through GitHub:
[Report a vulnerability](https://github.com/dudikeleti/DumpMiner/security/advisories/new).

Include a description of the problem, its impact, and the steps or a small program
that reproduces it. **Do not include memory dumps** or data taken from them. If a
dump is the only way to reproduce the problem, say so in the report and we will
agree on a safe way to proceed.

You can expect an acknowledgement within 7 days and an assessment, with a plan for
a fix, after that. Please give us a reasonable time to release a fix before you
disclose the problem publicly.

## Why dumps matter here

DumpMiner reads memory dumps, which are both sensitive and untrusted:

- **Sensitive:** a dump can contain credentials, keys, tokens and personal data.
  DumpMiner is local-first and never uploads dumps. Anything that could leak dump
  content (to a network service, a log, a report or an AI model without the user's
  consent) is a security issue.
- **Untrusted:** a dump can be crafted. Crashes, hangs or memory exhaustion caused
  by a malformed dump, and anything that could lead to code execution while
  analysing a dump, are security issues too.
