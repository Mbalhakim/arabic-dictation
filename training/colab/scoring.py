# Scoring used by the Colab tests: Arabic normalisation, word errors against the text that was read
# (the reading may start/end anywhere in the reference), and a check for looping / junk output.

import re

SYLLABLE_LOOP = re.compile(r'(\S{1,6}?)\1{4,}')

def is_arabic_letter(c):
    o = ord(c)
    return (0x0600 <= o <= 0x06FF) or (0x0750 <= o <= 0x077F) or (0x08A0 <= o <= 0x08FF) \
        or (0xFB50 <= o <= 0xFDFF) or (0xFE70 <= o <= 0xFEFF)

def max_repeat(words):
    best = 1
    for n in range(1, 9):
        for i in range(0, len(words) - 2 * n + 1):
            k = 1
            while i + (k + 1) * n <= len(words) and words[i:i + n] == words[i + k * n:i + (k + 1) * n]:
                k += 1
            best = max(best, k)
    return best

def looks_broken(text):
    letters = [c for c in text if c.isalpha()]
    if not letters:
        return False
    if sum(1 for c in letters if is_arabic_letter(c)) < len(letters) * 0.85:
        return True
    if SYLLABLE_LOOP.search(text) or '<unk>' in text:
        return True
    return max_repeat(text.split()) >= 3

def norm_words(t):
    t = re.sub('[‎‏‪-‮⁦-⁩]', '', t)
    t = re.sub('[ً-ٰٟـ]', '', t)
    t = re.sub('[أإآٱ]', 'ا', t)
    t = t.replace('ى', 'ي').replace('ة', 'ه').replace('ؤ', 'و').replace('ئ', 'ي')
    t = re.sub(r'[0-9٠-٩]+', ' ', t)
    t = re.sub(r'[^ء-ي\s]', ' ', t)
    return t.split()

def score(ref_words, hyp_words):
    """Returns (errors, number of reference words that were read)."""
    m = len(ref_words)
    prev = [0] * (m + 1)
    prev_start = list(range(m + 1))
    for i, hw in enumerate(hyp_words, 1):
        cur = [i] + [0] * m
        cur_start = [0] * (m + 1)
        for j in range(1, m + 1):
            sub = prev[j - 1] + (0 if hw == ref_words[j - 1] else 1)
            dele = prev[j] + 1
            ins = cur[j - 1] + 1
            if sub <= dele and sub <= ins:
                cur[j], cur_start[j] = sub, prev_start[j - 1]
            elif dele <= ins:
                cur[j], cur_start[j] = dele, prev_start[j]
            else:
                cur[j], cur_start[j] = ins, cur_start[j - 1]
        prev, prev_start = cur, cur_start
    end = min(range(m + 1), key=lambda j: prev[j])
    return prev[end], end - prev_start[end]
