// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#if !BLAST_NETSTANDARD20

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blast;

namespace BlastBenchmarks;

/// <summary>
/// Helper CLI entry points for encoding every corpus original across all six
/// (mode, dictionary size) combinations, used by <c>just verify-encoder</c> (independent
/// verification against Mark Adler's <c>blast.c</c>) and compression-ratio reporting.
/// </summary>
internal static class CorpusEncoderTool
{
    private static readonly (BlastLiteralMode Mode, string ModeName, BlastDictionarySize DictSize, int DictBytes)[] AllCombinations =
    {
        (BlastLiteralMode.Binary, "binary", BlastDictionarySize.Size1024, 1024),
        (BlastLiteralMode.Binary, "binary", BlastDictionarySize.Size2048, 2048),
        (BlastLiteralMode.Binary, "binary", BlastDictionarySize.Size4096, 4096),
        (BlastLiteralMode.Ascii, "ascii", BlastDictionarySize.Size1024, 1024),
        (BlastLiteralMode.Ascii, "ascii", BlastDictionarySize.Size2048, 2048),
        (BlastLiteralMode.Ascii, "ascii", BlastDictionarySize.Size4096, 4096)
    };

    /// <summary>
    /// Compresses every distinct original in <c>BlastTest/test-data/manifest.json</c> in all six
    /// combinations and writes the resulting <c>.blast</c> files under <paramref name="outputDir"/>,
    /// along with a tab-separated manifest (<c>index.tsv</c>) pairing each compressed file with
    /// its original path for independent decoder verification.
    /// </summary>
    public static int EncodeCorpusToDirectory(string outputDir)
    {
        Directory.CreateDirectory(outputDir);

        var (corpusDir, originals, _) = CorpusLoader.LoadAllOriginalsAndReferences();
        string indexPath = Path.Combine(outputDir, "index.tsv");
        using var writer = new StreamWriter(indexPath);

        int count = 0;
        foreach (string originalRel in originals)
        {
            string originalFull = Path.Combine(corpusDir, originalRel);
            byte[] originalBytes = File.ReadAllBytes(originalFull);
            string safeBase = originalRel.Replace('/', '_').Replace('\\', '_');

            foreach (var (mode, modeName, dictSize, dictBytes) in AllCombinations)
            {
                var options = new BlastCompressOptions
                {
                    LiteralMode = mode,
                    DictionarySize = dictSize
                };

                byte[] compressed = BlastCodec.Compress(originalBytes, options);
                string fileName = $"{safeBase}.{modeName}-{dictBytes}.blast";
                string outPath = Path.Combine(outputDir, fileName);
                File.WriteAllBytes(outPath, compressed);

                writer.WriteLine($"{originalRel}	{modeName}-{dictBytes}	{originalFull}	{outPath}");
                count++;
            }
        }

        Console.WriteLine($"Encoded {count} streams ({originals.Length} originals x 6 combinations) into {outputDir}");
        return 0;
    }

    /// <summary>
    /// Prints a comparison table of compressed sizes and ratios for every corpus original in all
    /// six combinations, alongside the corpus's reference-encoder <c>.blast</c> size where one
    /// exists for that exact original and combination.
    /// </summary>
    public static int PrintCompressionRatios()
    {
        var (corpusDir, originals, referenceSizes) = CorpusLoader.LoadAllOriginalsAndReferences();

        Console.WriteLine("Original	Variant	OrigBytes	EncoderBytes	EncoderRatio	RefBytes	RefRatio	DeltaBytes	DeltaPct");
        foreach (string originalRel in originals)
        {
            string originalFull = Path.Combine(corpusDir, originalRel);
            byte[] originalBytes = File.ReadAllBytes(originalFull);

            foreach (var (mode, modeName, dictSize, dictBytes) in AllCombinations)
            {
                var options = new BlastCompressOptions
                {
                    LiteralMode = mode,
                    DictionarySize = dictSize
                };

                byte[] compressed = BlastCodec.Compress(originalBytes, options);
                string variant = $"{modeName}-{dictBytes}";
                string encRatio = originalBytes.Length > 0
                    ? ((double)compressed.Length / originalBytes.Length * 100.0).ToString("F2", CultureInfo.InvariantCulture) + "%"
                    : "n/a";

                string key = $"{originalRel}|{variant}";
                if (referenceSizes.TryGetValue(key, out int refSize))
                {
                    string refRatio = originalBytes.Length > 0
                        ? ((double)refSize / originalBytes.Length * 100.0).ToString("F2", CultureInfo.InvariantCulture) + "%"
                        : "n/a";
                    int delta = compressed.Length - refSize;
                    string deltaPct = refSize > 0
                        ? ((double)delta / refSize * 100.0).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%"
                        : "0.00%";
                    Console.WriteLine(
                        $"{originalRel}	{variant}	{originalBytes.Length}	{compressed.Length}	{encRatio}	{refSize}	{refRatio}	{delta:+#;-#;0}	{deltaPct}");
                }
                else
                {
                    Console.WriteLine(
                        $"{originalRel}	{variant}	{originalBytes.Length}	{compressed.Length}	{encRatio}	-	-	-	-");
                }
            }
        }

        return 0;
    }
}

#endif
