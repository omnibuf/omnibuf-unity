# OmniBuf for Unity

[![CI](https://github.com/omnibuf/omnibuf-unity/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/omnibuf/omnibuf-unity/actions/workflows/ci.yml?query=branch%3Amain)
[![NuGet Core](https://img.shields.io/nuget/v/OmniBuf.Unity.Core?label=NuGet%20Core&color=004880)](https://www.nuget.org/packages/OmniBuf.Unity.Core)
[![NuGet SourceGenerator](https://img.shields.io/nuget/v/OmniBuf.Unity.SourceGenerator?label=NuGet%20SG&color=004880)](https://www.nuget.org/packages/OmniBuf.Unity.SourceGenerator)
[![GitHub Release](https://img.shields.io/github/v/release/omnibuf/omnibuf-unity)](https://github.com/omnibuf/omnibuf-unity/releases/latest)
[![OmniBuf Spec: v1 DRAFT-1](https://img.shields.io/badge/OmniBuf%20Spec-v1%20DRAFT--1-FF4F18)](https://omnibuf.com/spec)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](./LICENSE)
[![Website](https://img.shields.io/badge/website-omnibuf.com-111111?style=flat&labelColor=111111&color=D4FF33)](https://omnibuf.com)

Zero-dependency, IL2CPP and AOT-safe [OmniBuf v1](https://omnibuf.com) serialization for Unity 2022.3 LTS, Unity 6 LTS, and Unity 7 CoreCLR.

## Design Goals

Unity's managed runtime targets `.NET Standard 2.1` and C# 9, and IL2CPP/AOT targets (iOS, consoles, WebGL) block runtime reflection emit and `System.Linq.Expressions` compilation. This repository solves that with three layers:

1. **Zero-dependency core runtime (`src/OmniBuf.Unity.Core`)**: Multi-targets `netstandard2.1` and `net8.0` with no external NuGet packages. Implements TZCNT Prefix-Varints, strict RFC 3629 UTF-8 validation, container backpatching, `MaxNestingDepth = 32`, `Field #0` `SchemaMeta`, schema-less `DecodeBlind` / `DecodeBlindJson`, and `OmniBufOpaque` header-hop splicing.
2. **Roslyn Source Generator (`src/OmniBuf.Unity.SourceGenerator`)**: Targets `netstandard2.0` as Unity requires for analyzer DLLs. Processes `[OmniBufMessage]` and `[OmniBufField]` on partial structs, classes, and records to emit static `MarshalOmniBuf` / `UnmarshalOmniBuf` codecs and optional `Opaque<T>` views at compile time.
3. **Unity UPM Package (`Packages/com.omnibuf.unity`)**: Ships Unity math codecs (`Vector2`, `Vector3`, `Vector4`, `Quaternion`, `Color`, `Color32`, `Bounds`, `Rect`), `OmniBufAsset`, a `.obuf` `ScriptedImporter`, and a custom Inspector with blind JSON preview.

## Quick Start

Annotate a `partial struct` or `partial class` with `[OmniBufMessage]` and `[OmniBufField]`:

```csharp
using OmniBuf;
using UnityEngine;

[OmniBufMessage(TypeName = "PlayerTransform", GenerateOpaque = true)]
public partial struct PlayerTransform
{
    [OmniBufField(1, Name = "entity_id")]
    public uint EntityId;

    [OmniBufField(2, Name = "position")]
    public Vector3 Position;

    [OmniBufField(3, Name = "rotation")]
    public Quaternion Rotation;
}

byte[] packet = PlayerTransform.MarshalOmniBuf(transform);
PlayerTransform decoded = PlayerTransform.UnmarshalOmniBuf(packet);
```

Set `MarshalOptions(selfDescribing: true)` to embed `Field #0` `SchemaMeta` for blind inspection in the Unity Inspector or CLI tools.

## Installing the UPM Package

Install directly from Git URL in Unity Package Manager (**Add package from git URL...**):

```text
https://github.com/omnibuf/omnibuf-unity.git#upm
```

Pin a specific release tag with `#upm/v0.1.0`, install via OpenUPM (`openupm add com.omnibuf.unity`), or download the `.tgz` archive attached to each GitHub Release.

For headless .NET servers or NuGetForUnity, install `OmniBuf.Unity.Core` and `OmniBuf.Unity.SourceGenerator` from NuGet.org.

To build the `.NET Standard 2.1` runtime DLL, `.NET Standard 2.0` Roslyn source generator DLL, and Unity `.meta` files locally:

```bash
just pack-upm
```

Add `artifacts/upm/com.omnibuf.unity` through Unity Package Manager (**Add package from disk...**).

## Development & Verification

Tool versions are pinned in `mise.toml` (`dotnet = "8.0.423"`, `just = "1.60.0"`, `buf = "1.76.0"`, `protobuf = "37.1"`).

```bash
just fmt          # Format all C# projects
just test         # Run xUnit test suite
just conformance  # Run cross-language conformance runner (-tier blind,struct)
just pack-upm     # Stage the UPM package with compiled DLLs
just bench        # Run the PeerUpdate benchmark suite and write testdata/benchmarks.json
just ci           # Full verification gate
```

## License

Apache License 2.0. See [LICENSE](LICENSE).
