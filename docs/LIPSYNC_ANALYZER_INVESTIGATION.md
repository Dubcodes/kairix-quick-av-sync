# Speech / Lip Sync analyzer investigation

Date: 2026-12-05

This is development evidence, not a product capability claim. The personal fixture and all derived media/model files remain ignored under the repository. No model or runtime dependency is included in the application.

## Real-fixture baseline

Fixture `2026-12-04 09-36-51.mp4` is 66.98 seconds of 1920×1080 50 fps H.264 video with 48 kHz stereo AAC audio. Its absolute A/V delay is unknown. The untouched `SpeechLipSyncAnalyzer` from commit `649c5b068dd6cfd6f573b12142c0fc65981d3c3b` was run over 62 overlapping five-second windows at one-second steps, using the 640×360 application analysis raster and normalized mouth/jaw ROI `0.44,0.47,0.18,0.22`.

| Result | Count |
|---|---:|
| Accepted | 5 / 62 (8.1%) |
| Rejected | 57 / 62 (91.9%) |
| Ambiguous-correlation rejection | 57 / 62 (91.9%) |
| Accepted catastrophic aliases (`abs(result) >= 150 ms`) | 2 / 5 (40.0%) |

Accepted values were `-220`, `+260`, `+20`, `-40`, and `-60 ms`; median `-40 ms`. Per-window evidence is written to ignored `artifacts/fixture-analysis/lipsync-real/baseline-windows.csv`.

## Candidate localization models

| Role | Exact model | Upstream | License | SHA-256 | Bytes |
|---|---|---|---|---|---:|
| Face detection | `face_detection_yunet_2023mar.onnx` | [OpenCV Zoo YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) | MIT model-directory license | `8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4` | 232,589 |
| 68 landmarks | `pipnet_r18_300w_celeba_68.onnx` | [yakhyo/pipnet-onnx](https://github.com/yakhyo/pipnet-onnx/tree/d787dd3fc230a18f3fb52c5118eb6cb4540d0bb7) / [original PIPNet](https://github.com/jhb86253817/PIPNet) | MIT repositories | `63fa56fd4b8f6ccc4b88f2b36e00fa3d8c21a2c4244ab9381e8b432cef35197b` | 47,906,949 |

The PIPNet 68-point export identifies 300W plus unlabeled CelebA as its GSSL training inputs. Repository/model licensing and training-dataset redistribution rights are separate questions; production redistribution remains blocked pending a deliberate training-data/license review.

The prototype used OpenCV 4.12 CPU DNN. Measured mean cost on this Windows development machine was approximately 3.0–3.3 ms of face-detector work per source frame when refreshed every fifth frame, plus 25.5–26.6 ms PIPNet inference per analyzed frame. A five-second 50 fps window would therefore require about 6.4 seconds for landmarks alone if every frame were processed. Periodic landmarks plus tracking/interpolation would be mandatory for the existing one-second cadence.

For a possible .NET implementation, ONNX Runtime 1.32's measured Windows native DLL was 22,668,640 bytes. The two models plus that DLL would add approximately 70.8 MB before managed glue/resources, implying an owner EXE around 211 MB versus the current approximately 140 MB. This is an estimate, not a published build measurement.

## Compared development architectures

The development-only prototype compared:

1. current generic ROI motion plus RMS baseline;
2. YuNet/PIPNet-aligned 96×64 canonical-mouth image motion and dark-area change;
3. normalized lip-opening geometry plus common-motion-reduced mouth evidence against positive log-energy derivative and spectral flux.

The strongest candidate was landmark/mouth evidence plus spectral onset. It used a mean-centered lag surface and a development-only ±500 ms search to expose boundary aliases; neither this range nor any acceptance threshold was moved into production.

At original scale it accepted 45/62 windows (72.6%), substantially above the baseline 5/62. Its zero-shift aggregate was `+20 ms`. Known-shift aggregate response was:

| Injected delta | Accepted | Median estimate | Delta from zero-shift median | Direction/size assessment |
|---:|---:|---:|---:|---|
| -200 ms | 48 | +60 ms | +40 ms | wrong direction; alias failure |
| -120 ms | 49 | -20 ms | -40 ms | correct direction, severe under-response |
| -80 ms | 50 | -40 ms | -60 ms | correct direction, 20 ms short |
| -40 ms | 49 | 0 ms | -20 ms | correct direction, 20 ms short |
| 0 ms | 45 | +20 ms | 0 ms | baseline B |
| +40 ms | 45 | +60 ms | +40 ms | correct |
| +80 ms | 42 | +100 ms | +80 ms | correct |
| +120 ms | 43 | +140 ms | +120 ms | correct |
| +200 ms | 39 | +200 ms | +180 ms | correct direction, 20 ms short |

For windows accepted both before and after a shift, the median and 90th-percentile relative errors were 0 ms at original scale because correlation peaks normally translated exactly by the injected delta. That summary hides an unacceptable tail: 18/333 comparisons (5.4%) had at least 100 ms relative error, and only 315/333 (94.6%) moved in the correct direction. The aggregate `-200 ms` failure confirms the estimator can still select a different alias cluster as the accepted-window set changes.

## Synthetic distance-like probes

These are **SYNTHETIC DISTANCE-LIKE ROBUSTNESS PROBES**, created by shrinking the entire useful scene without aspect distortion and padding back to 640×360. They are not physical multi-distance validation.

| Synthetic scale | Face/landmark success | Median equivalent face size | Median mouth size before 96×64 normalization | Zero-shift accepted | Aggregate estimate | Relative-error tail |
|---:|---:|---:|---:|---:|---:|---|
| 100% | 100% | 136.4 px | 30.3 px | 45/62 (72.6%) | +20 ms | 18/333 catastrophic; p90 0 ms |
| 75% | 100% | 102.9 px | 22.7 px | 43/62 (69.4%) | +20 ms | 9/320 catastrophic; p90 0 ms |
| 50% | 100% | 70.6 px | 15.1 px | 48/62 (77.4%) | -40 ms | 22/356 catastrophic; p90 0 ms |
| 35% | 100% | 49.0 px | 10.7 px | 44/62 (71.0%) | +20 ms | 36/335 catastrophic; p90 180 ms |

Detection success does not mean reliable synchronization. The 50% aggregate moved by 60 ms without changing source timing, and the 35% error tail became materially worse. About 10–15 pixels of pre-normalization mouth extent is below the demonstrated reliable range for this prototype; a future UI should report `FACE TOO SMALL FOR RELIABLE LIP SYNC` instead of returning a number.

## Decision

Do not productize this model path yet. It improves useful-window rate and normalizes localization, but it fails the known-shift/scale reliability contract, is too slow when evaluated on every frame, and has unresolved training-data redistribution diligence. Production `SpeechLipSyncAnalyzer`, `LipSyncTracker`, tracker constants, UI, capture, timing compensation, reconstruction, Human Clap, and Flash behavior remain unchanged.

Reproducible development commands:

```powershell
dotnet run --project tools/Kairix.QuickAVSync.LipSyncFixtureRunner -c Release -- --input "2026-12-04 09-36-51.mp4" --output artifacts/fixture-analysis/lipsync-real
python tools/lipsync_fixture_prototype.py --input "2026-12-04 09-36-51.mp4" --models artifacts/fixture-analysis/lipsync-real/generated/models --pipnet-support artifacts/fixture-analysis/lipsync-real/generated/pipnet --output artifacts/fixture-analysis/lipsync-real/prototype-v4
```
