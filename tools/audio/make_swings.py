"""Quiet, subtle weapon swing whooshes -> assets/audio/sfx/swing/{light,medium,heavy}_N.wav (44.1 kHz mono 16-bit).

Each sound is filtered noise through a band-pass whose centre sweeps up and back down (a doppler-like pass of the
blade), with a swell-then-quick-cut envelope, a little cloth flutter, and per class:
  light  - daggers, fists, claws, whips: very short airy flicks, high and thin (0.15-0.22 s)
  medium - swords, katanas, spears, staves: airy swish with a faint blade whistle riding the sweep (0.22-0.32 s)
  heavy  - greatswords, axes, hammers: deeper, softer, slower whoosh with a soft low body (0.34-0.45 s)
Levels are normalised to a fixed short-term loudness; the game then plays them a further feel.json sound.swingDb quieter.
Played by scripts/Sfx.cs (PlaySwing): random pick without immediate repeats, small pitch / volume spread.

Run: uv run --with numpy --with scipy python tools/audio/make_swings.py
"""
import wave
from pathlib import Path

import numpy as np
from scipy.signal import butter, sosfilt

SR = 44100
OUT = Path(__file__).resolve().parents[2] / "assets" / "audio" / "sfx" / "swing"


def svf_bandpass(x, fc, q):
    """State-variable band-pass with a per-sample centre frequency fc (array) and Q."""
    y = np.zeros_like(x); lo = bp = 0.0; damp = 1.0 / q
    f = 2 * np.sin(np.pi * np.clip(fc, 20, SR * 0.2) / SR)
    for i in range(len(x)):
        hp = x[i] - lo - damp * bp
        bp += f[i] * hp
        lo += f[i] * bp
        y[i] = bp
    return y


def pink(n, rng):
    """Roughly pink noise (softer, airier than white)."""
    w = rng.standard_normal(n)
    spec = np.fft.rfft(w); fr = np.fft.rfftfreq(n, 1 / SR); fr[0] = fr[1]
    return np.fft.irfft(spec / np.sqrt(fr), n)


def envelope(n, peak_at, attack_pow, cut):
    """Swell to the peak (curved rise), then a quick exponential cut."""
    k = np.arange(n) / n
    rise = np.clip(k / peak_at, 0, 1) ** attack_pow
    fall = np.exp(-np.clip(k - peak_at, 0, None) / max(1e-3, (1 - peak_at)) * cut)
    return rise * fall


def sweep(n, peak_at, f_lo, f_hi, f_end):
    """Centre frequency: rises from f_lo to f_hi at the peak (approach), then glides to f_end (recede)."""
    k = np.arange(n) / n
    up = 0.5 - 0.5 * np.cos(np.pi * np.clip(k / peak_at, 0, 1))
    down = np.clip((k - peak_at) / (1 - peak_at), 0, 1) ** 0.7
    lf = np.log(f_lo) + (np.log(f_hi) - np.log(f_lo)) * up
    lf = np.where(k > peak_at, np.log(f_hi) + (np.log(f_end) - np.log(f_hi)) * down, lf)
    return np.exp(lf)


def flutter(n, rate, depth, rng):
    """Slow random amplitude wobble: cloth and air turbulence."""
    pts = int(n / SR * rate) + 3
    ctrl = rng.uniform(1 - depth, 1, pts)
    return np.interp(np.arange(n), np.linspace(0, n, pts), ctrl)


