# AGENTS.md

## Repository scope

IfcIO reads and writes ISO 10303-21 STEP IFC2x3 and IFC4 files, including IFCZIP; IFC4.3 is currently read-only for supported inspection/geometry, not an IFC write target. Use buildingSMART schema specifications as the source of truth and preserve schema semantics. The legacy viewer, GLB/OBJ, clash/measure/grid/diff/BCF and 4D sequence logic are frozen: bug fixes only, not new features or options. See the README's **Scope and frozen features**.

- `src/IfcIO`: IFC engine, public API and native validation (including IDS). The regular build preserves compatibility namespaces, signatures and assembly identity under `src/IfcIO/Compatibility`.
- `src/IfcIO.Scene`: separate IOScene adapter; use only the public IfcIO API and preserve scene identities (model key, SourceId, IfcGuid and property value forms).
- `src/IfcIO.Cli`: CLI and command-line presentation.
- `tests/IfcIO.Tests` and `tests/IfcIO.Scene.Tests`: xUnit tests and small IFC/scene fixtures.

## Working practices

- Read [CONTRIBUTING.md](CONTRIBUTING.md), [README.md](README.md), and any more specific instructions before editing. Keep changes focused; check existing issues and pull requests to avoid duplicate work. Preserve unrelated changes.
- Keep the core independently authored, managed .NET with no new runtime dependencies. Follow local C# style, nullable reference types, and warnings-as-errors. Do not weaken checks merely to make a build pass.
- Use synthetic fixtures, targeted regression tests, and assertions of observable behavior. Report the commands, results, skipped tests, and limitations honestly; do not claim native-application validation without running it.
- Honor the clean-room rules: no copied implementation code, decompiled/leaked source, proprietary headers, vendor SDKs or binaries. Never commit private models, customer data, private file names, paths, sizes, GUIDs or other identifying details, personal data, or credentials. Keep private fixtures outside version control.
- Submit small reviewable changes and update public docs when observable behavior changes. Release versions, tags, publishing, and merges are maintainer decisions.
- When changing the model, reader or writer, check applicable IFC schemas, units, coordinates, placements, identifiers and relationships. Add read/write round-trip tests where the schema is writable, plus focused quantitative geometry assertions where applicable; report unsupported features rather than silently changing their meaning.

## Build and test

Use the SDK selected by `global.json` and the .NET 8 and 10 runtimes. From the repository root:

```sh
dotnet restore IfcIO.slnx
dotnet build IfcIO.slnx -c Release --no-restore /warnaserror
dotnet test IfcIO.slnx -c Release --no-build
dotnet build src/IfcIO.Scene/IfcIO.Scene.csproj -c Release -p:BuildNativeCoreOnly=true --artifacts-path ./artifacts/native-core-check
```

Run the native-only build for engine/adapter changes; keep its artifacts separate and do not package it. Core tests currently target net10.0; scene tests target net8.0 and net10.0. Preserve library compatibility with both target frameworks. Consult CI and CONTRIBUTING.md for package/release details.
