# Architecture

Kairix Quick A/V Sync now has three deliberate layers.

```text
Windows Media Foundation + WASAPI ─┐
future macOS AVFoundation ────├─> ICaptureBackend / common samples
future Linux backend ───────┘                 │
                                                   ▼
                                      Kairix.QuickAVSync.Core
                                  timing / buffers / clap analysis
                                                   │
                                                   ▼
                                             sync result
```

## Projects

### `Kairix.QuickAVSync.Core` (`net10.0`)

Portable engine with no Windows Desktop dependency:

- capture/session and detector contracts;
- platform-neutral device, format, audio, video, status, and timestamp models;
- rational frame rates, field identity, and centralized reconstructed-field timestamps;
- bounded rolling buffers and work-window selection;
- adaptive PCM transient detector and waveform builder;
- luminance-only `IVisualClapDetector` with the motion implementation;
- clock-domain correlation, discontinuity detection, and quality propagation;
- device ranking, conservative audio/video pairing, sync wording, and history;
- deterministic synthetic backend and known-offset fixtures;
- analysis-generation guard for stale-result rejection.
- fixed-capacity rolling buffers clear overwritten and explicitly cleared references; snapshots are copies, not retained live storage.
- platform-neutral input-signal provenance/authority/lock models, provider coordination, passive cadence analysis, and source-aware format recommendations.
- platform-neutral capture-format classification that keeps common HD and conventional SD modes concise while retaining every driver mode for advanced access.

Core samples safely own their arrays. Backends must not mutate arrays after publishing them. The Windows backend extracts independently configurable analysis luma and BGRA presentation rasters (defaults 640×360 and 160×90) before crossing the boundary. Luma alone feeds automatic visual analysis. Every `VideoFrame` identifies its native source sample, temporal position, progressive/field kind, and whether its review timestamp is direct or reconstructed.

### `Kairix.QuickAVSync.Windows` (`net10.0-windows`)

Windows infrastructure:

- Media Foundation activation, native type selection, synchronous source-reader worker, sample/device timestamp extraction, native row-parity field separation, bob, and luma/presentation conversion;
- Config Manager/SetupAPI Container ID lookup;
- MMDevice endpoint/property enumeration;
- WASAPI shared-mode PCM capture with endpoint QPC timestamps;
- Windows memory/process status, bounded queued local logging, and settings persistence. The single log writer batches disk work away from capture callbacks and is flushed on application disposal.

Media Foundation native-mode diagnostics retain whether the interlace attribute was present, its raw value, interpreted scan/layout/order, and the final negotiated media type. Missing metadata never silently becomes progressive.

## Source identification

Kairix deliberately separates the authoritative Media Foundation **capture output** from the pre-conversion **physical input signal** and from **observed estimates**. `IInputSignalProvider` permits generic Windows metadata and future optional vendor adapters without putting vendor code in Core. `InputSignalCoordinator` applies explicit precedence: authoritative standard device metadata, authoritative vendor metadata, user declaration, then high/medium/low observed estimates. A provider exception is isolated and never prevents capture.

The generic Windows provider currently returns unavailable because no universal documented Windows contract exposes connector lock, source dimensions, cadence, and scan state across ordinary capture hardware. Passive `ObservedSignalAnalyzer` therefore samples the bounded luma stream in the background. It measures timestamp cadence/jitter, shared consecutive-frame content evidence, periodic paired repeats, and alternating row-parity evidence. Temporal cadence and scan mode remain separate; absence of interlace evidence never proves progressive scan. Static and sensor-noise-only scenes do not satisfy the activity gate needed for a repeat/cadence conclusion.

Passive source estimates never change capture or reconstruction settings. A strong A-A/B-B cadence may suggest a half-rate progressive transport plus field reconstruction, but operator intent is required. No vendor runtime is a hard dependency.

`CaptureOpenOptions` keeps the exact native capture mode separate from optional `FieldReconstructionOptions`. The latter carries the progressive transport rate, target field rate, and field order without changing `ICaptureSession.CurrentFormat`, which remains the authoritative Media Foundation result.

### `Kairix.QuickAVSync` (`net10.0-windows`, WPF)

