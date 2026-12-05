# 0003. Local-first: dumps never leave the user's machine

- Status: Accepted
- Date: 2026-12-05

## Context

A memory dump is a copy of a process's memory. It routinely contains passwords,
tokens, connection strings, keys and personal or customer data. Many teams are
not allowed to send dumps to a third-party service, and a tool that does so by
default cannot be used where it is needed most.

## Decision

- DumpMiner analyses dumps locally and never uploads them.
- When AI features are used, the model receives metadata produced by the engine
  (for example type names, counts and stack frames), not raw memory, and that
  metadata is redacted by default. A local model is the default.
- Anything sent to a model or an external service is visible to the user.
- Integrations with external systems (for example observability tools) send only
  identifiers and time windows, never dump content.

## Consequences

- Features that would need dump content in the cloud are out of scope.
- Redaction and "what was sent" are product features with tests, not afterthoughts.
- Downloading a debugging component (such as a DAC) from a public symbol server
  sends only the runtime's build identity, and users must be able to turn it off.
