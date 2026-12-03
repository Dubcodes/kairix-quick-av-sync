using Kairix.QuickAVSync.Models;
using Kairix.QuickAVSync.Services;
using Kairix.QuickAVSync.Windows.Infrastructure;
using Kairix.QuickAVSync.Windows.Capture;
using Kairix.QuickAVSync.ViewModels;
using Kairix.QuickAVSync.Controls;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Kairix.QuickAVSync.Windows.Tests;

public sealed class ManualReviewTimingPresentationTests
{
    private static readonly FrameTimingAnalysis InvalidTimeline = new FrameTimingAnalyzer().Analyze(
        [Frame(0, 0), Frame(0, 1)], 50);

    [Fact]
    public void AudioCandidateHasExplicitLabelWithoutInventingResult()
    {
        var review = new EventReviewState(T(0), T(0)); review.SetAudioCandidate(T(20));
        Assert.Equal("AUDIO CANDIDATE", ReviewMeasurementPresentation.ResultModeText(null, review.ResultMode));
        Assert.Equal("VISUAL NOT FOUND", ReviewMeasurementPresentation.ResultText(null, review));
        Assert.Equal(0, ReviewMeasurementPresentation.SyncValue(null, review));
    }

    [Fact]
    public void InvalidAutomaticResultRemainsVisibleWithSeparateTimingWarning()
    {
        var review = ReviewWithAuto(80);
        Assert.Equal(ReviewResultMode.Auto, review.ResultMode);
        Assert.Equal("AUDIO LEADS VIDEO BY 80 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(80, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
        Assert.Equal("AUTO RESULT · TIMING WARNING", ReviewMeasurementPresentation.ResultModeText(InvalidTimeline, review.ResultMode));

        ReviewMeasurementPresentation.EnterManualPreview(review);

        Assert.Equal(ReviewResultMode.ManualPreview, review.ResultMode);
        Assert.Equal("AUDIO LEADS VIDEO BY 80 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(80, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
        Assert.Equal("MANUAL PREVIEW · TIMING WARNING", ReviewMeasurementPresentation.ResultModeText(InvalidTimeline, review.ResultMode));
    }

    [Fact]
    public void ManualClapSelectedPointsImmediatelyProducePreviewOnInvalidTimeline()
    {
        var review = new EventReviewState(T(0), T(0));
        review.SetInitialPlayhead(T(-100));
        ReviewMeasurementPresentation.EnterManualPreview(review);

        Assert.Equal(ReviewResultMode.ManualPreview, review.ResultMode);
        Assert.Equal("AUDIO LAGS VIDEO BY 100 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(-100, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
    }

    [Fact]
    public void AudioOnlyReviewActionLeavesAutomaticSuppressionAndUpdatesSelectedDifference()
    {
        var review = ReviewWithAuto(80);
        ReviewMeasurementPresentation.EnterManualPreview(review);
        review.MoveAudioMark(25, 300);

        Assert.Equal(ReviewResultMode.ManualPreview, review.ResultMode);
        Assert.Equal("AUDIO LEADS VIDEO BY 55 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(55, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
    }

    [Fact]
    public void VideoAndAudioMovementUpdateManualPreviewDespiteInvalidTimeline()
    {
        var review = ReviewWithAuto(80);
        review.MovePlayhead(T(-100));
        Assert.Equal("AUDIO LAGS VIDEO BY 100 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(-100, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));

        review.MoveAudioMark(25, 300);
        Assert.Equal("AUDIO LAGS VIDEO BY 125 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(-125, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
    }

    [Fact]
    public void ManualVisualCommitRetainsSelectedMeasurementOnInvalidTimeline()
    {
        var review = ReviewWithAuto(80);
        review.MovePlayhead(T(45));
        review.CommitManualVisual();

        Assert.Equal(ReviewResultMode.ManualResult, review.ResultMode);
        Assert.Equal("AUDIO LEADS VIDEO BY 45 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(45, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
        Assert.True(review.TryFinalize(out var result));
        Assert.Equal(45, result!.SignedMilliseconds);
    }

    [Fact]
    public void IntegrityWarningRemainsIndependentOfManualMeasurement()
    {
        var review = ReviewWithAuto(60);
        ReviewMeasurementPresentation.EnterManualPreview(review);

        Assert.Equal(InvalidTimeline.Status, ReviewMeasurementPresentation.TimelineIntegrityText(InvalidTimeline));
        Assert.Contains("INVALID", ReviewMeasurementPresentation.TimelineIntegrityText(InvalidTimeline));
        Assert.Equal("AUDIO LEADS VIDEO BY 60 ms", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
    }

    [Fact]
    public void UncorrelatedSelectedPointsStillRefuseNumericMeasurement()
    {
        var audio = new MediaTimestamp(0, TimingQuality.StreamTimestamp, "audio-clock");
        var video = new MediaTimestamp(800_000, TimingQuality.StreamTimestamp, "video-clock");
        var review = new EventReviewState(audio, audio);
        review.MovePlayhead(video);

        Assert.Equal("TIMING DOMAINS NOT CORRELATED", ReviewMeasurementPresentation.ResultText(InvalidTimeline, review));
        Assert.Equal(0, ReviewMeasurementPresentation.SyncValue(InvalidTimeline, review));
        Assert.False(review.TryFinalize(out _));
    }

    [Fact]
    public void ValidAutomaticResultPresentationIsUnchanged()
    {
        var valid = new FrameTimingAnalyzer().Analyze([Frame(0, 0), Frame(200_000, 1), Frame(400_000, 2)], 50);
        var review = ReviewWithAuto(40);

        Assert.True(valid.TimingValid);
        Assert.Equal("AUDIO LEADS VIDEO BY 40 ms", ReviewMeasurementPresentation.ResultText(valid, review));
        Assert.Equal(40, ReviewMeasurementPresentation.SyncValue(valid, review));
    }

    private static EventReviewState ReviewWithAuto(double visualMilliseconds)
    {
        var review = new EventReviewState(T(0), T(0));
        var frame = Frame((long)Math.Round(visualMilliseconds * 10_000), 1);
        review.SetAutoCandidate(new(frame.Timestamp, frame.TemporalIndex, .9, 1, frame));
        return review;
    }

    private static VideoFrame Frame(long ticks, int index) => new(new(ticks, TimingQuality.StreamTimestamp), 1, 1, [0], index);
    private static MediaTimestamp T(double milliseconds) => new((long)Math.Round(milliseconds * 10_000), TimingQuality.StreamTimestamp);
}

public sealed class MainViewModelHistoryIntegrationTests
{
    [Fact]
    public void AcceptedNormalAutomaticEventIsRetainedByTheViewModelPath() => RunSta(async () =>
    {
        var (viewModel, directory) = CreateViewModel();
        try
        {
            var scenario = AutomaticScenario(validTimeline: true, eventTicks: 0);
            FinalizeThroughViewModel(viewModel, scenario);

            var retained = Assert.Single(viewModel.RecentResults);
            Assert.NotNull(retained.Snapshot);
            Assert.True(retained.Snapshot!.Timeline!.TimingValid);
            Assert.Equal(scenario.Review.CurrentResult, retained.Result);
            Assert.Equal(.91, retained.Confidence);
        }
        finally { await viewModel.DisposeAsync(); Directory.Delete(directory, true); }
    });

    [Fact]
    public void ThreeTimingWarningAutomaticEventsRemainVisibleInBoundedHistory() => RunSta(async () =>
    {
        var (viewModel, directory) = CreateViewModel();
        try
        {
            for (var index = 0; index < 3; index++) FinalizeThroughViewModel(viewModel, AutomaticScenario(validTimeline: false, eventTicks: index * 1_000_000));

            Assert.Equal(3, viewModel.RecentResults.Count);
            Assert.All(viewModel.RecentResults, retained => Assert.False(retained.Snapshot!.Timeline!.TimingValid));
        }
        finally { await viewModel.DisposeAsync(); Directory.Delete(directory, true); }
    });

    [Fact]
    public void HistoryCommandRestoresWarningSnapshotEntersHoldAndDoesNotDuplicate() => RunSta(async () =>
    {
        var (viewModel, directory) = CreateViewModel();
        try
        {
            var scenario = AutomaticScenario(validTimeline: false, eventTicks: 4_000_000);
            FinalizeThroughViewModel(viewModel, scenario);
            var retained = Assert.Single(viewModel.RecentResults);
            var originalBytes = retained.Snapshot!.Frames[0].Luma.ToArray();
            scenario.Frames[0].Luma[0] = 255;
            scenario.Waveform[0] = 99;
            scenario.FrameTicks[0] = 99;

            viewModel.SelectHistoryCommand.Execute(retained);

            Assert.True(viewModel.IsHold);
            Assert.True(viewModel.IsInReview);
            Assert.Equal("HISTORY REVIEW · TIMING WARNING", viewModel.ResultModeText);
            Assert.Equal(retained.Result, viewModel.CurrentResult);
            Assert.Equal(retained.RawResult, viewModel.CurrentRawResult);
            Assert.Equal(retained.Confidence, retained.Snapshot.AutoCandidate.Confidence);
            Assert.Equal(VisualDetectorKind.FlashTestSignal, retained.Snapshot.AutoCandidate.Trace!.DetectorKind);
            Assert.Equal(originalBytes, retained.Snapshot.Frames[0].Luma);
            Assert.NotEqual(99, viewModel.Waveform[0]);
            Assert.NotEqual(99, viewModel.ReviewFrameTicks[0]);
            Assert.False(ReviewTimeline.AcceptsAutomaticEvents(viewModel.AutoDetect, viewModel.AutoSpike, viewModel.IsHold, false));
            Assert.Single(viewModel.RecentResults);

            viewModel.ResumeLiveCommand.Execute(null);
            Assert.False(viewModel.IsInReview);
            Assert.True(viewModel.IsHold);
            viewModel.IsHold = false;
            Assert.True(ReviewTimeline.AcceptsAutomaticEvents(viewModel.AutoDetect, viewModel.AutoSpike, viewModel.IsHold, false));
            Assert.Single(viewModel.RecentResults);
        }
        finally { await viewModel.DisposeAsync(); Directory.Delete(directory, true); }
    });

    [Fact]
    public void LipSyncHistoryRestoresCapturedRawCorrectedTimingAndMarkersExactly() => RunSta(async () =>
    {
        var (viewModel, directory) = CreateViewModel();
        try
        {
            var reference = new MediaTimestamp(1_000_000, TimingQuality.StreamTimestamp, "test");
            var audio = reference with { Ticks100ns = 1_200_000 };
            var visual = reference with { Ticks100ns = 1_800_000 };
            var marker = new LipSyncMarker(audio, visual, 40, .83, true, 0, .8, .9, 60, 200_000, VideoTimingOffsetSource.Manual);
            var analysis = new LipSyncAnalysisResult(new(40, "AUDIO LEADS VIDEO BY 40 ms"), [marker], .83, 0, "Estimated Lip Sync", TimeSpan.FromMilliseconds(4),
                new(60, "AUDIO LEADS VIDEO BY 60 ms"), 200_000, VideoTimingOffsetSource.Manual, 60, 40, .9, .2, .7, 2, 3, 2, 2, 0, 5000);
            var frame = new VideoFrame(visual, 1, 1, [7], 0);
            var snapshot = LipSyncHistorySnapshotFactory.Create(reference, [frame], [.1f, .4f], [80d], analysis);
            var retained = new SessionResult(DateTime.Now, analysis.Result!, analysis.Confidence, analysis.RawResult, 20,
                VideoTimingOffsetSource.Manual, LipSyncSnapshot: snapshot, AnalysisLabel: "Lip Sync");

            viewModel.SelectHistoryCommand.Execute(retained);

            Assert.True(viewModel.IsHold);
            Assert.True(viewModel.IsInReview);
            Assert.Equal(analysis.Result, viewModel.CurrentResult);
            Assert.Equal(analysis.RawResult, viewModel.CurrentRawResult);
            Assert.Equal("LIP SYNC CONFIDENCE", viewModel.ConfidenceHeading);
            Assert.Equal("83%", viewModel.ConfidenceText);
            Assert.Equal(marker, Assert.Single(viewModel.LipSyncMarkers));
            Assert.Equal(snapshot.Waveform, viewModel.Waveform);
            Assert.Equal(snapshot.FrameTicks, viewModel.ReviewFrameTicks);
            Assert.Contains("-20.0 ms", viewModel.TimingCorrectionText);
            Assert.Contains("manual profile override", viewModel.TimingCorrectionText);
        }
        finally { await viewModel.DisposeAsync(); Directory.Delete(directory, true); }
    });

    [Fact]
    public void HistoryDepthOptionsPersistAndShrinkImmediatelyWithoutMediaSerialization() => RunSta(async () =>
    {
        var (viewModel, directory) = CreateViewModel();
        try
        {
            Assert.Equal(new[] { 3, 5, 10, 20 }, viewModel.SessionHistoryDepths);
            viewModel.SessionHistoryDepth = 20;
            Assert.Equal(20, viewModel.SessionHistoryDepth);
            viewModel.SessionHistoryDepth = 10;
            for (var index = 0; index < 10; index++) FinalizeThroughViewModel(viewModel, AutomaticScenario(validTimeline: false, eventTicks: index * 1_000_000));
            Assert.Equal(10, viewModel.RecentResults.Count);

            viewModel.SessionHistoryDepth = 5;
            Assert.Equal(5, viewModel.RecentResults.Count);
            viewModel.SessionHistoryDepth = 3;
            Assert.Equal(3, viewModel.RecentResults.Count);

            await viewModel.DisposeAsync();
            var json = File.ReadAllText(Path.Combine(directory, "settings.json"));
            Assert.Contains("\"SessionHistoryDepth\": 3", json);
            Assert.DoesNotContain("Waveform", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Snapshot", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Frames", json, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(directory, true); }
    });

    private static (MainViewModel ViewModel, string Directory) CreateViewModel()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "viewmodel-test-state", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var settings = new SettingsService(Path.Combine(directory, "settings.json"));
        var logger = new AppLogger(Path.Combine(directory, "current.log"));
        return (new MainViewModel(settings, logger, [], applyTheme: false), directory);
    }

    private static AutomaticHistoryScenario AutomaticScenario(bool validTimeline, long eventTicks)
    {
        VideoFrame[] frames = validTimeline
            ? [Frame(eventTicks, 0, 10), Frame(eventTicks + 200_000, 1, 20), Frame(eventTicks + 400_000, 2, 30)]
            : [Frame(eventTicks, 0, 10), Frame(eventTicks, 1, 20)];
        var timeline = new FrameTimingAnalyzer().Analyze(frames, 50);
        Assert.Equal(validTimeline, timeline.TimingValid);
        var reference = new MediaTimestamp(eventTicks, TimingQuality.StreamTimestamp);
        var review = new EventReviewState(reference, reference, new(50_000, VideoTimingOffsetSource.Manual));
        var candidateFrame = frames[Math.Min(1, frames.Length - 1)];
        review.SetAutoCandidate(new(candidateFrame.Timestamp, candidateFrame.TemporalIndex, .91, .8, candidateFrame,
            new(0, 1, 2, .7, .8, .9, DetectorKind: VisualDetectorKind.FlashTestSignal, CandidateMargin: .4)));
        return new(review, frames, [0.1f, 0.5f, 0.2f], [0d, 20d, 40d], timeline);
    }

    private static void FinalizeThroughViewModel(MainViewModel viewModel, AutomaticHistoryScenario scenario)
    {
        SetField(viewModel, "_review", scenario.Review);
        SetField(viewModel, "_reviewFrames", scenario.Frames);
        SetField(viewModel, "_waveform", scenario.Waveform);
        SetField(viewModel, "_reviewFrameTicks", scenario.FrameTicks);
        SetField(viewModel, "_timelineAnalysis", scenario.Timeline);
        SetField(viewModel, "_isReview", true);
        typeof(MainViewModel).GetMethod("FinalizeCurrentEvent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, null);
    }

    private static void SetField(MainViewModel viewModel, string name, object value) =>
        typeof(MainViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewModel, value);

    private static VideoFrame Frame(long ticks, int index, byte luma) =>
        new(new(ticks, TimingQuality.StreamTimestamp), 1, 1, [luma], index);

    private static void RunSta(Func<Task> action)
    {
        Exception? exception = null;
        var thread = new Thread(() => { try { action().GetAwaiter().GetResult(); } catch (Exception failure) { exception = failure; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (exception is not null) ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private sealed record AutomaticHistoryScenario(
        EventReviewState Review,
        VideoFrame[] Frames,
        float[] Waveform,
        double[] FrameTicks,
        FrameTimingAnalysis Timeline);
}

public sealed class SettingsTests
{
    [Fact]
    public void LoggerFlushesItsBoundedBackgroundQueueOnDispose()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "logger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "current.log");
            using (var logger = new AppLogger(path))
            {
                logger.Write("capture.samples", "callback-safe diagnostic");
                logger.Write("shutdown", "flush marker");
            }
            var content = File.ReadAllText(path);
            Assert.Contains("callback-safe diagnostic", content);
            Assert.Contains("flush marker", content);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact] public void RoundTripsOnlyAllowedConfiguration()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { using var service = new SettingsService(path); service.Save(new() { LastDeviceId = "device", AutoDetect = false, VisualDetector = VisualDetectorKind.FlashTestSignal, VisualSensitivity = 77, AudioSensitivity = 68, SessionHistoryDepth = 10, RollingBufferSeconds = 12, DetectionWidth = 960, DetectionHeight = 540, ReviewWidth = 480, ReviewHeight = 270, Theme = "Solar Flare", AudioDisplayStyle = "Filled Peaks", AudioDisplayAmplitude = "dB · 96 dB", SettingsPanelExpanded = false, NativeFormatByDevice = new() { ["device"] = "1920x1080|30000/1001|p|Nv12" }, ReconstructFieldsByDevice = new() { ["device"] = true }, ReconstructionFieldOrderByDevice = new() { ["device"] = "bottom" }, VideoTimingOffsetOverridesMilliseconds = new() { ["profile"] = 18.5 } }); var loaded = service.Load(); Assert.Equal("device", loaded.LastDeviceId); Assert.False(loaded.AutoDetect); Assert.Equal(VisualDetectorKind.FlashTestSignal, loaded.VisualDetector); Assert.Equal(77, loaded.VisualSensitivity); Assert.Equal(68, loaded.AudioSensitivity); Assert.Equal(10, loaded.SessionHistoryDepth); Assert.Equal(12, loaded.RollingBufferSeconds); Assert.Equal((960, 540), (loaded.DetectionWidth, loaded.DetectionHeight)); Assert.Equal((480, 270), (loaded.ReviewWidth, loaded.ReviewHeight)); Assert.Equal("Solar Flare", loaded.Theme); Assert.Equal("Peak Fill", loaded.AudioDisplayStyle); Assert.Equal("dB · 96 dB", loaded.AudioDisplayAmplitude); Assert.False(loaded.SettingsPanelExpanded); Assert.Equal("1920x1080|30000/1001|p|Nv12", loaded.NativeFormatByDevice["device"]); Assert.True(loaded.ReconstructFieldsByDevice["device"]); Assert.Equal("bottom", loaded.ReconstructionFieldOrderByDevice["device"]); Assert.Equal(18.5, loaded.VideoTimingOffsetOverridesMilliseconds["profile"]); var json = File.ReadAllText(path); Assert.Contains("\"SessionHistoryDepth\": 10", json); Assert.DoesNotContain("waveform", json, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("Snapshot", json, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("Frames", json, StringComparison.OrdinalIgnoreCase); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void MissingDetectorSettingDefaultsToHumanClap()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { File.WriteAllText(path, "{\"VisualSensitivity\":65}"); using var service = new SettingsService(path); Assert.Equal(VisualDetectorKind.HumanClap, service.Load().VisualDetector); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Theory]
    [InlineData(VisualDetectorKind.HumanClap)]
    [InlineData(VisualDetectorKind.FlashTestSignal)]
    public void DetectorSelectionPersists(VisualDetectorKind detector)
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { using var service = new SettingsService(path); service.Save(new() { VisualDetector = detector }); Assert.Equal(detector, service.Load().VisualDetector); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void DetectorSelectionPersistsWithoutChangingTimingOrReconstructionProfiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try
        {
            using (var service = new SettingsService(path)) service.Save(new() { VisualDetector = VisualDetectorKind.FlashTestSignal, ReconstructFieldsByDevice = new() { ["device"] = true }, ReconstructionFieldOrderByDevice = new() { ["device"] = "bottom" }, VideoTimingOffsetOverridesMilliseconds = new() { ["profile"] = 20 } });
            using var restored = new SettingsService(path); var settings = restored.Load();
            Assert.Equal(VisualDetectorKind.FlashTestSignal, settings.VisualDetector); Assert.True(settings.ReconstructFieldsByDevice["device"]); Assert.Equal("bottom", settings.ReconstructionFieldOrderByDevice["device"]); Assert.Equal(20, settings.VideoTimingOffsetOverridesMilliseconds["profile"]);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact] public void DebouncedSaveWritesOnlyTheLatestPendingSnapshotWhenFlushed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { using var service = new SettingsService(path); service.ScheduleSave(new() { VisualSensitivity = 20 }, TimeSpan.FromSeconds(30)); service.ScheduleSave(new() { VisualSensitivity = 81 }, TimeSpan.FromSeconds(30)); Assert.False(File.Exists(path)); service.FlushPending(); Assert.Equal(81, service.Load().VisualSensitivity); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void ReconstructionProfilesSurviveRestartAndRemainDeviceScoped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try
        {
            using (var service = new SettingsService(path)) service.Save(new()
            {
                NativeFormatByDevice = new() { ["magewell"] = "1920x1080|25/1|p|Yuy2", ["other"] = "1920x1080|50/1|p|Nv12" },
                ReconstructFieldsByDevice = new() { ["magewell"] = true, ["other"] = false },
                ReconstructionFieldOrderByDevice = new() { ["magewell"] = "bottom", ["other"] = "top" }
            });
            using var restored = new SettingsService(path); var settings = restored.Load();
            Assert.Equal("1920x1080|25/1|p|Yuy2", settings.NativeFormatByDevice["magewell"]); Assert.True(settings.ReconstructFieldsByDevice["magewell"]); Assert.Equal("bottom", settings.ReconstructionFieldOrderByDevice["magewell"]);
            Assert.False(settings.ReconstructFieldsByDevice["other"]); Assert.Equal("top", settings.ReconstructionFieldOrderByDevice["other"]);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void ExplicitlyDisablingReconstructionPersistsAcrossRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try
        {
            using (var service = new SettingsService(path)) service.Save(new() { ReconstructFieldsByDevice = new() { ["magewell"] = false }, ReconstructionFieldOrderByDevice = new() { ["magewell"] = "top" } });
            using var restored = new SettingsService(path); var settings = restored.Load();
            Assert.False(settings.ReconstructFieldsByDevice["magewell"]); Assert.Equal("top", settings.ReconstructionFieldOrderByDevice["magewell"]);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact] public void CorruptOrStaleProcessingSettingsFallBackSafely()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { File.WriteAllText(path, "{ definitely-not-json"); using (var corrupt = new SettingsService(path)) Assert.Equal(640, corrupt.Load().DetectionWidth); File.WriteAllText(path, "{\"DetectionWidth\":-1,\"DetectionHeight\":0,\"ReviewWidth\":99999,\"ReviewHeight\":0,\"Theme\":\"Missing\"}"); using var stale = new SettingsService(path); var loaded = stale.Load(); Assert.Equal((640, 360), (loaded.DetectionWidth, loaded.DetectionHeight)); Assert.Equal((160, 90), (loaded.ReviewWidth, loaded.ReviewHeight)); Assert.Equal("Light", loaded.Theme); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    [Fact]
    public void NewInstallDefaultsAreLightWithThreeHundredMillisecondWorkWindow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { using var service = new SettingsService(path); var loaded = service.Load(); Assert.Equal("Light", loaded.Theme); Assert.Equal("Centered Fill", loaded.AudioDisplayStyle); Assert.Equal("Auto Gain", loaded.AudioDisplayAmplitude); Assert.Equal(300, loaded.WorkWindowMilliseconds); Assert.Equal(50, loaded.AudioSensitivity); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    [Fact]
    public void InvalidTimingOverridesAreDiscarded()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { File.WriteAllText(path, "{\"VideoTimingOffsetOverridesMilliseconds\":{\"valid\":18.5,\"huge\":6000}}"); using var service = new SettingsService(path); var loaded = service.Load(); Assert.Equal(18.5, loaded.VideoTimingOffsetOverridesMilliseconds["valid"]); Assert.False(loaded.VideoTimingOffsetOverridesMilliseconds.ContainsKey("huge")); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    [Fact]
    public void UnknownAppearanceValuesFallBackSafely()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-{Guid.NewGuid():N}.json");
        try { File.WriteAllText(path, "{\"AudioDisplayStyle\":\"Unknown\",\"AudioDisplayAmplitude\":\"Overdrive\"}"); using var service = new SettingsService(path); var loaded = service.Load(); Assert.Equal("Centered Fill", loaded.AudioDisplayStyle); Assert.Equal("Auto Gain", loaded.AudioDisplayAmplitude); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

public sealed class ApplicationIconTests
{
    [Fact]
    public void ApplicationIconIsReferencedAndContainsTheRequiredSizes()
    {
        var project = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ui", "ApplicationProject.csproj"));
        Assert.Contains("<ApplicationIcon>Assets\\Kairix.QuickAVSync.ico</ApplicationIcon>", project, StringComparison.Ordinal);

        var icon = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Kairix.QuickAVSync.ico"));
        Assert.True(icon.Length > 22);
        Assert.Equal((byte)0, icon[0]); Assert.Equal((byte)0, icon[1]); Assert.Equal((byte)1, icon[2]); Assert.Equal((byte)0, icon[3]);
        var count = icon[4] | icon[5] << 8;
        Assert.Equal(7, count);
        var sizes = Enumerable.Range(0, count).Select(index => icon[6 + index * 16]).Select(size => size == 0 ? 256 : size).ToArray();
        Assert.Equal([16, 24, 32, 48, 64, 128, 256], sizes);
    }
}

public sealed class WindowsEnumerationTests
{
    [Fact] public void AudioEndpointEnumerationIsDeterministicAndUnique()
    {
        var endpoints = new WindowsAudioEndpointService().Enumerate();
        Assert.Equal(endpoints.Count, endpoints.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
    [Fact] public async Task MediaFoundationEnumerationReturnsUniqueDescriptors()
    {
        var devices = await new WindowsCaptureBackend().EnumerateDevicesAsync(default);
        Assert.Equal(devices.Count, devices.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
    [Fact] public async Task GenericProviderDoesNotMislabelCaptureOutputAsPhysicalInput()
    {
        var provider = new GenericWindowsInputSignalProvider();
        var device = new CaptureDeviceDescriptor("one", "Capture", CaptureDeviceKind.ExternalCapture, "windows-mf");
        Assert.True(provider.CanHandle(device));
        Assert.Null(await provider.GetSignalAsync(device, default));
    }
}

public sealed class NativeFieldFrameConverterTests
{
    [Theory]
    [InlineData(VideoPixelFormat.Nv12)] [InlineData(VideoPixelFormat.Yuy2)] [InlineData(VideoPixelFormat.Uyvy)] [InlineData(VideoPixelFormat.Bgr24)] [InlineData(VideoPixelFormat.Bgra32)]
    public void FastLumaIsByteExactForProgressiveTopAndBottom(VideoPixelFormat format)
    {
        var (bytes, layout) = KnownRows(format, 10, 20, 30, 40);
        foreach (var kind in new[] { TemporalImageKind.ProgressiveFrame, TemporalImageKind.TopField, TemporalImageKind.BottomField })
        {
            var converted = NativeVideoFrameConverter.Convert(bytes, layout, 4, 4, 2, 2, kind);
            var expectedRows = kind switch { TemporalImageKind.TopField => new byte[] { 10, 10, 30, 30 }, TemporalImageKind.BottomField => [20, 20, 40, 40], _ => [10, 20, 30, 40] };
            Assert.Equal(expectedRows.SelectMany(value => Enumerable.Repeat(value, 4)), converted.Luma);
        }
    }

    [Theory] [InlineData(320, 180)] [InlineData(640, 360)] [InlineData(960, 540)]
    public void ReusablePlanPropagatesConfiguredAnalysisDimensions(int width, int height)
    {
        var source = new byte[960 * 540 * 2]; for (var index = 0; index < source.Length; index += 2) source[index] = 90;
        var plan = NativeVideoFrameConverter.CreatePlan(new(960, 540, 1920, VideoPixelFormat.Yuy2), width, height, 160, 90);
        var first = NativeVideoFrameConverter.Convert(source, plan); var second = NativeVideoFrameConverter.Convert(source, plan);
        Assert.Equal(width * height, first.Luma.Length); Assert.Equal(first.Luma, second.Luma); Assert.Equal(160 * 90 * 4, first.Bgra.Length);
    }
    [Fact]
    public void Yuy2WovenRowsBecomeDistinctBobbedTopAndBottomImages()
    {
        var bytes = Yuy2Rows(10, 20, 30, 40);
        var layout = new NativeFrameLayout(4, 4, 8, VideoPixelFormat.Yuy2);
        var top = NativeVideoFrameConverter.Convert(bytes, layout, 2, 4, 2, 4, TemporalImageKind.TopField);
        var bottom = NativeVideoFrameConverter.Convert(bytes, layout, 2, 4, 2, 4, TemporalImageKind.BottomField);
        Assert.Equal([10, 10, 10, 10, 30, 30, 30, 30], top.Luma.Select(value => (int)value));
        Assert.Equal([20, 20, 20, 20, 40, 40, 40, 40], bottom.Luma.Select(value => (int)value));
        Assert.NotEqual(top.Bgra, bottom.Bgra);
    }

    [Fact]
    public void BgraWovenRowsUseTheSameParityAwareBobAbstraction()
    {
        var bytes = Enumerable.Range(0, 4).SelectMany(row => Enumerable.Range(0, 2).SelectMany(_ => new byte[] { (byte)(10 + row * 30), (byte)(10 + row * 30), (byte)(10 + row * 30), 255 })).ToArray();
        var layout = new NativeFrameLayout(2, 4, 8, VideoPixelFormat.Bgra32);
        var top = NativeVideoFrameConverter.Convert(bytes, layout, 2, 4, 2, 4, TemporalImageKind.TopField);
        var bottom = NativeVideoFrameConverter.Convert(bytes, layout, 2, 4, 2, 4, TemporalImageKind.BottomField);
        Assert.Equal([10, 10, 10, 10, 70, 70, 70, 70], top.Luma.Select(value => (int)value));
        Assert.Equal([40, 40, 40, 40, 100, 100, 100, 100], bottom.Luma.Select(value => (int)value));
    }

    [Fact]
    public void ProgressiveConversionRemainsOneWholeFrameImage()
    {
        var bytes = Yuy2Rows(10, 20, 30, 40);
        var converted = NativeVideoFrameConverter.Convert(bytes, new(4, 4, 8, VideoPixelFormat.Yuy2), 2, 4, 2, 4);
        Assert.Equal([10, 10, 20, 20, 30, 30, 40, 40], converted.Luma.Select(value => (int)value));
    }

    private static byte[] Yuy2Rows(params byte[] rows) => rows.SelectMany(y => new byte[] { y, 128, y, 128, y, 128, y, 128 }).ToArray();
    private static (byte[] Bytes, NativeFrameLayout Layout) KnownRows(VideoPixelFormat format, params byte[] rows)
    {
        return format switch
        {
            VideoPixelFormat.Nv12 => ([.. rows.SelectMany(value => Enumerable.Repeat(value, 4)), .. Enumerable.Repeat((byte)128, 8)], new(4, 4, 4, format)),
            VideoPixelFormat.Yuy2 => (rows.SelectMany(value => new byte[] { value, 128, value, 128, value, 128, value, 128 }).ToArray(), new(4, 4, 8, format)),
            VideoPixelFormat.Uyvy => (rows.SelectMany(value => new byte[] { 128, value, 128, value, 128, value, 128, value }).ToArray(), new(4, 4, 8, format)),
            VideoPixelFormat.Bgr24 => (rows.SelectMany(value => Enumerable.Range(0, 4).SelectMany(_ => new[] { value, value, value })).ToArray(), new(4, 4, 12, format)),
            _ => (rows.SelectMany(value => Enumerable.Range(0, 4).SelectMany(_ => new[] { value, value, value, (byte)255 })).ToArray(), new(4, 4, 16, format))
        };
    }
}

public sealed class NativeFormatRankingTests
{
    [Fact]
    public void RanksBroadcast1080pAndNativeLumaFormatsDeterministically()
    {
        var candidates = new[]
        {
            Candidate(0, 1280, 720, 60, VideoPixelFormat.Nv12),
            Candidate(1, 1920, 1080, 25, VideoPixelFormat.Bgra32),
            Candidate(2, 1920, 1080, 50, VideoPixelFormat.Yuy2),
            Candidate(3, 1920, 1080, 50, VideoPixelFormat.Nv12)
        };

        Assert.Equal([2, 3, 1, 0], WindowsNativeFormatRanker.Rank(candidates).Select(candidate => candidate.NativeIndex));
    }

    [Fact]
    public void FallsBackUntilADeviceAcceptsACandidate()
    {
        var attempts = new List<int>();
        var selected = WindowsNativeFormatRanker.TryInRankedOrder(
            new[] { Candidate(0, 1920, 1080, 50, VideoPixelFormat.Yuy2), Candidate(1, 1920, 1080, 25, VideoPixelFormat.Yuy2), Candidate(2, 1280, 720, 50, VideoPixelFormat.Nv12) },
            candidate => { attempts.Add(candidate.NativeIndex); return candidate.NativeIndex == 1; });

        Assert.Equal([0, 1], attempts);
        Assert.Equal(1, selected?.NativeIndex);
    }

    [Fact]
    public void UnknownPixelSubtypeIsRankedAfterSupportedEquivalent()
    {
        var ranked = WindowsNativeFormatRanker.Rank(new[] { Candidate(0, 1920, 1080, 50, VideoPixelFormat.Unknown), Candidate(1, 1920, 1080, 50, VideoPixelFormat.Uyvy) });
        Assert.Equal([1, 0], ranked.Select(candidate => candidate.NativeIndex));
    }

    [Fact]
    public void AutoPrefersSensibleNativeQualityOverLowResolutionCurrentDefault()
    {
        var ranked = WindowsNativeFormatRanker.Rank(new[]
        {
            Candidate(0, 640, 480, 30, VideoPixelFormat.Yuy2) with { IsCurrent = true },
            Candidate(1, 1920, 1080, 30, VideoPixelFormat.Nv12)
        });

        Assert.Equal(1, ranked[0].NativeIndex);
        Assert.Equal(Rational.From(30), ranked[0].Format.FrameRate);
    }

    [Fact]
    public void ManualModeLeadsThenFallsBackToAutoRanking()
    {
        var modes = new[] { Candidate(0, 1920, 1080, 30, VideoPixelFormat.Nv12), Candidate(1, 1280, 720, 60, VideoPixelFormat.Yuy2) };
        var selectedId = WindowsNativeFormatRanker.ModeId(modes[1]);
        var ranked = WindowsNativeFormatRanker.Rank(modes, selectedId);
        Assert.Equal([1, 0], ranked.Select(candidate => candidate.NativeIndex));
    }

    [Fact]
    public void StrictManualModeReturnsOnlyExactCandidate()
    {
        var modes = new[] { Candidate(0, 1920, 1080, 30, VideoPixelFormat.Nv12), Candidate(1, 1920, 1080, 50, VideoPixelFormat.Yuy2) };
        var exact = WindowsNativeFormatRanker.Rank(modes, WindowsNativeFormatRanker.ModeId(modes[1]), null, true);
        Assert.Single(exact); Assert.Equal(1, exact[0].NativeIndex);
    }

    [Fact]
    public void StrictManualModeDoesNotFallBackWhenUnavailable()
    {
        var modes = new[] { Candidate(0, 1920, 1080, 30, VideoPixelFormat.Nv12) };
        Assert.Throws<InvalidOperationException>(() => WindowsNativeFormatRanker.Rank(modes, "1920x1080|50/1|p|Yuy2", null, true));
    }

    [Fact]
    public void StrictPostNegotiationVerificationChecksRateAndPixelFormat()
    {
        var requested = Candidate(0, 1920, 1080, 50, VideoPixelFormat.Yuy2);
        Assert.True(WindowsNativeFormatVerifier.Matches(requested, requested.Format, VideoPixelFormat.Yuy2));
        Assert.False(WindowsNativeFormatVerifier.Matches(requested, requested.Format with { FrameRate = Rational.From(60) }, VideoPixelFormat.Yuy2));
        Assert.False(WindowsNativeFormatVerifier.Matches(requested, requested.Format, VideoPixelFormat.Nv12));
    }

    [Fact]
    public void StableModeIdKeepsTheNativeRationalRate()
    {
        var candidate = new WindowsNativeFormatCandidate(12, new(1920, 1080, Rational.From(30_000, 1_001), ScanMode.Progressive, FieldOrder.Unknown, PixelFormat: VideoPixelFormat.Nv12), VideoPixelFormat.Nv12);
        Assert.Contains("30000/1001", WindowsNativeFormatRanker.ModeId(candidate));
    }

    [Fact]
    public void ModeIdPreservesScanLayoutAndFieldOrder()
    {
        var progressive = new CaptureFormat(1920, 1080, Rational.From(25), ScanMode.Progressive, FieldOrder.Unknown, PixelFormat: VideoPixelFormat.Yuy2);
        var unknown = progressive with { ScanMode = ScanMode.Unknown };
        var topFirst = progressive with { ScanMode = ScanMode.Interlaced, FieldOrder = FieldOrder.TopFirst, InterlaceLayout = InterlaceLayout.FullFrame };
        var bottomFirst = topFirst with { FieldOrder = FieldOrder.BottomFirst };

        Assert.Equal(4, new[] { progressive, unknown, topFirst, bottomFirst }.Select(format => WindowsNativeFormatRanker.ModeId(format, VideoPixelFormat.Yuy2)).Distinct().Count());
    }

    [Fact]
    public void PreservesFractionalNativeFrameRate()
    {
        var rate = Rational.From(30_000, 1_001);
        var candidate = new WindowsNativeFormatCandidate(0, new(1920, 1080, rate, ScanMode.Progressive, FieldOrder.Unknown, PixelFormat: VideoPixelFormat.Yuy2), VideoPixelFormat.Yuy2, true);
        Assert.Equal(rate, WindowsNativeFormatRanker.Rank([candidate])[0].Format.FrameRate);
    }

    [Fact]
    public void AutoWithUserDeclared1080i50AndUnknownHandlingUsesGenericRanking()
    {
        var p60 = Candidate(0, 1920, 1080, 60, VideoPixelFormat.Yuy2);
        var p50 = Candidate(1, 1920, 1080, 50, VideoPixelFormat.Yuy2);
        var source = InputSignalOptions.Common.Single(option => option.Id == "1920x1080-50i").Signal;
        Assert.Equal(WindowsNativeFormatRanker.Rank([p60, p50]).Select(candidate => candidate.NativeIndex), WindowsNativeFormatRanker.Rank([p60, p50], null, source).Select(candidate => candidate.NativeIndex));
    }

    [Fact]
    public void AutoWithUserDeclared1080p25Prefers1080p25()
    {
        var p60 = Candidate(0, 1920, 1080, 60, VideoPixelFormat.Yuy2);
        var p25 = Candidate(1, 1920, 1080, 25, VideoPixelFormat.Yuy2);
        var source = InputSignalOptions.Common.Single(option => option.Id == "1920x1080-25p").Signal;
        Assert.Equal(1, WindowsNativeFormatRanker.Rank([p60, p25], null, source)[0].NativeIndex);
    }

    [Fact]
    public void ExplicitCaptureModeOverridesSourcePreference()
    {
        var p60 = Candidate(0, 1920, 1080, 60, VideoPixelFormat.Yuy2);
        var p50 = Candidate(1, 1920, 1080, 50, VideoPixelFormat.Yuy2);
        var source = InputSignalOptions.Common.Single(option => option.Id == "1920x1080-50i").Signal;
        Assert.Equal(0, WindowsNativeFormatRanker.Rank([p60, p50], WindowsNativeFormatRanker.ModeId(p60), source)[0].NativeIndex);
    }

    [Fact]
    public void EstimatedAndUnknownSourcesLeaveGenericRankingUnchanged()
    {
        var modes = new[] { Candidate(0, 1920, 1080, 60, VideoPixelFormat.Yuy2), Candidate(1, 1920, 1080, 50, VideoPixelFormat.Yuy2) };
        var estimated = new InputSignalInfo(1920, 1080, TemporalCadenceHz: 50, Provenance: InputSignalProvenance.ObservedAnalysis, Authority: SignalAuthority.EstimatedHigh);
        Assert.Equal(WindowsNativeFormatRanker.Rank(modes).Select(candidate => candidate.NativeIndex), WindowsNativeFormatRanker.Rank(modes, null, estimated).Select(candidate => candidate.NativeIndex));
        Assert.Equal(WindowsNativeFormatRanker.Rank(modes).Select(candidate => candidate.NativeIndex), WindowsNativeFormatRanker.Rank(modes, null, InputSignalInfo.Unknown).Select(candidate => candidate.NativeIndex));
    }

    [Fact]
    public void MissingSourceMatchFallsBackToGenericRanking()
    {
        var modes = new[] { Candidate(0, 1920, 1080, 60, VideoPixelFormat.Yuy2), Candidate(1, 1280, 720, 50, VideoPixelFormat.Yuy2) };
        var source = InputSignalOptions.Common.Single(option => option.Id == "1920x1080-50i").Signal;
        Assert.Equal(WindowsNativeFormatRanker.Rank(modes).Select(candidate => candidate.NativeIndex), WindowsNativeFormatRanker.Rank(modes, null, source).Select(candidate => candidate.NativeIndex));
    }

    private static WindowsNativeFormatCandidate Candidate(int index, int width, int height, int rate, VideoPixelFormat pixel) =>
        new(index, new(width, height, Rational.From(rate), ScanMode.Progressive, FieldOrder.Unknown, PixelFormat: pixel), pixel);
}

public sealed class HardwareProbeArgumentTests
{
    [Fact]
    public void PreviouslyFailingPositionalShapeRetainsDeviceWithoutSource()
    {
        var parsed = HardwareProbeArguments.Parse(["USB Capture SDI", "--mode", "1920x1080|50/1|p|Yuy2", "--analyze-signal"]);
        Assert.Equal("USB Capture SDI", parsed.DeviceName); Assert.Equal("1920x1080|50/1|p|Yuy2", parsed.ModeId); Assert.Null(parsed.SourceId); Assert.True(parsed.AnalyzeSignal);
    }

    [Fact]
    public void CanonicalShapeRetainsDeviceWithoutSource()
    {
        var parsed = HardwareProbeArguments.Parse(["--device", "USB Capture SDI", "--mode", "1920x1080|50/1|p|Yuy2", "--analyze-signal"]);
        Assert.Equal("USB Capture SDI", parsed.DeviceName); Assert.Equal("1920x1080|50/1|p|Yuy2", parsed.ModeId); Assert.Null(parsed.SourceId);
    }

    [Fact] public void SourceAndTimingFlagsParse() { var parsed = HardwareProbeArguments.Parse(["--device", "USB Capture SDI", "--source", "1920x1080-50i", "--timing-detail"]); Assert.Equal("1920x1080-50i", parsed.SourceId); Assert.Null(parsed.ModeId); Assert.True(parsed.TimingDetail); }
    [Fact] public void FieldReconstructionParses() { var parsed = HardwareProbeArguments.Parse(["--device", "USB Capture SDI", "--reconstruct-fields", "--field-order", "bottom"]); Assert.True(parsed.ReconstructFields); Assert.Equal("bottom", parsed.FieldOrder); }
    [Fact] public void DeviceWithoutModeParses() { var parsed = HardwareProbeArguments.Parse(["--device", "A quoted friendly name"]); Assert.Equal("A quoted friendly name", parsed.DeviceName); Assert.Null(parsed.ModeId); }
    [Fact] public void UnknownOptionFails() => Assert.Throws<ArgumentException>(() => HardwareProbeArguments.Parse(["--wat"]));
    [Fact] public void MissingValueFails() => Assert.Throws<ArgumentException>(() => HardwareProbeArguments.Parse(["--device"]));
    [Fact] public void MissingModeValueFails() => Assert.Throws<ArgumentException>(() => HardwareProbeArguments.Parse(["--device", "USB Capture SDI", "--mode", "--analyze-signal"]));
    [Fact] public void ProcessingResolutionsParse() { var parsed = HardwareProbeArguments.Parse(["--detection-resolution", "960x540", "--review-resolution", "320X180"]); Assert.Equal((960, 540, 320, 180), (parsed.DetectionWidth, parsed.DetectionHeight, parsed.ReviewWidth, parsed.ReviewHeight)); }
    [Fact] public void ProcessingResolutionDefaultsAreStable() { var parsed = HardwareProbeArguments.Parse([]); Assert.Equal((640, 360, 160, 90), (parsed.DetectionWidth, parsed.DetectionHeight, parsed.ReviewWidth, parsed.ReviewHeight)); }
    [Theory] [InlineData("640")] [InlineData("0x360")] [InlineData("640x0")] [InlineData("99999x360")] public void InvalidProcessingResolutionFails(string value) => Assert.Throws<ArgumentException>(() => HardwareProbeArguments.Parse(["--detection-resolution", value]));

    [Fact]
    public void DuplicateFriendlyNameRequiresDeviceId()
    {
        var devices = new[] { Device("id-one", "USB Capture SDI"), Device("id-two", "USB Capture SDI") };
        var parsed = HardwareProbeArguments.Parse(["--device", "USB Capture SDI"]);
        Assert.Contains("ambiguous", Assert.Throws<InvalidOperationException>(() => parsed.ResolveDevice(devices)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("id-two", HardwareProbeArguments.Parse(["--device-id", "id-two"]).ResolveDevice(devices).Id);
    }

    [Fact]
    public void NoRequestedDeviceNeverChoosesArbitraryFirstDevice()
    {
        var devices = new[] { Device("one", "One"), Device("two", "Two") };
        Assert.Throws<InvalidOperationException>(() => HardwareProbeArguments.Parse([]).ResolveDevice(devices));
    }

    private static CaptureDeviceDescriptor Device(string id, string name) => new(id, name, CaptureDeviceKind.ExternalCapture, WindowsCaptureBackend.BackendName);
}

public sealed class InterlaceMetadataTests
{
    [Fact]
    public void MissingAttributeRemainsUnknown()
    {
        var info = WindowsInterlaceMetadata.Parse(null);
        Assert.False(info.AttributePresent);
        Assert.Equal(ScanMode.Unknown, info.ScanMode);
    }

    [Fact]
    public void ProgressiveValueIsMappedTruthfully() => Assert.Equal(ScanMode.Progressive, WindowsInterlaceMetadata.Parse(2).ScanMode);

    [Theory]
    [InlineData(3, FieldOrder.TopFirst, InterlaceLayout.FullFrame)]
    [InlineData(4, FieldOrder.BottomFirst, InterlaceLayout.FullFrame)]
    [InlineData(5, FieldOrder.TopFirst, InterlaceLayout.SingleField)]
    [InlineData(6, FieldOrder.BottomFirst, InterlaceLayout.SingleField)]
    public void InterlacedValuesPreserveLayoutAndOrder(int raw, FieldOrder order, InterlaceLayout layout)
    {
        var info = WindowsInterlaceMetadata.Parse(raw);
        Assert.True(info.AttributePresent);
        Assert.Equal(ScanMode.Interlaced, info.ScanMode);
        Assert.Equal(order, info.FieldOrder);
        Assert.Equal(layout, info.Layout);
    }

    [Fact]
    public void MixedAndUnexpectedValuesNeverPretendToBeProgressive()
    {
        Assert.Equal(ScanMode.Unknown, WindowsInterlaceMetadata.Parse(7).ScanMode);
        Assert.Equal(ScanMode.Unknown, WindowsInterlaceMetadata.Parse(99).ScanMode);
    }
}

public sealed class MemoryStatusTests
{
    [Fact]
    public void SegmentsPartitionPhysicalMemoryWithoutDoubleCountingProcess()
    {
        var status = new MemoryStatus(1_000, 300, 100);
        Assert.Equal(700UL, status.SystemUsedBytes);
        Assert.Equal(100UL, status.ProcessUsedBytes);
        Assert.Equal(600UL, status.OtherSystemUsedBytes);
        Assert.Equal(status.TotalBytes, status.AvailableBytes + status.OtherSystemUsedBytes + status.ProcessUsedBytes);
    }

    [Fact]
    public void ProcessSegmentCannotExceedTotalUsedMemory()
    {
        var status = new MemoryStatus(1_000, 950, 100);
        Assert.Equal(50UL, status.ProcessUsedBytes);
        Assert.Equal(0UL, status.OtherSystemUsedBytes);
        Assert.Equal(status.TotalBytes, status.AvailableBytes + status.OtherSystemUsedBytes + status.ProcessUsedBytes);
    }
}

public sealed class CaptureReadinessTests
{
    [Fact] public void ComparableVideoAndAudioAreReady() => Assert.Equal("Ready to clap", WindowsCaptureReadiness.Describe(true, true, true, false, TimingQuality.DeviceHardware));
    [Fact] public void VideoWithoutAudioIsLiveButNotReady() => Assert.Equal("Video live — embedded audio not found", WindowsCaptureReadiness.Describe(true, false, false, false, TimingQuality.DeviceHardware));
    [Fact] public void UncorrelatedVideoIsNotPresentedAsReady() => Assert.Equal("Video live — timing not comparable", WindowsCaptureReadiness.Describe(true, true, true, false, TimingQuality.StreamTimestamp));
    [Fact] public void AudioFailureDoesNotMarkVideoFailed() => Assert.Equal("Video live — embedded audio unavailable", WindowsCaptureReadiness.Describe(true, true, false, true, TimingQuality.DeviceHardware));
}

public sealed class ColourConversionTests
{
    [Fact] public void NeutralYuvProducesNeutralBgr() { WindowsColorConversion.YuvToBgr(128, 128, 128, out var blue, out var green, out var red); Assert.InRange(blue, 128, 132); Assert.InRange(green, 128, 132); Assert.InRange(red, 128, 132); }
    [Fact] public void RedYuvDoesNotSwapRedAndBlue() { WindowsColorConversion.YuvToBgr(81, 90, 240, out var blue, out var green, out var red); Assert.InRange(red, 240, 255); Assert.InRange(green, 0, 20); Assert.InRange(blue, 0, 20); }
}

public sealed class MediaFoundationInteropContractTests
{
    [Fact]
    public void CriticalInterfaceIdsMatchWindowsSdk()
    {
        Assert.Equal(new("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), Interface("IMFAttributes").GUID);
        Assert.Equal(new("7FEE9E9A-4A89-47A6-899C-B6A53A70FB67"), Interface("IMFActivate").GUID);
        Assert.Equal(new("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), Interface("IMFMediaType").GUID);
        Assert.Equal(new("70AE66F2-C809-4E4F-8915-BDCB406B7993"), Interface("IMFSourceReader").GUID);
        Assert.Equal(new("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), Interface("IMFSample").GUID);
        Assert.Equal(new("045FA593-8799-42B8-BC8D-8968C6453507"), Interface("IMFMediaBuffer").GUID);
    }

    [Fact]
    public void SampleVtableSuffixMatchesWindowsSdkExactly()
    {
        string[] expected = ["GetSampleFlags", "SetSampleFlags", "GetSampleTime", "SetSampleTime", "GetSampleDuration", "SetSampleDuration", "GetBufferCount", "GetBufferByIndex", "ConvertToContiguousBuffer", "AddBuffer", "RemoveBufferByIndex", "RemoveAllBuffers", "GetTotalLength", "CopyToBuffer"];
        var methods = DeclaredMethods("IMFSample");
        Assert.Equal(expected, methods.TakeLast(expected.Length).Select(method => method.Name));
        Assert.All(methods.TakeLast(expected.Length), method => Assert.True((method.MethodImplementationFlags & MethodImplAttributes.PreserveSig) != 0, method.Name));
    }

    [Fact]
    public void ReaderAndBufferVtablesMatchWindowsSdk()
    {
        Assert.Equal(["GetStreamSelection", "SetStreamSelection", "GetNativeMediaType", "GetCurrentMediaType", "SetCurrentMediaType", "SetCurrentPosition", "ReadSample", "Flush", "GetServiceForStream", "GetPresentationAttribute"], DeclaredMethods("IMFSourceReader").Select(method => method.Name));
        Assert.Equal(["Lock", "Unlock", "GetCurrentLength", "SetCurrentLength", "GetMaxLength"], DeclaredMethods("IMFMediaBuffer").Select(method => method.Name));
    }

    [Fact]
    public void AttributeCallsPreserveNativeHresults()
    {
        Assert.All(DeclaredMethods("IMFAttributes"), method => Assert.True((method.MethodImplementationFlags & MethodImplAttributes.PreserveSig) != 0, method.Name));
    }

    private static Type Interface(string name) => typeof(WindowsCaptureBackend).Assembly.GetType($"Kairix.QuickAVSync.Windows.Capture.{name}", true)!;
    private static MethodInfo[] DeclaredMethods(string name) => Interface(name).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(method => method.MetadataToken).ToArray();
}

public sealed class UniformImageMappingTests
{
    [Theory]
    [InlineData(1920, 1080, 1920, 1080, 0, 0, 1920, 1080)]
    [InlineData(1600, 1200, 1920, 1080, 0, 150, 1600, 900)]
    [InlineData(800, 1200, 1920, 1080, 0, 375, 800, 450)]
    [InlineData(1600, 900, 800, 600, 200, 0, 1200, 900)]
    public void UniformDisplayRectMatchesTheImagePixels(double hostWidth, double hostHeight, double sourceWidth, double sourceHeight,
        double x, double y, double width, double height)
    {
        var actual = UniformImageMapping.DisplayRect(hostWidth, hostHeight, sourceWidth, sourceHeight);
        Assert.Equal(x, actual.X, 6); Assert.Equal(y, actual.Y, 6);
        Assert.Equal(width, actual.Width, 6); Assert.Equal(height, actual.Height, 6);
    }

    [Fact]
    public void NormalizedRegionRoundTripsThroughLetterboxedDisplay()
    {
        var display = UniformImageMapping.DisplayRect(1600, 1200, 1920, 1080);
        var region = new NormalizedMouthRegion(.25, .35, .4, .2);
        var roundTrip = UniformImageMapping.ToNormalized(UniformImageMapping.ToDisplay(region, display), display);
        Assert.Equal(region.X, roundTrip.X, 6); Assert.Equal(region.Y, roundTrip.Y, 6);
        Assert.Equal(region.Width, roundTrip.Width, 6); Assert.Equal(region.Height, roundTrip.Height, 6);
    }

    [Fact]
    public void DragEndpointsInBlackBarsClampToVisibleImage()
    {
        var display = UniformImageMapping.DisplayRect(1600, 1200, 1920, 1080);
        Assert.Equal(new Point(300, display.Top), UniformImageMapping.Clamp(new Point(300, 20), display));
        Assert.Equal(new Point(300, display.Bottom), UniformImageMapping.Clamp(new Point(300, 1180), display));
        Assert.Equal(new Point(display.Left, 400), UniformImageMapping.Clamp(new Point(-20, 400), display));
        Assert.Equal(new Point(display.Right, 400), UniformImageMapping.Clamp(new Point(1620, 400), display));
        Assert.Equal(NormalizedMouthRegion.Default, UniformImageMapping.ToNormalized(new Rect(0, 0, 100, 100), display));
    }

    [Fact]
    public void MissingSourceDimensionsProduceNoEditableDisplay()
    {
        Assert.True(UniformImageMapping.DisplayRect(800, 600, 0, 0).IsEmpty);
    }
}

public sealed class MouthRegionGeometryTests
{
    [Fact]
    public void MovePreservesSizeAndClampsEveryEdge()
    {
        var source = new NormalizedMouthRegion(.2, .3, .4, .25);
        var moved = MouthRegionGeometry.Move(source, .15, -.1);
        Assert.Equal(.35, moved.X, 6); Assert.Equal(.2, moved.Y, 6);
        Assert.Equal(.4, moved.Width, 6); Assert.Equal(.25, moved.Height, 6);
        var topLeft = MouthRegionGeometry.Move(source, -1, -1);
        Assert.Equal((0d, 0d, .4, .25), (topLeft.X, topLeft.Y, topLeft.Width, topLeft.Height));
        var bottomRight = MouthRegionGeometry.Move(source, 1, 1);
        Assert.Equal((.6, .75, .4, .25), (bottomRight.X, bottomRight.Y, bottomRight.Width, bottomRight.Height));
    }

    [Theory]
    [InlineData(MouthRegionHit.TopLeft, .3, .4, .3, .2)]
    [InlineData(MouthRegionHit.Top, .2, .4, .4, .2)]
    [InlineData(MouthRegionHit.TopRight, .2, .4, .5, .2)]
    [InlineData(MouthRegionHit.Right, .2, .3, .5, .3)]
    [InlineData(MouthRegionHit.BottomRight, .2, .3, .5, .4)]
    [InlineData(MouthRegionHit.Bottom, .2, .3, .4, .4)]
    [InlineData(MouthRegionHit.BottomLeft, .3, .3, .3, .4)]
    [InlineData(MouthRegionHit.Left, .3, .3, .3, .3)]
    public void EveryResizeHandleMovesItsExpectedEdges(MouthRegionHit handle, double x, double y, double width, double height)
    {
        var resized = MouthRegionGeometry.Resize(new(.2, .3, .4, .3), handle, .1, .1, .05, .05);
        Assert.Equal(x, resized.X, 6); Assert.Equal(y, resized.Y, 6);
        Assert.Equal(width, resized.Width, 6); Assert.Equal(height, resized.Height, 6);
    }

    [Fact]
    public void ResizeEnforcesMinimumWithoutMovingOppositeEdge()
    {
        var resized = MouthRegionGeometry.Resize(new(.2, .3, .1, .1), MouthRegionHit.Left, .2, 0, .05, .04);
        Assert.Equal(.25, resized.X, 6); Assert.Equal(.05, resized.Width, 6); Assert.Equal(.3, resized.X + resized.Width, 6);
    }

    [Fact]
    public void HandleHitTargetsTakePrecedenceOverBodyMove()
    {
        var rect = new Rect(100, 100, 300, 160);
        Assert.Equal(MouthRegionHit.TopLeft, MouthRegionGeometry.HitTest(new(106, 106), rect, 12));
        Assert.Equal(MouthRegionHit.Body, MouthRegionGeometry.HitTest(new(250, 180), rect, 12));
        Assert.Equal(MouthRegionHit.None, MouthRegionGeometry.HitTest(new(20, 20), rect, 12));
        Assert.Equal(8, MouthRegionGeometry.HandleCentres(rect).Count);
    }

    [Theory]
    [InlineData(MouthRegionHit.Body, "SizeAll")]
    [InlineData(MouthRegionHit.TopLeft, "SizeNWSE")]
    [InlineData(MouthRegionHit.Top, "SizeNS")]
    [InlineData(MouthRegionHit.TopRight, "SizeNESW")]
    [InlineData(MouthRegionHit.Right, "SizeWE")]
    [InlineData(MouthRegionHit.BottomRight, "SizeNWSE")]
    [InlineData(MouthRegionHit.Bottom, "SizeNS")]
    [InlineData(MouthRegionHit.BottomLeft, "SizeNESW")]
    [InlineData(MouthRegionHit.Left, "SizeWE")]
    [InlineData(MouthRegionHit.None, "Cross")]
    public void EveryInteractionTargetHasTheExpectedCursor(MouthRegionHit hit, string expected)
    {
        Assert.Equal(expected, MouthRegionGeometry.CursorFor(hit).ToString());
    }

    [Fact]
    public void CreateNewRegionUsesDisplayedVideoCoordinatesAndMinimumSize()
    {
        var display = UniformImageMapping.DisplayRect(1600, 1200, 1920, 1080);
        var selection = MouthRegionGeometry.RectFromPoints(new(1200, 800), new(400, 300));
        var region = UniformImageMapping.ToNormalized(selection, display);
        Assert.True(MouthRegionGeometry.MeetsMinimum(region, display, .02, 8));
        Assert.False(MouthRegionGeometry.MeetsMinimum(new(.2, .2, .001, .001), display, .02, 8));
    }

    [Fact]
    public void NormalizedRegionSurvivesHostResizeAndMaximizeRoundTrips()
    {
        var region = new NormalizedMouthRegion(.27, .54, .31, .18);
        foreach (var display in new[]
        {
            UniformImageMapping.DisplayRect(960, 540, 1920, 1080),
            UniformImageMapping.DisplayRect(1400, 900, 1920, 1080),
            UniformImageMapping.DisplayRect(2560, 1080, 1920, 1080),
            UniformImageMapping.DisplayRect(900, 1400, 1920, 1080)
        })
        {
            var restored = UniformImageMapping.ToNormalized(UniformImageMapping.ToDisplay(region, display), display);
            Assert.Equal(region.X, restored.X, 6); Assert.Equal(region.Y, restored.Y, 6);
            Assert.Equal(region.Width, restored.Width, 6); Assert.Equal(region.Height, restored.Height, 6);
        }
    }
}

public sealed class LipSyncAnalysisOwnershipTests
{
    [Fact]
    public void AutomaticScheduleStartsOnlyForOneLiveEligibleAnalysis()
    {
        Assert.True(LipSyncAutoSchedule.ShouldStart(false, true, true, true, false, true, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, true, true, true, false, true, true));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, false, true, true, false, true, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, true, false, true, false, true, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, true, true, false, false, true, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, true, true, true, true, true, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(false, true, true, true, false, false, false));
        Assert.False(LipSyncAutoSchedule.ShouldStart(true, true, true, true, false, true, false));
    }

    [Fact]
    public void OnlyCurrentRequestForCurrentCaptureDeviceAndModeMayCommit()
    {
        var ownership = new LipSyncAnalysisOwnership();
        var ticket = ownership.Begin(4, "device-a", AnalysisModeKind.SpeechLipSync);
        Assert.True(ownership.CanCommit(ticket, 4, "device-a", AnalysisModeKind.SpeechLipSync, false));
        Assert.False(ownership.CanCommit(ticket, 5, "device-a", AnalysisModeKind.SpeechLipSync, false));
        Assert.False(ownership.CanCommit(ticket, 4, "device-b", AnalysisModeKind.SpeechLipSync, false));
        Assert.False(ownership.CanCommit(ticket, 4, "device-a", AnalysisModeKind.HumanClap, false));
        Assert.False(ownership.CanCommit(ticket, 4, "device-a", AnalysisModeKind.SpeechLipSync, true));
    }

    [Fact]
    public void NewRequestAndExplicitSupersessionInvalidateOlderWork()
    {
        var ownership = new LipSyncAnalysisOwnership();
        var first = ownership.Begin(2, "device", AnalysisModeKind.SpeechLipSync);
        var second = ownership.Begin(2, "device", AnalysisModeKind.SpeechLipSync);
        Assert.False(ownership.CanCommit(first, 2, "device", AnalysisModeKind.SpeechLipSync, false));
        Assert.True(ownership.CanCommit(second, 2, "device", AnalysisModeKind.SpeechLipSync, false));
        ownership.Supersede();
        Assert.False(ownership.CanCommit(second, 2, "device", AnalysisModeKind.SpeechLipSync, false));
    }
}

public sealed class OperatorUiContractTests
{
    private static string Ui => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ui", "MainWindow.xaml"));
    private static string AppUi => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ui", "App.xaml"));

    [Fact]
    public void SettingsAreTabbedAndCollapsedRailCanReopen()
    {
        foreach (var id in new[] { "AppearanceTab", "DetectionTab", "ReviewTab", "CaptureTab", "ShortcutsTab", "AboutTab", "OpenSettingsRailButton" }) Assert.Contains($"AutomationProperties.AutomationId=\"{id}\"", Ui);
        Assert.Contains("SettingsNavigationItemStyle", Ui);
        Assert.Contains("Header=\"◐  Appearance\"", Ui);
        Assert.Contains("Header=\"◎  Detection\"", Ui);
        Assert.Contains("Property=\"TabStripPlacement\" Value=\"Left\"", AppUi);
        Assert.Contains("DynamicResource PanelSecondaryBrush", AppUi);
        Assert.Contains("AudioDisplayStyleSelector", Ui);
        Assert.Contains("AutomaticDetectionToggle", Ui);
        Assert.Contains("AudioSensitivitySlider", Ui);
        Assert.Contains("AnalysisModeSelector", Ui);
        Assert.Contains("Text=\"Session history depth\"", Ui);
        Assert.Contains("ItemsSource=\"{Binding SessionHistoryDepths}\" SelectedItem=\"{Binding SessionHistoryDepth}\"", Ui);
        Assert.Contains("AutomationProperties.Name=\"Session history depth: retain 3, 5, 10, or 20 events\"", Ui);
        Assert.Contains("ItemsSource=\"{Binding AnalysisModes}\" SelectedItem=\"{Binding SelectedAnalysisMode}\"", Ui);
        Assert.Equal(2, Ui.Split("IsMoveToPointEnabled=\"True\"").Length - 1);
        Assert.DoesNotContain("Content=\"Reconstruct fields\"", Ui);
        Assert.DoesNotContain("{Binding ReconstructInterlacedFields}", Ui);
    }

    [Fact]
    public void ResultPanelAndVideoUseOnlyOperatorEssentials()
    {
        Assert.DoesNotContain("TIMING CORRECTION", Ui);
        Assert.DoesNotContain("RAW MEASUREMENT", Ui);
        Assert.DoesNotContain("TIMING QUALITY", Ui);
        Assert.DoesNotContain("StringFormat=Detected:", Ui);
        Assert.Contains("Text=\"{Binding ConfidenceHeading}\"", Ui);
        Assert.Contains("SESSION HISTORY", Ui);
    }

    [Fact]
    public void LipSyncModeUsesOnDemandControlsAndHidesClapOnlyControls()
    {
        Assert.Contains("AutomationProperties.AutomationId=\"ClapOperationControls\"", Ui);
        Assert.Contains("Visibility=\"{Binding IsClapAnalysisMode, Converter={StaticResource BooleanToVisibilityConverter}}\"", Ui);
        Assert.Contains("AutomationProperties.AutomationId=\"LipSyncOperationControls\"", Ui);
        Assert.Contains("AutomationProperties.AutomationId=\"AnalyzeLipSyncOperationButton\"", Ui);
        Assert.Contains("Content=\"{Binding ArmStateText}\"", Ui);
        Assert.Contains("SourcePixelWidth=\"{Binding VideoSourceWidth}\" SourcePixelHeight=\"{Binding VideoSourceHeight}\"", Ui);
    }

    [Fact]
    public void AboutShowsTraceableBuildIdentity()
    {
        Assert.Contains("{Binding BuildChannelText}", Ui);
        Assert.Contains("{Binding BuildText}", Ui);
        Assert.Contains("{Binding BuildCommitText}", Ui);
    }

    [Fact]
    public void AboutShowsCompactProjectLinksWithStableAutomationIds()
    {
        Assert.Contains("<WrapPanel", Ui);
        foreach (var id in new[] { "BuyMeACoffeeLink", "GitHubLink", "ProjectWebsiteLink" })
            Assert.Contains($"AutomationProperties.AutomationId=\"{id}\"", Ui);
        Assert.Contains("Content=\"Buy me a coffee\" Command=\"{Binding CoffeeCommand}\"", Ui);
        Assert.Contains("Content=\"GitHub\" Command=\"{Binding GitHubCommand}\"", Ui);
        Assert.Contains("Content=\"Project website\" Command=\"{Binding ProjectWebsiteCommand}\"", Ui);
    }

    [Fact]
    public void ReviewControlsHaveRequiredOrderAndAvailability()
    {
        var labels = new[] { "Pre A", "Pre V", "Mark Visual", "Nxt V", "Nxt A", "Live View" };
        var prior = -1;
        foreach (var label in labels) { var next = Ui.IndexOf($"Content=\"{label}\"", StringComparison.Ordinal); Assert.True(next > prior, label); prior = next; }
        Assert.Contains("Content=\"Mark Visual\" Command=\"{Binding MarkVisualCommand}\" IsEnabled=\"{Binding IsInReview}\"", Ui);
        Assert.Contains("Command=\"{Binding JumpAutoCommand}\"", Ui);
        Assert.DoesNotContain("{Binding ViewerStateText}", Ui);
        Assert.Contains("Text=\"A\"", Ui);
        Assert.Contains("Text=\"Mark audio at playhead\"", Ui);
    }

    [Theory]
    [InlineData("Centered Fill")]
    [InlineData("Centered Bars")]
    [InlineData("Centered Line")]
    [InlineData("Peak Fill")]
    [InlineData("Peak Bars")]
    [InlineData("Peak Line")]
    public void AudioDisplayStylesArePersistable(string style)
    {
        var path = Path.Combine(Path.GetTempPath(), $"kairix-style-{Guid.NewGuid():N}.json");
        try { using var service = new SettingsService(path); service.Save(new() { AudioDisplayStyle = style }); Assert.Equal(style, service.Load().AudioDisplayStyle); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

public sealed class ExternalProjectLinkTests
{
    [Fact]
    public void CommandsAndExactUrlsAreExposed()
    {
        Assert.Equal("https://buymeacoffee.com/dubcodes", AppConstants.BuyMeACoffeeUrl);
        Assert.Equal("https://github.com/Dubcodes/kairix-quick-av-sync", AppConstants.GitHubUrl);
        Assert.Equal("https://www.dubcodesmedia.com/kairix/kairix-av-sync", AppConstants.ProjectWebsiteUrl);
        foreach (var command in new[] { "CoffeeCommand", "GitHubCommand", "ProjectWebsiteCommand" })
            Assert.NotNull(typeof(MainViewModel).GetProperty(command));
    }

    [Theory]
    [InlineData("https://buymeacoffee.com/dubcodes")]
    [InlineData("https://github.com/Dubcodes/kairix-quick-av-sync")]
    [InlineData("https://www.dubcodesmedia.com/kairix/kairix-av-sync")]
    public void EveryProjectLinkUsesTheDefaultBrowserShellPath(string url)
    {
        System.Diagnostics.ProcessStartInfo? observed = null;
        Assert.True(ExternalUrlLauncher.TryOpen(url, info => observed = info));
        Assert.NotNull(observed);
        Assert.Equal(url, observed!.FileName);
        Assert.True(observed.UseShellExecute);
    }

    [Fact]
    public void BrowserLaunchFailureIsReportedWithoutEscaping()
    {
        string? message = null;
        var opened = ExternalUrlLauncher.TryOpen(
            AppConstants.GitHubUrl,
            _ => throw new InvalidOperationException("test failure"),
            value => message = value);

        Assert.False(opened);
        Assert.Contains("test failure", message);
        Assert.Contains(AppConstants.GitHubUrl, message);
    }
}

public sealed class KeyboardShortcutTests
{
    [Theory]
    [InlineData(Key.Space, ModifierKeys.None, MainWindowShortcut.ManualClap)]
    [InlineData(Key.Enter, ModifierKeys.None, MainWindowShortcut.MarkVisual)]
    [InlineData(Key.Left, ModifierKeys.None, MainWindowShortcut.PreviousVideo)]
    [InlineData(Key.Right, ModifierKeys.None, MainWindowShortcut.NextVideo)]
    [InlineData(Key.Left, ModifierKeys.Shift, MainWindowShortcut.CoarsePreviousVideo)]
    [InlineData(Key.Right, ModifierKeys.Shift, MainWindowShortcut.CoarseNextVideo)]
    [InlineData(Key.Left, ModifierKeys.Control, MainWindowShortcut.PreviousAudio)]
    [InlineData(Key.Right, ModifierKeys.Control, MainWindowShortcut.NextAudio)]
    [InlineData(Key.Left, ModifierKeys.Control | ModifierKeys.Shift, MainWindowShortcut.PreviousAudio)]
    [InlineData(Key.A, ModifierKeys.None, MainWindowShortcut.MarkAudioAtPlayhead)]
    [InlineData(Key.H, ModifierKeys.None, MainWindowShortcut.ToggleHold)]
    [InlineData(Key.R, ModifierKeys.None, MainWindowShortcut.LiveView)]
    [InlineData(Key.F5, ModifierKeys.None, MainWindowShortcut.Reconnect)]
    public void ShortcutRoutingMatchesOperatorContract(Key key, ModifierKeys modifiers, MainWindowShortcut expected) =>
        Assert.Equal(expected, MainWindow.ResolveShortcut(key, modifiers));
}

public sealed class ThemeContrastTests
{
    [Fact]
    public void EveryThemeMaintainsOrdinaryTextContrast()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Themes"), "*.xaml");
        Assert.Equal(7, files.Length);
        foreach (var file in files)
        {
            var colors = ReadColors(file);
            AssertContrast(file, colors, "PrimaryTextBrush", "PanelBackgroundBrush");
            AssertContrast(file, colors, "SecondaryTextBrush", "PanelBackgroundBrush");
            AssertContrast(file, colors, "MutedTextBrush", "PanelBackgroundBrush");
            AssertContrast(file, colors, "ControlTextBrush", "ControlBackgroundBrush");
            AssertContrast(file, colors, "ControlTextBrush", "ControlSurfaceBrush");
            AssertContrast(file, colors, "ControlTextBrush", "ControlPopupBrush");
            AssertContrast(file, colors, "ControlTextBrush", "ControlHoverBrush");
            AssertContrast(file, colors, "ControlTextBrush", "ControlPressedBrush");
            AssertContrast(file, colors, "ControlDisabledTextBrush", "ControlDisabledBrush", 3);
            AssertContrast(file, colors, "AccentTextBrush", "AccentBrush");
            AssertContrast(file, colors, "PrimaryTextBrush", "PanelSecondaryBrush");
            AssertContrast(file, colors, "SecondaryTextBrush", "PanelSecondaryBrush");
            AssertContrast(file, colors, "PlayheadBrush", "PanelSecondaryBrush");
            AssertContrast(file, colors, "PlayheadBrush", "PlayheadOutlineBrush");
        }
    }

    private static Dictionary<string, string> ReadColors(string path)
    {
        var document = System.Xml.Linq.XDocument.Load(path); System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return document.Descendants().Where(element => element.Name.LocalName == "SolidColorBrush").ToDictionary(element => element.Attribute(x + "Key")!.Value, element => element.Attribute("Color")!.Value);
    }

    private static void AssertContrast(string file, IReadOnlyDictionary<string, string> colors, string foreground, string background, double minimum = 4.5) =>
        Assert.True(Contrast(colors[foreground], colors[background]) >= minimum, $"{Path.GetFileNameWithoutExtension(file)} {foreground}/{background} contrast was {Contrast(colors[foreground], colors[background]):0.00}");

    private static double Contrast(string first, string second)
    {
        var a = Luminance(first); var b = Luminance(second); return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static double Luminance(string color)
    {
        var hex = color.TrimStart('#'); if (hex.Length == 8) hex = hex[2..];
        static double Channel(int value) { var normalized = value / 255d; return normalized <= .04045 ? normalized / 12.92 : Math.Pow((normalized + .055) / 1.055, 2.4); }
        return .2126 * Channel(Convert.ToInt32(hex[..2], 16)) + .7152 * Channel(Convert.ToInt32(hex.Substring(2, 2), 16)) + .0722 * Channel(Convert.ToInt32(hex.Substring(4, 2), 16));
    }
}

public sealed class ThemedControlRenderingTests
{
    [Fact]
    public void EveryThemeInstantiatesTheKairixControlSurfacesAndComboBoxStates()
    {
        RunSta(() =>
        {
            var app = new Kairix.QuickAVSync.App();
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Apply(theme.Name);
                foreach (var key in new[] { "ControlSurfaceBrush", "ControlPopupBrush", "ControlDisabledBrush", "ControlDisabledTextBrush", "FocusBrush" }) Assert.IsType<SolidColorBrush>(app.Resources[key]);
                var combo = new ComboBox { ItemsSource = new[] { "one", "two" }, SelectedIndex = 0 };
                var text = new TextBox { Text = "value" }; var button = new Button { Content = "Apply" }; var check = new CheckBox { Content = "Enabled", IsChecked = true }; var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50 };
                var host = new StackPanel(); host.Children.Add(combo); host.Children.Add(text); host.Children.Add(button); host.Children.Add(check); host.Children.Add(slider);
                var window = new Window { Content = host, Width = 320, Height = 180, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000 };
                window.Show();
                window.UpdateLayout();
                combo.ApplyTemplate(); text.ApplyTemplate(); button.ApplyTemplate(); check.ApplyTemplate(); slider.ApplyTemplate();
                Assert.NotNull(combo.Template);
                Assert.NotNull(combo.Template.FindName("PART_Popup", combo));
                var dropDownToggle = Assert.IsType<ToggleButton>(FindVisualChild<ToggleButton>(combo));
                Assert.Equal(2, Grid.GetColumnSpan(dropDownToggle));
                var dropDownBinding = BindingOperations.GetBinding(dropDownToggle, ToggleButton.IsCheckedProperty);
                Assert.NotNull(dropDownBinding);
                Assert.Equal("IsDropDownOpen", dropDownBinding.Path.Path);
                Assert.Equal(BindingMode.TwoWay, dropDownBinding.Mode);
                Assert.NotNull(text.Template.FindName("PART_ContentHost", text));
                combo.IsDropDownOpen = true; combo.IsDropDownOpen = false; combo.IsEnabled = false;
                Assert.False(combo.IsEnabled);
                window.Close();
            }
            app.Shutdown();
        });
    }

    private static void RunSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() => { try { action(); } catch (Exception failure) { exception = failure; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (exception is not null) ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } descendant) return descendant;
        }

        return null;
    }
}