def whoosh(rng, dur, f_lo, f_hi, f_end, q, peak_at, attack_pow=1.6, cut=3.0, whistle=0.0, body=0.0,
           flut=(30, 0.25), hp=150, lp=9000):
    n = int(dur * SR)
    fc = sweep(n, peak_at, f_lo, f_hi, f_end)
    noise = pink(n, rng); noise /= np.abs(noise).max() + 1e-9
    x = svf_bandpass(svf_bandpass(noise, fc, q), fc, q)   # two passes: a focused, soft band (no hiss above it)
    x /= np.abs(x).max() + 1e-9
    if whistle > 0:   # thin blade whistle: a very narrow band riding a little above the sweep
        w = svf_bandpass(rng.standard_normal(n) * 0.05, fc * rng.uniform(2.2, 2.8), 18)
        x += whistle * w / (np.abs(w).max() + 1e-9)
    if body > 0:      # soft low body for heavy weapons
        b = svf_bandpass(rng.standard_normal(n) * 0.05, fc * 0.35, 1.2)
        x += body * b / (np.abs(b).max() + 1e-9)
    x *= envelope(n, peak_at, attack_pow, cut) * flutter(n, flut[0], flut[1], rng)
    x = sosfilt(butter(2, hp, "highpass", fs=SR, output="sos"), x)
    x = sosfilt(butter(2, lp, "lowpass", fs=SR, output="sos"), x)
    fi, fo = int(0.006 * SR), int(0.02 * SR)   # click-free edges
    x[:fi] *= np.linspace(0, 1, fi); x[-fo:] *= np.linspace(1, 0, fo) ** 2
    return x


def short_rms_db(x, win=0.1):
    m = int(win * SR); e = np.convolve(x ** 2, np.ones(m) / m, "valid") if len(x) > m else [np.mean(x ** 2)]
    return 10 * np.log10(max(e) + 1e-12)


def save(name, x, target_db, peak_cap=0.7):
    for _ in range(4):   # level to the target short-term loudness; noise spikes are rounded off softly, not cut
        x = x * 10 ** ((target_db - short_rms_db(x)) / 20)
        x = peak_cap * np.tanh(x / peak_cap)
    with wave.open(str(OUT / f"{name}.wav"), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((np.clip(x, -1, 1) * 32767).astype("<i2").tobytes())
    print(f"{name}.wav  {len(x) / SR:.2f}s  peak {20 * np.log10(np.abs(x).max()):.1f} dBFS  100ms-rms {short_rms_db(x):.1f} dBFS")


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for f in OUT.glob("*.wav"): f.unlink()
    rng = np.random.default_rng(20261204)
    u = rng.uniform
    # light: quick flicks (daggers, fists, claws)
    for i in range(4):
        x = whoosh(rng, u(0.15, 0.22), u(900, 1400), u(2600, 4200), u(1500, 2200), q=u(1.2, 1.8), peak_at=u(0.55, 0.7),
                   attack_pow=u(1.2, 1.8), cut=u(3.5, 5), whistle=u(0, 0.08), flut=(u(35, 60), u(0.15, 0.3)), hp=400, lp=11000)
        save(f"light_{i + 1}", x, -18)
    # medium: airy swish + faint blade whistle (swords, spears, staves); 2 and 4 are more cloth-and-air (no whistle)
    for i in range(5):
        cloth = i in (1, 3)
        x = whoosh(rng, u(0.22, 0.32), u(450, 700), u(1500, 2400), u(700, 1100), q=u(1.4, 2.4) if not cloth else u(0.9, 1.3),
                   peak_at=u(0.58, 0.7), attack_pow=u(1.5, 2.2), cut=u(3, 4.2), whistle=0 if cloth else u(0.1, 0.18),
                   flut=(u(22, 40), u(0.3, 0.45) if cloth else u(0.1, 0.2)), hp=180, lp=9500)
        save(f"medium_{i + 1}", x, -16)
    # heavy: deep, soft, slower (greatswords, axes, hammers)
    for i in range(4):
        x = whoosh(rng, u(0.34, 0.45), u(160, 240), u(520, 850), u(260, 400), q=u(1.0, 1.6), peak_at=u(0.6, 0.72),
                   attack_pow=u(1.8, 2.6), cut=u(2.6, 3.4), body=u(0.25, 0.4), flut=(u(14, 24), u(0.2, 0.35)), hp=60, lp=5000)
        save(f"heavy_{i + 1}", x, -16)


if __name__ == "__main__":
    main()
