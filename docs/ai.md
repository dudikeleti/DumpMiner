# Explanations by a language model

`dumpminer explain` asks a language model to explain an analysis in plain
words: what happened, why it matters and what to check next. The rules still
decide. The model only explains their report, and DumpMiner checks every
statement it makes against the report's evidence before showing it.

AI is optional. Every other command works without it. Explanations are
checked against the report they explain; letting a model investigate on its
own, with [`investigate`](investigate.md) or Ask AI in the desktop app, is
experimental, with [measured results](investigate.md#measured-results).

```shell
dumpminer explain crash.dmp                       # a model on this machine, through Ollama
dumpminer explain report.json -q "Why did it crash?"
dumpminer explain crash.dmp --finding F2          # only one finding
dumpminer explain crash.dmp --dry-run             # show what would be sent, send nothing
dumpminer explain crash.dmp --json                # for programs
```

The input is a dump, or a report written by `dumpminer analyze --json` with the
same version. A saved report is not analysed again.

To let a model go further than the report, calling DumpMiner's tools to test its
own hypotheses, use [`dumpminer investigate`](investigate.md).

## Choosing a model

By default `explain` uses [Ollama](https://ollama.com) on this machine, so
nothing leaves it, unless `OLLAMA_HOST` or `DUMPMINER_AI_ENDPOINT` points to
another machine. Download the default model once with `ollama pull qwen3.5:9b`,
or name another one with `--model`. [Measured results](investigate.md#measured-results)
compares the models measured on the labelled corpus. Before it asks, `explain`
names the model and the endpoint on standard error.

Any service with an OpenAI-compatible chat API works with `--provider openai`.
The API key is read from an environment variable, never from the command line.
`OPENAI_API_KEY` is only sent to api.openai.com; any other service needs
`--api-key-env`, so an OpenAI key never reaches another service:

```shell
export OPENAI_API_KEY=...
dumpminer explain crash.dmp --provider openai --model <model>

export OPENROUTER_API_KEY=...
dumpminer explain crash.dmp --provider openai --endpoint https://openrouter.ai/api/v1 \
  --api-key-env OPENROUTER_API_KEY --model <model>

# LM Studio, vLLM or llama.cpp on this machine: no key needed
dumpminer explain crash.dmp --provider openai --endpoint http://127.0.0.1:1234/v1 --model <model>
```

| Option | Environment variable | Default |
|---|---|---|
| `--provider ollama\|openai` | `DUMPMINER_AI_PROVIDER` | `ollama` |
| `--model <name>` | `DUMPMINER_AI_MODEL` | `qwen3.5:9b` for Ollama; required for `openai` |
| `--endpoint <url>` | `DUMPMINER_AI_ENDPOINT` | `OLLAMA_HOST`, else `http://127.0.0.1:11434` for Ollama; `https://api.openai.com/v1` for `openai` |
| `--api-key-env <variable>` | | `OPENAI_API_KEY` for api.openai.com; required for other services, except on this machine, where no key is sent unless one is named |
| `--model-timeout <minutes>` | `DUMPMINER_AI_TIMEOUT` | 10 minutes for each answer, 1 to 240 |

An option wins over its environment variable. DumpMiner refuses an `http://`
endpoint that is not on this machine: the request carries data from the dump.

With Ollama, DumpMiner uses Ollama's own API rather than its OpenAI-compatible
one. Ollama gives a model a context of 4,096 tokens unless asked for more, and
cuts a longer prompt without an error; only its own API can ask for more.
DumpMiner sizes the context from the prompt (at least 8,192 tokens), sets the
temperature and seed to 0 so the same report gives the same answer, turns
thinking off, and allows an answer of up to 4,096 tokens. A request times out
after 10 minutes unless `--model-timeout` allows more: a model of 9 billion
parameters on four CPU cores, with no GPU, writes about five tokens a second
and can need longer for a long prompt and a full answer.

## What is sent

A model gets two messages: fixed instructions, and the question with a summary
of the report in JSON. A test lists every property the summary can contain, so a
new field in the report is not sent until someone decides it may be. It
contains:

- the dump's operating system and architecture, and for each .NET runtime its
  version, thread count, managed heap size, GC mode and, when it could not be
  opened, the error;
- the status and the verdict;
- the findings, their links, and the outcome, message and reason code of every
  rule, including the problems it ruled out;
- the evidence those findings and rules cite: thread groups, exceptions (with
  the expression that was null or zero and where its value came from), lock
  tables, object paths, counters, GC state, crash details (the crashing
  thread, signal and exception code), fatal errors (what ended the process,
  the methods of a stack overflow's recursion and whether they were read from
  return addresses on the stack, and the method that called
  `Environment.FailFast` or native code, by name), activities (the trace and
  span IDs, operation name and start time of the work a thread was doing) and
  checks of a method's IL (the method by name, whose IL it runs, each problem's
  offset, effect, code, message and exception, how many places are only
  unverifiable, and what the check did not cover). A stack keeps its 12
  innermost frames.

Most reports take 10,000 to 30,000 characters. Of one that takes more than
36,000, such as that of a process in which hundreds of threads handle an
exception, the most important findings that fit are sent: causes first, then the
surest and the most severe, each with the first five pieces of evidence of a
kind. The model is told how many more there are, and `sent` says it as
`omittedFindings` and `omittedEvidence`. `--finding` explains others.

It never contains the dump, any memory that the report does not already
describe, or the paths of the dump, its modules and the DAC. Unless you ask for
them, it also leaves out:

- exception messages, including those in the message of a rule that failed,
  and the message given to `Environment.FailFast`, which a finding and the
  verdict can quote (`--include-exception-messages`). A message is text from
  the process's memory and can hold personal data or secrets.
- file paths in the text that is sent (`--include-paths`): anything that looks
  like an absolute path becomes `<path>`, and so does your home directory. A
  path can hold user and machine names. Send paths when one is the point, such
  as the missing file of a `FileNotFoundException`; that message also needs
  `--include-exception-messages`.

The string literals of an expression that was null are never sent:
`rates["EUR"]` goes as `rates["<withheld>"]`.

Type, method, field, variable and module names, thread IDs and object addresses
are sent: the explanation is about them. So are the hosts and ports that a finding names, such
as the origin and proxy of DM0106 (a proxy without its user and password), and
the trace IDs and operation names of activities. If your code's names or your
network's host names are confidential, use a model on your own machine.

`--dry-run` prints exactly what would be sent, and needs no API key. The JSON
output of every run records it under `sent`, with the number of exception
messages withheld, and of stack frames, findings and evidence left out.

## How statements are checked

The model must answer with a list of statements. Each one is a `fact` (what the
evidence shows), an `inference` (a conclusion drawn from it) or a `suggestion`
(what to check or change next), and cites the IDs it rests on: findings (`F1`),
evidence (`E1`) or rules (`DM0001`).

DumpMiner rejects a statement when:

| `rejection.code` | The statement |
|---|---|
| `no-citation` | cites nothing. |
| `unknown-citation` | cites or names an ID the model was not given. |
| `ungrounded-address` | names an object address that is not in what it cites. |
| `ungrounded-thread` | names a thread that is not in what it cites. |
| `ungrounded-link` | contains a web or file link that is not in what it cites. |
| `ungrounded-name` | names a type, method or module (a dotted name such as `Shop.Orders.Apply`) that is not in what it cites. Not checked for suggestions, which may name code to change. |
| `ungrounded-number` | states a count, size or percentage that is in nothing the model was given, such as a sum. Not checked for suggestions, which may name a limit to set. |

A finding's citations include its evidence, and a rule's include its findings
and their evidence. Rejected statements are kept and shown as rejected, with
the reason, so a reader sees what the model got wrong instead of a silently
shortened answer.

Numbers are read as written: "128,000 objects", "about 25 MiB", "over 1,000
frames", "42%". A number holds when one in what the model was given is within
the precision it is written with (`25 MiB` is 24 to 26 MiB, read as MiB or as
MB, and `128,000` is 127,000 to 129,000), within a tenth when it is approximate
("about", "~"), or past its bound ("over", "up to"). The numbers it can hold are
the values, the numbers in texts, a fraction as a percentage and how many items
a list holds. Unlike names, a number may come from an item the statement does
not cite: small models often copy a number right and cite the wrong item for
it, and rejecting those hid correct answers. A percentage may also be the share
of a number in a total that the statement cites, such as the live heap or
private memory. Any other number the model computes, such as a sum, is
rejected: with enough numbers to choose from, almost any sum would match. A
number below 10 without a unit is not checked, because prose is full of them
("2 locks"), and neither is a number inside a name, an ID, a version, a date or
an address.

The check proves where the names, threads, addresses and numbers in a statement
come from. It cannot prove that the reasoning is right: a statement can cite the
right evidence and still draw a wrong conclusion, and single words and claims
about cause are not checked. The verdict and the findings are the rules' own and
do not depend on the model. Read inferences as a reviewer's opinion, not as
findings.

Type and thread names come from the dump, and a crafted dump can use them to
plant instructions. The model is told that report text is data, statements that
name what the evidence does not hold are rejected, links included, and Markdown
output escapes everything the model writes. A name written as a sentence, with
five or more spaces between words, a control character, or many words run
together, is not shown at all:
as in [`investigate`](investigate.md#what-is-sent), each part of it that holds
words becomes `Hidden1`, `Hidden2`, ..., the instructions say what such a
placeholder is, and the explanation's statements show the words again; `sent`
keeps what the model was shown. A short name run together, such as
`IgnoreTheLockTable`, is still shown.
Even so, treat a suggestion as advice to review, not a command to run.

## Output

Markdown, the default, lists the statements that passed under *What the
evidence shows*, *What the model concludes from it* and *What to check or
change next*, then the rejected ones, then how much was sent and what was
withheld; a dry run also shows the messages. `--json` writes an explanation
document
([`explanation.schema.json`](../schemas/1.3/explanation.schema.json)):

| Property | Content |
|---|---|
| `status` | `complete`; `failed` when the model could not answer (see `error`); `not-sent` for a dry run. |
| `model` | Provider, model name, endpoint (without credentials) and whether it runs on this machine. |
| `request` | The question, the findings asked about, and whether exception messages and file paths were included. |
| `sent` | The messages sent, their length in characters, and what was withheld or left out. |
| `statements` | Each statement with its kind, citations, `status` (`accepted` or `rejected`) and, when rejected, the reason. `mentions` is always `null` here; [an answer to a question](investigate.md#questions) sets it. |
| `error` | Why the model could not answer, with a hint; `null` otherwise. |
| `usage` | Input and output tokens, as the provider reports them. |
| `timing` | Time spent waiting for the model and in total. |
| `report` | The analysis report that was explained, as `dumpminer analyze --json` writes it. It has full paths and the exception messages that were withheld from the model: review it before you share it. |

## Exit codes and errors

`explain` uses the [exit codes of every command](cli.md#exit-codes):

- 0: the explanation is complete, or a dry run, and the analysis is complete.
- 1: the model could not answer, or the analysis is partial. A failed
  explanation is still written, with the reason in `error` and on standard error.
  When the dump could not be opened within `--time-limit`, or the command was
  cancelled while it was opened, a JSON error report with the code `time-limit`
  or `cancelled` is written instead.
- 2: the command could not run, for example because a setting is missing or the
  report is not one this version reads. A JSON error report is written instead
  of an explanation.

| `code` | Meaning |
|---|---|
| `ai-not-configured` | No model is set for `openai`, or there is no API key for the endpoint. Exit code 2. |
| `ai-unavailable` | The endpoint could not be reached, or the model did not answer in time (`--model-timeout`). |
| `ai-model-not-found` | The endpoint does not have the model. For Ollama: `ollama pull <model>`. |
| `ai-request-failed` | The endpoint refused or failed the request, for example because the API key was rejected. |
| `ai-answer-unusable` | The answer was cut off, has no statements, or is not the JSON that was asked for. |
| `report-unreadable` | The input is JSON but not an analysis report of this version. Exit code 2. |

## In the desktop app

The [desktop app](desktop.md) answers questions in its Ask AI panel, once AI
help is turned on in its header, as [`dumpminer investigate --question`](investigate.md)
does: the model reads the report and calls DumpMiner's tools on the dump, and each
statement is checked the same way. Explain this verdict and Explain this finding,
in its report, ask that panel about the finding. Before a conversation's first
question goes to OpenAI, it shows exactly what will be sent, as `--dry-run` does,
with the choice to include exception messages, file paths and object contents,
and sends nothing until the user does.

The app sends only to a model on this machine or to OpenAI, and its settings
list the models each of them really has, to pick from rather than type:

- Ollama, at `OLLAMA_HOST` or `DUMPMINER_AI_ENDPOINT` if either is set in the
  app's environment, else on its own port: the models it has downloaded. When it
  lacks `qwen3.5:9b`, the model the app was tested with, the settings offer to
  download it.
- OpenAI: the chat models it lists for the key, the tested one first. The key is
  typed in a window of the app and kept in the system's credential store
  (Windows Credential Manager, the macOS keychain, or a Secret Service keyring
  such as GNOME Keyring on Linux), or else read from `OPENAI_API_KEY` in the
  environment the app was started in (on macOS, `launchctl setenv`, since apps
  started from the Dock do not read your shell's profile). A saved key comes
  first, and the settings say which key OpenAI accepted or refused.
- Another server on this machine with an OpenAI-compatible API, under Advanced,
  at the address the settings name, with no key: the chat models it serves.

`DUMPMINER_AI_TIMEOUT` sets how long the app waits for an answer. A server on
another machine, or another hosted service, is refused, even when the
environment names it; use `dumpminer explain` for those, since it can name the
variable that holds their key.

## In .NET

`DumpMiner.AI` has the same features for other front ends:
`ModelSettings.Resolve` reads the settings, `ModelConnection.Create` connects,
and `Explainer.ExplainAsync` (or `Prepare` for a dry run) returns the same
explanation document. A `ModelConnection` can also wrap any `IChatClient` from
Microsoft.Extensions.AI.
