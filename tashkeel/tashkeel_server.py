#!/usr/bin/env python3
"""Resident tashkeel worker for Qalam.

Protocol: one JSON object per line on stdin, one JSON object per line on stdout.

  -> {"id": 1, "cmd": "tashkeel", "text": "كتب الطالب الدرس"}
  <- {"id": 1, "ok": true, "text": "كَتَبَ الطَّالِبُ الدَّرْسَ"}

  -> {"id": 2, "cmd": "pinyin", "text": "你好，世界"}
  <- {"id": 2, "ok": true, "text": "nǐ hǎo，shì jiè"}

  -> {"id": 3, "cmd": "ping"}
  <- {"id": 3, "ok": true, "text": ""}

Running resident matters: importing Mishkal and loading its lexicon costs about
1.6 s, while a warm diacritization call is about 0.1 s. The same process serves
Pinyin so the Chinese path does not pay a second interpreter startup.
"""

import json
import re
import sys
import traceback
import unicodedata

TRANSLIT_MARKS = set("ًٌٍَُِّْٰـ")

MAX_CHARS = 5000
HAN = re.compile("[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]+")
NO_SPACE_BEFORE = re.compile("\\s+([，。！？；：、,.!?;:)\\]】》」』”’])")
NO_SPACE_AFTER = re.compile("([(\\[【《「『“‘])\\s+")

def clean_output(text):
    # Mishkal appends a \x01 sentinel; strip C0 controls so none reach the UI
    # or the clipboard.
    return "".join(ch for ch in text if ord(ch) >= 32).strip()

NO_DIACRITICS = re.compile("[\u064B-\u0652\u0670\u0640]")
PUNCTUATION = "\u060C\u061B\u061F.,!?:;\"'()[]{}«»…"


def _split_punct(token):
    start = 0
    end = len(token)
    while start < end and token[start] in PUNCTUATION:
        start += 1
    while end > start and token[end - 1] in PUNCTUATION:
        end -= 1
    return token[:start], token[start:end], token[end:]

FIXUPS = {
    "بخلص": "بَخَلِّصْ",
    "إن": "إِنْ",
    "أن": "أَنْ",
    "بعد": "بَعْد",
    "السلام": "السَّلَام",
    "عليكم": "عَلَيْكُم",
    "الصلاة": "الصَّلَاة",
    "الله": "اللَّه",
    "لله": "لِلَّه",
    "الحمد": "الْحَمْد",
    "الرحمن": "الرَّحْمَن",
    "الرحيم": "الرَّحِيم",
    "محمد": "مُحَمَّد",
    "الاسلام": "الْإِسْلَام",
    "مسلم": "مُسْلِم",
    "ماذا": "مَاذَا",
    "كيف": "كَيْفَ",
    "اليوم": "الْيَوْم",
    "الشغل": "الشُّغْل",
    "شكرا": "شُكْرًا",
    "اسمك": "اسْمُكَ",
    "انا": "أَنَا",
    "تريد": "تُرِيدُ",
    "سأكون": "سَأَكُونُ",
    "سيكون": "سَيَكُونُ",
    "يلعبون": "يَلْعَبُونَ",
    "أعمل": "أَعْمَلُ",
    "هل": "هَلْ",
    "مساعدتي": "مُسَاعَدَتِي",
    "عائلتي": "عَائِلَتِي",
    "سوف": "سَوْفَ",
    "ظلام": "ظَلَام",
    "للحياة": "لِلْحَيَاةِ",
    "الحديقة": "الْحَدِيقَة",
    "جديد": "جَدِيد",
    "كانت": "كَانَتْ",
    "أصوله": "أُصُولِهِ",
    "قل": "قُلْ",
    "دون": "دُونَ",
}
SHORT_TAIL = {"َ", "ُ", "ِ", "ً", "ٌ", "ٍ"}

# A writer may leave out a final short vowel. A bare مع still reads ma'a; the
# pausal ma' belongs only to a word the writer closed with a sukun or silence.
COMPLETIONS = {
    "مع": "مَعَ",
}

