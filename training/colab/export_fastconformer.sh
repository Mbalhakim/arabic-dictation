#!/bin/bash
# Converts nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0 to the ONNX files the app's
# sherpa-onnx engine reads, using sherpa-onnx's own export scripts (export-onnx-*.py, from
# github.com/k2-fsa/sherpa-onnx v2.0.1, scripts/nemo/fast-conformer-hybrid-transducer-ctc).
# Makes both versions (CTC and transducer), small int8 copies, then tests them with the
# same sherpa-onnx version the app uses. Output: /content/fastconformer-ar.zip
set -e
PKG=/content/pkg
MODEL=nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0
OUT=/content/fastconformer-ar
mkdir -p /content/fc_export "$OUT"
cd /content/fc_export

python -c "import nemo" 2>/dev/null || pip -q install "nemo_toolkit[asr]"
pip -q install onnx onnxruntime "sherpa-onnx==2.0.1" soundfile

DOC="NVIDIA FastConformer Hybrid Large, Arabic (MSA), punctuation + diacritics"
echo "=== Exporting CTC version ==="
python $PKG/export-onnx-ctc-non-streaming.py --model $MODEL --doc "$DOC" > ctc_export.log 2>&1 \
  || { tail -30 ctc_export.log; exit 1; }
cp model.int8.onnx tokens.txt "$OUT/"

echo "=== Exporting transducer version ==="
python $PKG/export-onnx-transducer-non-streaming.py --model $MODEL --doc "$DOC" > rnnt_export.log 2>&1 \
  || { tail -30 rnnt_export.log; exit 1; }
cp encoder.int8.onnx decoder.int8.onnx joiner.int8.onnx "$OUT/"
cmp -s tokens.txt "$OUT/tokens.txt" || echo "WARNING: tokens differ between CTC and transducer export"

ls -la "$OUT"
echo "=== Testing the converted files with sherpa-onnx (the app's engine) ==="
python $PKG/test_sherpa.py $PKG /content/fc_export "$OUT"

cd /content && rm -f fastconformer-ar.zip && zip -q -r fastconformer-ar.zip fastconformer-ar
ls -la /content/fastconformer-ar.zip
echo "EXPORT OK"
