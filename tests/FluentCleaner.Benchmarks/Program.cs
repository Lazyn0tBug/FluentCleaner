using System.Diagnostics;
using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Benchmarks;

// L-5 bench: EnumerateEntries (existing [DllImport] path) vs
// EnumerateEntriesZeroAlloc (new [LibraryImport]+fixed-byte path).
//
// Not BenchmarkDotNet by design -- this is a hand-rolled harness so:
//   - No extra NuGet dependency on a "manual" perf tool that ships
//     outside the test suite.
//   - Numbers come out on every run (no [Benchmark] attribute plumbing).
//   - GC measurement is per-call via GC.GetAllocatedBytesForCurrentThread,
//     which is the exact column we care about for the L-5 claim.
//
// Usage:
//   dotnet run --project tests\FluentCleaner.Benchmarks -- [scales...]
// Default scales: 10000 100000.
//
// Layout: each scale uses ONE directory with N files. Single-dir
// layout stresses the linear FindFirstFile MFT walk, which is the
// realistic worst case for cleanup tools scanning a downloads folder.
//
// Output (P3 / `// L-5: changelog-friendly` -- changelog entry points):
//   All bench output goes through the swappable `Write` delegate. The
//   default sink is the console; tests or future automation can replace
//   it (e.g. with a List<string> capture to feed a CHANGELOG generator)
//   before calling RunBench. Direct Console.WriteLine usage inside this
//   file is reserved for top-level wiring / fatal errors only.

internal static class Program
{
    private static readonly int[] DefaultScales =
        { 10_000, 100_000 };

    private const int WarmupIters = 3;
    private const int MeasureIters = 7;

    // Single output sink for the entire bench. Default Console.WriteLine;
    // tests / automation may substitute (see header note) by reassigning
    // before RunBench.
    public static Action<string> Write = Console.WriteLine;

    public static int Main(string[] args)
    {
        var scales = args.Length == 0
            ? DefaultScales
            : args.Select(int.Parse).ToArray();

        RunBench(scales);
        return 0;
    }

    /// <summary>
    /// Pure compute entry point -- no Console / no args. Tests and
    /// automation call this directly with their own `Write` delegate
    /// assigned. Returns the rows for programmatic consumers.
    /// </summary>
    public static IReadOnlyList<Row> RunBench(int[] scales)
    {
        // Post-D-5: both EnumerateEntries and EnumerateEntriesZeroAlloc
        // route through the same source-gen out WIN32_FIND_DATAW path,
        // so the columns are now method-name labels rather than
        // implementation-flavour labels. The remaining delta is
        // "List materialise vs Action callback per entry" -- both
        // pay the same kernel-call cost.
        Write($"{"files",-10}{"EnumerateEntries ms",-21}{"EnumerateEntriesZeroAlloc ms",-29}" +
              $"{"speedup",-12}{"EnumerateEntries KB",-21}{"EnumerateEntriesZeroAlloc KB",-29}{"KB saved",-12}");
        Write(new string('-', 121));

        var rows = new List<Row>(scales.Length);
        foreach (var totalFiles in scales)
        {
            using var fixture = new TempDir(totalFiles);
            var row = MeasureOne(fixture.Path);
            Write(
                $"{totalFiles,-10}" +
                $"{row.BaselineMsMedian,21:F3}" +
                $"{row.ZeroAllocMsMedian,29:F3}" +
                $"{row.SpeedupRatio,12:F2}x" +
                $"{row.BaselineAllocBytes / 1024.0,21:F1}" +
                $"{row.ZeroAllocAllocBytes / 1024.0,29:F1}" +
                $"{(row.BaselineAllocBytes - row.ZeroAllocAllocBytes) / 1024.0,12:F1}");
            rows.Add(row);
        }
        return rows;
    }

    private static Row MeasureOne(string root)
    {
        var ct = CancellationToken.None;

        // Warmup: run both paths a few times to clear JIT and any
        // first-call source-gen cache work out of the measurement.
        for (int i = 0; i < WarmupIters; i++)
        {
            CountViaBaseline(root, ct);
            CountViaZeroAlloc(root, ct);
        }

        // Measurement: interleaved to spread any GC pauses evenly.
        var baselineTimes = new double[MeasureIters];
        var baselineAlloc = new long[MeasureIters];
        var zeroTimes = new double[MeasureIters];
        var zeroAlloc = new long[MeasureIters];

        for (int i = 0; i < MeasureIters; i++)
        {
            baselineTimes[i] = TimeMs(() => CountViaBaseline(root, ct));
            baselineAlloc[i] = AllocBytes(() => CountViaBaseline(root, ct));

            zeroTimes[i] = TimeMs(() => CountViaZeroAlloc(root, ct));
            zeroAlloc[i] = AllocBytes(() => CountViaZeroAlloc(root, ct));
        }

        return new Row(
            BaselineMsMedian: Median(baselineTimes),
            ZeroAllocMsMedian: Median(zeroTimes),
            BaselineAllocBytes: (long)Median(baselineAlloc.Select(d => (double)d).ToArray()),
            ZeroAllocAllocBytes: (long)Median(zeroAlloc.Select(d => (double)d).ToArray()));
    }

    private static int CountViaBaseline(string root, CancellationToken ct)
    {
        // Existing path: returns IReadOnlyList<FoundEntry>. The
        // caller-side work here is just counting entries; that mirrors
        // a typical "how many files in this dir" call site.
        var entries = Win32Find.EnumerateEntries(root, "*", ct);
        return entries.Count;
    }

    private static int CountViaZeroAlloc(string root, CancellationToken ct)
    {
        // New path: visitor receives one FoundEntry per match.
        // NOTE: a single-underscore identifier '_' as a lambda
        // parameter is treated as a discard in C# 9+, so we name
        // it 'e' instead. The visitor here intentionally touches
        // _.Path.Length so the JIT can't dead-code-eliminate the
        // string materialisation step that we're trying to measure.
        var n = 0;
        Win32Find.EnumerateEntriesZeroAlloc(root, "*", ct, e =>
        {
            _ = e.Path.Length;
            n++;
        });
        return n;
    }

    // --- Measurement helpers ------------------------------------------

    private static double TimeMs(Action a)
    {
        GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        a();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static long AllocBytes(Action a)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        a();
        var after = GC.GetAllocatedBytesForCurrentThread();
        return after - before;
    }

    private static double Median(double[] xs)
    {
        Array.Sort(xs);
        return xs[xs.Length / 2];
    }

    public readonly record struct Row(
        double BaselineMsMedian,
        double ZeroAllocMsMedian,
        long   BaselineAllocBytes,
        long   ZeroAllocAllocBytes)
    {
        public double SpeedupRatio =>
            BaselineMsMedian <= 0 ? 0 : BaselineMsMedian / ZeroAllocMsMedian;
    }

    // --- Fixture ------------------------------------------------------

    private sealed class TempDir : IDisposable
    {
        public string Path { get; }

        public TempDir(int totalFiles)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "FluentCleaner.Bench." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);

            // All files in ONE directory. This is the realistic
            // worst-case for FindFirstFile (a single linear MFT scan)
            // and the typical shape for cleanup tools that scan a
            // downloads folder or temp folder.
            for (int f = 0; f < totalFiles; f++)
            {
                // File.Create + immediate Dispose touches the file
                // without writing any payload -- fastest creation.
                File.Create(System.IO.Path.Combine(Path, $"f{f:00000000}"))
                    .Dispose();
            }
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch { /* ignore; OS will reclaim */ }
        }
    }
}
