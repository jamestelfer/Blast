// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BlastBenchmarks;

/// <summary>
/// Compares two sets of BenchmarkDotNet JSON reports for <see cref="DecompressBenchmarks"/>, one
/// from a baseline commit and one from the working tree, measured on the same machine. Reads the
/// culture-invariant JSON reports rather than the CSV ones, whose number format and separator
/// follow the machine's locale.
/// </summary>
internal static class BenchmarkComparison
{
    private const string ReportPattern = "*-report-full-compressed.json";

    /// <summary>
    /// Prints a Markdown comparison of <paramref name="baseDir"/> against <paramref name="headDir"/>
    /// (BenchmarkDotNet artifact directories). Returns a non-zero exit code if either directory
    /// holds no decompression results.
    /// </summary>
    public static int Run(string baseDir, string headDir, string label)
    {
        Dictionary<string, Result> baseline;
        Dictionary<string, Result> head;
        JsonElement? environment;
        try
        {
            baseline = Load(baseDir, out _);
            head = Load(headDir, out environment);
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        if (baseline.Count == 0 || head.Count == 0)
        {
            Console.Error.WriteLine($"No DecompressBenchmarks results found in '{baseDir}' or '{headDir}'.");
            return 1;
        }

        if (!baseline.Keys.Intersect(head.Keys).Any())
        {
            Console.Error.WriteLine($"No case was measured in both '{baseDir}' and '{headDir}'.");
            return 1;
        }

        var md = new StringBuilder();
        md.AppendLine(CultureInfo.InvariantCulture, $"### {label}");
        md.AppendLine();
        if (environment is { } env)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"Host: {Describe(env)}");
            md.AppendLine();
        }

        md.AppendLine("| Case | Output | Baseline | This tree | Speedup | Baseline allocated | Allocated |");
        md.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");

        double minSpeedup = double.MaxValue;
        double maxSpeedup = 0;
        string minCase = string.Empty;
        foreach (string caseId in head.Keys.Where(baseline.ContainsKey).OrderBy(id => id, StringComparer.Ordinal))
        {
            int outputBytes = CorpusLoader.GetDecompressedLength(caseId);
            Result before = baseline[caseId];
            Result after = head[caseId];
            double speedup = before.MeanNanoseconds / after.MeanNanoseconds;
            if (speedup < minSpeedup)
            {
                minSpeedup = speedup;
                minCase = caseId;
            }

            maxSpeedup = Math.Max(maxSpeedup, speedup);
            md.AppendLine(CultureInfo.InvariantCulture, $"| `{caseId}` | {outputBytes:N0} B | {Throughput(outputBytes, before):N2} MB/s | {Throughput(outputBytes, after):N2} MB/s | {speedup:F2}× | {before.AllocatedBytes:N0} B | {after.AllocatedBytes:N0} B |");
        }

        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"Speedup ranges from {minSpeedup:F2}× (`{minCase}`) to {maxSpeedup:F2}×.");

        string[] missing = baseline.Keys.Except(head.Keys).Concat(head.Keys.Except(baseline.Keys)).ToArray();
        if (missing.Length > 0)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"Cases measured on one side only: {string.Join(", ", missing)}.");
        }

        Console.Write(md.ToString());
        return 0;
    }

    private static double Throughput(int outputBytes, Result result) =>
        outputBytes / result.MeanNanoseconds * 1_000.0;

    private static string Describe(JsonElement env)
    {
        string Get(string name) =>
            env.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "?"
                : "?";

        return $"{Get("ProcessorName")} ({Get("Architecture")}), {Get("OsVersion")}, {Get("RuntimeVersion")}, "
            + $"SDK {Get("DotNetCliVersion")}, BenchmarkDotNet {Get("BenchmarkDotNetVersion")}";
    }

    private static Dictionary<string, Result> Load(string artifactsDir, out JsonElement? environment)
    {
        environment = null;
        var results = new Dictionary<string, Result>(StringComparer.Ordinal);
        if (!Directory.Exists(artifactsDir))
        {
            return results;
        }

        foreach (string file in Directory.EnumerateFiles(artifactsDir, ReportPattern, SearchOption.AllDirectories))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("HostEnvironmentInfo", out JsonElement env))
            {
                environment = env.Clone();
            }

            foreach (JsonElement benchmark in root.GetProperty("Benchmarks").EnumerateArray())
            {
                if (benchmark.GetProperty("Type").GetString() != nameof(DecompressBenchmarks))
                {
                    continue;
                }

                string? parameters = benchmark.GetProperty("Parameters").GetString();
                const string Prefix = "CaseId=";
                if (parameters is null || !parameters.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                double mean = benchmark.GetProperty("Statistics").GetProperty("Mean").GetDouble();
                long allocated = benchmark.TryGetProperty("Memory", out JsonElement memory)
                    ? memory.GetProperty("BytesAllocatedPerOperation").GetInt64()
                    : 0;
                string caseId = parameters.Substring(Prefix.Length);
                if (results.ContainsKey(caseId))
                {
                    // BenchmarkDotNet omits the job from Parameters, so several jobs would collide here.
                    throw new InvalidDataException(
                        $"Case '{caseId}' appears more than once in '{artifactsDir}'; compare one job at a time.");
                }

                results[caseId] = new Result(mean, allocated);
            }
        }

        return results;
    }

    private sealed record Result(double MeanNanoseconds, long AllocatedBytes);
}
