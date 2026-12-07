// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlastBenchmarks;

/// <summary>
/// Loads decompression benchmark cases from the regression corpus manifest.
/// </summary>
internal static class CorpusLoader
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Lazy<CorpusManifest> CachedManifest = new(LoadManifest);

    /// <summary>
    /// Returns the expected decompressed output size in bytes for a corpus case
    /// without reading its compressed payload into memory.
    /// </summary>
    public static int GetDecompressedLength(string caseId)
    {
        var manifest = CachedManifest.Value;
        var entry = GetBenchmarkEntry(manifest, caseId);
        return ResolveExpectedLength(manifest.Directory, entry);
    }

    /// <summary>
    /// Loads a corpus case by its manifest identifier into memory.
    /// </summary>
    public static CorpusCase LoadCase(string caseId)
    {
        var manifest = CachedManifest.Value;
        var entry = GetBenchmarkEntry(manifest, caseId);

        var compressedPath = Path.Combine(manifest.Directory, entry.Compressed);
        byte[] rawCompressed = File.ReadAllBytes(compressedPath);
        int offset = GetStreamOffset(rawCompressed, entry.Container);
        byte[] compressed = offset == 0
            ? rawCompressed
            : rawCompressed.AsSpan(offset).ToArray();

        int expectedLength = ResolveExpectedLength(manifest.Directory, entry);

        return new CorpusCase(entry.Id, compressed, expectedLength);
    }

#if !BLAST_NETSTANDARD20
    /// <summary>
    /// Loads the uncompressed original payload and target mode/dictionary size for an encoder benchmark case.
    /// </summary>
    public static EncodeCorpusCase LoadEncodeCase(string caseId)
    {
        var manifest = CachedManifest.Value;
        var entry = GetBenchmarkEntry(manifest, caseId);

        if (entry.Expected is null)
        {
            throw new InvalidOperationException($"Corpus case '{caseId}' has no expected original file.");
        }

        string expectedPath = Path.Combine(manifest.Directory, entry.Expected);
        byte[] original = File.ReadAllBytes(expectedPath);
        if (entry.ExpectedLength.HasValue && entry.ExpectedLength.Value < original.Length)
        {
            original = original.AsSpan(0, entry.ExpectedLength.Value).ToArray();
        }

        Blast.BlastLiteralMode mode = string.Equals(entry.Mode, "ascii", StringComparison.OrdinalIgnoreCase)
            ? Blast.BlastLiteralMode.Ascii
            : Blast.BlastLiteralMode.Binary;

        Blast.BlastDictionarySize dictSize = ParseDictionarySize(entry.DictionarySize);

        return new EncodeCorpusCase(entry.Id, original, mode, dictSize);
    }

    /// <summary>
    /// Returns every distinct corpus original (from non-error, full-file manifest entries) along
    /// with a lookup of reference compressed stream sizes keyed by <c>"{original}|{mode}-{dict}"</c>.
    /// </summary>
    public static (string CorpusDirectory, string[] Originals, Dictionary<string, int> ReferenceSizes)
        LoadAllOriginalsAndReferences()
    {
        var manifest = CachedManifest.Value;

        var originals = manifest.Entries
            .Where(e => e.ExpectedError is null && e.Expected is not null && !e.ExpectedLength.HasValue)
            .Select(e => e.Expected!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        var referenceSizes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in manifest.Entries)
        {
            if (entry.ExpectedError is not null ||
                entry.Expected is null ||
                entry.ExpectedLength.HasValue ||
                entry.Streams != 1 ||
                string.Equals(entry.Mode, "mixed", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int dictInt = TryParseDictionarySizeInt(entry.DictionarySize);
            if (dictInt == 0)
            {
                continue;
            }

            string key = $"{entry.Expected}|{entry.Mode}-{dictInt}";
            // Prefer the primary encoder-produced reference file (for example run-100k.binary-4096
            // over the hand-built run-100k.binary-4096.len518 variant).
            if (referenceSizes.ContainsKey(key))
            {
                continue;
            }

            string compressedPath = Path.Combine(manifest.Directory, entry.Compressed);
            byte[] rawCompressed = File.ReadAllBytes(compressedPath);
            int offset = GetStreamOffset(rawCompressed, entry.Container);
            referenceSizes[key] = rawCompressed.Length - offset;
        }

        return (manifest.Directory, originals, referenceSizes);
    }

    private static Blast.BlastDictionarySize ParseDictionarySize(JsonElement element) =>
        TryParseDictionarySizeInt(element) switch
        {
            1024 => Blast.BlastDictionarySize.Size1024,
            2048 => Blast.BlastDictionarySize.Size2048,
            _ => Blast.BlastDictionarySize.Size4096
        };

    private static int TryParseDictionarySizeInt(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int size))
        {
            return size;
        }

        return 0;
    }