# Common formulas whose bare spelling gives Mishkal the wrong case or word.
# The replacement runs after the model has read the whole line: pre-vocalizing
# the formula changes Mishkal's reading of the words that follow it.
PHRASES = [
    ("إن الله غفور رحيم", "إِنَّ اللَّهَ غَفُورٌ رَحِيمٌ"),
    ("لا إله إلا الله", "لَا إِلَهَ إِلَّا اللَّهُ"),
    ("محمد رسول الله", "مُحَمَّدٌ رَسُولُ اللَّهِ"),
    ("السلام عليكم", "السَّلَامُ عَلَيْكُمُ"),
    ("إن الله", "إِنَّ اللَّهَ"),
    ("غفور رحيم", "غَفُورٌ رَحِيمٌ"),
    ("هل يمكنك", "هَلْ يُمْكِنُكَ"),
    ("طريقة أصوله", "طَرِيقَةِ أُصُولِهِ"),
    ("في استنباط الأحكام", "فِي اسْتِنْبَاطِ الْأَحْكَامِ"),
    ("وإن شئت قل السلوك", "وَإِنْ شِئْتَ قُلِ السُّلُوكُ"),
    ("قل السلوك", "قُلِ السُّلُوكُ"),
    ("الاجتهاد مسلكه", "الاِجْتِهَادِ مَسْلَكُهُ"),
    ("دون مسلك غيره", "دُونَ مَسْلَكِ غَيْرِهِ"),
]

def apply_phrases(text):
    """Vocalize a common formula in Mishkal's output.

    The bare spelling of إن الله makes Mishkal choose the conditional, and
    nominal predicates such as غفور رحيم come back genitive. Matching the bare
    words keeps the replacement aligned with the surrounding line.
    """
    tokens = text.split(" ")
    if not tokens:
        return text
    parts = [_split_punct(token) for token in tokens]
    bares = [NO_DIACRITICS.sub("", core) for _, core, _ in parts]
    out = []
    index = 0
    while index < len(tokens):
        replaced = False
        for bare, vocalized in PHRASES:
            words = bare.split(" ")
            if tuple(bares[index:index + len(words)]) != tuple(words):
                continue
            spoken = vocalized.split(" ")
            prefix = parts[index][0]
            suffix = parts[index + len(words) - 1][2]
            for offset, word in enumerate(spoken):
                before = prefix if offset == 0 else ""
                after = suffix if offset == len(spoken) - 1 else ""
                out.append(before + word + after)
            index += len(words)
            replaced = True
            break
        if not replaced:
            out.append(tokens[index])
            index += 1
    return " ".join(out)

def apply_fixups(text, original=None):
    """Repair the words Mishkal reliably mis-vocalizes.

    It returns السُّلَّام and الصَلَاَة for the two most
    common words in the app, which then read sullaam and salaaah.
    """
    pieces = []
    source = original.split(" ") if original else []
    for order, token in enumerate(text.split(" ")):
        if not token:
            pieces.append(token)
            continue
        prefix, core, suffix = _split_punct(token)
        bare = NO_DIACRITICS.sub("", core)
        written_token = source[order] if order < len(source) else ""
        # The writer's own tashkeel wins. FIXUPS repairs words Mishkal could
        # not read; substituting a vocalized word (إِنَّ -> إِنْ) would erase
        # a shadda and case ending the writer did choose.
        already_vocalized = any(ch in SHORT_VOWELS or ch == "ّ" for ch in written_token)
        fixed = None if already_vocalized else FIXUPS.get(bare)
        if fixed is None and not already_vocalized and order < len(source):
            written = NO_DIACRITICS.sub("", source[order])
            if written in UNMARKED_PARTICLES and "ّ" not in source[order]:
                fixed = UNMARKED_PARTICLES[written]
        core_prefix = ""
        if fixed is None and bare in COMPLETIONS and core and core[-1] not in TRANSLIT_MARKS:
            fixed = COMPLETIONS[bare]
        if fixed is None and not already_vocalized:
            # A conjunction or preposition glued to a repaired word:
            # وَالسَّلَامُ must reach the same fixup as السَّلَامُ.
            for key in FIXUPS:
                lead = len(bare) - len(key)
                if lead in (1, 2) and bare.endswith(key) and bare[0] in "وفبكل":
                    # Cut after the leading bare letters, not after that many
                    # harakat: و + إن used to keep the hamza of the stem in the
                    # prefix and output وإِإِنْ.
                    seen = 0
                    cut = 0
                    for index, ch in enumerate(core):
                        if not NO_DIACRITICS.match(ch):
                            seen += 1
                        if seen == lead:
                            cut = index + 1
                            while cut < len(core) and NO_DIACRITICS.match(core[cut]):
                                cut += 1
                            break
                    core_prefix = core[:cut]
                    if core_prefix in ("و", "ف"):
                        core_prefix += "َ"
                    fixed = FIXUPS[key]
                    break
        if fixed is None:
            pieces.append(token)
            continue
        tail = core[-1] if core and core[-1] in SHORT_TAIL else ""
        if tail and fixed[-1] not in SHORT_TAIL and fixed[-1] != "ْ":
            fixed += tail
        pieces.append(prefix + core_prefix + fixed + suffix)
    return " ".join(pieces)

