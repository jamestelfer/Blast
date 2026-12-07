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
    just bench-netstandard --job short {{args}}

# Run decompression benchmarks against the net8.0 build (hosted on the .NET 10 runtime)
bench-net8 *args:
    BlastTargetFramework=net8.0 dotnet restore BlastBenchmarks/BlastBenchmarks.csproj --locked-mode
    BlastTargetFramework=net8.0 dotnet run --project BlastBenchmarks --configuration Release --no-restore -- {{args}}

# Run a quick benchmark pass against the net8.0 build
bench-quick-net8 *args:
    just bench-net8 --job short {{args}}

# Pack the NuGet package (optionally overriding the version) and verify its contents
pack version="": restore
    #!/usr/bin/env bash
    set -euo pipefail
    rm -rf artifacts/pack
    pack_args=(--configuration Release --no-restore --output artifacts/pack)
    if [[ -n "{{version}}" ]]; then
        pack_args+=("-p:Version={{version}}")
    fi
    dotnet pack Blast/Blast.csproj "${pack_args[@]}"
    shopt -s nullglob
    nupkg=(artifacts/pack/*.nupkg)
    snupkg=(artifacts/pack/*.snupkg)
    test "${#nupkg[@]}" -eq 1
    test "${#snupkg[@]}" -eq 1
    entries="$(zipinfo -1 "${nupkg[0]}")"
    grep -qx 'lib/netstandard2\.0/Blast\.dll' <<< "$entries"
    grep -qx 'lib/net8\.0/Blast\.dll' <<< "$entries"
    grep -qx 'lib/net10\.0/Blast\.dll' <<< "$entries"
    grep -qx 'README\.md' <<< "$entries"
    echo "Verified ${nupkg[0]} and ${snupkg[0]} contain netstandard2.0, net8.0, net10.0, and README.md"

# Audit GitHub Actions workflows with zizmor in a pinned Docker container
lint-workflows:
    docker run --rm -v "$PWD:/repo:ro" -w /repo ghcr.io/zizmorcore/zizmor:1.33.1@sha256:ecd3ffe6158de1322e05a044ed43749bee12b1dccb7e1a7859bc6ac4b2a1c516 --offline .github

# Verify the clean-room encoder against Mark Adler's independent blast.c reference decoder.
# Compiles blast.c into a temporary directory, compresses every corpus original in all six
# (mode, dictionary size) combinations with BlastCodec.Compress, decodes each file with blast.c,
# and checks byte-for-byte equality against the original. Requires a C compiler (cc).
verify-encoder: build
    #!/usr/bin/env bash
    set -euo pipefail
    tmp_dir="$(mktemp -d)"
    trap 'rm -rf "$tmp_dir"' EXIT

    cat > "$tmp_dir/blast_cli.c" << 'EOF'
    #include <stdio.h>
    #include <stdlib.h>
    #include "blast.h"

    struct io_state {
        FILE *in;
        FILE *out;
        unsigned char inbuf[16384];
    };

    static unsigned in_func(void *how, unsigned char **buf) {
        struct io_state *s = (struct io_state *)how;
        *buf = s->inbuf;
        return (unsigned)fread(s->inbuf, 1, sizeof(s->inbuf), s->in);
    }

    static int out_func(void *how, unsigned char *buf, unsigned len) {
        struct io_state *s = (struct io_state *)how;
        return fwrite(buf, 1, len, s->out) != len;
    }

    int main(int argc, char **argv) {
        if (argc != 3) {
            fprintf(stderr, "Usage: %s <input.blast> <output>\n", argv[0]);
            return 2;
        }
        struct io_state state;
        state.in = fopen(argv[1], "rb");
        if (!state.in) { perror("fopen input"); return 3; }
        state.out = fopen(argv[2], "wb");
        if (!state.out) { perror("fopen output"); fclose(state.in); return 4; }

        int ret = blast(in_func, &state, out_func, &state);
        fclose(state.in);
        fclose(state.out);

        if (ret != 0) {
            fprintf(stderr, "blast() returned %d for %s\n", ret, argv[1]);
            return 5;
        }
        return 0;
    }
    EOF

    cc -O2 -I Blast/reference-code \
        "$tmp_dir/blast_cli.c" Blast/reference-code/blast.c \
        -o "$tmp_dir/blast_cli"

    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- \
        --encode-corpus "$tmp_dir/encoded"

    verified=0
    while IFS=$'\t' read -r orig_rel variant orig_path blast_path; do
        decoded="$tmp_dir/decoded.bin"
        "$tmp_dir/blast_cli" "$blast_path" "$decoded"
        cmp -s "$orig_path" "$decoded" || {
            echo "MISMATCH: $orig_rel ($variant)" >&2
            exit 1
        }
        verified=$((verified + 1))
    done < "$tmp_dir/encoded/index.tsv"

    echo "Verified $verified encoded streams byte-for-byte with Mark Adler's blast.c."

# Print compression ratios for every corpus original in all six (mode, dictionary size) combinations
encoder-ratios: restore
    dotnet run --project BlastBenchmarks --configuration Release --no-restore -- --compression-ratios

# Remove build output
clean:
    dotnet clean
    rm -rf Blast/bin Blast/obj BlastTest/bin BlastTest/obj BlastTest.NetStandard20/bin BlastTest.NetStandard20/obj BlastBenchmarks/bin BlastBenchmarks/obj BenchmarkDotNet.Artifacts artifacts
