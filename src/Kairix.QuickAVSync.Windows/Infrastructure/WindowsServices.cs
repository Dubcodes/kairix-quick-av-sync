using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using Kairix.QuickAVSync.Capture;
using Kairix.QuickAVSync.Models;
using Kairix.QuickAVSync.Services;

namespace Kairix.QuickAVSync.Windows.Infrastructure;

public sealed class SettingsService(string? path = null) : IDisposable
{
    private readonly object _settingsGate = new();
    private Timer? _saveTimer;
    private AppSettings? _pending;
    public string Path { get; } = path ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kairix", "QuickAVSync", "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public AppSettings Load() { try { return Sanitize(File.Exists(Path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Options) ?? new() : new()); } catch { return new(); } }
    public void Save(AppSettings value)
    {
        lock (_settingsGate) { _pending = null; _saveTimer?.Change(Timeout.Infinite, Timeout.Infinite); Write(Sanitize(value)); }
    }
    public void ScheduleSave(AppSettings value, TimeSpan? delay = null)
    {
        lock (_settingsGate)
        {
            _pending = Sanitize(value);
            _saveTimer ??= new Timer(_ => TryFlushPending(), null, Timeout.Infinite, Timeout.Infinite);
            _saveTimer.Change(delay ?? TimeSpan.FromMilliseconds(300), Timeout.InfiniteTimeSpan);
        }
    }
    public void FlushPending()
    {
        lock (_settingsGate)
        {
            if (_pending is null) return;
            var value = _pending; _saveTimer?.Change(Timeout.Infinite, Timeout.Infinite); Write(value); _pending = null;
        }
    }
    private void TryFlushPending()
    {
        try { FlushPending(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private void Write(AppSettings clean)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(clean, Options));
    }
    private static AppSettings Sanitize(AppSettings value)
    {
        var themes = new HashSet<string>(["Graphite", "Midnight", "Light", "High Contrast", "Synthwave", "Terminal", "Solar Flare"], StringComparer.Ordinal);
        var audioStyles = new HashSet<string>(["Centered Fill", "Centered Bars", "Centered Line", "Peak Fill", "Peak Bars", "Peak Line"], StringComparer.Ordinal);
        return new AppSettings
        {
            LastDeviceId = value.LastDeviceId, LastDeviceName = value.LastDeviceName,
            AutoDetect = value.AutoDetect, AutoSpike = value.AutoSpike, AutoVisual = value.AutoVisual,
            VisualDetector = Enum.IsDefined(value.VisualDetector) ? value.VisualDetector : VisualDetectorKind.HumanClap,
            AnalysisMode = value.AnalysisMode == AnalysisModeKind.HumanClap && value.VisualDetector == VisualDetectorKind.FlashTestSignal
                ? AnalysisModeKind.FlashTestSignal : Enum.IsDefined(value.AnalysisMode) ? value.AnalysisMode : AnalysisModeKind.HumanClap,
            AutoLipSync = value.AutoLipSync,
            VisualSensitivity = Math.Clamp(value.VisualSensitivity, 0, 100), AudioSensitivity = Math.Clamp(value.AudioSensitivity, 0, 100), RollingBufferSeconds = Math.Clamp(value.RollingBufferSeconds, 1, 30),
            SessionHistoryDepth = value.SessionHistoryDepth switch { 5 => 5, 10 => 10, 20 => 20, _ => 3 },
            ShowAllCaptureModes = value.ShowAllCaptureModes,
            WorkWindowMilliseconds = Math.Clamp(value.WorkWindowMilliseconds, 50, 2000),
            DetectionWidth = value.DetectionWidth is > 0 and <= 8192 ? value.DetectionWidth : 640,
            DetectionHeight = value.DetectionHeight is > 0 and <= 4320 ? value.DetectionHeight : 360,
            ReviewWidth = value.ReviewWidth is > 0 and <= 8192 ? value.ReviewWidth : 160,
            ReviewHeight = value.ReviewHeight is > 0 and <= 4320 ? value.ReviewHeight : 90,
            Theme = themes.Contains(value.Theme ?? "") ? value.Theme! : "Light",
            AudioDisplayStyle = audioStyles.Contains(WaveformDisplayTransform.NormalizeStyle(value.AudioDisplayStyle)) ? WaveformDisplayTransform.NormalizeStyle(value.AudioDisplayStyle) : "Centered Fill",
            AudioDisplayAmplitude = WaveformDisplayTransform.NormalizeAmplitude(value.AudioDisplayAmplitude),
            SettingsPanelExpanded = value.SettingsPanelExpanded,
            NativeFormatByDevice = new(value.NativeFormatByDevice ?? new(), StringComparer.Ordinal),
            ReconstructFieldsByDevice = new(value.ReconstructFieldsByDevice ?? new(), StringComparer.Ordinal),
            ReconstructionFieldOrderByDevice = new(value.ReconstructionFieldOrderByDevice ?? new(), StringComparer.Ordinal),
            VideoTimingOffsetOverridesMilliseconds = new((value.VideoTimingOffsetOverridesMilliseconds ?? new())
                .Where(pair => double.IsFinite(pair.Value) && pair.Value is >= -5000 and <= 5000)
                .ToDictionary(pair => pair.Key, pair => pair.Value), StringComparer.Ordinal),
            MouthRegionByDevice = new((value.MouthRegionByDevice ?? new())
                .ToDictionary(pair => pair.Key, pair => pair.Value.Normalize()), StringComparer.Ordinal)
        };
    }
    public void Dispose() { FlushPending(); lock (_settingsGate) { _saveTimer?.Dispose(); _saveTimer = null; } }
}

public sealed record MemoryStatus(ulong TotalBytes, ulong AvailableBytes, long ProcessBytes)
{
    public ulong SystemUsedBytes => TotalBytes >= AvailableBytes ? TotalBytes - AvailableBytes : 0;
    public ulong ProcessUsedBytes => (ulong)Math.Clamp(ProcessBytes, 0, (long)Math.Min(SystemUsedBytes, long.MaxValue));
    public ulong OtherSystemUsedBytes => SystemUsedBytes >= ProcessUsedBytes ? SystemUsedBytes - ProcessUsedBytes : 0;
}

public sealed class MemoryStatusService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MemoryStatusEx { public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>(); public uint Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx status);
    public MemoryStatus Get()
    {
        var status = new MemoryStatusEx();
        if (!GlobalMemoryStatusEx(status)) return new(0, 0, Process.GetCurrentProcess().WorkingSet64);
        return new(status.TotalPhys, status.AvailPhys, Process.GetCurrentProcess().WorkingSet64);
    }
}

public sealed class AppLogger : IDiagnosticSink, IDisposable
{
    private readonly string _path;
    private readonly Channel<string> _lines;
    private readonly Task _writerTask;
    private int _disposed;

    public AppLogger(string? path = null)
    {
        _path = path ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kairix", "QuickAVSync", "logs", "current.log");
        _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(1024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public string Path => _path;
    public void Write(string message) => Write("app", message);
    public void Write(string category, string message)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _lines.Writer.TryWrite($"{DateTimeOffset.Now:O} [{category}] {message}");
    }

    private async Task WriteLoopAsync()
    {
        var batch = new List<string>(64);
        await foreach (var line in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            batch.Add(line);
            while (batch.Count < 256 && _lines.Reader.TryRead(out var next)) batch.Add(next);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                if (File.Exists(_path) && new FileInfo(_path).Length > 1_000_000)
                    File.Move(_path, System.IO.Path.ChangeExtension(_path, ".previous.log"), true);
                await File.AppendAllLinesAsync(_path, batch).ConfigureAwait(false);
            }
            catch { }
            finally { batch.Clear(); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lines.Writer.TryComplete();
        try { _writerTask.GetAwaiter().GetResult(); }
        catch { }
    }
}
