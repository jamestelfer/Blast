# Recipes for building and testing Blast. Tool versions are pinned in mise.toml.

set shell := ["bash", "-euo", "pipefail", "-c"]

# List available recipes
default:
    @just --list

# Restore packages, failing if a lock file is out of date
restore:
    dotnet restore --locked-mode

# Build all projects
build: restore
    dotnet build --no-restore

# Run the test suite
test: build
    dotnet test --no-build

# Format the code
format:
    dotnet format

# Check formatting without changing files
format-check:
    dotnet format --verify-no-changes

# Run decompression benchmarks against the net10.0 build (optional BenchmarkDotNet arguments, e.g. --filter '*datasus*')
bench *args: restore
    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- {{args}}

# Run a quick benchmark pass against the net10.0 build with a short job for rapid comparisons
bench-quick *args: restore
    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- --job short {{args}}

# Run decompression benchmarks against the netstandard2.0 build
bench-netstandard *args:
    BlastTargetFramework=netstandard2.0 dotnet restore BlastBenchmarks/BlastBenchmarks.csproj --locked-mode
    BlastTargetFramework=netstandard2.0 dotnet run --project BlastBenchmarks --configuration Release --no-restore -- {{args}}

# Run a quick benchmark pass against the netstandard2.0 build
bench-quick-netstandard *args:
    BlastTargetFramework=netstandard2.0 dotnet restore BlastBenchmarks/BlastBenchmarks.csproj --locked-mode
    BlastTargetFramework=netstandard2.0 dotnet run --project BlastBenchmarks --configuration Release --no-restore -- --job short {{args}}

# Pack the NuGet package and verify it contains both netstandard2.0 and net10.0 assemblies
pack: restore
    #!/usr/bin/env bash
    set -euo pipefail
    rm -rf artifacts/pack
    dotnet pack Blast/Blast.csproj --configuration Release --no-restore --output artifacts/pack
    shopt -s nullglob
    nupkg=(artifacts/pack/*.nupkg)
    test "${#nupkg[@]}" -eq 1
    entries="$(zipinfo -1 "${nupkg[0]}")"
    grep -qx 'lib/netstandard2\.0/Blast\.dll' <<< "$entries"
    grep -qx 'lib/net10\.0/Blast\.dll' <<< "$entries"
    echo "Verified ${nupkg[0]} contains lib/netstandard2.0/Blast.dll and lib/net10.0/Blast.dll"

# Remove build output
clean:
    dotnet clean
    rm -rf Blast/bin Blast/obj BlastTest/bin BlastTest/obj BlastTest.NetStandard20/bin BlastTest.NetStandard20/obj BlastBenchmarks/bin BlastBenchmarks/obj BenchmarkDotNet.Artifacts artifacts