Views, custom waveform/sync/trend controls, commands, presentation state, WPF image conversion, and composition of the Core and Windows backends. The trend control projects numeric points directly from the bounded session-history collection and never retains historical media independently. WPF remains the right V1 choice; this pass deliberately did not introduce another UI framework. The view model owns each event-analysis, passive-analysis, debounced-reconnect, and capture lifetime: supersession cancels and awaits work, generation checks reject stale UI delivery, and capture callbacks are detached before a retiring session's buffers are cleared.

## Capture and timing flow

```text
ICaptureSession
  ├─ VideoFrame (frame/field identity + small owned luma + bounded BGRA presentation + timestamp/domain)
  │      ├─ bounded rolling buffer
  │      ├─ coalesced latest preview
  │      └─ cancellable work-window analysis by the one selected visual detector engine
  └─ AudioChunk (float PCM + timestamp/domain)
         ├─ bounded rolling buffer
         └─ adaptive transient detector → Audio Zero

Fixed event reference + independently movable Audio/Auto/Manual/Playhead marks → selected result mode → comparable-domain check → SyncResult
```

Windows video prefers `MFSampleExtension_DeviceTimestamp`, which Microsoft defines as the QPC-epoch MFTIME domain in 100 ns units. WASAPI capture's QPC position is also delivered in 100 ns units. Those observations are comparable. `IMFSample::GetSampleTime` is retained as a stream-relative fallback but is not silently compared with endpoint QPC. See [capture backends](CAPTURE_BACKENDS.md).

Native capture workers own their apartment-bound COM resources until their worker task exits. Normal stop first cancels, detaches forwarding handlers, flushes the source reader as appropriate, and awaits the worker. If that bounded wait expires, the backend reports a `CaptureWorkerTerminationException`, retains the worker/session lifetime, and does not release Source Reader, Media Foundation, or WASAPI objects from another thread. The caller logs the failure and does not reopen over the unresolved session.

Explicit native-mode selection is strict. The Windows backend attempts only the exact stable mode ID and reads the active media type back after `SetCurrentMediaType`; disagreement in dimensions, rational rate, scan/layout/field order, or pixel format fails the open. Auto remains the only fallback path.

For explicit woven-field reconstruction, the authoritative capture mode remains progressive (for example, 1920×1080 25p YUY2) while the selected interpretation makes the review cadence interlaced (50i). That selected interpretation is the sole runtime reconstruction truth; there is no separate enable switch. The locked native buffer is converted twice: even or odd source rows are selected before downscale, and each selected parity is expanded independently with deterministic nearest-line bob into both analysis and presentation images. No full woven frame is downscaled and split later, and the two temporal positions do not share image content.

`ReconstructedFieldTimestampModel` derives the exact field interval from the target rational rate. The current phase assumption is `CaptureTimestampRepresentsSecondField`: the configured first field receives `T - field interval`, and the configured second field receives `T`. Bottom-first changes actual temporal ordering, not merely labels. Derived observations retain clock domain and timing quality, while timestamp-origin metadata avoids implying that both fields were timestamped directly by hardware. This phase assumption has not yet been physically calibrated.

Every Windows video frame carries platform-neutral observations for DeviceTimestamp, sample time, Source Reader time, and monotonic host arrival. Core analyzes original capture order before review sorting, collapses exact duplicate primary timestamps to one navigation position, invalidates backwards/duplicate timestamp measurements and gross declared/observed cadence mismatch, and retains distinct-time near-identical images as diagnostic evidence. `FrameContentAnalyzer` is shared by passive and frozen-timeline paths; it may report repeated pairs and estimated unique-image rate but never synthesizes fields or deletes samples.

In reconstruction mode the capture worker emits two field frames sharing one `NativeSampleIndex`. Review navigation and visual detection use the interpreted field rate. `FrameTimingAnalyzer` analyzes derived media timestamps at that review cadence, but groups arrival/device/sample/reader observations by native identity and reports the factual transport cadence separately. Audio remains unchanged on the WASAPI QPC timeline.

Measurement compensation is a separate fourth layer. `VideoTimingCompensation` never mutates frames or observations. For explicit reconstruction its automatic offset is the exact target field interval; corrected visual time is `raw interpreted visual time - effective video offset`. The same offset is applied to every field in a pair, so 20 ms raw spacing remains 20 ms corrected spacing. `EventReviewState` retains raw candidate, manual mark, and playhead timestamps while calculating Auto, Manual Preview, and Manual Result through this helper. Detector proximity and video-window selection are centered at `audio + effective offset`, because detection still examines raw captured frames.

