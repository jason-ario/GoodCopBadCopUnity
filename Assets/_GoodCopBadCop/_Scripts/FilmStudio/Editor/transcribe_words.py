"""Word-level transcription for Film Studio voice-overs.

Usage: python transcribe_words.py <audio file> <output.json> [model]
Needs: pip install faster-whisper
Writes: {"words": [{"t": start, "end": end, "text": "word"}, ...]}
"""
import json
import sys
import wave


def load_audio(path):
    """16 kHz mono float32. faster-whisper's own decoder first, then a plain-WAV fallback."""
    try:
        from faster_whisper import decode_audio
        return decode_audio(path, sampling_rate=16000)
    except Exception:
        import numpy as np
        with wave.open(path, "rb") as w:
            sr, ch, width, n = w.getframerate(), w.getnchannels(), w.getsampwidth(), w.getnframes()
            raw = w.readframes(n)
        dtype = {1: np.uint8, 2: np.int16, 4: np.int32}[width]
        a = np.frombuffer(raw, dtype=dtype).astype(np.float32)
        if width == 1:
            a = (a - 128.0) / 128.0
        else:
            a /= float(2 ** (8 * width - 1))
        if ch > 1:
            a = a.reshape(-1, ch).mean(axis=1)
        if sr != 16000:
            x_old = np.arange(len(a)) / sr
            x_new = np.arange(int(len(a) * 16000 / sr)) / 16000.0
            a = np.interp(x_new, x_old, a).astype(np.float32)
        return a


def main():
    if len(sys.argv) < 3:
        print(__doc__, file=sys.stderr)
        sys.exit(2)
    src, out = sys.argv[1], sys.argv[2]
    model_name = sys.argv[3] if len(sys.argv) > 3 else "small"
    from faster_whisper import WhisperModel

    model = WhisperModel(model_name, device="cpu", compute_type="int8")
    segments, _ = model.transcribe(load_audio(src), word_timestamps=True)
    words = []
    for seg in segments:
        for w in seg.words or []:
            text = w.word.strip()
            if text:
                words.append({"t": round(float(w.start), 3), "end": round(float(w.end), 3), "text": text})
    with open(out, "w", encoding="utf-8") as f:
        json.dump({"words": words}, f, ensure_ascii=False)
    print(f"{len(words)} words")


if __name__ == "__main__":
    main()
