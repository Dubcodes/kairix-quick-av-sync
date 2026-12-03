using Kairix.QuickAVSync.Models;

namespace Kairix.QuickAVSync.Services;

public enum LipSyncTrackerState { WaitingForSpeech, Acquiring, Locked, LowConfidence }
public enum LipSyncLockEvent { None, Acquired, Changed, Released }

public sealed record LipSyncWindowObservation(
    long Sequence,
    DateTimeOffset ObservedAt,
    bool Accepted,
    double? CorrectedMilliseconds,
    double? RawMilliseconds,
    double WindowConfidence,
    int MarkerCount,
    double? MarkerSpreadMilliseconds,
    double? CorrelationMargin,
    double Weight,
    string Status);

public sealed record LipSyncTrackerSnapshot(
    LipSyncTrackerState State,
    SyncResult? Result,
    SyncResult? RawResult,
    double? Confidence,
    int SupportingWindows,
    int RecentWindowCount,
    double? ConsensusSpreadMilliseconds,
    int ConsecutiveUnusableWindows,
    LipSyncLockEvent LockEvent,
    string Reason,
    SyncResult? LastStableResult,
    SyncResult? LastStableRawResult,
    IReadOnlyList<LipSyncWindowObservation> RecentWindows)
{
    public bool IsLocked => State is LipSyncTrackerState.Locked or LipSyncTrackerState.LowConfidence && Result is not null;
    public bool ShouldCreateHistoryEntry => LockEvent is LipSyncLockEvent.Acquired or LipSyncLockEvent.Changed;
    public string StateText => State switch
    {
        LipSyncTrackerState.WaitingForSpeech => "WAITING FOR SPEECH",
        LipSyncTrackerState.Acquiring => "ACQUIRING",
        LipSyncTrackerState.Locked => "LOCKED",
        _ => "LOW CONFIDENCE"
    };
    public string SupportText => SupportingWindows > 0
        ? $"{SupportingWindows} / {Math.Max(SupportingWindows, Math.Min(5, RecentWindowCount))} recent windows agree"
        : "Waiting for consistent speech windows";
}

/// <summary>
/// Bounded scalar-only consensus above the five-second SpeechLipSyncAnalyzer.
/// It never owns frames, waveforms, samples, or history media.
/// </summary>
public sealed class LipSyncTracker
{
    public const int Capacity = 10;
    public const int ConsensusWindowCount = 5;
    public const double AgreementToleranceMilliseconds = 30;
    public const int RequiredSupport = 3;
    public const int LowConfidenceAfterUnusable = 3;
    public const int ReleaseAfterUnusable = 6;

    private readonly List<LipSyncWindowObservation> _recent = [];
    private readonly List<LipSyncWindowObservation> _distantRun = [];
    private long _sequence;
    private double? _lockedCorrected;
    private double? _lockedRaw;
    private double _lockedConfidence;
    private double _lockedSpread;
    private int _lockedSupport;
    private int _consecutiveUnusable;
    private SyncResult? _lastStableResult;
    private SyncResult? _lastStableRawResult;

    public LipSyncTrackerSnapshot Current { get; private set; } = Empty("Tracker reset");

    public LipSyncTrackerSnapshot Add(LipSyncAnalysisResult analysis, DateTimeOffset? observedAt = null)
    {
        var observation = Observe(analysis, observedAt ?? DateTimeOffset.UtcNow);
        _recent.Add(observation);
        if (_recent.Count > Capacity) _recent.RemoveAt(0);

        if (_lockedCorrected is null) return Current = Acquire(observation);
        return Current = UpdateLock(observation);
    }

    public LipSyncTrackerSnapshot Reset(string reason = "Tracker reset")
    {
        _recent.Clear(); _distantRun.Clear(); _lockedCorrected = null; _lockedRaw = null; _lockedConfidence = 0;
        _lockedSpread = 0; _lockedSupport = 0; _consecutiveUnusable = 0; _lastStableResult = null; _lastStableRawResult = null;
        return Current = Empty(reason);
    }

    private LipSyncTrackerSnapshot Acquire(LipSyncWindowObservation latest)
    {
        _distantRun.Clear();
        if (!latest.Accepted) _consecutiveUnusable++; else _consecutiveUnusable = 0;
        var candidate = BestCluster(LatestConsensusWindow());
        if (candidate.Items.Count == 0)
            return Snapshot(LipSyncTrackerState.WaitingForSpeech, null, null, null, 0, null, LipSyncLockEvent.None,
                latest.Accepted ? "No consensus cluster" : latest.Status);

        var competing = BestCluster(LatestConsensusWindow().Where(item => !candidate.Items.Contains(item)).ToArray());
        var dominant = candidate.Items.Count >= RequiredSupport && candidate.Items.Count >= competing.Items.Count + 2;
        if (!dominant)
            return Snapshot(LipSyncTrackerState.Acquiring, ResultFor(candidate.Corrected), ResultFor(candidate.Raw),
                ConsensusConfidence(candidate), candidate.Items.Count, candidate.Spread, LipSyncLockEvent.None,
                $"Acquiring: {candidate.Items.Count} agreeing, {competing.Items.Count} competing");

        ApplyLock(candidate);
        return Snapshot(LipSyncTrackerState.Locked, ResultFor(_lockedCorrected!.Value), ResultFor(_lockedRaw!.Value),
            _lockedConfidence, _lockedSupport, _lockedSpread, LipSyncLockEvent.Acquired, "Lock acquired from temporal consensus");
    }

