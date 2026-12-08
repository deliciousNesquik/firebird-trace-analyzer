# Contributing to Firebird Trace Analyzer

Thank you for considering a contribution. This file covers what you need to know to make a
PR that lands quickly. Everything here is also enforced by CI where possible, so following
it saves review round-trips.

- [License](#license)
- [Ways to contribute](#ways-to-contribute)
- [Getting started](#getting-started)
- [Project layout](#project-layout)
- [Conventions your PR must follow](#conventions)
- [Pull requests](#pull-requests)
- [Releases](#releases)

## License

The project is licensed under [PolyForm Noncommercial 1.0.0](LICENSE.md). By submitting a
contribution you agree that it is licensed under the same license. Noncommercial use only —
keep that in mind before proposing commercial-oriented features.

## Ways to contribute

- **Bug report** — use the *Bug report* issue template (blank issues are disabled). Attach a
  sanitized log excerpt; see [Reporting bugs](https://deliciousnesquik.github.io/firebird-trace-analyzer/guides/reporting-bugs/)
  for what logs contain and how to clean them.
- **Feature request** — use the *Feature request* template and lead with the problem, not the solution.
- **Code** — parser engine, UI, services (see the conventions below).
- **Documentation** — the [docs site](https://deliciousnesquik.github.io/firebird-trace-analyzer/)
  lives in `docs/` (Starlight, bilingual).
- **Plugins** — you do **not** need a PR to extend the app: write a plugin against the SDK
  ([docs/sdk](https://deliciousnesquik.github.io/firebird-trace-analyzer/sdk/overview/),
  ready-to-copy project in [`TemplatePlugin/`](TemplatePlugin/)) and distribute the DLL yourself.

## Getting started

Requires the **.NET 10 SDK**.

```bash
dotnet build FirebirdTrace.sln      # build everything
dotnet test FirebirdTrace.sln       # run the full test suite — must be green before any push
dotnet run --project FirebirdTraceAnalyzer   # launch the desktop app
```

Docs site (Node ≥ 22.12):

```bash
cd docs && npm install && npm run dev
```

## Project layout

| Project | Role |
| --- | --- |
| `FirebirdTraceParser` | Pure parsing engine + event models. No UI dependencies. `TreatWarningsAsErrors`. |
| `FirebirdTraceAnalyzer` | Avalonia desktop app (MVVM, CommunityToolkit.Mvvm). |
| `TemplatePlugin` | Example sort/filter plugin; reference for the plugin SDK. |
| `FirebirdTraceParser.Tests` / `FirebirdTraceAnalyzer.Tests` | xUnit test projects. |
| `docs/` | Documentation site (Starlight). |

Deeper architecture notes: [`AGENTS.md`](AGENTS.md) (written for AI coding agents, but equally
useful for humans), [`GLOSSARY.md`](GLOSSARY.md) (project terminology), and per-directory
`README.md` files inside the parser.

## Conventions

These are repo-wide rules; a PR that misses one will be asked to fix it.

1. **Commit messages** — conventional prefix + short summary in Russian
   (`feat(parser): …`, `fix(ui): …`). Subject ≤ 72 characters; a body is only needed for a
   non-obvious *why*. Code comments are in **Russian**.
2. **Documentation is bilingual** — every page under `docs/src/content/docs/**` has an RU
   mirror under `docs/src/content/docs/ru/**`; update both sides together. Internal content
   links must be base-absolute (`/firebird-trace-analyzer/section/page/`).
3. **UI strings** — resolve via `loc:Tr` / `Loc.Tr(...)` from `FirebirdTraceAnalyzer/Assets/i18n/`:
   add the key to **both** `en.json` and `ru.json` (a test guards parity).
4. **Parser rules** — log-line shapes are regex rules in
   `FirebirdTraceAnalyzer/Configuration/rules.json` (validated by `rules.schema.json`), not
   hardcoded regexes. The app seeds a user copy into AppData on first run and keeps using it —
   editing the repo copy does not change an already-seeded local install.
5. **Hot paths are allocation-sensitive** — route repeatable strings through
   `ParsingContext.Intern(...)` and preserve span/slicing idioms in the parser.
6. **Compiled bindings** — XAML binding paths are checked at build time; views need
   `x:DataType`.
7. **Logging** — read the invariant comment block at the top of
   `FirebirdTraceAnalyzer/Configuration/nlog.config` before touching logging configuration.
8. **Media for docs** — screenshots and videos follow
   [`docs/public/video-tutorials/README.md`](docs/public/video-tutorials/README.md)
   (window 1000×700, capture 1200×900, checker script included).
9. **Terminology** — check [`GLOSSARY.md`](GLOSSARY.md) before introducing a new term.

## Pull requests

- PRs target `master`. CI runs `dotnet build` + the **full test suite** on every PR — it must
  be green before review.
- Keep PRs small and focused: one feature or one fix per PR, reference the issue
  (`Fixes #NN` for fixes so GitHub closes it on merge).
- Docs-only changes skip the test job automatically; build the docs locally before pushing.
- Do not touch `docs/public/video-tutorials/` or release assets unless the change is part of
  your feature — they follow their own standards.

## Releases

Maintainer-only. Versions come from git tags via MinVer — never hardcode `<Version>` in a
csproj. Pushing a `vX.Y.Z` tag runs the release workflow (self-contained builds for
win-x64 / osx-x64 / osx-arm64 / linux-x64). After publishing,
`python3 build/sync-release-notes.py` syncs release bodies from the changelog and updates the
homepage version badge (see [`build/README.md`](build/README.md)).
