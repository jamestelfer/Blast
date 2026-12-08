// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System.Reflection;
using System.Runtime.Versioning;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BlastBenchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 3 && string.Equals(args[0], "--compare-decompress", StringComparison.Ordinal))
        {
            return BenchmarkComparison.Run(args[1], args[2], args.Length >= 4 ? args[3] : "Decompression");
        }

#if !BLAST_NETSTANDARD20
        if (args.Length >= 2 && string.Equals(args[0], "--encode-corpus", StringComparison.Ordinal))
        {
            return CorpusEncoderTool.EncodeCorpusToDirectory(args[1]);
        }

        if (args.Length >= 1 && string.Equals(args[0], "--compression-ratios", StringComparison.Ordinal))
        {
            return CorpusEncoderTool.PrintCompressionRatios();
        }
#endif

        bool hasJobArg = HasOption(args, "-j", "--job");
        bool hasFilterOrListOrHelp = HasOption(
            args,
            "-f",
            "--filter",
            "--list",
            "--info",
            "--help",
            "--version",
            "--allCategories",
            "--anyCategories",
            "--attribute");

        var effectiveArgs = hasFilterOrListOrHelp
            ? args
            : ["--filter", "*", .. args];

        string? blastTargetFramework = Environment.GetEnvironmentVariable("BlastTargetFramework");
        string blastTfm = typeof(Blast.BlastDecoder).Assembly
            .GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName ?? "unknown";
        Console.WriteLine($"Blast assembly target framework: {blastTfm}");

        var config = CreateConfig(includeDefaultJob: !hasJobArg, blastTargetFramework);
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(effectiveArgs, config);
        return 0;
    }

    private static bool HasOption(string[] args, params string[] names)
    {
        foreach (string arg in args)
        {
            foreach (string name in names)
            {
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IConfig CreateConfig(bool includeDefaultJob, string? blastTargetFramework)
    {
        // DefaultConfig.Instance already includes MarkdownExporter.GitHub and CsvExporter.Default.
        var config = DefaultConfig.Instance
            .WithSummaryStyle(SummaryStyle.Default.WithMaxParameterColumnWidth(40))
            .AddColumn(new OutputSizeColumn())
            .AddColumn(new ThroughputColumn());

        if (includeDefaultJob)
        {
            // Configure a default job that produces statistically stable measurements
            // while keeping a full corpus run well within 15 minutes on a 4-core arm64 host.
            // Omitted when callers pass --job (for example --job short in bench-quick).
            var defaultJob = Job.Default
                .WithId("Baseline")
                .WithWarmupCount(3)
                .WithMinIterationCount(8)
                .WithMaxIterationCount(15);

            config = config.AddJob(defaultJob);
        }

        if (!string.IsNullOrEmpty(blastTargetFramework))
        {
            // Forward BlastTargetFramework to BenchmarkDotNet's generated child harness build
            // for both the default job and CLI-configured jobs (such as --job short).
            config = config.AddJob(
                Job.Default
                    .WithArguments([new MsBuildArgument($"/p:BlastTargetFramework={blastTargetFramework}")])
                    .AsMutator());
        }

        return config;
    }
}