`VideoTimingProfileKey` is the single stable key for manual overrides and includes device identity, native mode identity, reconstruction state, field order, and target field rate. Session history snapshots corrected result, raw result, effective offset, and automatic/manual provenance so later settings changes cannot rewrite prior events.

## Processing and presentation performance

`CaptureOpenOptions` keeps three rasters distinct: the native capture raster selected from Media Foundation, the detection raster stored as `VideoFrame.Luma`, and the review raster stored as `PresentationBgra`. Changing either processing raster reconnects the same exact native mode and interpretation. A reusable conversion plan precomputes progressive/top/bottom source maps. NV12, YUY2, and UYVY use direct luma-byte reads for analysis; only presentation performs YUV-to-BGR conversion.

The live path queues the newest `VideoFrame` and creates a WPF bitmap only when that frame reaches the dispatcher. Periodic passive analysis snapshots the rolling buffer rather than retaining a second full-frame queue. Detector cell density scales with input resolution and rents a bounded set of scratch arrays. Rolling buffers retain references and grow as captured frames arrive; the UI estimates analysis plus presentation image bytes from raster, temporal rate, and requested duration.

WPF colors are semantic `DynamicResource` values supplied by Graphite, Midnight, Light, High Contrast, Synthwave, Terminal, or Solar Flare dictionaries. Runtime replacement of the active dictionary updates standard and custom-drawn controls. Settings writes are debounced for interactive controls and synchronously flushed at shutdown.

The signed calculation remains `visual - audio`: positive is audio leads, negative is audio lags. Core returns `TIMING DOMAINS NOT CORRELATED` instead of a number when domains differ.

`EventReviewState` owns the current event reference and keeps it fixed for the event lifetime. Audio correction, playhead preview, automatic visual selection, and committed manual visual selection are independent state transitions. Only a genuinely new event or Live View finalizes the current result for session history, and finalization is idempotent.

A displayed automatic result does not pause the detector. A new automatic event remains pending while one selected engine analyzes its bounded work window. A visual match atomically commits a confirmed Auto Result and normal history entry. If visual matching fails, sufficiently impulsive audio commits an Audio Candidate with waveform/audio mark/review frames but no measurement or history entry; weaker unmatched audio is discarded without changing the display. Both retained outcomes return to ARMED and may be replaced by a later admissible event. Manual Clap and explicit marker/playhead edits enter manual review immediately instead.

Timeline integrity and selected-point measurement are separate concepts. `FrameTimingAnalysis` can invalidate an entire event for trusted automatic measurement while retaining its diagnostic status. In Manual Preview or Manual Result, `EventReviewState` calculates from the explicitly selected audio and video timestamps through the existing clock-correlation and video-compensation rules. A comparable pair therefore remains measurable even when the surrounding timeline is invalid; uncorrelated selected clocks still return no number. `TimelineIntegrityText` remains independently visible.

## Concurrency and ownership

- Capture workers never wait for WPF rendering or visual analysis.
- The rolling buffers have fixed capacities and replace the oldest owned samples.
- Preview dispatch stores only the newest pending frozen image.
- Work-window/waveform construction and visual analysis run on background tasks.
- Each event receives an increasing generation. Cancellation plus the generation check prevents a completed stale detector from changing current UI state.
- Reconnect unsubscribes callbacks before disposing the prior session.

## Future platforms

- **Windows (current):** WPF UI, Media Foundation video, MMDevice/WASAPI audio.
- **macOS (future):** likely AVFoundation backend implementing the same Core contracts. No current support claim.
- **Linux (future):** likely a combination of PipeWire, V4L2, ALSA, or another appropriate stack after research. No current support claim.
- **Future UI:** Avalonia or another cross-platform UI could consume Core later. WPF is not being replaced for Windows V1.

## Operator UI and diagnostics

The WPF shell separates routine operation from engineering detail. The normal result column binds only the result, evidence-only confidence, and the configured bounded session-history summaries. The input panel keeps capture mode, driver-negotiated output, observed delivery, source-cadence evidence, interpretation, and live audio visually distinct. Settings uses a theme-aware left navigation strip with named Detection, Appearance, Review, Capture, Shortcuts, and About pages. About remains the detailed home for transport/reconstruction/phase, memory, raw-versus-corrected, and last-event detector diagnostics. Collapsing Settings retains a narrow reopen rail.

