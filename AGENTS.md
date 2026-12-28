# AGENTS.md

Repository instructions for AI coding agents working in `omnibuf-unity`.

## Toolchain Setup

Tool versions live in `mise.toml` (`dotnet = "8.0.423"`, `just = "1.60.0"`, `buf = "1.76.0"`, `protobuf = "37.1"`). Load the environment shims before invoking CLI commands:

```bash
export PATH="$HOME/.local/share/mise/shims:/opt/homebrew/bin:/usr/local/bin:$PATH"
eval "$(mise env)"
```

## Repository Layout

- `src/OmniBuf.Unity.Core`: Zero-dependency core runtime multi-targeting `netstandard2.1;net8.0` (`OmniBufEncoder`, `OmniBufDecoder`, `OmniBufOpaque`, `SchemaMeta`, `OmniBufBlind`, attributes, options). No `Google.Protobuf` dependency and no runtime reflection or expression compilation.
- `src/OmniBuf.Unity.SourceGenerator`: Roslyn `IIncrementalGenerator` targeting `netstandard2.0` (required by Unity for analyzer DLLs). Emits static `MarshalOmniBuf` / `UnmarshalOmniBuf` codecs and optional `Opaque<T>` views for `[OmniBufMessage]` partial structs, classes, and records.
- `src/OmniBuf.Unity.Math`: Headless math shims (`Vector2`, `Vector3`, `Vector4`, `Quaternion`, `Color`, `Color32`, `Bounds`, `Rect`) and codecs multi-targeting `netstandard2.1;net8.0` so `dotnet test` verifies Unity math codecs without the Unity Editor.
- `Packages/com.omnibuf.unity`: Unity UPM package (`package.json`, `Runtime/OmniBuf.Unity.Runtime.asmdef`, Unity math codecs under `#if UNITY_5_3_OR_NEWER`, `Editor/OmniBuf.Unity.Editor.asmdef`, `.obuf` `ScriptedImporter` and Inspector under `#if UNITY_EDITOR`). All `.cs` files under `Packages/` must stay C# 9.0 compatible.
- `src/OmniBuf.Unity.Conformance`: Length-prefixed stdin/stdout conformance adapter exercising `blind` and `struct` tiers via source-generated models.
- `src/OmniBuf.Unity.Benchmarks`: Reproducible `PeerUpdate` benchmark runner writing structured metrics to `testdata/benchmarks.json`.
- `tests/OmniBuf.Unity.Tests`: xUnit test suite covering wire invariants, source generator output, Unity math codecs, opaque splicing, and blind decoding.

## Wire Format Invariants

Every change to `src/OmniBuf.Unity.Core` or `src/OmniBuf.Unity.SourceGenerator` must preserve these wire rules:

1. TZCNT Prefix-Varints reject reserved markers where `(b & 0x07) == 0 && b != 0`. Non-minimal encodings remain valid.
2. Strings enforce strict RFC 3629 UTF-8 validation on both `netstandard2.1` and `net8.0`. Surrogates and overlong byte sequences throw `OmniBufException`.
3. `WireArray` and `WireMap` headers enforce `MaxNestingDepth = 32` (`depth + 1` at the container header, `depth + 2` for inner `SubMsg` elements) and reject trailing bytes even when `Count == 0`.
4. `WireBool` inside arrays and maps requires canonical `0x00` or `0x01` element bytes.
5. `WireExtended` (`15`) carries a mandatory 1-byte subtype header (`0x00..0xFF`); zero-byte payloads fail validation.
6. `Field #0` (`SchemaMeta`) requires `WireSubMsg` and is discovered in a preliminary scan pass during `DecodeBlind` so trailing metadata still resolves earlier fields.

## Required Verification Gate

Run `just fmt` and `just ci` after every code edit:

```bash
just fmt
just ci
```

`just ci` executes `dotnet format --verify-no-changes`, `dotnet build -c Release -warnaserror`, `dotnet test -c Release`, `just pack-upm`, and `conformance-runner -tier blind,struct` (`0 failed, 0 skipped`).

## Documentation & Copy Style

- Never use em-dashes anywhere in C# comments, XML docs, commit messages, or Markdown files.
- Keep inline code comments short and omit trailing periods on 2-3 word comments.
- Mix crisp 5-9 word sentences with detailed technical explanations.
