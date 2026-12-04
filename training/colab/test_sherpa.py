# Checks the exported ONNX files with sherpa-onnx (same engine and version as the app) on the
# same 70 sentences (scoring.py). Compares full-size and int8 (the app ships int8).
#
#   python test_sherpa.py pkg_dir export_dir int8_dir

import glob, os, sys, time, wave
import numpy as np

PKG, FULL, INT8 = sys.argv[1], sys.argv[2], sys.argv[3]
sys.path.insert(0, PKG)
import scoring as ev
import sherpa_onnx

THREADS = os.cpu_count() or 2

def read_wav(path):
    with wave.open(path, 'rb') as w:
        assert w.getframerate() == 16000 and w.getnchannels() == 1 and w.getsampwidth() == 2
        a = np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16)
    return a.astype(np.float32) / 32768.0

def ctc(d, name):
    return sherpa_onnx.OfflineRecognizer.from_nemo_ctc(
        model=os.path.join(d, name), tokens=os.path.join(INT8, 'tokens.txt'),
        num_threads=THREADS, decoding_method='greedy_search')

def rnnt(d, suffix):
    return sherpa_onnx.OfflineRecognizer.from_transducer(
        encoder=os.path.join(d, 'encoder%s.onnx' % suffix), decoder=os.path.join(d, 'decoder%s.onnx' % suffix),
        joiner=os.path.join(d, 'joiner%s.onnx' % suffix), tokens=os.path.join(INT8, 'tokens.txt'),
        num_threads=THREADS, decoding_method='greedy_search', model_type='nemo_transducer')

def main():
    segs = sorted(glob.glob(os.path.join(PKG, 'segs', '*.wav')))
    ref = ev.norm_words(open(os.path.join(PKG, 'ref.txt'), encoding='utf-8').read())
    audio = [read_wav(f) for f in segs]
    total = sum(len(a) for a in audio) / 16000.0
    setups = [
        ('SHERPA_ctc_full',  lambda: ctc(FULL, 'model.onnx')),
        ('SHERPA_ctc_int8',  lambda: ctc(INT8, 'model.int8.onnx')),
        ('SHERPA_rnnt_full', lambda: rnnt(FULL, '')),
        ('SHERPA_rnnt_int8', lambda: rnnt(INT8, '.int8')),
    ]
    os.makedirs('/content/results', exist_ok=True)
    rows = []
    for name, make in setups:
        try:
            rec = make()
        except Exception as e:
            print('%s: could not load (%s)' % (name, e))
            continue
        lines = []
        t0 = time.time()
        for a in audio:
            s = rec.create_stream()
            s.accept_waveform(16000, a)
            rec.decode_stream(s)
            lines.append(s.result.text.strip())
        secs = time.time() - t0
        open('/content/results/%s.txt' % name, 'w', encoding='utf-8').write('\n'.join(lines))
        errors, ref_len = ev.score(ref, ev.norm_words(' '.join(lines)))
        acc = 100.0 * (1 - errors / max(1, ref_len))
        loops = sum(1 for t in lines if ev.looks_broken(t))
        rows.append((name, acc, errors, ref_len, loops, secs / total))
        print('%-17s accuracy %5.1f%%   errors %4d / %4d   looping %2d / %d   CPU %.2f s per 1 s of speech'
              % (name, acc, errors, ref_len, loops, len(segs), secs / total))
        print('   first sentences: ' + ' | '.join(lines[1:4]))

    out = ['| setup | words correct | errors | looping sentences | CPU time per 1 s of speech (Colab, %d threads) |' % THREADS,
           '|---|---|---|---|---|']
    for (name, acc, errors, ref_len, loops, rtf) in rows:
        out.append('| %s | %.1f%% | %d / %d | %d / %d | %.2f s |' % (name, acc, errors, ref_len, loops, len(segs), rtf))
    table = '\n'.join(out)
    print('\n' + table)
    open('/content/results/sherpa.md', 'w', encoding='utf-8').write(table + '\n')

if __name__ == '__main__':
    main()
