// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System.Globalization;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BlastBenchmarks;

/// <summary>
/// Reports decompression throughput in decimal MB/s (1,000,000 bytes per second)
/// computed from the decompressed payload size and the mean execution time.
/// </summary>
internal sealed class ThroughputColumn : IColumn
{
    public string Id => nameof(ThroughputColumn);
    public string ColumnName => "Throughput";
    public bool AlwaysShow => true;
    public ColumnCategory Category => ColumnCategory.Custom;
    public int PriorityInCategory => 0;
    public bool IsNumeric => true;
    public UnitType UnitType => UnitType.Dimensionless;
    public string Legend => "Decompressed output throughput in MB/s (10^6 bytes/s), calculated from output bytes / mean time";

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase) =>
        GetValue(summary, benchmarkCase, SummaryStyle.Default);

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
    {
        var report = summary[benchmarkCase];
        var statistics = report?.ResultStatistics;
        if (statistics is null || statistics.Mean <= 0)
        {
            return "NA";
        }

        var caseIdObj = benchmarkCase.Parameters[nameof(DecompressBenchmarks.CaseId)];
        if (caseIdObj is not string caseId)
        {
            return "NA";
        }

        int decompressedBytes = CorpusLoader.LoadCase(caseId).DecompressedBytes;
        double seconds = statistics.Mean / 1_000_000_000.0;
        double megabytesPerSecond = (decompressedBytes / 1_000_000.0) / seconds;

        return megabytesPerSecond.ToString("F2", CultureInfo.InvariantCulture) + " MB/s";
    }

    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

    public bool IsAvailable(Summary summary) => true;
}

/// <summary>
/// Reports the uncompressed output size in bytes for each benchmarked corpus case.
/// </summary>
internal sealed class OutputSizeColumn : IColumn
{
    public string Id => nameof(OutputSizeColumn);
    public string ColumnName => "Output";
    public bool AlwaysShow => true;
    public ColumnCategory Category => ColumnCategory.Params;
    public int PriorityInCategory => 1;
    public bool IsNumeric => true;
    public UnitType UnitType => UnitType.Size;
    public string Legend => "Decompressed output size in bytes";

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase) =>
        GetValue(summary, benchmarkCase, SummaryStyle.Default);

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
    {
        var caseIdObj = benchmarkCase.Parameters[nameof(DecompressBenchmarks.CaseId)];
        if (caseIdObj is not string caseId)
        {
            return "NA";
        }

        int decompressedBytes = CorpusLoader.LoadCase(caseId).DecompressedBytes;
        return decompressedBytes.ToString("N0", CultureInfo.InvariantCulture) + " B";
    }

    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

    public bool IsAvailable(Summary summary) => true;
}
