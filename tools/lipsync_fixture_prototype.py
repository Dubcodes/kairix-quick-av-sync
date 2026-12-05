"""Development-only real-fixture benchmark for candidate Speech/Lip Sync features.

This script never enters the product build. Models and generated reports are supplied
from ignored artifacts so licensing, accuracy, scale behavior, and runtime can be
measured before any production dependency decision.
"""

from __future__ import annotations

import argparse
import csv
import importlib.util
import math
import subprocess
import time
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np


FPS = 50
HOP_MS = 20
SHIFTS_MS = (-200, -120, -80, -40, 0, 40, 80, 120, 200)
SCALES = (1.0, 0.75, 0.5, 0.35)


@dataclass
class FeatureSet:
    normalized_visual: np.ndarray
    landmark_visual: np.ndarray
    mouth_opening_state: np.ndarray
    mouth_dark_state: np.ndarray
    face_valid: np.ndarray
    face_sizes: np.ndarray
    mouth_sizes: np.ndarray
    face_ms: float
    landmark_ms: float


class PipNetCv:
    def __init__(self, model_path: Path, support_path: Path) -> None:
        meanface_path = support_path / "model" / "meanface.py"
        spec = importlib.util.spec_from_file_location("kairix_pipnet_meanface", meanface_path)
        if spec is None or spec.loader is None:
            raise RuntimeError(f"Cannot load {meanface_path}")
        meanface = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(meanface)

        self.net = cv2.dnn.readNetFromONNX(str(model_path))
        self.output_names = self.net.getUnconnectedOutLayersNames()
        self.input_size = 256
        self.num_landmarks = 68
        self.neighbors = 10
        self.feature_size = 8
        self.reverse1, self.reverse2, self.max_len = meanface.get_meanface_info(self.num_landmarks, self.neighbors)

    def infer(self, image: np.ndarray, bbox: np.ndarray) -> np.ndarray:
        x1, y1, x2, y2 = map(float, bbox)
        width = x2 - x1 + 1
        height = y2 - y1 + 1
        x1 -= int(width * 0.1)
        y1 += int(height * 0.1)
        x2 += int(width * 0.1)
        y2 += int(height * 0.1)
        x1 = max(int(x1), 0)
        y1 = max(int(y1), 0)
        x2 = min(int(x2), image.shape[1] - 1)
        y2 = min(int(y2), image.shape[0] - 1)
        crop = image[y1 : y2 + 1, x1 : x2 + 1]
        rgb = cv2.cvtColor(cv2.resize(crop, (256, 256)), cv2.COLOR_BGR2RGB).astype(np.float32)
        mean = np.array([0.485, 0.456, 0.406], dtype=np.float32) * 255
        std = np.array([0.229, 0.224, 0.225], dtype=np.float32) * 255
        blob = np.ascontiguousarray(np.transpose((rgb - mean) / std, (2, 0, 1))[None], dtype=np.float32)
        self.net.setInput(blob)
        outputs = self.net.forward(self.output_names)
        output = dict(zip(self.output_names, outputs, strict=True))
        cls_map = output["cls_map"]
        offset_x = output["offset_x"]
        offset_y = output["offset_y"]
        nb_x = output["nb_x"]
        nb_y = output["nb_y"]
        landmarks = self._decode(cls_map, offset_x, offset_y, nb_x, nb_y)
        landmarks[:, 0] = landmarks[:, 0] * (x2 - x1 + 1) + x1
        landmarks[:, 1] = landmarks[:, 1] * (y2 - y1 + 1) + y1
        return landmarks

    def _decode(self, cls_map, offset_x, offset_y, nb_x, nb_y) -> np.ndarray:
        n, nb, size = self.num_landmarks, self.neighbors, self.feature_size
        cls_flat = cls_map.reshape(n, size * size)
        max_ids = np.argmax(cls_flat, axis=1)
        cols = (max_ids % size).astype(np.float32)
        rows = (max_ids // size).astype(np.float32)
        own_x = np.take_along_axis(offset_x.reshape(n, -1), max_ids[:, None], axis=1).squeeze(1)
        own_y = np.take_along_axis(offset_y.reshape(n, -1), max_ids[:, None], axis=1).squeeze(1)
        ids = np.broadcast_to(max_ids[:, None, None], (n, nb, 1))
        nb_own_x = np.take_along_axis(nb_x.reshape(n, nb, -1), ids, axis=2).squeeze(2)
        nb_own_y = np.take_along_axis(nb_y.reshape(n, nb, -1), ids, axis=2).squeeze(2)
        pred_x = (cols + own_x) / size
        pred_y = (rows + own_y) / size
        nb_pred_x = (cols[:, None] + nb_own_x) / size
        nb_pred_y = (rows[:, None] + nb_own_y) / size
        rev_x = nb_pred_x.reshape(-1)[self.reverse1 * nb + self.reverse2].reshape(n, self.max_len)
        rev_y = nb_pred_y.reshape(-1)[self.reverse1 * nb + self.reverse2].reshape(n, self.max_len)
        merged_x = np.mean(np.concatenate([pred_x[:, None], rev_x], axis=1), axis=1)
        merged_y = np.mean(np.concatenate([pred_y[:, None], rev_y], axis=1), axis=1)
        return np.stack([merged_x, merged_y], axis=1)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--models", required=True, type=Path)
    parser.add_argument("--pipnet-support", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--scales", default="1,0.75,0.5,0.35")
    return parser.parse_args()


def distance_probe(frame: np.ndarray, scale: float) -> np.ndarray:
    if scale == 1:
        return frame
    height, width = frame.shape[:2]
    small = cv2.resize(frame, (round(width * scale), round(height * scale)), interpolation=cv2.INTER_AREA)
    canvas = np.full_like(frame, 24)
    x = (width - small.shape[1]) // 2
    y = (height - small.shape[0]) // 2
    canvas[y : y + small.shape[0], x : x + small.shape[1]] = small
    return canvas


def canonical_mouth(frame: np.ndarray, landmarks: np.ndarray) -> np.ndarray:
    source = np.float32([landmarks[48], landmarks[54], landmarks[33]])
    target = np.float32([[18, 40], [78, 40], [48, 7]])
    transform = cv2.getAffineTransform(source, target)
    return cv2.warpAffine(cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY), transform, (96, 64), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)


def robust_normalize(values: np.ndarray) -> np.ndarray:
    finite = values[np.isfinite(values)]
    if finite.size == 0:
        return np.zeros_like(values)
    low, high = np.percentile(finite, [10, 90])
    output = np.clip((values - low) / max(1e-8, high - low), 0, 1)
    output[~np.isfinite(output)] = 0
    return output


def extract_video(input_path: Path, scale: float, detector, landmarker: PipNetCv) -> FeatureSet:
    capture = cv2.VideoCapture(str(input_path))
    if not capture.isOpened():
        raise RuntimeError(f"Cannot open {input_path}")
    canonical_previous = None
    mar_values, dark_values, motion_values, valid_values, face_sizes, mouth_sizes = [], [], [], [], [], []
    bbox = None
    face_seconds = 0.0
    landmark_seconds = 0.0
    index = 0
    while True:
        ok, source = capture.read()
        if not ok:
            break
        frame = distance_probe(cv2.resize(source, (640, 360), interpolation=cv2.INTER_AREA), scale)
        if index % 5 == 0 or bbox is None:
            started = time.perf_counter()
            detector.setInputSize((frame.shape[1], frame.shape[0]))
            _, faces = detector.detect(frame)
            face_seconds += time.perf_counter() - started
            if faces is not None and len(faces):
                face = max(faces, key=lambda item: item[2] * item[3])
                bbox = np.array([face[0], face[1], face[0] + face[2], face[1] + face[3]], dtype=np.float32)
            else:
                bbox = None
        if bbox is None:
            mar_values.append(np.nan); dark_values.append(np.nan); motion_values.append(np.nan); valid_values.append(0)
            face_sizes.append(0); mouth_sizes.append(0); canonical_previous = None; index += 1; continue
        try:
            started = time.perf_counter()
            landmarks = landmarker.infer(frame, bbox)
            landmark_seconds += time.perf_counter() - started
            mouth_width = max(1.0, float(np.linalg.norm(landmarks[60] - landmarks[64])))
            mar = (np.linalg.norm(landmarks[61] - landmarks[67]) + np.linalg.norm(landmarks[62] - landmarks[66]) + np.linalg.norm(landmarks[63] - landmarks[65])) / (3 * mouth_width)
            crop = canonical_mouth(frame, landmarks)
            inner = crop[31:53, 22:74]
            dark = float(np.mean(inner < np.percentile(crop, 30)))
            motion = 0.0 if canonical_previous is None else float(np.mean(cv2.absdiff(crop, canonical_previous))) / 255.0
            canonical_previous = crop
            mar_values.append(float(mar)); dark_values.append(dark); motion_values.append(motion); valid_values.append(1)
            face_sizes.append(math.sqrt(max(0.0, (bbox[2] - bbox[0]) * (bbox[3] - bbox[1]))))
            mouth_box = landmarks[48:68]
            mouth_sizes.append(math.sqrt(max(0.0, np.ptp(mouth_box[:, 0]) * np.ptp(mouth_box[:, 1]))))
        except (cv2.error, ValueError, IndexError):
            mar_values.append(np.nan); dark_values.append(np.nan); motion_values.append(np.nan); valid_values.append(0)
            face_sizes.append(0); mouth_sizes.append(0); canonical_previous = None
        index += 1
    capture.release()
    mar = fill_missing(np.asarray(mar_values)); dark = fill_missing(np.asarray(dark_values)); motion = fill_missing(np.asarray(motion_values))
    mar_delta = np.diff(mar, prepend=mar[0])
    mouth_opening = np.maximum(0, mar_delta)
    dark_change = np.abs(np.diff(dark, prepend=dark[0]))
    normalized = smooth(0.70 * robust_normalize(motion) + 0.30 * robust_normalize(dark_change))
    landmark = smooth(0.55 * robust_normalize(mouth_opening) + 0.25 * robust_normalize(motion) + 0.20 * robust_normalize(dark_change))
    count = max(1, len(mar_values))
    return FeatureSet(normalized, landmark, smooth(robust_normalize(mar)), smooth(robust_normalize(dark)),
        np.asarray(valid_values), np.asarray(face_sizes), np.asarray(mouth_sizes), face_seconds * 1000 / count, landmark_seconds * 1000 / count)


def fill_missing(values: np.ndarray) -> np.ndarray:
    good = np.flatnonzero(np.isfinite(values))
    if good.size == 0:
        return np.zeros_like(values)
    return np.interp(np.arange(values.size), good, values[good])


def smooth(values: np.ndarray) -> np.ndarray:
    return np.convolve(values, np.array([0.2, 0.6, 0.2]), mode="same")


def extract_audio(input_path: Path) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    command = ["ffmpeg", "-v", "error", "-i", str(input_path), "-map", "0:a:0", "-f", "f32le", "-acodec", "pcm_f32le", "-ar", "48000", "-ac", "1", "pipe:1"]
    samples = np.frombuffer(subprocess.check_output(command), dtype=np.float32)
    window, hop = 1200, 960
    log_energy, flux = [], []
    previous_spectrum = None
    taper = np.hanning(window).astype(np.float32)
    for first in range(0, max(0, len(samples) - window + 1), hop):
        block = samples[first : first + window]
        log_energy.append(math.log(max(1e-8, float(np.sqrt(np.mean(block * block))))))
        spectrum = np.abs(np.fft.rfft(block * taper))
        spectrum /= max(1e-8, float(np.linalg.norm(spectrum)))
        flux.append(0.0 if previous_spectrum is None else float(np.linalg.norm(np.maximum(0, spectrum - previous_spectrum))))
        previous_spectrum = spectrum
    energy = np.asarray(log_energy)
    positive_energy = np.maximum(0, np.diff(energy, prepend=energy[0]))
    rms_onset = smooth(robust_normalize(positive_energy))
    spectral_onset = smooth(0.55 * robust_normalize(np.asarray(flux)) + 0.45 * robust_normalize(positive_energy))
    return smooth(robust_normalize(energy)), rms_onset, spectral_onset


def local_peaks(values: np.ndarray) -> int:
    threshold = max(0.55, float(np.median(values) + 0.15))
    return sum(values[i] >= threshold and values[i] >= values[i - 1] and values[i] > values[i + 1] for i in range(1, len(values) - 1))


def estimate_window(visual: np.ndarray, audio: np.ndarray, start: int, shift_ms: int) -> dict:
    length = 5 * FPS
    v = robust_normalize(visual[start : start + length])
    a = robust_normalize(audio[start : start + length])
    valid_length = min(len(v), len(a))
    v, a = v[:valid_length], a[:valid_length]
    bins = []
    shift_bins = round(shift_ms / HOP_MS)
    for lag_ms in range(-500, 501, 20):
        lag_bins = round(lag_ms / HOP_MS)
        pairs_v, pairs_a = [], []
        for index in range(valid_length):
            audio_index = index - lag_bins + shift_bins
            if 0 <= audio_index < valid_length:
                pairs_v.append(v[index]); pairs_a.append(a[audio_index])
        x, y = np.asarray(pairs_v), np.asarray(pairs_a)
        x = x - np.mean(x); y = y - np.mean(y)
        denominator = math.sqrt(float(np.dot(x, x) * np.dot(y, y)))
        score = 0.0 if denominator < 1e-9 else float(np.dot(x, y) / denominator)
        bins.append((lag_ms, score))
    best_lag, best_score = max(bins, key=lambda item: (item[1], -abs(item[0])))
    competitor = max((item for item in bins if abs(item[0] - best_lag) >= 60), key=lambda item: (item[1], -abs(item[0])))
    margin = 0.0 if best_score < 1e-9 else max(0.0, (best_score - competitor[1]) / best_score)
    visual_events, audio_events = local_peaks(v), local_peaks(a)
    accepted = best_score >= 0.15 and margin >= 0.05 and visual_events >= 2 and audio_events >= 2
    reason = "" if accepted else "weak score" if best_score < 0.15 else "ambiguous" if margin < 0.05 else "not enough events"
    return {"accepted": accepted, "lag": best_lag, "score": best_score, "competitor": competitor[1], "margin": margin, "visual_events": visual_events, "audio_events": audio_events, "reason": reason}


def benchmark_mode(mode: str, scale: float, visual: np.ndarray, audio: np.ndarray) -> tuple[list[dict], list[dict]]:
    windows = []
    for shift in SHIFTS_MS:
        for second in range(62):
            result = estimate_window(visual, audio, second * FPS, shift)
            windows.append({"mode": mode, "scale": scale, "shift": shift, "start": second, **result})
    summaries = []
    originals = {row["start"]: row for row in windows if row["shift"] == 0 and row["accepted"]}
    base_values = [row["lag"] for row in originals.values()]
    base = float(np.median(base_values)) if base_values else math.nan
    for shift in SHIFTS_MS:
        selected = [row for row in windows if row["shift"] == shift and row["accepted"]]
        values = [row["lag"] for row in selected]
        relative_errors = [abs(row["lag"] - originals[row["start"]]["lag"] - shift) for row in selected if row["start"] in originals]
        catastrophic = sum(error >= 100 for error in relative_errors)
        summaries.append({"mode": mode, "scale": scale, "shift": shift, "accepted": len(selected), "total": 62,
            "median": float(np.median(values)) if values else math.nan, "base": base,
            "delta": (float(np.median(values)) - base) if values else math.nan,
            "median_relative_error": float(np.median(relative_errors)) if relative_errors else math.nan,
            "p90_relative_error": float(np.percentile(relative_errors, 90)) if relative_errors else math.nan,
            "catastrophic": catastrophic, "compared": len(relative_errors)})
    return windows, summaries


def write_csv(path: Path, rows: list[dict]) -> None:
    if not rows:
        return
    with path.open("w", newline="", encoding="utf-8") as stream:
        writer = csv.DictWriter(stream, fieldnames=list(rows[0]))
        writer.writeheader(); writer.writerows(rows)


def main() -> int:
    args = parse_args(); args.output.mkdir(parents=True, exist_ok=True)
    detector = cv2.FaceDetectorYN.create(str(args.models / "face_detection_yunet_2023mar.onnx"), "", (320, 320), 0.75, 0.3, 5000)
    landmarker = PipNetCv(args.models / "pipnet_r18_300w_celeba_68.onnx", args.pipnet_support)
    energy_audio, rms_audio, spectral_audio = extract_audio(args.input)
    all_windows, all_summaries, scale_rows = [], [], []
    scales = tuple(float(value) for value in args.scales.split(','))
    for scale in scales:
        cache = args.output / f"features-{scale:.2f}.npz"
        started = time.perf_counter()
        if cache.exists():
            saved = np.load(cache)
            features = FeatureSet(saved["normalized_visual"], saved["landmark_visual"], saved["mouth_opening_state"], saved["mouth_dark_state"],
                saved["face_valid"], saved["face_sizes"], saved["mouth_sizes"], float(saved["face_ms"]), float(saved["landmark_ms"]))
            runtime = 0.0
        else:
            features = extract_video(args.input, scale, detector, landmarker); runtime = time.perf_counter() - started
            np.savez_compressed(cache, normalized_visual=features.normalized_visual, landmark_visual=features.landmark_visual,
                mouth_opening_state=features.mouth_opening_state, mouth_dark_state=features.mouth_dark_state,
                face_valid=features.face_valid, face_sizes=features.face_sizes, mouth_sizes=features.mouth_sizes,
                face_ms=features.face_ms, landmark_ms=features.landmark_ms)
        valid = features.face_valid.astype(bool)
        scale_rows.append({"scale": scale, "frames": len(valid), "face_success_percent": 100 * float(np.mean(valid)),
            "median_face_pixels": float(np.median(features.face_sizes[valid])) if np.any(valid) else 0,
            "median_mouth_pixels": float(np.median(features.mouth_sizes[valid])) if np.any(valid) else 0,
            "face_ms_per_frame": features.face_ms, "landmark_ms_per_frame": features.landmark_ms,
            "total_seconds": runtime})
        candidates = (
            ("normalized-mouth-rms", features.normalized_visual, rms_audio),
            ("normalized-mouth-spectral", features.normalized_visual, spectral_audio),
            ("landmark-rms", features.landmark_visual, rms_audio),
            ("landmark-spectral", features.landmark_visual, spectral_audio),
            ("mouth-opening-energy", features.mouth_opening_state, energy_audio),
            ("mouth-dark-energy", features.mouth_dark_state, energy_audio),
        )
        for mode, visual, audio in candidates:
            windows, summaries = benchmark_mode(mode, scale, visual, audio)
            all_windows.extend(windows); all_summaries.extend(summaries)
        print(f"scale {scale:.2f}: face {scale_rows[-1]['face_success_percent']:.1f}% in {runtime:.1f}s", flush=True)
    write_csv(args.output / "prototype-windows.csv", all_windows)
    write_csv(args.output / "prototype-summary.csv", all_summaries)
    write_csv(args.output / "scale-runtime.csv", scale_rows)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