    private LipSyncTrackerSnapshot UpdateLock(LipSyncWindowObservation latest)
    {
        if (!latest.Accepted)
        {
            _distantRun.Clear(); _consecutiveUnusable++;
            if (_consecutiveUnusable >= ReleaseAfterUnusable)
            {
                _lockedCorrected = null; _lockedRaw = null; _lockedSupport = 0; _lockedConfidence = 0; _lockedSpread = 0;
                return Snapshot(LipSyncTrackerState.WaitingForSpeech, null, null, null, 0, null, LipSyncLockEvent.Released,
                    $"Lock released after {_consecutiveUnusable} unusable windows");
            }
            var state = _consecutiveUnusable >= LowConfidenceAfterUnusable ? LipSyncTrackerState.LowConfidence : LipSyncTrackerState.Locked;
            var decayed = _lockedConfidence * Math.Pow(.82, _consecutiveUnusable);
            return Snapshot(state, ResultFor(_lockedCorrected!.Value), ResultFor(_lockedRaw!.Value), decayed,
                _lockedSupport, _lockedSpread, LipSyncLockEvent.None, $"Retaining lock through {_consecutiveUnusable} unusable window(s)");
        }

        var distance = Math.Abs(latest.CorrectedMilliseconds!.Value - _lockedCorrected!.Value);
        if (distance <= AgreementToleranceMilliseconds)
        {
            _consecutiveUnusable = 0; _distantRun.Clear();
            var cluster = ClusterAround(LatestConsensusWindow(), _lockedCorrected.Value);
            if (cluster.Items.Count > 0) ApplyLock(cluster);
            return Snapshot(LipSyncTrackerState.Locked, ResultFor(_lockedCorrected!.Value), ResultFor(_lockedRaw!.Value),
                _lockedConfidence, _lockedSupport, _lockedSpread, LipSyncLockEvent.None, "Latest window supports current lock");
        }

        _consecutiveUnusable = 0;
        if (_distantRun.Count == 0 || Math.Abs(latest.CorrectedMilliseconds.Value - WeightedMedian(_distantRun, item => item.CorrectedMilliseconds!.Value)) <= AgreementToleranceMilliseconds)
            _distantRun.Add(latest);
        else
        {
            _distantRun.Clear(); _distantRun.Add(latest);
        }

        if (_distantRun.Count >= RequiredSupport)
        {
            var replacement = Cluster(_distantRun);
            var previous = _lockedCorrected.Value; ApplyLock(replacement); _distantRun.Clear();
            return Snapshot(LipSyncTrackerState.Locked, ResultFor(_lockedCorrected!.Value), ResultFor(_lockedRaw!.Value),
                _lockedConfidence, _lockedSupport, _lockedSpread, LipSyncLockEvent.Changed,
                $"Lock changed from {previous:+0.0;-0.0;0.0} ms after three consecutive agreeing distant windows");
        }

        var pendingState = _distantRun.Count >= 2 ? LipSyncTrackerState.LowConfidence : LipSyncTrackerState.Locked;
        return Snapshot(pendingState, ResultFor(_lockedCorrected.Value), ResultFor(_lockedRaw!.Value),
            _lockedConfidence * (_distantRun.Count == 1 ? .85 : .65), _lockedSupport, _lockedSpread, LipSyncLockEvent.None,
            $"Possible offset change: {_distantRun.Count} consecutive distant window(s)");
    }

    private LipSyncWindowObservation Observe(LipSyncAnalysisResult analysis, DateTimeOffset observedAt)
    {
        var margin = analysis.CorrelationMargin ?? 0;
        var confidence = analysis.Confidence ?? 0;
        var spread = analysis.SpreadMilliseconds ?? double.PositiveInfinity;
        var accepted = analysis.HasEstimate && analysis.RawResult is not null && analysis.Markers.Count >= 2 && confidence >= .45 && margin >= .06 && spread <= 90;
        var markerFactor = Math.Clamp(analysis.Markers.Count / 5d, .4, 1);
        var marginFactor = Math.Clamp(.45 + margin * 2.5, .45, 1);
        var spreadFactor = double.IsFinite(spread) ? Math.Clamp(1 - spread / 120d, .25, 1) : .25;
        var weight = accepted ? Math.Max(.01, confidence * markerFactor * marginFactor * spreadFactor) : 0;
        return new(++_sequence, observedAt, accepted, analysis.Result?.SignedMilliseconds, analysis.RawResult?.SignedMilliseconds,
            confidence, analysis.Markers.Count, analysis.SpreadMilliseconds, analysis.CorrelationMargin, weight, analysis.Status);
    }

