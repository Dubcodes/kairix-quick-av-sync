using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Kairix.QuickAVSync.Models;
using Kairix.QuickAVSync.Services;

namespace Kairix.QuickAVSync.LipSyncFixtureRunner;

internal static class Program
{
    private const int Width = 640;
    private const int Height = 360;
    private const int FrameRate = 50;
    private const int SampleRate = 48_000;
    private const int Channels = 2;
    private const string ClockDomain = "lipsync-fixture";
    private static readonly NormalizedMouthRegion BaselineRegion = new(.44, .47, .18, .22);

    public static async Task<int> Main(string[] args)
    {
        var input = Value(args, "--input") ?? throw new ArgumentException("--input is required");
        var output = Value(args, "--output") ?? "artifacts/fixture-analysis/lipsync-real";
        if (!File.Exists(input)) throw new FileNotFoundException("Fixture not found", input);
        Directory.CreateDirectory(output);
        RequireTool("ffmpeg");

        var audio = await DecodeAudioAsync(input);
        var results = await AnalyzeBaselineAsync(input, audio);
        WriteBaseline(output, input, results);
        Console.WriteLine($"Lip Sync baseline complete: {Path.GetFullPath(output)}");
        return 0;
    }

    private static async Task<IReadOnlyList<WindowResult>> AnalyzeBaselineAsync(string input, IReadOnlyList<AudioChunk> audio)
    {
        var analyzer = new SpeechLipSyncAnalyzer();
        var arguments = new[] { "-v", "error", "-i", input, "-map", "0:v:0", "-vf", $"scale={Width}:{Height}:flags=area,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "pipe:1" };
        using var process = Start("ffmpeg", arguments);
        var errorTask = process.StandardError.ReadToEndAsync();
        var stream = process.StandardOutput.BaseStream;
        var bytes = new byte[Width * Height];
        var rolling = new Queue<VideoFrame>();
        var output = new List<WindowResult>();
        var frameIndex = 0;
        while (await ReadFrameAsync(stream, bytes))
        {
            var ticks = (long)Math.Round(frameIndex / (double)FrameRate * TimeSpan.TicksPerSecond);
            rolling.Enqueue(new(new(ticks, TimingQuality.StreamTimestamp, ClockDomain, ticks), Width, Height, bytes.ToArray(), frameIndex, NativeSampleIndex: frameIndex));
            while (rolling.Count > FrameRate * 5 + 1) rolling.Dequeue();
            if (frameIndex >= FrameRate * 5 && frameIndex % FrameRate == 0)
            {
                var endSeconds = frameIndex / (double)FrameRate;
                var startSeconds = endSeconds - 5;
                var chunks = SelectAudio(audio, startSeconds, endSeconds);
                var result = await analyzer.AnalyzeAsync(rolling.ToArray(), chunks, BaselineRegion, default, CancellationToken.None);
                output.Add(new(startSeconds, endSeconds, result));
            }
            frameIndex++;
        }
        await process.WaitForExitAsync();
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg video decode failed: {error}");
        return output;
    }

    private static IReadOnlyList<AudioChunk> SelectAudio(IReadOnlyList<AudioChunk> audio, double startSeconds, double endSeconds)
    {
        var start = (long)Math.Round(startSeconds * TimeSpan.TicksPerSecond);
        var end = (long)Math.Round(endSeconds * TimeSpan.TicksPerSecond);
        return audio.Where(chunk => chunk.Timestamp.Ticks100ns + chunk.Duration.Ticks >= start && chunk.Timestamp.Ticks100ns <= end).ToArray();
    }

    private static async Task<IReadOnlyList<AudioChunk>> DecodeAudioAsync(string input)
    {
        var arguments = new[] { "-v", "error", "-i", input, "-map", "0:a:0", "-f", "f32le", "-acodec", "pcm_f32le", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", Channels.ToString(CultureInfo.InvariantCulture), "pipe:1" };
        using var process = Start("ffmpeg", arguments);
        var errorTask = process.StandardError.ReadToEndAsync();
        using var memory = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(memory);
        await process.WaitForExitAsync();
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg audio decode failed: {error}");
        var samples = MemoryMarshal.Cast<byte, float>(memory.ToArray()).ToArray();
        var chunks = new List<AudioChunk>();
        const int chunkFrames = 4_800;
        var totalFrames = samples.Length / Channels;
        for (var first = 0; first < totalFrames; first += chunkFrames)
        {
            var frames = Math.Min(chunkFrames, totalFrames - first);
            var owned = new float[frames * Channels];
            Array.Copy(samples, first * Channels, owned, 0, owned.Length);
            var ticks = (long)Math.Round(first / (double)SampleRate * TimeSpan.TicksPerSecond);
            chunks.Add(new(new(ticks, TimingQuality.StreamTimestamp, ClockDomain, ticks), owned, SampleRate, Channels));
        }
        return chunks;
    }

    private static void WriteBaseline(string output, string input, IReadOnlyList<WindowResult> windows)
    {
        var csv = new StringBuilder("startSeconds,endSeconds,accepted,rejectionReason,bestRawLagMs,bestCorrectedLagMs,bestScore,competingScore,correlationMargin,visualEvents,audioEvents,matchedMarkers,aggregateOffsetMs,confidence,spreadMs,runtimeMs\n");
        foreach (var window in windows)
        {
            var result = window.Analysis;
            csv.AppendLine(string.Join(',', F(window.Start), F(window.End), result.HasEstimate ? "true" : "false", Csv(Reason(result)),
                F(result.BestRawLagMilliseconds), F(result.BestCorrectedLagMilliseconds), F(result.BestCorrelationScore), F(result.CompetingCorrelationScore),
                F(result.CorrelationMargin), result.VisualEventCount, result.AudioEventCount, result.Markers.Count, F(result.Result?.SignedMilliseconds),
                F(result.Confidence), F(result.SpreadMilliseconds), F(result.Runtime.TotalMilliseconds)));
        }
        File.WriteAllText(Path.Combine(output, "baseline-windows.csv"), csv.ToString());

        var accepted = windows.Where(item => item.Analysis.HasEstimate).ToArray();
        var rejected = windows.Count - accepted.Length;
        var ambiguous = windows.Count(item => item.Analysis.Status.Contains("Ambiguous correlation peaks", StringComparison.Ordinal));
        var catastrophic = accepted.Count(item => Math.Abs(item.Analysis.Result!.SignedMilliseconds) >= 150);
        var values = accepted.Select(item => item.Analysis.Result!.SignedMilliseconds).OrderBy(value => value).ToArray();
        var report = $"""
            # Real Lip Sync fixture baseline

            Generated with the untouched `SpeechLipSyncAnalyzer` at commit `649c5b068dd6cfd6f573b12142c0fc65981d3c3b`.

            - Fixture: `{Path.GetFileName(input)}` (ignored; not tracked)
            - Windowing: five seconds, one-second step
            - Analysis raster: {Width}×{Height} at {FrameRate} fps
            - Normalized mouth/jaw ROI: X {BaselineRegion.X:0.000}, Y {BaselineRegion.Y:0.000}, W {BaselineRegion.Width:0.000}, H {BaselineRegion.Height:0.000}
            - Windows: {windows.Count}
            - Accepted: {accepted.Length} ({Percent(accepted.Length, windows.Count)})
            - Rejected: {rejected} ({Percent(rejected, windows.Count)})
            - Ambiguous-correlation rejections: {ambiguous} ({Percent(ambiguous, windows.Count)})
            - Catastrophic accepted aliases (absolute result >=150 ms): {catastrophic} ({Percent(catastrophic, Math.Max(1, accepted.Length))} of accepted)
            - Accepted result distribution: {Distribution(values)}

            `baseline-windows.csv` contains the per-window evidence requested by the development brief.
            """;
        File.WriteAllText(Path.Combine(output, "baseline-report.md"), report);
    }

    private static string Reason(LipSyncAnalysisResult result) => result.HasEstimate ? "" : result.Status.Replace("NOT ENOUGH LIP-SYNC EVIDENCE · ", "", StringComparison.Ordinal);
    private static string Distribution(IReadOnlyList<double> values) => values.Count == 0 ? "none" : $"min {values[0]:+0.0;-0.0;0.0} ms; p25 {Quantile(values, .25):+0.0;-0.0;0.0}; median {Quantile(values, .5):+0.0;-0.0;0.0}; p75 {Quantile(values, .75):+0.0;-0.0;0.0}; max {values[^1]:+0.0;-0.0;0.0}";
    private static double Quantile(IReadOnlyList<double> sorted, double fraction) => sorted[(int)Math.Round((sorted.Count - 1) * fraction)];
    private static string Percent(int count, int total) => total == 0 ? "0.0%" : (count / (double)total).ToString("P1", CultureInfo.InvariantCulture);
    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static string F(double? value) => value?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
    private static string? Value(string[] args, string name) { var index = Array.IndexOf(args, name); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null; }

    private static void RequireTool(string command)
    {
        using var process = Start(command, ["-version"]); process.StandardOutput.ReadLine(); process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"Required development tool is unavailable: {command}");
    }

    private static Process Start(string fileName, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}");
    }

    private static async Task<bool> ReadFrameAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0) return offset == 0 ? false : throw new EndOfStreamException("Partial raw frame");
            offset += read;
        }
        return true;
    }

    private sealed record WindowResult(double Start, double End, LipSyncAnalysisResult Analysis);
}