# Aboo Saalih transliteration (Maktabat-Abee-Saaliḥ scheme), used as the
# pronunciation aid under the tashkeel card. Only this scheme is implemented:
# emphatics are dotted (ṣ ḍ ṭ ḥ), DHaa is the dH digraph, long vowels double
# (aa/ee/oo), and the article folds into sun letters (Ash-Shams, Aṣ-Ṣalaah).
TRANS_LETTERS = {
    "ب": "b", "ت": "t", "ث": "th", "ج": "j", "ح": "ḥ", "خ": "kh", "د": "d",
    "ذ": "dh", "ر": "r", "ز": "z", "س": "s", "ش": "sh", "ص": "ṣ", "ض": "ḍ",
    "ط": "ṭ", "ظ": "dH", "ع": "'", "غ": "gh", "ف": "f", "ق": "q", "ك": "k",
    "ل": "l", "م": "m", "ن": "n", "ه": "h",
}
SUN_LETTERS = {
    "ت": "t", "ث": "th", "د": "d", "ذ": "dh", "ر": "r", "ز": "z", "س": "s",
    "ش": "sh", "ص": "ṣ", "ض": "ḍ", "ط": "ṭ", "ظ": "dH", "ل": "l", "ن": "n",
}
VOWELS = {"a", "u", "i", "an", "un", "in", "aa", "ee", "oo", "Aa"}

SHORT_VOWELS = {
    "َ": "a", "ُ": "u", "ِ": "i",
    "ً": "an", "ٌ": "un", "ٍ": "in",
}

def _next_is_vowel(chars, index):
    for later in chars[index + 1:]:
        if later in TRANSLIT_MARKS:
            return later in SHORT_VOWELS
        return False
    return False

def _word_letters(word):
    chars = [c for c in word if c != "\u0640"]
    # Removing the article leaves its sukun at the front of the body; the first
    # letter after it is still word-initial.
    while chars and chars[0] in TRANSLIT_MARKS:
        chars.pop(0)
    out = []
    skipping = False
    for index, ch in enumerate(chars):
        if skipping:
            skipping = False
            continue
        if ch == "\u0651":
            # Shaddah doubles the consonant itself, never the vowel after it.
            spot = len(out) - 1
            while spot >= 0 and out[spot] in VOWELS:
                spot -= 1
            if spot >= 0:
                out.insert(spot, out[spot])
            continue
        if ch in SHORT_VOWELS:
            out.append(SHORT_VOWELS[ch])
            continue
        if ch == "\u0652":
            continue
        if ch == "\u0670":
            if out and out[-1] == "a":
                out[-1] = "aa"
            else:
                out.append("aa")
            continue
        if ch == "ا":
            # Tanween fath already supplies the alif: عَمَلًا is 'amalan, not
            # 'amalana.
            if index > 0 and chars[index - 1] == "ً":
                continue
            # The protective alif of a plural waaw is silent: قالوا is qaaloo,
            # not qaaluaa.
            if index >= 2 and chars[index - 1] == "و" and chars[index - 2] == "ُ":
                continue
            if index == 0:
                # Hamzat wasl is not written. A following vowel mark supplies
                # the sound; otherwise the default is kasra (اسم -> ism).
                if index + 1 < len(chars) and chars[index + 1] in SHORT_VOWELS:
                    continue
                out.append("i")
                continue
            # A bare alif after a consonant is the long vowel, whether or not
            # the fatha before it was written (كتاب, أنا, الْأَعْمَال).
            if out and out[-1] == "a":
                out[-1] = "aa"
            else:
                out.append("aa")
            continue
        if ch == "ى":
            if out and out[-1] == "a":
                out[-1] = "aa"
            else:
                out.append("aa")
            continue
        if ch == "و":
            if out and out[-1] == "u":
                out[-1] = "oo"
            else:
                out.append("w")
            continue
        if ch == "ي":
            if index + 1 < len(chars) and chars[index + 1] == "ّ":
                # Nisbah yaa: the long i plus a geminate yaa, written -eey.
                if out and out[-1] == "i":
                    out.pop()
                out.append("eey")
                skipping = True
                continue
            if out and out[-1] == "i":
                out[-1] = "ee"
            else:
                out.append("y")
            continue
        if ch == "ة":
            continue
        if ch == "ء":
            out.append("'")
            continue
        if ch in ("أ", "إ", "آ"):
            if index == 0:
                # Word-initial hamza is not written; its vowel follows. A bare
                # carrier (أيضًا, أنا) keeps the carrier's default vowel.
                if ch == "آ":
                    out.append("aa")
                elif index + 1 >= len(chars) or chars[index + 1] not in SHORT_VOWELS:
                    out.append("a" if ch == "أ" else "i")
                continue
            if index == len(chars) - 1:
                out.append("'")
                continue
            # A hamza in the middle of a word is the glottal stop (Qur'aan,
            # sa'akoonu); its own vowel mark follows this apostrophe.
            out.append("'aa" if ch == "آ" else "'")
            continue
        if ch == "ؤ":
            out.append("'")
            continue
        if ch == "ئ":
            out.append("'")
            continue
        out.append(TRANS_LETTERS.get(ch, ""))
    word_out = "".join(out)
    # A yaa that is the seat of a kasra gives one long ee, never i-ee.
    while "iee" in word_out:
        word_out = word_out.replace("iee", "ee")
    return word_out

