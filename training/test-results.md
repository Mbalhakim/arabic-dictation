# Accuracy test — final results

Test recording: 5 min 12 s of the Syrian civil code read aloud, split by the app into 70 sentences and
scored against the exact text (words correct, after removing diacritics and punctuation). Run on Colab.

| Setup | Words correct | Looping sentences | Speed |
|---|---|---|---|
| **FastConformer, transducer, int8 (what the app uses)** | **81.5%** | 0 / 70 | 0.12 s CPU per 1 s of speech |
| FastConformer, CTC, int8 | 79.6% | 0 / 70 | 0.08 s CPU per 1 s of speech |
| Whisper large-v3-turbo, full 30 s window, beam 5 | 76.0% | 0 / 70 | far too slow on a laptop CPU |
| Whisper Syrian/dialect fine-tune (`oddadmix/whisper-large-v3-turbo-arabic-dialectal`) | 69.2% | | same as Whisper |
| Whisper large-v3-turbo, the old app settings (short window, beam 1) | 39.4% | 30 / 70 | |

On the user's PC, 92 s of speech decoded in about 9 s with the app's model.

## Why Whisper lost

Whisper's speed shortcut (a shortened audio window) made it loop ("X X X X ..."). The full window fixed
the loops but took longer than the speech itself on a CPU. FastConformer is more accurate and about 40x faster.

## Known weak points of FastConformer

- Numbers come out as words (خمسة, not 5).
- No punctuation.
- Foreign names and rare terms are sometimes wrong. `words.txt` can fix repeated mistakes.
