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

# Run decompression benchmarks (optional BenchmarkDotNet arguments, e.g. --filter '*datasus*')
bench *args: restore
    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- {{args}}

# Run a quick benchmark pass with a short job for rapid comparisons
bench-quick *args: restore
    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- --job short {{args}}

# Remove build output
clean:
    dotnet clean
    rm -rf Blast/bin Blast/obj BlastTest/bin BlastTest/obj BlastBenchmarks/bin BlastBenchmarks/obj BenchmarkDotNet.Artifacts