Waveform rendering consumes the same immutable peak-amplitude array for Centered Fill, Centered Bars, Centered Line, Peak Fill, Peak Bars, and Peak Line. Centered modes use the drawing area's vertical midpoint; Peak modes put zero at its bottom and extend levels upward. A display-only transform applies either snapshot-wide Auto Gain (90% target, with a -50 dBFS minimum useful peak), direct Linear scale, or a floored 20·log10 dB scale. The transform is invoked only while rendering: it never rebuilds or mutates audio samples, detector state, timestamps, review marks, or results. Style/amplitude changes invalidate drawing only. The video playhead is drawn with a theme-specific contrasting outline while the existing audio marker remains unchanged. ARMED/HOLD is a session latch over the persisted Automatic detection master setting and never stops capture or buffering.

## Visual detector engines and resolution isolation

`VisualDetectorFactory` selects exactly one platform-neutral `IVisualClapDetector` for each event. Both engines consume one shared bounded transition-feature pass; they do not duplicate capture, rolling buffers, timing compensation, reconstruction, waveform, review, or history.

`MotionVisualClapDetector` is the default Human Clap engine. It requires multiple localized pre-contact transitions, scores coarse spatial continuity, approach quality, contact drop, and post-contact settle, and ranks every credible pair. An onset/reset after a quiet hold cannot outrank a genuine approach/contact sequence. `FlashTestSignalVisualDetector` instead requires a stable luminance baseline and selects the first strong positive global or central-region onset; negative disappearance/reset edges are ineligible. Each engine uses its own bounded minimum quality floor. Sensitivity changes acceptance thresholds, not evidence-derived confidence, and audio proximity remains only a weak tie-breaker.

Experimental Speech / Lip Sync is a separate automatic analysis path, not an `IVisualClapDetector` and not part of clap-event admission. The operator selects a normalized per-device mouth ROI within the actual `Uniform`-fitted source-image rectangle. The direct-manipulation overlay moves, redraws, and resizes from eight handles while preserving source coordinates across host size and letterbox/pillarbox changes. When enabled, a one-second coordinator starts at most one background analysis over the newest five seconds of bounded rolling-buffer snapshots; a slow analysis is skipped rather than queued, and live video never enters Hold. **Analyze Now** uses that same path.

The window analyzer correlates lightweight local mouth motion with audio activity over a corrected ±300 ms domain. Matching remains deterministic, monotonic, and one-to-one, and materially separate competing peaks remain ambiguous. At most ten independent event markers are retained per window. Above it, `LipSyncTracker` retains only ten scalar observations and no frames, waveform, samples, thumbnails, or snapshots. A dominant three-of-latest-five cluster within 30 ms acquires a lock; its displayed value is a weighted median whose confidence combines window confidence, marker count, correlation margin, support, and spread. One distant result is ignored, two lower health, and three consecutive strong agreeing distant results change the lock. Unusable windows decay confidence, become Low Confidence after three, and release after six. The newest accepted window supplies the bounded waveform and markers while the tracker supplies the live result. Session history receives a RAM-only processed review snapshot only on first lock or confirmed lock change and reuses the existing Hold/history path. Raw timestamps and raw `visual - audio` offsets are preserved, while operator-facing values use the captured `VideoTimingOffset`. Capture generation, selected device, ROI, selected mode, Auto preference, request identity, and disposal state are revalidated before a result can commit.

`VisualDetectionTrace` retains the selected engine and its bounded quality components: Human approach/continuity/drop/settle/margin or Flash pre-stability/luma/changed-fraction/onset/margin. The WPF layer combines that trace with raw audio/expected/chosen timestamps, temporal/native/field identity, raw/compensated/corrected values, score/confidence, analysis time, backend conversion average/maximum, timestamp faults, and audio-continuity faults in one bounded log/UI diagnostic. Audio Candidate diagnostics retain peak, noise floor, RMS, crest, peak/noise, attack, and fallback outcome.

Detection resolution enters only native-buffer-to-luma conversion and spatial analysis. `VideoFrame.Timestamp`, `NativeSampleIndex`, `TemporalIndex`, `TimingObservation`, reconstruction position, and measurement compensation are assigned independently of output raster dimensions. A resolution change currently reconnects because conversion plans are session-scoped, but deterministic same-resolution and changed-resolution reconnect fixtures retain phase. No settling gate is justified by current deterministic evidence; physical device evidence would be required before adding one.
