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
        return new CorpusManifest(corpusDir, byId);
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
    }
}

/// <summary>
/// In-memory representation of a single corpus decompression benchmark case.
/// </summary>
internal sealed record CorpusCase(
    string Id,
    byte[] CompressedBytes,
    int DecompressedBytes);