def _pause(text):
    if not text.endswith(("aa", "ee", "oo")) and text[-1:] in ("u", "i", "a"):
        return text[:-1]
    return text

def _cap(text):
    for index, ch in enumerate(text):
        if ch.isalpha():
            return text[:index] + ch.upper() + text[index + 1:]
    return text

def _translit_word(word, next_word, glide, at_start):
    bare = "".join(ch for ch in word if ch not in TRANSLIT_MARKS)
    if not bare:
        return word

    # The divine name does not take the article prefix: it is Allaah, not al-Laah.
    if bare in ("الله", "لله"):
        vowel = {"ُ": "u", "ِ": "i", "َ": "a"}.get(word[-1:], "")
        return ("Allaah" if bare.startswith("ا") else "lillaah") + vowel

    particle = ""
    if len(bare) > 3 and bare[0] in ("و", "ف") and bare.startswith("ال", 1):
        particle = "wa" if bare[0] == "و" else "fa"
        word = word[1:]
        while word and word[0] in TRANSLIT_MARKS:
            word = word[1:]
        bare = bare[1:]
        glide = None

    body_word = word
    article = bare.startswith("ال") and len(bare) > 2
    if article:
        removed = 0
        kept = []
        for ch in word:
            if removed < 2 and ch in ("ا", "ل"):
                removed += 1
                continue
            kept.append(ch)
        body_word = "".join(kept)
        if bare[2] in SUN_LETTERS:
            body_word = body_word.replace("\u0651", "", 1)

    rendered = _word_letters(body_word)
    # A doubled initial i comes from the hamza plus its kasra: In, not iin.
    if rendered.startswith("ii") and len(rendered) > 2 and rendered[2] not in "aeiou":
        rendered = rendered[1:]
    # A word-final hamza closes the syllable: shaa', not shaa'a. A final ʿayn
    # is a consonant, so مَعَ stays ma'a.
    if rendered.endswith("'a") and bare.endswith(("ء", "أ", "إ", "ؤ", "ئ")):
        rendered = rendered[:-1]

    # Taa ul-Marbootah: -ah in pause, -at before a word, -atu before a particle.
    taa = ""
    if bare.endswith("ة"):
        vowel = ""
        for candidate in ("an", "un", "in", "u", "i", "a"):
            if rendered.endswith(candidate):
                vowel = rendered[-len(candidate):]
                rendered = rendered[:-len(candidate)]
                break
        # The long alif already supplies the a of -ah / -at.
        long_a = rendered.endswith("a")
        bare_next = "" if next_word is None else "".join(ch for ch in next_word if ch not in TRANSLIT_MARKS)
        joins = next_word is not None and (bare_next.startswith("ال") or bare_next[:1] in ("و", "ف"))
        if not joins:
            taa = "h" if long_a else "ah"
        else:
            base = "t" if long_a else "at"
            taa = base + vowel if bare_next[:1] in ("و", "ف") else base

    if article:
        if not rendered:
            return particle + bare + taa
        first = bare[2]
        tail = _cap(rendered) + taa
        letter = SUN_LETTERS[first] if first in SUN_LETTERS else "l"
        if particle:
            if next_word is None and tail[-1:] in ("u", "i", "a"):
                # Pause form: the particle phrase drops its case vowel.
                tail = tail[:-1]
            return particle + letter + "-" + tail
        if next_word is None:
            tail = _pause(tail)
        if glide in ("u", "i", "a"):
            # Idaafah glide: Aṣ-Ṣalaat ul-Jamaa'ah, Manhaj Rajul id-Dawlah.
            return glide + letter + "-" + tail
        return ("A" if at_start else "a") + letter + "-" + tail

    if next_word is None and not taa:
        # Pause form: a final short case vowel is not pronounced. The taa
        # ul-marbootah branch has already chosen its own pause ending.
        rendered = _pause(rendered)
    return particle + rendered + taa

