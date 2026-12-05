# 0008. AI is optional, model-agnostic and evidence-bound

- Status: Accepted
- Date: 2026-12-05

## Context

Users differ in which models they may use: local models, a company gateway, or a
hosted provider. Tying DumpMiner to one vendor would exclude many of them.

## Decision

- AI integrations use Microsoft.Extensions.AI (`IChatClient`), so any model with
  an adapter can be used, including local models and gateways such as
  OpenRouter.
- AI is a layer on top of the engine. Answers must cite evidence produced by
  the engine; citations that do not check out are rejected and shown as
  rejected.
- Accuracy is published per model, measured on the labelled corpus.
- Everything works without AI.

## Consequences

- The engine exposes its evidence in a form a model can cite and a verifier can
  check.
- Model accuracy is part of the release process.
