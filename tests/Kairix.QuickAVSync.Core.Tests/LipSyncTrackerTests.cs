using Kairix.QuickAVSync.Models;
using Kairix.QuickAVSync.Services;

namespace Kairix.QuickAVSync.Core.Tests;

public sealed class LipSyncTrackerTests
{
    [Fact]
    public void StableClusterAcquiresNearWeightedMedian()
    {
        var tracker = new LipSyncTracker();
        var updates = new[] { 11d, 14, 13, 12 }.Select(value => tracker.Add(Window(value))).ToArray();
        Assert.Equal(LipSyncTrackerState.Locked, updates[^1].State);
        Assert.InRange(updates[^1].Result!.SignedMilliseconds, 12, 13);
        Assert.Single(updates, update => update.ShouldCreateHistoryEntry);
        Assert.InRange(updates[^1].Confidence!.Value, .5, 1);
    }

    [Fact]
    public void OneExtremeOutlierDoesNotMoveEstablishedLock()
    {
        var tracker = Locked(11, 14, 13, 12);
        var update = tracker.Add(Window(264));
        Assert.Equal(LipSyncTrackerState.Locked, update.State);
        Assert.InRange(update.Result!.SignedMilliseconds, 11, 15);
        Assert.False(update.ShouldCreateHistoryEntry);
    }

    [Fact]
    public void AmbiguousWindowRetainsLockAndReducesConfidence()
    {
        var tracker = Locked(11, 14, 13, 12); var before = tracker.Current.Confidence;
        var update = tracker.Add(Invalid("Ambiguous correlation peaks"));
        Assert.NotNull(update.Result);
        Assert.Equal(LipSyncTrackerState.Locked, update.State);
        Assert.True(update.Confidence < before);
    }

    [Fact]
    public void RepeatedNoSpeechBecomesLowConfidenceThenReleases()
    {
        var tracker = Locked(11, 14, 13, 12);
        LipSyncTrackerSnapshot update = tracker.Current;
        for (var index = 0; index < LipSyncTracker.LowConfidenceAfterUnusable; index++) update = tracker.Add(Invalid("No speech"));
        Assert.Equal(LipSyncTrackerState.LowConfidence, update.State);
        Assert.NotNull(update.Result);
        for (var index = LipSyncTracker.LowConfidenceAfterUnusable; index < LipSyncTracker.ReleaseAfterUnusable; index++) update = tracker.Add(Invalid("No speech"));
        Assert.Equal(LipSyncTrackerState.WaitingForSpeech, update.State);
        Assert.Equal(LipSyncLockEvent.Released, update.LockEvent);
        Assert.Null(update.Result);
        Assert.InRange(update.LastStableResult!.SignedMilliseconds, 11, 14);
    }

    [Fact]
    public void ThreeConsecutiveStrongDistantWindowsReacquireAfterStepChange()
    {
        var tracker = Locked(13, 15, 14, 15);
        var first = tracker.Add(Window(115));
        Assert.InRange(first.Result!.SignedMilliseconds, 13, 15);
        var second = tracker.Add(Window(118));
        Assert.Equal(LipSyncTrackerState.LowConfidence, second.State);
        var third = tracker.Add(Window(112));
        Assert.Equal(LipSyncLockEvent.Changed, third.LockEvent);
        Assert.InRange(third.Result!.SignedMilliseconds, 112, 118);
        var fourth = tracker.Add(Window(116));
        Assert.InRange(fourth.Result!.SignedMilliseconds, 112, 118);
    }

    [Fact]
    public void JitterRemainsRobustlyLocked()
    {
        var tracker = new LipSyncTracker();
        foreach (var value in new double[] { 42, 57, 38, 51, 45, 60, 40 }) tracker.Add(Window(value));
        Assert.Equal(LipSyncTrackerState.Locked, tracker.Current.State);
        Assert.InRange(tracker.Current.Result!.SignedMilliseconds, 40, 55);
    }

    [Fact]
    public void AlternatingAliasesDoNotClaimHighConfidenceLock()
    {
        var tracker = new LipSyncTracker();
        foreach (var value in new double[] { 15, 260, 14, 265, 13, 258 }) tracker.Add(Window(value));
        Assert.Equal(LipSyncTrackerState.Acquiring, tracker.Current.State);
        Assert.False(tracker.Current.IsLocked);
        Assert.False(tracker.Current.ShouldCreateHistoryEntry);
    }

    [Fact]
    public void StableWindowsCreateOneHistorySignalAndRealChangeCreatesOneMore()
    {
        var tracker = new LipSyncTracker(); var historySignals = 0;
        foreach (var value in new double[] { 11, 14, 13, 12, 14, 11, 13 }) if (tracker.Add(Window(value)).ShouldCreateHistoryEntry) historySignals++;
        Assert.Equal(1, historySignals);
        foreach (var value in new double[] { 115, 118, 112, 116, 114 }) if (tracker.Add(Window(value)).ShouldCreateHistoryEntry) historySignals++;
        Assert.Equal(2, historySignals);
    }

    [Fact]
    public void ScalarHistoryIsBoundedAndContainsNoMedia()
    {
        var tracker = new LipSyncTracker();
        for (var index = 0; index < 20; index++) tracker.Add(Window(index));
        Assert.Equal(LipSyncTracker.Capacity, tracker.Current.RecentWindows.Count);
        Assert.Equal(11, tracker.Current.RecentWindows[0].Sequence);
        Assert.DoesNotContain(typeof(LipSyncWindowObservation).GetProperties(), property => property.PropertyType == typeof(VideoFrame));
    }

    private static LipSyncTracker Locked(params double[] values)
    {
        var tracker = new LipSyncTracker(); foreach (var value in values) tracker.Add(Window(value));
        Assert.True(tracker.Current.IsLocked); return tracker;
    }

    private static LipSyncAnalysisResult Window(double corrected, double confidence = .8, double margin = .2, int markers = 6, double spread = 5)
    {
        var timestamp = new MediaTimestamp(0, TimingQuality.StreamTimestamp, "test");
        var markerList = Enumerable.Range(0, markers).Select(index => new LipSyncMarker(timestamp, timestamp, corrected, confidence, index == 0, index, .8, .8, corrected)).ToArray();
        return new(new(corrected, "corrected"), markerList, confidence, spread, "Estimated Lip Sync", TimeSpan.FromMilliseconds(20),
            new(corrected, "raw"), BestCorrectedLagMilliseconds: corrected, BestCorrelationScore: .8, CompetingCorrelationScore: .2, CorrelationMargin: margin);
    }

    private static LipSyncAnalysisResult Invalid(string reason) =>
        new(null, [], null, null, $"NOT ENOUGH LIP-SYNC EVIDENCE · {reason}", TimeSpan.FromMilliseconds(10), CorrelationMargin: 0);
}