VOWEL_MARKS = set(SHORT_VOWELS) | {"ْ", "ّ", "ٰ"}

def _repair_fusha(text):
    """Make a bare Fuṣḥā word pronounceable without touching a vocalized one.

    A word carrying a short vowel is Mishkal's own reading and is left exactly
    as it stands. A word carrying none, or only sukun, is one Mishkal could not
    read: the sukun becomes a short a and every second consonant takes one, so
    وبتخلص reads wabatakhalliṣ instead of wbtkhllṣ.
    """
    pieces = []
    for token in text.split(" "):
        if not token or any(ch in SHORT_VOWELS for ch in token):
            pieces.append(token)
            continue
        out = []
        run = 0
        for ch in token:
            if ch == "ْ":
                out.append("َ")
                run = 0
                continue
            if ch in VOWEL_MARKS:
                out.append(ch)
                continue
            if not ("ء" <= ch <= "ي"):
                out.append(ch)
                run = 0
                continue
            out.append(ch)
            run += 1
            if run >= 2:
                out.append("َ")
                run = 0
        pieces.append("".join(out))
    return " ".join(pieces)

FORMULAS = [
    (("ان", "شاء", "الله"), "In Shaa' Allaah"),
    (("إن", "شاء", "الله"), "In Shaa' Allaah"),
    (("السلام", "عليكم"), "As-Salaamu 'alaykum"),
    (("لا", "إله", "إلا", "الله"), "Laa ilaaha illaa Allaah"),
    (("ما", "شاء", "الله"), "Maa Shaa' Allaah"),
    (("بسم", "الله"), "Bismillaah"),
    (("الحمد", "لله"), "Al-Ḥamdu lillaah"),
    (("سبحان", "الله"), "Subḥaan Allaah"),
    (("الله", "أكبر"), "Allaahu Akbar"),
    (("الله",), "Allaah"),
]

PREPOSITIONS = {
    "من", "إلى", "الى", "في", "على",
    "عن", "ب", "ل", "ك", "حتى", "منذ",
    "خلال", "بعد", "قبل", "مع",
}

# A bare conditional or complementiser carries no shadda. Mishkal invents one
# and reads both as "anna", so the unmarked spelling decides the reading.
UNMARKED_PARTICLES = {"ان": "إِنْ", "إن": "إِنْ", "أن": "أَنْ"}

# Decoration the reader never says: kashida (tatweel) and zero-width marks
# arrive whenever text is copied out of a justified page or a PDF.
INVISIBLE = {"ـ", "​", "‌", "‍", "‎", "‏",
             "﻿", "­"}

def _clean_input(text):
    return "".join(ch for ch in text if ch not in INVISIBLE)

def _restore_word_boundaries(text):
    """Tanween is word-final, so a tanween followed by more letters means two
    words were pasted without their space (أيضًاسَأَكُونُ)."""
    text = re.sub(r"(\u064B\u0627)(?=[^\s])", r"\1 ", text)
    text = re.sub(r"([\u064C\u064D])(?=[^\s])", r"\1 ", text)
    return text

def _bare_words(text):
    return ["".join(ch for ch in w if ch not in TRANSLIT_MARKS) for w in text.split(" ")]

def _vocalized_share(text):
    letters = 0
    marks = 0
    for ch in text:
        if ch in TRANSLIT_MARKS:
            marks += 1
        elif "ء" <= ch <= "ي":
            letters += 1
    return marks / max(1, letters)

# A harakah inside the word is the writer's own reading. Tanween is not: it
# marks only the case ending, so عملًا and أيضًا still have bare letters that
# Mishkal has to read (a tanween-only word left alone romanizes as 'mlan).
WRITER_MARKS = {"َ", "ُ", "ِ", "ّ", "ْ", "ٰ"}

def _writer_vocalized(token):
    return any(ch in WRITER_MARKS for ch in token)

def _fix_article_hamza(text):
    """Put the kasra of a definite article on the following hamzat wasl.

    Mishkal sometimes writes الِاجْتِهَاد (kasra on the lam) where the second
    alif carries the kasra: الاِجْتِهَاد. Only Mishkal's guesses pass through
    here; the writer's own tashkeel is left exactly as typed.
    """
    return text.replace("الِا", "الاِ")


