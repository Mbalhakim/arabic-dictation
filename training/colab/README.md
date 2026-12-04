# Making the app's speech model on Google Colab — تحويل النموذج على Google Colab

Nothing runs on your PC except uploading and downloading. You need a Google account. No GPU needed.

## Steps / الخطوات

1. Open https://colab.research.google.com
2. **File → Upload notebook** → choose `fastconformer_export.ipynb` (this folder).
3. Press ▶ on each cell, **in order**, waiting for each to finish. When asked, pick `eval_package.zip` (this folder).
4. The last cell downloads `fastconformer-ar.zip`. Unzip it so the app has
   `models\fastconformer-ar\tokens.txt`, `encoder.int8.onnx`, `decoder.int8.onnx`, `joiner.int8.onnx`.

١. افتح https://colab.research.google.com
٢. **File → Upload notebook** واختر `fastconformer_export.ipynb` من هذا المجلد.
٣. اضغط ▶ على كل خلية بالترتيب، وعند الطلب اختر `eval_package.zip` من هذا المجلد.
٤. آخر خلية تنزّل `fastconformer-ar.zip`. فكّه داخل مجلد `models` في البرنامج.

## What it does

It converts `nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0` to ONNX with sherpa-onnx's own export
scripts, shrinks it to int8, and tests it with the same sherpa-onnx version as the app on the 70-sentence
test recording, scored against the exact text.

## Files

- `fastconformer_export.ipynb`: the notebook
- `eval_package.zip`: the test recording split into 70 sentences (`segs\`), its text (`ref.txt`) and the scripts below.
  Not on GitHub (it is a personal voice recording): make your own with 16 kHz mono wav files in `segs\` and the
  matching text in `ref.txt`.
- `export_fastconformer.sh`, `export-onnx-ctc-non-streaming.py`, `export-onnx-transducer-non-streaming.py`: the export
- `test_sherpa.py`, `scoring.py`: the accuracy test