    private IReadOnlyList<LipSyncWindowObservation> LatestConsensusWindow() => _recent.TakeLast(ConsensusWindowCount).ToArray();

    private static ClusterResult BestCluster(IReadOnlyList<LipSyncWindowObservation> observations)
    {
        var accepted = observations.Where(item => item.Accepted).ToArray();
        if (accepted.Length == 0) return ClusterResult.Empty;
        return accepted.Select(seed => ClusterAround(accepted, seed.CorrectedMilliseconds!.Value))
            .OrderByDescending(cluster => cluster.Items.Count).ThenByDescending(cluster => cluster.Items.Sum(item => item.Weight))
            .ThenBy(cluster => Math.Abs(cluster.Corrected)).First();
    }

    private static ClusterResult ClusterAround(IReadOnlyList<LipSyncWindowObservation> observations, double centre)
    {
        var selected = observations.Where(item => item.Accepted && Math.Abs(item.CorrectedMilliseconds!.Value - centre) <= AgreementToleranceMilliseconds).ToArray();
        if (selected.Length == 0) return ClusterResult.Empty;
        var refined = WeightedMedian(selected, item => item.CorrectedMilliseconds!.Value);
        selected = selected.Where(item => Math.Abs(item.CorrectedMilliseconds!.Value - refined) <= AgreementToleranceMilliseconds).ToArray();
        return Cluster(selected);
    }

    private static ClusterResult Cluster(IReadOnlyList<LipSyncWindowObservation> selected)
    {
        if (selected.Count == 0) return ClusterResult.Empty;
        var corrected = WeightedMedian(selected, item => item.CorrectedMilliseconds!.Value);
        var raw = WeightedMedian(selected, item => item.RawMilliseconds!.Value);
        var deviations = selected.Select(item => Math.Abs(item.CorrectedMilliseconds!.Value - corrected)).OrderBy(value => value).ToArray();
        var spread = Median(deviations);
        return new(selected.ToArray(), corrected, raw, spread);
    }

    private void ApplyLock(ClusterResult cluster)
    {
        _lockedCorrected = cluster.Corrected; _lockedRaw = cluster.Raw; _lockedSpread = cluster.Spread;
        _lockedSupport = cluster.Items.Count; _lockedConfidence = ConsensusConfidence(cluster); _consecutiveUnusable = 0;
        _lastStableResult = ResultFor(cluster.Corrected); _lastStableRawResult = ResultFor(cluster.Raw);
    }

    private static double ConsensusConfidence(ClusterResult cluster)
    {
        if (cluster.Items.Count == 0) return 0;
        var withinWindow = cluster.Items.Sum(item => item.WindowConfidence * item.Weight) / Math.Max(.0001, cluster.Items.Sum(item => item.Weight));
        var support = Math.Clamp(cluster.Items.Count / 5d, .35, 1);
        var agreement = Math.Clamp(1 - cluster.Spread / AgreementToleranceMilliseconds, .2, 1);
        return Math.Clamp(withinWindow * (.45 + .55 * support) * agreement, 0, 1);
    }

    private LipSyncTrackerSnapshot Snapshot(LipSyncTrackerState state, SyncResult? result, SyncResult? rawResult, double? confidence,
        int support, double? spread, LipSyncLockEvent lockEvent, string reason) =>
        new(state, result, rawResult, confidence, support, _recent.Count, spread, _consecutiveUnusable, lockEvent, reason,
            _lastStableResult, _lastStableRawResult, _recent.ToArray());

    private static LipSyncTrackerSnapshot Empty(string reason) =>
        new(LipSyncTrackerState.WaitingForSpeech, null, null, null, 0, 0, null, 0, LipSyncLockEvent.None, reason, null, null, []);

    private static SyncResult ResultFor(double value)
    {
        var rounded = Math.Round(Math.Abs(value), 1);
        var wording = Math.Abs(value) < .05 ? "AUDIO AND VIDEO IN SYNC"
            : value > 0 ? $"AUDIO LEADS VIDEO BY {rounded:0.#} ms" : $"AUDIO LAGS VIDEO BY {rounded:0.#} ms";
        return new(value, wording, true);
    }

    private static double WeightedMedian(IReadOnlyList<LipSyncWindowObservation> values, Func<LipSyncWindowObservation, double> selector)
    {
        var ordered = values.OrderBy(selector).ToArray(); var half = ordered.Sum(item => item.Weight) / 2; double sum = 0;
        foreach (var item in ordered) { sum += item.Weight; if (sum >= half) return selector(item); }
        return selector(ordered[^1]);
    }

    private static double Median(IReadOnlyList<double> values) => values.Count == 0 ? 0
        : values.Count % 2 == 0 ? (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2 : values[values.Count / 2];

    private sealed record ClusterResult(IReadOnlyList<LipSyncWindowObservation> Items, double Corrected, double Raw, double Spread)
    {
        public static ClusterResult Empty { get; } = new([], 0, 0, 0);
    }
}