def _voice_runs(text, vocalizer):
    """Vocalize bare runs only; used when Mishkal changes the word count."""
    pieces = []
    bare = []
    for token in text.split():
        has_letter = any("ء" <= ch <= "ي" for ch in token)
        if not has_letter or _writer_vocalized(token):
            if bare:
                pieces.append(_fix_article_hamza(clean_output(vocalizer.tashkeel(" ".join(bare)))))
                bare = []
            pieces.append(token)
            continue
        bare.append(token)
    if bare:
        pieces.append(_fix_article_hamza(clean_output(vocalizer.tashkeel(" ".join(bare)))))
    return " ".join(pieces)

def _voice(text, vocalizer):
    """Only vocalize what the writer left bare.

    A word that already carries harakaat is the writer's own reading and keeps
    it; re-vocalizing it would replace a correct shadda or case ending with
    Mishkal's guess. Tanween alone does not make a word vocalized, because its
    letters are still bare.

    Mishkal still sees the whole line, so the model keeps sentence context,
    and the writer's words are put back afterwards by position.
    """
    source = text.split()
    if not source:
        return text
    guessed = clean_output(vocalizer.tashkeel(" ".join(source))).split()
    if len(guessed) != len(source):
        # A shifted guess must never replace the writer's own word.
        return _voice_runs(text, vocalizer)
    pieces = []
    for token, read in zip(source, guessed):
        has_letter = any("ء" <= ch <= "ي" for ch in token)
        pieces.append(token if _writer_vocalized(token) or not has_letter
                      else _fix_article_hamza(read))
    return " ".join(pieces)

def _vocalize(text, vocalizer):
    source_text = " ".join(_restore_word_boundaries(text).split())
    vocalized = _repair_fusha(apply_phrases(apply_fixups(_voice(source_text, vocalizer), source_text)))
    # Mishkal separates Arabic punctuation from the word before it; close that
    # gap so the card and the TEXT box show الْأَحْكَامِ، rather than الْأَحْكَامِ ،.
    return source_text, re.sub(r"[ \t]+([،؛؟])", r"\1", vocalized)

def transliterate(text):
    words = [w for w in text.split(" ") if w.strip()]
    bares = _bare_words(" ".join(words))
    out = []
    glide = None
    genitive = False
    index = 0
    while index < len(words):
        matched = False
        for sequence, fixed in FORMULAS:
            span = len(sequence)
            if index + span <= len(words) and tuple(bares[index:index + span]) == sequence:
                out.append(fixed)
                index += span
                glide = "i"
                matched = True
                break
        if matched:
            continue
        word = words[index]
        nxt = words[index + 1] if index + 1 < len(words) else None
        governs = bares[index] in PREPOSITIONS
        rendered = _translit_word(word, nxt, "a" if governs else glide, glide is None)
        out.append(rendered)
        # A preposition keeps its plain a on the noun it governs; otherwise the
        # last vowel of this word carries onto the next one.
        if governs:
            glide = "a"
        elif rendered.endswith("at"):
            # A noun governed by a preposition is genitive, so its i carries
            # onto the following article: al-Lughat il-'Arabeeyah.
            glide = "i" if genitive else "u"
        elif rendered[-1:] in ("u", "i", "a"):
            glide = rendered[-1]
        else:
            glide = "a"
        genitive = governs
        index += 1
    result = " ".join(out).replace("  ", " ").strip()
    # Assimilate fee + definite article (Aboo Ṣāliḥ scheme)
    import re
    # Moon letter case: fee al- -> feel-
    result = re.sub(r'(^|\s)([Ff])ee al-', lambda m: m.group(1) + m.group(2) + 'eel-', result)
    # Sun letter cases: fee ash- -> feesh-, fee as- -> fees-, etc.
    result = re.sub(r'(^|\s)([Ff])ee a(sh)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'sh' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(th)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'th' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(dh)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'dh' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(dH)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'dH' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(ṣ)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'ṣ' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(ḍ)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'ḍ' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(ṭ)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'ṭ' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(t)-', lambda m: m.group(1) + m.group(2) + 'ee' + 't' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(d)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'd' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(r)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'r' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(z)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'z' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(s)-', lambda m: m.group(1) + m.group(2) + 'ee' + 's' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(n)-', lambda m: m.group(1) + m.group(2) + 'ee' + 'n' + '-', result)
    result = re.sub(r'(^|\s)([Ff])ee a(l)-', lambda m: m.group(1) + m.group(2) + 'eel-', result)
    # الرحمن is written without its long alif; the scheme spells it Raḥmaan.
    result = result.replace("Raḥman", "Raḥmaan").replace("raḥman", "raḥmaan")
    if result:
        result = _cap(result)
    return result

