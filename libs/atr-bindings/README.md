# ATR bindings

Code that reads what the commands of Agent Tools Restricted print. It is kept apart from the web projects under
`src/` because a package is meant to replace this directory: its projects carry the library's name, and they name
no type and no path of the rest of the repository.

| Path | Holds |
|---|---|
| `src/DagNodes.ATR.Contracts` | `Records/`, the namespace `DagNodes.ATR.Contracts.Records`: the strict decoder of `ai-tools-records(5)` (`RecordStream`), the severities (`RecordSeverity`, `RecordSeverities`) and the exit fold (`RecordExit.Fold`). It references .NET alone and starts no process, so a web host may reference it |
| `tests/DagNodes.ATR.Contracts.Tests` | NUnit tests that reference the contracts alone: the vectors replayed over the decoder, the severity tokens, the fold |
| `tests/vectors` | `vectors.json`, the answers the man page's own decoder gives, and `generate.sh`, which writes it from an ATR checkout |

`DagNodes.ATR.Bindings`, the typed invocation of ATR's commands, is not written. It may reference the contracts;
the contracts do not reference it, and a web host references the contracts alone.

## Test

From the repository's root:

```bash
dotnet test libs/atr-bindings/tests/DagNodes.ATR.Contracts.Tests
```

`ATR.Web.slnx` lists both projects, so the repository's `./verify.sh test` runs these tests too.

## What the directory takes from the repository

The two projects do not build outside this repository yet. They take from its root:

| File | What |
|---|---|
| `Directory.Build.props` | the target framework (`net10.0`), C# 14, nullable reference types, warnings as errors, the analysis level, lock files on restore |
| `Directory.Packages.props` | the versions of the test packages: `Microsoft.NET.Test.Sdk`, `NUnit`, `NUnit3TestAdapter`, `NUnit.Analyzers` |
| `.editorconfig` | the style rules, and CA1861 turned off for the tests |
| `LICENSES/MIT.txt`, `REUSE.toml` | the licence, MIT, and the copyright line |

A copy of this directory needs its own form of these four, and a solution file, before it builds alone.