#endif

    private static CorpusManifestEntry GetBenchmarkEntry(CorpusManifest manifest, string caseId)
    {
        if (!manifest.ById.TryGetValue(caseId, out var entry))
        {
            throw new KeyNotFoundException($"Corpus case '{caseId}' was not found in manifest.json.");
        }

        if (entry.ExpectedError is not null)
        {
            throw new InvalidOperationException($"Corpus case '{caseId}' is an error case and cannot be benchmarked.");
        }

        return entry;
    }

    private static int ResolveExpectedLength(string corpusDir, CorpusManifestEntry entry)
    {
        if (entry.ExpectedLength.HasValue)
        {
            return entry.ExpectedLength.Value;
        }

        if (entry.Expected is null)
        {
            throw new InvalidOperationException($"Corpus case '{entry.Id}' does not specify an expected output file.");
        }

        var expectedPath = Path.Combine(corpusDir, entry.Expected);
        return (int)new FileInfo(expectedPath).Length;
    }

    private static int GetStreamOffset(byte[] input, string? container)
    {
        return container switch
        {
            null => 0,
            "dbc" => DbcStreamOffset(input),
            _ => throw new InvalidOperationException($"Unsupported container type '{container}'.")
        };
    }

    /// <summary>
    /// Computes the offset of the DCL implode stream in a DATASUS .dbc file:
    /// bytes 8–9 hold the little-endian DBF header length, followed by a 4-byte CRC.
    /// </summary>
    private static int DbcStreamOffset(byte[] dbc)
    {
        int headerLength = dbc[8] | (dbc[9] << 8);
        return headerLength + 4;
    }

    private static CorpusManifest LoadManifest()
    {
        string corpusDir = FindCorpusDirectory();
        string manifestPath = Path.Combine(corpusDir, "manifest.json");
        var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
            File.ReadAllText(manifestPath),
            ManifestJsonOptions);

        if (entries is null || entries.Count == 0)
        {
            throw new InvalidOperationException($"Corpus manifest '{manifestPath}' is empty or invalid.");
        }

        var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        return new CorpusManifest(corpusDir, entries, byId);
    }

    private static string FindCorpusDirectory()
    {
        foreach (string? startPath in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrEmpty(startPath))
            {
                continue;
            }

            var dir = new DirectoryInfo(startPath);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "BlastTest", "test-data");
                if (File.Exists(Path.Combine(candidate, "manifest.json")))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            $"Corpus directory 'BlastTest/test-data' with manifest.json was not found above '{AppContext.BaseDirectory}' or '{Environment.CurrentDirectory}'.");
    }

    private sealed record CorpusManifest(
        string Directory,
        List<CorpusManifestEntry> Entries,
        Dictionary<string, CorpusManifestEntry> ById);

    private sealed class CorpusManifestEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("compressed")]
        public string Compressed { get; set; } = string.Empty;

        [JsonPropertyName("container")]
        public string? Container { get; set; }

        [JsonPropertyName("expected")]
        public string? Expected { get; set; }

        [JsonPropertyName("expectedLength")]
        public int? ExpectedLength { get; set; }

        [JsonPropertyName("expectedError")]
        public string? ExpectedError { get; set; }

        [JsonPropertyName("mode")]
        public string? Mode { get; set; }

        [JsonPropertyName("dictionarySize")]
        public JsonElement DictionarySize { get; set; }

        [JsonPropertyName("streams")]
        public int Streams { get; set; }
    }
}

/// <summary>
/// In-memory representation of a single corpus decompression benchmark case.
/// </summary>
internal sealed record CorpusCase(
    string Id,
    byte[] CompressedBytes,
    int DecompressedBytes);

#if !BLAST_NETSTANDARD20
/// <summary>
/// In-memory representation of a single corpus compression benchmark case.
/// </summary>
internal sealed record EncodeCorpusCase(
    string Id,
    byte[] OriginalBytes,
    Blast.BlastLiteralMode Mode,
    Blast.BlastDictionarySize DictionarySize);
#endif