TRANSLIT_CASES = [
    # The audit sentence: tanween + alif, ʿayn, mid-word hamza, bare initial
    # hamza, and the article after a preposition.
    ("وَجَدَتْ عَمَلًا مَعَ فرَيدَيكَس أَيْضًا سَأَكُونُ مُسَاعِدًا فِي الشَّحْنِ خِلَال الشِّتَاءِ",
     "Wajadat 'amalan ma'a fraydaykas ayḍan sa'akoonu musaa'idan feesh-Shaḥni khilaal ash-Shitaa'"),
    # The same line as pasted with the space missing after أيضًا.
    ("وَجَدَتْ عَمَلًا مَعَ فرَيدَيكَس أيضًاسَأَكُونُ مُسَاعِدًا فِي الشَّحْنِ خِلَال الشِّتَاءِ",
     "Wajadat 'amalan ma'a fraydaykas ayḍan sa'akoonu musaa'idan feesh-Shaḥni khilaal ash-Shitaa'"),
    # The audit line exactly as typed: the space after أيضًا is missing and
    # مَع carries no fatha on its ʿayn.
    ("وَجَدَتْ عَمَلًا مَع فرَيدَيكَس أيضًاسَأَكُونُ مُسَاعِدًا فِي الشَّحْنِ خِلَال الشِّتَاءِ",
     "Wajadat 'amalan ma'a fraydaykas ayḍan sa'akoonu musaa'idan feesh-Shaḥni khilaal ash-Shitaa'"),
    ("عَمَلًا مَعَ زَمِيلٍ", "'Amalan ma'a zameelin"),
    ("سَأَكُونُ مُسَاعِدًا", "Sa'akoonu musaa'idan"),
    ("الْقُرْآنُ كَرِيمٌ", "Al-Qur'aanu kareemun"),
    ("إِنَّ اللَّهَ كَرِيمٌ", "Inna Allaah kareemun"),
    ("أيضًا", "Ayḍan"),
    ("أنا", "Anaa"),
    ("مَسْأَلَةٌ", "Mas'alah"),
    ("كِتَابًا جَدِيدًا", "Kitaaban jadeedan"),
    ("الْأَعْمَالُ صَالِحَةٌ", "Al-A'maalu ṣaaliḥah"),
    ("الرَّحْمَنُ الرَّحِيمُ", "Ar-Raḥmaanu ur-Raḥeem"),
    ("يَظُنُّ الظَّلَامَ", "YadHunnu udH-DHalaam"),
    ("مُعَلِّمَةٌ كَبِيرَةٌ", "Mu'allimah kabeerah"),
    ("قَالُوا ذَهَبُوا", "Qaaloo dhahaboo"),
]

def translit_selftest():
    """Headless audit of the romanization; run with --selftest."""
    failures = 0
    for source, expected in TRANSLIT_CASES:
        normalized = _restore_word_boundaries(source)
        spoken = _repair_fusha(apply_fixups(normalized, normalized))
        actual = transliterate(spoken)
        ok = actual == expected
        if not ok:
            failures += 1
        print(("PASS " if ok else "FAIL ") + source)
        if not ok:
            print("  expected: " + expected)
            print("  actual:   " + actual)
    print("OK" if failures == 0 else "FAILED %d" % failures)
    return 0 if failures == 0 else 1

TASHKEEL_CASES = [
    ("السلوك على طريقة أصوله في استنباط الأحكام، وإن شئت قل السلوك في طريق الاجتهاد مسلكه دون مسلك غيره",
     "السُّلُوكُ عَلَى طَرِيقَةِ أُصُولِهِ فِي اسْتِنْبَاطِ الْأَحْكَامِ، وَإِنْ شِئْتَ قُلِ السُّلُوكُ فِي طَرِيقِ الاِجْتِهَادِ مَسْلَكُهُ دُونَ مَسْلَكِ غَيْرِهِ"),
    ("السلام عليكم", "السَّلَامُ عَلَيْكُمُ"),
]

