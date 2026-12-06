"""Create Relios's original, deterministic PCM alarm tones using Python's standard library.

No recordings, third-party samples, network access or runtime synthesizer are used.
The generated WAV files are committed and embedded in the Windows executable.
"""
from array import array
from dataclasses import dataclass
from pathlib import Path
import hashlib
import json
import math
import sys
import wave

RATE = 44100
TAU = math.tau
ROOT = Path(__file__).resolve().parents[1] / 'src' / 'Relios.App' / 'Sounds'


@dataclass(frozen=True)
class Voice:
    partials: tuple[tuple[float, float], ...]
    attack: float
    decay: float


VOICES = {
    'soft': Voice(((1, 1), (2, .07), (3, .015)), .16, .92),
    'keys': Voice(((1, 1), (2, .20), (3, .055), (4, .015)), .04, .55),
    'wood': Voice(((1, 1), (2.01, .13), (3.98, .025)), .035, .32),
    'mellow': Voice(((1, 1), (2, .08)), .09, .65),
    'harp': Voice(((1, 1), (2, .17), (3, .035)), .035, .50),
    'round': Voice(((1, 1), (2, .045)), .12, .72),
    'knock': Voice(((1, 1), (2.003, .15), (3.01, .035)), .04, .28),
    'light': Voice(((1, 1), (2, .11), (3, .025)), .07, .64),
    'chord': Voice(((1, 1), (2, .06)), .15, .82),
}

# MIDI pitches describe original short patterns, not sampled commercial melodies.
# Each note: (onset in seconds, MIDI pitch, relative amplitude).
TONES = (
    ('gentle-tone', 'Yumuşak Tını', 'soft', 2.80, ((0, 64, 1), (.38, 67, .48))),
    ('warm-keys', 'Sıcak Tuşlar', 'keys', 2.65, ((0, 60, 1), (.31, 64, .82), (.62, 67, .70))),
    ('wooden-chime', 'Ahşap Tını', 'wood', 2.10, ((0, 62, 1), (.36, 69, .80), (.70, 66, .68))),
    ('calm-melody', 'Sakin Melodi', 'mellow', 2.90, ((0, 67, .88), (.40, 64, .94), (.80, 60, 1))),
    ('gentle-harp', 'Hafif Arp', 'harp', 2.65, ((0, 60, .9), (.22, 64, .82), (.44, 67, .75), (.66, 72, .52))),
    ('round-tone', 'Yuvarlak Ton', 'round', 2.35, ((0, 62, 1), (.53, 62, .72))),
    ('soft-knock', 'Nazik Vuruş', 'knock', 1.95, ((0, 57, 1), (.43, 64, .72))),
    ('morning-light', 'Gün Işığı', 'light', 2.75, ((0, 62, .9), (.36, 66, .8), (.72, 69, .66))),
    ('warm-chord', 'Sıcak Akor', 'chord', 2.85, ((0, 57, .82), (.08, 60, .65), (.16, 64, .54))),
    ('two-notes', 'İki Nota', 'mellow', 2.45, ((0, 65, 1), (.58, 62, .86))),
)


def render(voice: Voice, seconds: float, notes: tuple) -> array:
    count = round(seconds * RATE)
    samples = [0.0] * count
    for onset, midi, amplitude in notes:
        start = round(onset * RATE)
        frequency = 440 * 2 ** ((midi - 69) / 12)
        for i in range(start, count):
            t = (i - start) / RATE
            # Smooth attack and independently decaying upper partials avoid a sharp click.
            attack = math.sin(min(1, t / voice.attack) * math.pi / 2) ** 2
            envelope = attack * math.exp(-t / voice.decay)
            value = sum(weight * math.exp(-t * (multiple - 1) * .55) *
                        math.sin(TAU * frequency * multiple * t)
                        for multiple, weight in voice.partials)
            samples[i] += amplitude * envelope * value

    # Remove DC before the final fade, and give every file a clean zero-valued end.
    dc = sum(samples) / count
    fade_in, fade_out = round(.018 * RATE), round(.24 * RATE)
    for i in range(count):
        lead = min(1.0, i / fade_in)
        tail = min(1.0, (count - 1 - i) / fade_out)
        samples[i] = (samples[i] - dc) * math.sin(lead * math.pi / 2) ** 2 * math.sin(tail * math.pi / 2) ** 2

    peak = max(abs(s) for s in samples)
    audible = [s for s in samples if abs(s) >= peak * .015]
    rms = math.sqrt(sum(s * s for s in audible) / len(audible))
    # Keep similar signal energy with headroom. The app then applies its separate volume control.
    gain = min(.145 / rms, .68 / peak)
    pcm = array('h', (round(max(-1, min(1, s * gain)) * 32767) for s in samples))
    if sys.byteorder != 'little':
        pcm.byteswap()
    return pcm


def main() -> None:
    ROOT.mkdir(parents=True, exist_ok=True)
    records = []
    for sound_id, name, voice, seconds, notes in TONES:
        pcm = render(VOICES[voice], seconds, notes)
        target = ROOT / (sound_id + '.wav')
        with wave.open(str(target), 'wb') as output:
            output.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
            output.writeframes(pcm.tobytes())
        records.append({'id': sound_id, 'name': name, 'file': target.name,
                        'duration_seconds': seconds, 'sample_rate': RATE,
                        'sha256': hashlib.sha256(target.read_bytes()).hexdigest()})
        print(f'{name}: {seconds:.2f} seconds, {target.stat().st_size} bytes')
    manifest = {'format': 'PCM signed 16-bit little-endian mono', 'default_id': 'gentle-tone',
                'default_app_volume_percent': 40, 'original_synthesis': True, 'tones': records}
    (ROOT / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
