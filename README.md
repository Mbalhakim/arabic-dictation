# Arabic Dictation (offline) — الكتابة بالصوت بالعربي

Speak Arabic and each sentence is typed into Word, wherever the cursor is, a few seconds after you pause.
It works **without internet** and **without installing anything** (Windows 10 64-bit).

## Installing on the laptop

Copy `setup\ArabicDictation-Setup.exe` (about 100 MB) to the laptop with a USB stick and double-click it.
Click **التالي** → **تثبيت** → **إنهاء**. It installs for the current user (no admin password), puts
a «الكتابة بالصوت» icon on the desktop and in the Start menu, and appears in Windows' Apps list for uninstalling.
Installing a newer version over an old one keeps the user's `settings.txt` and `words.txt`.
Because the installer is not code-signed, Windows may first show "Windows protected your PC":
click **More info** → **Run anyway**.

Building the installer: `build.bat`, then `build_setup.bat` (needs Inno Setup 6 on the build PC only).
`installer\ArabicDictation.iss` is the installer script; `installer\make_images.ps1` draws the icon and banner.

## Folder layout (what gets installed)

```
ArabicDictation\
  ArabicDictation.exe          <- double-click this
  ArabicDictation.exe.config
  settings.txt                 <- optional settings
  words.txt                    <- your word-correction list (wrong => right)
  sherpa\                      <- speech engine (sherpa-onnx 2.0.1, onnxruntime, VC++ runtime DLLs; 21 MB)
  models\
    fastconformer-ar\          <- NVIDIA Arabic FastConformer, int8 (131 MB)
      tokens.txt, encoder.int8.onnx, decoder.int8.onnx, joiner.int8.onnx
```

The sister program for video and audio files, «تفريغ الفيديو», has its own project and installer
(`video-transcriber-arabic` folder on the Desktop).

Nothing else is needed on the laptop: no Python, no .NET install (Windows 10 already has it), no internet.

**Engine:** NVIDIA's Arabic FastConformer (`nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0`), run
through sherpa-onnx. On the 70-sentence test recording it got 81.5% of words right (Whisper large-v3-turbo:
76% at best, and it looped), never looped, and decodes about 10x faster than real time on a CPU.
It writes numbers as words and adds no punctuation. The model files are made on Colab with
`training\colab\fastconformer_export.ipynb`; `training\test-results.md` has the comparison.

## طريقة الاستخدام

1. افتح **ArabicDictation.exe**. تظهر نافذة في أسفل يمين الشاشة.
2. انتظر حتى يصبح الزر الكبير **أخضر** (بضع ثوانٍ في المرة الأولى).
3. افتح Word وضع المؤشر حيث تريد الكتابة.
4. اضغط الزر الأخضر **ابدأ الكلام** (أو مفتاح **F9**). يصبح الزر **أحمر**: تكلم الآن.
5. بعد كل جملة توقف لحظة قصيرة، وستُكتب الجملة في Word بعد بضع ثوانٍ.
6. اضغط الزر الأحمر **إيقاف** (أو **F9**) للتوقف. يتوقف الميكروفون فوراً، وتُكتب آخر جملة قلتها (الزر يصبح برتقالياً). لإلغائها اضغط الزر البرتقالي.
7. للخروج: زر **× إغلاق** في أعلى النافذة.

- **الميكروفون**: زر في أعلى النافذة لاختيار الميكروفون. الشريط الأخضر الصغير يتحرك عندما يسمعك البرنامج.
- لا تضغط بالفأرة في مكان آخر في الصفحة أثناء الكلام.
- يمكنك تحريك النافذة بسحبها من العنوان.

## How to use (English)

1. Run **ArabicDictation.exe**. Wait until the big button turns **green** (a few seconds).
2. Click into Word where the text should go.
3. Press the green **ابدأ الكلام** button (or **F9**). It turns **red**: speak.
4. Pause briefly after each sentence; it is typed into Word a few seconds later.
5. Press the red **إيقاف** button (or **F9**) to stop. The mic turns off at once and your last sentence is still typed (orange button); press the orange button to cancel it.
6. **× إغلاق** at the top closes the program (it asks first).

## How it works

- The app splits your speech at pauses (long continuous reading is split at short breaths, max 14 s).
- FastConformer turns each piece into text (well under a second per sentence on a 4-core laptop CPU), and the
  app types it.
- **Word-correction list** (`words.txt`, also in the tray menu "قائمة تصحيح الكلمات"): `wrong => right`,
  whole words only, applied to every sentence; saved changes apply immediately.
- **Right window only**: text goes to the window that was in front when you started the sentence. If you
  switched windows meanwhile, it is put on the clipboard instead (the window says so; press Ctrl+V in Word).

## Tips (settings.txt)

- **Noise gets typed / quiet voice missed?** Change `min_threshold`.
- **Sentences cut in the middle?** Raise `silence_ms` (e.g. `900`).
- **Text doesn't appear in some program?** Set `type_method=paste` (live text is then turned off).
- If something fails, the error is written to `temp\last_error.log`.

## Building from source

The engine and model are not in the git repository (too large). To build from source, put the sherpa-onnx 2.0.1
Windows x64 DLLs in `dist\sherpa\` and the model from `training\colab\fastconformer_export.ipynb` in
`dist\models\fastconformer-ar\` (or copy both from an installed copy of the app).

`build.bat` compiles the program with the C# compiler built into Windows
(`%WINDIR%\Microsoft.NET\Framework\v3.5\csc.exe`). The output goes to `dist\`. Source layout, one class per file:

```
src\Dictation\  Program, MainForm (+ MainForm.Typing: text into Word), KeyOut, Recorder, Segmenter, Transcriber
src\Shared\     Settings, WordFixes, SherpaAsr (FastConformer), Dialogs, Ui
```