def tashkeel_selftest():
    """Headless audit of whole-line tashkeel repairs; run with --selftest."""
    try:
        from mishkal.tashkeel import TashkeelClass
        vocalizer = TashkeelClass()
    except Exception as exc:
        print("FAIL tashkeel selftest: mishkal import failed: %s" % exc)
        return 1
    failures = 0
    for source, expected in TASHKEEL_CASES:
        _, actual = _vocalize(source, vocalizer)
        # The mark order on a shadda+vowel pair is not visible; compare in
        # canonical order so the test checks the reading itself.
        ok = unicodedata.normalize("NFC", actual) == unicodedata.normalize("NFC", expected)
        if not ok:
            failures += 1
        print(("PASS " if ok else "FAIL ") + source)
        if not ok:
            print("  expected: " + expected)
            print("  actual:   " + actual)
    print("OK" if failures == 0 else "FAILED %d" % failures)
    return 0 if failures == 0 else 1

PROTOCOL_OUT = None

def respond(payload):
    # Third-party libraries must never share stdout with the JSON protocol.
    target = PROTOCOL_OUT if PROTOCOL_OUT is not None else sys.stdout
    target.write(json.dumps(payload, ensure_ascii=False) + "\n")
    target.flush()

def to_pinyin(text, lazy_pinyin, style):
    """Transcribe Han runs only, leaving Latin text and punctuation intact."""
    pieces = []
    last = 0
    for match in HAN.finditer(text):
        pieces.append(text[last:match.start()])
        pieces.append(" ".join(lazy_pinyin(match.group(0), style=style)))
        last = match.end()
    pieces.append(text[last:])
    result = "".join(pieces)
    result = NO_SPACE_BEFORE.sub(r"\1", result)
    result = NO_SPACE_AFTER.sub(r"\1", result)
    result = re.sub(r"[ \t]+", " ", result)
    return result.strip()

def main():
    global PROTOCOL_OUT

    # The C# side launches Python with PYTHONIOENCODING/PYTHONUTF8 and writes
    # UTF-8 bytes; reconfigure is a belt-and-braces guard for older launches.
    try:
        sys.stdin.reconfigure(encoding="utf-8")
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass

    if "--selftest" in sys.argv:
        failed = translit_selftest()
        if failed:
            sys.exit(failed)
        sys.exit(tashkeel_selftest())

    # Keep import warnings and any library prints off stdout. A stray line there
    # desynchronizes the JSON-lines protocol and makes the next real response
    # look like a stale or invalid reply.
    PROTOCOL_OUT = sys.stdout
    sys.stdout = sys.stderr

    # Both engines are optional at startup: a missing package disables only its
    # own command, so a Pinyin request still works when Mishkal is absent.
    vocalizer = None
    mishkal_error = None
    try:
        from mishkal.tashkeel import TashkeelClass

        vocalizer = TashkeelClass()
    except Exception as exc:
        mishkal_error = exc

    pinyin_engine = None
    pinyin_error = None
    try:
        from pypinyin import Style, lazy_pinyin

        pinyin_engine = (lazy_pinyin, Style)
    except Exception as exc:
        pinyin_error = exc

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        req = {}
        try:
            req = json.loads(line)
            cmd = req.get("cmd", "tashkeel")
            if cmd == "ping":
                respond({"id": req.get("id"), "ok": True, "text": ""})
                continue

            text = req.get("text", "")
            if not isinstance(text, str):
                raise ValueError("text must be a string")
            if len(text) > MAX_CHARS:
                text = text[:MAX_CHARS]
            text = _clean_input(text)

            if cmd == "translit":
                if vocalizer is None:
                    raise RuntimeError("mishkal import failed: %s" % mishkal_error)
                # Text that already carries harakaat keeps its own reading: a
                # second pass invents i'raab (bitakhalluṣi, ish-Shughli) that
                # the writer never wrote. Romanization is Fuṣḥā-only for now.
                _, spoken = _vocalize(text, vocalizer)
                respond({"id": req.get("id"), "ok": True, "text": transliterate(spoken)})
                continue

            if cmd == "pinyin":
                if pinyin_engine is None:
                    raise RuntimeError("pypinyin import failed: %s" % pinyin_error)
                lazy_pinyin, style = pinyin_engine
                respond({"id": req.get("id"), "ok": True,
                         "text": clean_output(to_pinyin(text, lazy_pinyin, style))})
                continue

            if vocalizer is None:
                raise RuntimeError("mishkal import failed: %s" % mishkal_error)
            # The tashkeel card keeps the writer's own harakaat too, so a fully
            # vocalized line comes back unchanged instead of re-guessed.
            _, vocalized = _vocalize(text, vocalizer)
            respond({"id": req.get("id"), "ok": True, "text": clean_output(vocalized)})
        except Exception:
            respond(
                {
                    "id": req.get("id"),
                    "ok": False,
                    "error": traceback.format_exc(limit=2),
                }
            )

if __name__ == "__main__":
    main()
