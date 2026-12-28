# List available recipes
default:
    @just --list

# Build the entire solution in Release configuration
build:
    dotnet build OmniBuf.Unity.sln -c Release

# Run the xUnit test suite in Release configuration
test:
    dotnet test OmniBuf.Unity.sln -c Release

# Build the conformance adapter and run the cross-language conformance runner (blind, struct tiers)
conformance:
    #!/usr/bin/env bash
    set -euo pipefail
    dotnet build src/OmniBuf.Unity.Conformance/OmniBuf.Unity.Conformance.csproj -c Release -v minimal
    if [[ -n "${CONFORMANCE_RUNNER:-}" ]]; then
        RUNNER="$CONFORMANCE_RUNNER"
    elif [[ -x "../omnibuf-go/bin/conformance-runner" ]]; then
        RUNNER="../omnibuf-go/bin/conformance-runner"
    elif command -v conformance-runner >/dev/null 2>&1; then
        RUNNER="conformance-runner"
    elif command -v go >/dev/null 2>&1; then
        exec go run github.com/omnibuf/omnibuf-go/cmd/conformance-runner@v0.2.17 -tier blind,struct ./src/OmniBuf.Unity.Conformance/bin/Release/net8.0/OmniBuf.Unity.Conformance
    else
        echo "conformance-runner binary not found; set CONFORMANCE_RUNNER or install conformance-runner" >&2
        exit 1
    fi
    "$RUNNER" -tier blind,struct ./src/OmniBuf.Unity.Conformance/bin/Release/net8.0/OmniBuf.Unity.Conformance

# Run the PeerUpdate benchmark suite in Release mode and write testdata/benchmarks.json
bench:
    dotnet run --project src/OmniBuf.Unity.Benchmarks/OmniBuf.Unity.Benchmarks.csproj -c Release

# Format C# source files
fmt:
    dotnet format OmniBuf.Unity.sln

# Verify C# formatting with zero changes permitted
fmt-check:
    dotnet format OmniBuf.Unity.sln --verify-no-changes

# Compile with warnings treated as errors
lint:
    dotnet build OmniBuf.Unity.sln -c Release -warnaserror

# Assemble and verify the Unity UPM package with compiled netstandard2.1 Core DLL, netstandard2.0 SourceGenerator analyzer DLL, and Unity .meta files
pack-upm version="":
    #!/usr/bin/env bash
    set -euo pipefail
    dotnet build src/OmniBuf.Unity.Core/OmniBuf.Unity.Core.csproj -c Release -f netstandard2.1 -v minimal
    dotnet build src/OmniBuf.Unity.SourceGenerator/OmniBuf.Unity.SourceGenerator.csproj -c Release -f netstandard2.0 -v minimal
    if [[ -n "{{version}}" ]]; then
        python3 scripts/pack_upm.py --version "{{version}}" --tarball "artifacts/com.omnibuf.unity-{{version}}.tgz"
    else
        python3 scripts/pack_upm.py
    fi

# Full CI gate: formatting, compiler lint, xUnit tests, UPM packaging, and conformance
ci: fmt-check lint test pack-upm conformance
