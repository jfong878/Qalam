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

MAX_CHARS = 10000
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
    "كانت": "كَانَتْ",
    "أصوله": "أُصُولِهِ",
    "قل": "قُلْ",
    "دون": "دُونَ",
    "لله": "لِلَّهِ",
    "اللهم": "اللَّهُمَّ",
    "إبراهيم": "إِبْرَاهِيم",
    "موسى": "مُوسَى",
    "عيسى": "عِيسَى",
    "خلدون": "خَلْدُونْ",
    "أحمد": "أَحْمَدْ",
    "إنجيل": "إِنْجِيلْ",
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
    # Common formulas whose bare spelling gives Mishkal the wrong word or case.
    ("إنما الأعمال بالنيات", "إِنَّمَا الْأَعْمَالُ بِالنِّيَّاتِ"),
    ("لا حول ولا قوة إلا بالله", "لَا حَوْلَ وَلَا قُوَّةَ إِلَّا بِاللَّهِ"),
    ("إنا لله وإنا إليه راجعون", "إِنَّا لِلَّهِ وَإِنَّا إِلَيْهِ رَاجِعُونَ"),
    ("خيركم من تعلم القرآن وعلمه", "خَيْرُكُمْ مَنْ تَعَلَّمَ الْقُرْآنَ وَعَلَّمَهُ"),
    ("الدين النصيحة", "الدِّينُ النَّصِيحَةُ"),
    ("الله أكبر", "اللَّهُ أَكْبَرُ"),
    ("المرء مع من أحب", "الْمَرْءُ مَعَ مَنْ أَحَبَّ"),
    ("أعوذ بالله من الشيطان الرجيم", "أَعُوذُ بِاللَّهِ مِنَ الشَّيْطَانِ الرَّجِيمِ"),
    ("الله لا إله إلا هو", "اللَّهُ لَا إِلَهَ إِلَّا هُوَ"),
    ("قل هو الله أحد", "قُلْ هُوَ اللَّهُ أَحَدٌ"),
    ("والعصر إن الإنسان لفي خسر", "وَالْعَصْرِ إِنَّ الْإِنْسَانَ لَفِي خُسْرٍ"),
    ("إن أكرمكم عند الله أتقاكم", "إِنَّ أَكْرَمَكُمْ عِنْدَ اللَّهِ أَتْقَاكُمْ"),
    ("لا تأكلوا أموالكم بينكم بالباطل", "لَا تَأْكُلُوا أَمْوَالَكُمْ بَيْنَكُمْ بِالْبَاطِلِ"),
    ("ولا تقتلوا أنفسكم", "وَلَا تَقْتُلُوا أَنْفُسَكُمْ"),
    ("ورحمة الله", "وَرَحْمَةُ اللَّهِ"),
    ("إقامة الصلاة", "إِقَامَةُ الصَّلَاةِ"),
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
        core_units = _clean_units(core)
        fixed_units = _clean_units(fixed)
        tail = ""
        if core_units:
            tail = next((mark for mark in core_units[-1][1] if mark in SHORT_TAIL), "")
        fixed_marks = fixed_units[-1][1] if fixed_units else ""
        if (tail and fixed_units and fixed_units[-1][0] not in ("ا", "ى", "و")
                and not any(mark in SHORT_TAIL or mark == "ْ" for mark in fixed_marks)):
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

def _word_letters_units(units, skip_first_shadda=False):
    """Read letters grouped with their marks, never one raw mark at a time.

    Mark order in copied Arabic text is not fixed: a shadda can come before or
    after its vowel (نَبِيٌّ / نَبِيٌّ). Grouping the marks with their own letter
    makes shadda, vowels, tanween and dagger alif independent of that order.
    """
    out = []
    prev_marks = ""
    prev_letter = ""
    prev2_marks = ""
    for index, (ch, marks) in enumerate(units):
        if ch in TRANSLIT_MARKS:
            continue
        if index == 0 and skip_first_shadda and "ّ" in marks:
            marks = marks.replace("ّ", "", 1)
        if ch == "ا":
            # Tanween fath already supplies the alif (عَمَلًا), and the
            # protective alif of a plural waaw is silent (قالوا).
            if prev_letter and "ً" in prev_marks:
                pass
            elif prev_letter == "و" and "ُ" in prev2_marks:
                pass
            elif index == 0:
                # Hamzat wasl is not written. Its own vowel mark supplies the
                # sound; otherwise the default is kasra (اسم -> ism).
                if not any(mark in SHORT_VOWELS for mark in marks):
                    out.append("i")
            else:
                if out and out[-1] == "a":
                    out[-1] = "aa"
                else:
                    out.append("aa")
        elif ch == "ٱ":
            if index == 0 and not any(mark in SHORT_VOWELS for mark in marks):
                out.append("i")
        elif ch == "ى":
            # Alif maqsura after tanween fath is its carrier (هُدًى -> hudan).
            if not (prev_letter and "ً" in prev_marks):
                if out and out[-1] == "a":
                    out[-1] = "aa"
                else:
                    out.append("aa")
        elif ch == "و":
            if "ّ" in marks:
                out.append("ww")
            elif any(mark in SHORT_VOWELS for mark in marks):
                # A waw with its own vowel is a consonant (هُوَ, سَوْفَ).
                out.append("w")
            elif out and out[-1] == "u":
                out[-1] = "oo"
            else:
                out.append("w")
        elif ch == "ي":
            # Nisbah yaa before taa marbutah: long i plus geminate yaa (-eey).
            nisbah = ("ّ" in marks and "ِ" in prev_marks
                      and index + 1 < len(units) and units[index + 1][0] == "ة")
            if nisbah:
                if out and out[-1] == "i":
                    out.pop()
                out.append("eey")
            elif "ّ" in marks:
                # Genuine geminate yaa (عَلَيَّ, نَبِيّ).
                out.append("yy")
            elif any(mark in SHORT_VOWELS for mark in marks):
                # A yaa with its own vowel is a consonant (هِيَ, بِيَدِهِ).
                out.append("y")
            elif out and out[-1] == "i":
                out[-1] = "ee"
            else:
                out.append("y")
        elif ch == "ة":
            pass
        elif ch == "ء":
            out.append("'")
        elif ch in ("أ", "إ", "آ"):
            if index == 0:
                # Word-initial hamza is not written. Its vowel follows; a bare
                # carrier keeps the carrier's default vowel.
                if ch == "آ":
                    out.append("aa")
                elif not any(mark in SHORT_VOWELS or mark == "ّ" for mark in marks):
                    out.append("a" if ch == "أ" else "i")
            else:
                # Medial/final hamza is the glottal stop; its vowel follows.
                out.append("'aa" if ch == "آ" else "'")
        elif ch in ("ؤ", "ئ"):
            out.append("'")
        elif ch in TRANS_LETTERS:
            base = TRANS_LETTERS[ch]
            out.append(base + base if "ّ" in marks else base)
        if ch == "آ":
            vowels = ""
        elif ch in ("ا", "ى") and index > 0:
            # A long vowel letter never carries a short vowel of its own.
            vowels = ""
        else:
            vowels = marks.replace("ّ", "")
        for mark in vowels:
            if mark in SHORT_VOWELS:
                out.append(SHORT_VOWELS[mark])
        if "ٰ" in vowels:
            if out and out[-1] == "a":
                out[-1] = "aa"
            else:
                out.append("aa")
        prev2_marks = prev_marks
        prev_marks = marks
        prev_letter = ch
    word_out = "".join(out)
    # A yaa that is the seat of a kasra gives one long ee, never i-ee.
    while "iee" in word_out:
        word_out = word_out.replace("iee", "ee")
    return word_out


def _word_letters(word):
    chars = [c for c in word if c != "\u0640"]
    return _word_letters_units(_clean_units("".join(chars)))

NO_PAUSE = {"huwa", "hiya", "anta", "anti", "nahnu", "ma'a"}

def _pause(text):
    if text in NO_PAUSE or text.endswith("yya"):
        return text
    if not text.endswith(("aa", "ee", "oo")) and text[-1:] in ("u", "i", "a"):
        return text[:-1]
    return text

def _cap(text):
    for index, ch in enumerate(text):
        if ch.isalpha():
            return text[:index] + ch.upper() + text[index + 1:]
    return text


# The 30 Muqaṭṭa'aat openings map to the same literal letter-name layouts as
# the reader's coordinate table (aboo-saalih-transliteration.md §8). Surah 42
# carries two rows: 42:1 حم and 42:2 عسق.
MUQATTAAT = {
    "الم": "Alif Laam Meem",
    "المص": "Alif Laam Meem Ṣaad",
    "الر": "Alif Laam Raa'",
    "المر": "Alif Laam Meem Raa'",
    "كهيعص": "Kaaf Haa' Yaa' 'Ayn Ṣaad",
    "طه": "Ṭaa' Haa'",
    "طسم": "Ṭaa' Seen Meem",
    "طس": "Ṭaa' Seen",
    "يس": "Yaa' Seen",
    "ص": "Ṣaad",
    "حم": "Ḥaa' Meem",
    "عسق": "'Ayn Seen Qaaf",
    "ق": "Qaaf",
    "ن": "Noon",
}

# Proper names keep their capital wherever they appear. This is a vetted
# lexicon; common adjectives that can also be names (صالح, كريم, ...) are not
# forced uppercase without context, because a grammar engine is needed to tell
# "a righteous man" from "Prophet Ṣaaliḥ".
PROPER_NAMES = {
    # Prophets, messengers, and their families.
    "آدم", "إدريس", "نوح", "هود", "إبراهيم", "لوط", "إسماعيل", "إسحاق",
    "يعقوب", "يوسف", "أيوب", "شعيب", "موسى", "هارون", "داود", "سليمان",
    "إلياس", "اليسع", "يونس", "زكريا", "زكرياء", "يحيى", "عيسى", "محمد",
    "أحمد", "المسيح", "مريم", "آمنة", "هاجر", "سارة", "خديجة", "عائشة",
    "فاطمة", "زينب", "حفصة", "أسماء", "آسية",
    # People named in the corpus and common companions / scholars.
    "خالد", "خالدون", "عمر", "عثمان", "علي", "بلال", "سلمان", "صهيب",
    "عمار", "طلحة", "حمزة", "عباس", "جعفر", "معاوية", "خلدون", "تيمية",
    "أبو", "هريرة",
    # Places.
    "مكة", "المدينة", "يثرب", "مصر", "بغداد", "دمشق", "القدس", "فلسطين",
    "سوريا", "العراق", "الحجاز", "اليمن", "الشام", "عرفات", "عرفة", "صفا",
    "مروة", "الكعبة", "عدن", "حلب", "القاهرة", "الإسكندرية", "طيبة",
    "الطائف", "جدة", "الرياض",
    # Book titles (with or without the article).
    "القرآن", "الإنجيل", "التوراة", "الزبور", "الفرقان",
    "قرآن", "إنجيل", "توراة", "زبور", "فرقان",
}


def _starts_article(units):
    # A word that begins with alif+lam is the article (الَّذِي has the lam's own
    # shadda+fatha). After a b/l/k prefix, reject a real root word such as
    # بالغ whose lam carries a plain short vowel.
    if not (len(units) > 2 and units[0][0] == "ا" and units[1][0] == "ل"):
        return False
    if any(m in SHORT_VOWELS for m in units[0][1]):
        return False
    lam_marks = units[1][1]
    return "ّ" in lam_marks or not any(m in SHORT_VOWELS for m in lam_marks)


def _allah_translit(core):
    """Read Allaah and its fixed attached-particle forms."""
    units = _clean_units(core)
    bare = "".join(unit[0] for unit in units)
    forms = {
        "الله": "Allaah",
        "لله": "lillaah",
        "بالله": "billaah",
        "والله": "wallaah",
        "فالله": "fallaah",
        "تالله": "tallaah",
        "كالله": "kallaah",
        "ولله": "walillaah",
        "وبالله": "wabillaah",
        "فبالله": "fabillaah",
        "فوالله": "fawallaah",
        "اللهم": "Allaahumma",
    }
    if bare not in forms:
        return None
    base = forms[bare]
    if bare in ("اللهم",):
        return base
    vowel = ""
    if units:
        for mark in units[-1][1]:
            if mark in SHORT_VOWELS:
                vowel = SHORT_VOWELS[mark]
                break
    return base + vowel


def _translit_word(word, next_word, glide, at_start):
    _, core, _ = _split_punct(word)
    if not core:
        return ""
    bare = "".join(ch for ch in core if ch not in TRANSLIT_MARKS)
    if not bare:
        return core

    # Disjoint openings are recited letter by letter, never by the vowel loop.
    if bare in MUQATTAAT:
        return MUQATTAAT[bare]
    # Ibn is a name connector, so it keeps its capital; bin stays lowercase.
    if bare == "ابن":
        return "Ibn"
    if bare == "بن":
        return "bin"

    # The divine name and its fixed attached forms do not take the article
    # prefix: Allaah, billaahi, wallaahi, Allaahumma.
    allah = _allah_translit(core)
    if allah is not None:
        return allah

    units = _clean_units(core)
    particle = ""
    prefix_letter = ""

    def _synthetic_article(rest):
        # لِلْبَيْتِ drops the alif of the article: li + al-bayt.
        if (len(rest) > 2 and rest[0][0] == "ل"
                and rest[1][0] == "ل"
                and "ّ" not in rest[1][1]
                and not any(m in SHORT_VOWELS for m in rest[1][1])):
            return [["ا", ""], rest[1]] + rest[2:]
        return None

    if len(units) > 3 and units[0][0] in ("و", "ف"):
        rest = units[1:]
        contracted = _synthetic_article(rest) if len(rest) > 2 and rest[0][0] == "ل" else None
        if _starts_article(rest):
            particle = "wa" if units[0][0] == "و" else "fa"
            units = rest
        elif len(rest) > 3 and rest[0][0] in ("ب", "ل", "ك") and _starts_article(rest[1:]):
            particle = "wa" if units[0][0] == "و" else "fa"
            prefix_letter = rest[0][0]
            units = rest[1:]
        elif contracted is not None:
            particle = "wa" if units[0][0] == "و" else "fa"
            prefix_letter = "ل"
            units = contracted
    if not particle and len(units) > 3 and units[0][0] in ("ب", "ل", "ك"):
        if _starts_article(units[1:]):
            prefix_letter = units[0][0]
            units = units[1:]
        elif units[0][0] == "ل":
            contracted = _synthetic_article(units)
            if contracted is not None and _starts_article(contracted):
                prefix_letter = "ل"
                units = contracted

    article = _starts_article(units)
    body_units = units[2:] if article else units
    if article:
        first = body_units[0][0] if body_units else ""
        rendered = _word_letters_units(body_units, skip_first_shadda=(first in SUN_LETTERS))
    else:
        rendered = _word_letters_units(body_units)
    # A doubled initial i comes from the hamza plus its kasra: In, not iin.
    if rendered.startswith("ii") and len(rendered) > 2 and rendered[2] not in "aeiou":
        rendered = rendered[1:]
    # A word-final hamza closes the syllable: shaa', not shaa'a. A final ʿayn
    # is a consonant, so مَعَ stays ma'a.
    if rendered.endswith("'a") and bare.endswith(("ء", "أ", "إ", "ؤ", "ئ")):
        rendered = rendered[:-1]

    # Taa ul-Marbootah: -ah in pause, -at before an article or Ibn/bin.
    # Before a parallel wa/fa the scheme keeps the open -ah.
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
        next_core = "" if next_word is None else _split_punct(next_word)[1]
        bare_next = "".join(ch for ch in next_core if ch not in TRANSLIT_MARKS)
        joins = bool(bare_next) and (bare_next.startswith("ال") or bare_next in ("ابن", "بن", "ابنة", "بنت"))
        if not joins:
            taa = "h" if long_a else "ah"
        else:
            base = "t" if long_a else "at"
            taa = base

    if article:
        if not rendered:
            return particle + prefix_letter + bare + taa
        first = body_units[0][0] if body_units else ""
        tail = _cap(rendered) + taa
        letter = SUN_LETTERS[first] if first in SUN_LETTERS else "l"
        if prefix_letter:
            pfx = {"ب": "b", "ل": "l", "ك": "k"}[prefix_letter]
            article_glide = "a" if prefix_letter == "ك" else "i"
            if next_word is None:
                tail = _pause(tail)
            if particle:
                return particle + pfx + article_glide + letter + "-" + tail
            return pfx + article_glide + letter + "-" + tail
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

    # Proper names keep their capital mid-line as well as at the start.
    if bare in PROPER_NAMES:
        rendered = _cap(rendered)
    elif len(bare) > 1 and bare[0] in ("و", "ف") and bare[1:] in PROPER_NAMES:
        if rendered.startswith(("wa", "fa")) and len(rendered) > 2:
            rendered = rendered[:2] + _cap(rendered[2:])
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
        if not token:
            pieces.append(token)
            continue
        _, core, _ = _split_punct(token)
        if NO_DIACRITICS.sub("", core) in MUQATTAAT:
            pieces.append(token)
            continue
        if any(ch in SHORT_VOWELS for ch in token):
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
    """Tanween is word-final, so a tanween followed by a real letter means two
    words were pasted without their space (أيضًاسَأَكُونُ).

    A following haraka or shadda belongs to the same word (نَبِيٌّ), so it must
    never split the word and leave an orphan mark for Mishkal.
    """
    letters = "\u0621-\u063A\u0641-\u064A"
    text = re.sub(r"(\u064B\u0627)(?=[" + letters + r"])", r"\1 ", text)
    text = re.sub(r"([\u064C\u064D])(?=[" + letters + r"])", r"\1 ", text)
    return text

def _bare_words(text):
    words = []
    for token in text.split(" "):
        _, core, _ = _split_punct(token)
        words.append("".join(ch for ch in core if ch not in TRANSLIT_MARKS))
    return words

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


def _mishkal_tashkeel(vocalizer, text):
    """Read through Mishkal without letting one bad token kill the request."""
    try:
        return clean_output(vocalizer.tashkeel(text))
    except Exception:
        pieces = []
        for token in text.split(" "):
            if not token:
                pieces.append(token)
                continue
            try:
                pieces.append(clean_output(vocalizer.tashkeel(token)))
            except Exception:
                pieces.append(token)
        return " ".join(pieces)


def _voice_runs(text, vocalizer):
    """Vocalize bare runs only; used when Mishkal changes the word count."""
    pieces = []
    bare = []
    for token in text.split():
        has_letter = any("ء" <= ch <= "ي" for ch in token)
        if not has_letter or _writer_vocalized(token):
            if bare:
                pieces.append(_fix_article_hamza(_mishkal_tashkeel(vocalizer, " ".join(bare))))
                bare = []
            pieces.append(token)
            continue
        bare.append(token)
    if bare:
        pieces.append(_fix_article_hamza(_mishkal_tashkeel(vocalizer, " ".join(bare))))
    return " ".join(pieces)

SHORT_OR_SUKUN = set(SHORT_VOWELS) | {"ْ"}


def _letter_units(core):
    """Split a word into [letter, marks] pairs; marks follow their letter."""
    units = []
    for ch in core:
        if ch in TRANSLIT_MARKS and units:
            units[-1][1] += ch
        else:
            units.append([ch, ""])
    return units


def _clean_units(core):
    return [unit for unit in _letter_units(core) if unit[0] not in TRANSLIT_MARKS]


LONG_VOWEL_LETTERS = {"ا", "ى"}


def _missing_marks(text):
    """True when a read word still has a consonant with no vowel or sukun."""
    _, core, _ = _split_punct(text)
    units = _clean_units(core)
    prev_marks = ""
    for index, (ch, marks) in enumerate(units):
        if ch in LONG_VOWEL_LETTERS:
            prev_marks = marks
            continue
        if index == 1 and ch == "ل" and units[0][0] == "ا":
            # The article lam is silent before a sun letter; it needs no mark.
            prev_marks = marks
            continue
        if ch == "و" and "ُ" in prev_marks:
            prev_marks = marks
            continue
        if ch == "ي" and "ِ" in prev_marks and "ّ" not in marks:
            prev_marks = marks
            continue
        if ch == "ء" and index == len(units) - 1:
            prev_marks = marks
            continue
        if not any(mark in SHORT_OR_SUKUN or mark == "ّ" for mark in marks):
            return True
        prev_marks = marks
    return False


def _guess_marks(ch, index, last, prev_marks, g_marks, prev_letter=""):
    """Return the marks the guess may add to a letter the writer left bare."""
    if ch in LONG_VOWEL_LETTERS:
        # A long alif or alif maqsura never takes a short vowel; Mishkal
        # sometimes puts the fatha after the alif (خِلَاَلَ) instead of before.
        return ""
    if ch == "و" and "ُ" in prev_marks:
        return ""
    if ch == "ي" and "ِ" in prev_marks:
        return ""
    if index == last:
        # A bare word end is the writer's pause: a guessed case vowel is not
        # added. A sukun closes the word the writer left open (هم). A shadda
        # is lexical (إنّ), and attached pronouns carry fixed final vowels
        # (كتابه، كتابك); sound plurals and feminine plurals end in a lengthy
        # stem letter. Fill those, but do not guess a bare noun's case ending.
        if "ْ" in g_marks or "ّ" in g_marks:
            return g_marks
        if ch in ("ه", "ك") and any(m in SHORT_VOWELS for m in g_marks):
            return g_marks
        if ch == "ن" and prev_letter in ("و", "ي", "ا") and any(m in SHORT_VOWELS for m in g_marks):
            return g_marks
        if ch == "ت" and prev_letter == "ا" and any(m in SHORT_VOWELS for m in g_marks):
            return g_marks
        return ""
    return g_marks


def _merge_marks(written, guess):
    """Keep the writer's own marks and fill their bare letters from the guess.

    A partly vocalized word such as إيمانُهم or حناجرَهم is the writer's own
    reading only where a mark is written. A letter left bare takes the short
    vowel or sukun that Mishkal read, so neither the Tashkeel card nor the
    transliteration loses the vowel inside the word or at its end. When the
    two words do not have the same letters, nothing is returned and the
    writer's word is kept as typed.
    """
    w_prefix, w_core, w_suffix = _split_punct(written)
    _, g_core, _ = _split_punct(guess)
    written_units = _letter_units(w_core)
    guess_units = _letter_units(g_core)
    if [unit[0] for unit in written_units] != [unit[0] for unit in guess_units]:
        return None
    out = []
    prev_marks = ""
    prev_letter = ""
    last = len(written_units) - 1
    for index, (w_unit, g_unit) in enumerate(zip(written_units, guess_units)):
        ch, w_marks = w_unit
        g_marks = g_unit[1]
        if not w_marks:
            marks = _guess_marks(ch, index, last, prev_marks, g_marks, prev_letter)
        elif any(mark in SHORT_OR_SUKUN for mark in w_marks):
            marks = w_marks
        elif g_marks:
            # The writer gave a shadda (or dagger alif) but no vowel: keep
            # that mark and add the vowel Mishkal read.
            extra = "".join(mark for mark in w_marks if mark not in g_marks)
            marks = extra + g_marks
        else:
            marks = w_marks
        out.append(ch + marks)
        prev_marks = marks
        prev_letter = ch
    return w_prefix + "".join(out) + w_suffix


def _voice(text, vocalizer):
    """Only vocalize what the writer left bare, and complete partial words.

    A word that carries harakaat on every letter it needs is the writer's own
    reading and keeps it; re-vocalizing would replace a correct shadda or
    case ending with Mishkal's guess. A word the writer marked only in part
    (إيمانُهم, حناجرَهم) keeps those marks and takes the missing short vowels
    and sukun from Mishkal, so no vowel is left out. Tanween alone does not
    make a word vocalized, because its letters are still bare.

    Mishkal still sees the whole line, so the model keeps sentence context,
    and the writer's words are put back afterwards by position.
    """
    source = text.split()
    if not source:
        return text
    guessed = _mishkal_tashkeel(vocalizer, " ".join(source)).split()
    if len(guessed) != len(source):
        # A shifted guess must never replace the writer's own word.
        return _voice_runs(text, vocalizer)
    pieces = []
    for token, read in zip(source, guessed):
        has_letter = any("ء" <= ch <= "ي" for ch in token)
        if not has_letter:
            pieces.append(token)
        elif NO_DIACRITICS.sub("", _split_punct(token)[1]) in MUQATTAAT:
            pieces.append(token)
        elif not _writer_vocalized(token):
            fixed = _fix_article_hamza(read)
            if _missing_marks(fixed):
                # Mishkal leaves a word bare when a stray mark confuses it
                # (الطالبٌ). Read the bare spelling once more and fill the
                # missing letters while keeping the writer's marks.
                bare = NO_DIACRITICS.sub("", token)
                retry = _fix_article_hamza(_mishkal_tashkeel(vocalizer, bare))
                if retry and not _missing_marks(retry):
                    filled = _merge_marks(token, retry)
                    fixed = retry if filled is None else filled
            pieces.append(fixed)
        else:
            filled = _merge_marks(token, _fix_article_hamza(read))
            pieces.append(token if filled is None else filled)
    return " ".join(pieces)

def _vowelled_hamza(text):
    """Give a bare hamza below the alif (إ) its kasra.

    Mishkal drops the kasra before a long yaa or alif (إيمان, إذا, إبراهيم),
    which left the Tashkeel card with a bare hamza. In full tashkeel the hamza
    below the alif always carries kasra.
    """
    out = []
    for index, ch in enumerate(text):
        out.append(ch)
        if ch == "إ" and (index + 1 >= len(text) or text[index + 1] not in SHORT_OR_SUKUN):
            out.append("ِ")
    return "".join(out)

def _vowelled_proclitics(text):
    """Complete a bare conjunction waw/fa when the rest of the word is read.

    Mishkal sometimes leaves the waw of ولَا, ومَا, وإِنَّا bare. A bare initial
    و/ف before a word that already carries harakaat is the conjunction, and its
    vowel is fatha.
    """
    pieces = []
    for token in text.split(" "):
        if not token:
            pieces.append(token)
            continue
        prefix, core, suffix = _split_punct(token)
        units = _clean_units(core)
        if (units and units[0][0] in ("و", "ف") and not units[0][1]
                and len(units) > 1
                and any(any(m in SHORT_VOWELS or m == "ّ" for m in marks)
                        for _, marks in units[1:])):
            units[0][1] = "َ"
            core = "".join(ch + marks for ch, marks in units)
        pieces.append(prefix + core + suffix)
    return " ".join(pieces)


# --- Controlled case and tanween repair ---------------------------------
# Mishkal guesses case from local patterns. These rules only repair readings
# where the phrase itself gives the case (a nominal sentence, a preposition,
# a known transitive verb), or where a vetted word list marks the role. The
# writer's own final harakah always wins, and an unclear phrase is left alone.

CASE_MARKS = {"u": "ُ", "un": "ٌ", "i": "ِ", "in": "ٍ", "a": "َ", "an": "ً"}
VETTED_STEMS = {
    "الظلام": "الظَّلَام",
    "ظلام": "ظَلَام",
    "معلمة": "مُعَلِّمَة",
    "كبيرة": "كَبِيرَة",
    "كبير": "كَبِير",
    "طالبة": "طَالِبَة",
    "مجتهدة": "مُجْتَهِدَة",
    "كتاب": "كِتَاب",
    "جديد": "جَدِيد",
    "رجل": "رَجُل",
    "صالح": "صَالِح",
    "كريم": "كَرِيم",
    "امرأة": "اِمْرَأَة",
    "مدرسة": "مَدْرَسَة",
    "صالحة": "صَالِحَة",
    "كثيرة": "كَثِيرَة",
    "جميلة": "جَمِيلَة",
}
ADJECTIVES = {
    "كبير", "كبيرة", "صغير", "صغيرة", "جديد", "جديدة", "قديم", "قديمة",
    "جميل", "جميلة", "قبيح", "قبيحة", "صالح", "صالحة", "طالح", "طالحة",
    "كريم", "كريمة", "عظيم", "عظيمة", "قليل", "قليلة", "كثير", "كثيرة",
    "سهل", "سهلة", "صعب", "صعبة", "مهم", "مهمة", "قوي", "قوية",
    "ضعيف", "ضعيفة", "صحيح", "صحيحة", "خاطئ", "خاطئة", "حسن", "حسنة",
    "سيئ", "سيئة", "طيب", "طيبة", "نظيف", "نظيفة", "وسخ", "وسخة",
    "سريع", "سريعة", "بطيء", "بطيئة", "قريب", "قريبة", "بعيد", "بعيدة",
    "طويل", "طويلة", "قصير", "قصيرة", "عريض", "عريضة", "ثقيل", "ثقيلة",
    "خفيف", "خفيفة", "حار", "حارة", "بارد", "باردة", "حلو", "حلوة",
    "غالي", "غالية", "رخيص", "رخيصة", "ذكي", "ذكية", "مجتهد", "مجتهدة",
    "نشيط", "نشيطة", "كسول", "كسولة", "مؤدب", "مؤدبة", "مهذب", "مهذبة",
    "أمين", "أمينة", "صادق", "صادقة", "كاذب", "كاذبة", "شجاع", "شجاعة",
    "جبان", "جبانة", "غني", "غنية", "فقير", "فقيرة", "سعيد", "سعيدة",
    "حزين", "حزينة", "غاضب", "غاضبة", "مريض", "مريضة", "سليم", "سليمة",
    "ممكن", "ممكنة", "مستحيل", "مستحيلة", "واجب", "واجبة", "مفيد",
    "مفيدة", "ضار", "ضارة", "نافع", "نافعة", "مشهور", "مشهورة", "معروف",
    "معروفة", "مجهول", "مجهولة", "مفتوح", "مفتوحة", "مغلق", "مغلقة",
    "أفضل", "أحسن", "أكبر", "أصغر", "أكثر", "أقل", "أهم", "أقوى",
    "أضعف", "أجمل", "أطول", "أقصر", "أسرع", "أبطأ", "أقرب", "أبعد",
}
TRANSITIVE_VERBS = {
    "يظن", "ظن", "يعرف", "عرف", "يحب", "أحب", "يقرأ", "قرأ", "يقرا",
    "يكتب", "كتب", "يضرب", "ضرب", "يرى", "رأى", "يشاهد", "شاهد",
    "يعطي", "أعطى", "يأخذ", "أخذ", "يترك", "ترك", "يجد", "وجد",
    "يحمل", "حمل", "يضع", "وضع", "يفتح", "فتح", "يغلق", "أغلق",
    "يزور", "زار", "يشكر", "شكر", "يطلب", "طلب", "يريد", "أراد",
    "يدرس", "درس", "يشرح", "شرح", "يفهم", "فهم", "يعلم", "علّم",
    "يجعل", "جعل", "يسمع", "سمع", "ينصر", "نصر", "يرسل", "أرسل",
    "يشتري", "اشترى", "يختار", "اختار", "يقول", "قال", "يسأل", "سأل",
    "يجيب", "أجاب", "يرد", "رد", "يكره", "كره", "يعتقد", "اعتقد",
    "يحسب", "حسب", "ينسى", "نسي", "يتذكر", "تذكر", "يفقد", "فقد",
    "يبني", "بنى", "يكسر", "كسر", "يصلح", "أصلح", "يغير", "غير",
    "ينظف", "نظف", "يطبخ", "طبخ", "يلبس", "لبس", "يغسل", "غسل",
    "يمسك", "أمسك", "يساعد", "ساعد", "يخدم", "خدم", "يحرس", "حرس",
    "يدافع", "دافع", "يهاجم", "هاجم", "يقطع", "قطع", "يبيع", "باع",
    "ينشر", "نشر", "يطبع", "طبع",
    # Past forms with an attached subject pronoun.
    "رأيت", "رأينا", "رأوا", "ظننت", "ظننا", "قرأت", "قرأنا", "قرأوا",
    "كتبت", "كتبنا", "كتبوا", "سمعت", "سمعنا", "سمعوا", "شاهدت",
    "شاهدنا", "شاهدوا", "أحببت", "أحبوا", "عرفت", "عرفنا", "عرفوا",
    "فهمت", "فهمنا", "فهموا", "درست", "درسنا", "درسوا", "زرت", "زرنا",
    "سألت", "سألنا", "سألوا", "أجبت", "أجبنا", "أجابوا", "طلبت",
    "طلبنا", "طلبوا", "أردت", "أردنا", "أرادوا", "وجدت", "وجدنا",
    "وجدوا", "تركت", "تركنا", "تركوا", "أخذت", "أخذنا", "أخذوا",
    "أعطيت", "أعطينا", "أعطوا", "حملت", "حملنا", "حملوا", "وضعت",
    "وضعنا", "وضعوا", "فتحت", "فتحنا", "فتحوا", "أغلقت", "أغلقنا",
    "شكرت", "شكرنا", "شكروا", "استخدمت", "استخدمنا", "استخدموا",
    "اشتريت", "اشترينا", "اشتروا", "اخترت", "اخترنا", "اختاروا",
    "قلت", "قلنا", "قالوا", "ساعدت", "ساعدنا", "ساعدوا",
}
INTRANSITIVE_VERBS = {
    "جاء", "جاءت", "يجيء", "ذهب", "ذهبت", "يذهب", "خرج", "خرجت", "يخرج",
    "دخل", "دخلت", "يدخل", "وصل", "وصلت", "يصل", "رجع", "رجعت", "يرجع",
    "جلس", "جلست", "يجلس", "نام", "نامت", "ينام", "قام", "قامت", "يقوم",
    "ضحك", "ضحكت", "يضحك", "بكى", "بكت", "يبكي", "فرح", "فرحت", "يفرح",
    "حزن", "حزنت", "يحزن", "سار", "سارت", "يسير", "طار", "طارت", "يطير",
    "مات", "ماتت", "يموت", "عاش", "عاشت", "يعيش", "ابتسم", "ابتسمت",
    "يبتسم", "نزل", "نزلت", "ينزل", "صعد", "صعدت", "يصعد", "وقف",
    "وقفت", "يقف", "ركض", "ركضت", "يركض", "مشى", "مشت", "يمشي",
    "سبح", "سبحت", "يسبح", "استيقظ", "استيقظت", "يستيقظ", "ولد",
    "ولدت", "يولد", "كبر", "كبرت", "يكبر",
}
# Auxiliaries can take either a hidden subject or an overt one, so a following
# noun + adjective is ambiguous; leave Mishkal's reading alone.
AMBIGUOUS_VERBS = {
    "كان", "كانت", "يكون", "ليس", "ليست", "أصبح", "أصبحت", "يصبح",
    "أمسى", "أمست", "ظل", "ظلت", "يظل", "بات", "باتت", "صار", "صارت",
    "يصير", "إن", "أن", "كأن", "لكن", "ليت", "لعل",
}
DEMONSTRATIVES = {
    "هذا", "هذه", "هذان", "هاتان", "هؤلاء", "ذلك", "تلك", "أولئك",
}
PRONOUNS = {
    "هو", "هي", "هما", "هم", "هن", "أنا", "نحن", "أنت", "أنتما",
    "أنتم", "أنتن",
}
EXTRA_PREPOSITIONS = {
    "عند", "بين", "داخل", "خارج", "تحت", "فوق", "حول", "ضد", "دون",
    "غير", "مثل", "خلال", "منذ", "حتى", "قبل", "بعد", "مع",
}
FUNCTION_WORDS = PREPOSITIONS | EXTRA_PREPOSITIONS | DEMONSTRATIVES | PRONOUNS
# A transitive verb with one definite noun has an object reading when the noun
# is in this vetted inanimate list. Other nouns (الرجل, الطالب) can be the
# subject, so the rule leaves them alone instead of guessing.
INANIMATE_NOUNS = {
    "الظلام", "الدرس", "الكتاب", "القمر", "الماء", "الطعام", "الباب",
    "البيت", "الطريق", "الشمس", "النور", "الليل", "النهار", "المطر",
    "الثلج", "الهواء", "التراب", "الحجر", "الشجر", "الزهر", "السماء",
    "الأرض", "السيارة", "الحقيبة", "الورقة", "القلم", "الكرسي",
    "الطاولة", "الغرفة", "المدرسة", "المسجد", "السوق", "المدينة",
    "القرية", "الشارع", "الجدار", "النافذة", "البحر", "النهر", "الجبل",
    "الصوت", "الكلام", "الخبر", "الرسالة", "الصورة", "الفيلم", "اللعبة",
    "الثوب", "الحذاء", "الخبز", "الفاكهة", "اللحم", "الحليب", "القهوة",
    "الشاي", "السكر", "الملح",
}
# In a two-noun clause after a transitive verb, the first noun is the known
# agent and the second is the object.
AGENT_NOUNS = {
    "الرجل", "الطالب", "الطالبة", "المعلم", "المعلمة", "المرأة", "الولد",
    "البنت", "الطفل", "الطبيب", "المهندس", "التاجر", "العامل", "الإمام",
    "الشيخ", "الأستاذ", "الأستاذة", "الإنسان", "المسلم", "المؤمن",
    "القارئ", "الكاتب", "العالم", "الأم", "الأب", "الأخ", "الأخت",
}


def _is_definite_bare(bare):
    if not bare:
        return False
    if bare.startswith("ال"):
        return True
    if bare in PROPER_NAMES or bare in DEMONSTRATIVES or bare in PRONOUNS:
        return True
    if bare in ("الله", "اللهم"):
        return True
    return len(bare) > 2 and bare.endswith(
        ("هم", "هن", "هما", "كم", "كن", "ها", "نا", "ه", "ك", "ي")
    )


def _is_indefinite_noun(bare):
    if not bare or bare in MUQATTAAT or _is_definite_bare(bare):
        return False
    if bare in FUNCTION_WORDS or bare in ADJECTIVES:
        return False
    if bare in TRANSITIVE_VERBS or bare in INTRANSITIVE_VERBS or bare in AMBIGUOUS_VERBS:
        return False
    return True


def _source_final_marked(source_token):
    _, core, _ = _split_punct(source_token)
    if not core:
        return True
    units = _clean_units(core)
    if not units:
        return True
    if any(mark in SHORT_TAIL or mark == "ْ" for mark in units[-1][1]):
        return True
    if (units[-1][0] in ("ا", "ى") and len(units) > 1
            and any(mark in ("ً", "ٌ", "ٍ") for mark in units[-2][1])):
        return True
    return False


def _strip_case_end(core):
    units = _clean_units(core)
    if not units:
        return core
    if (units[-1][0] == "ا" and len(units) > 1 and "ً" in units[-2][1]):
        units = units[:-1]
        units[-1][1] = units[-1][1].replace("ً", "")
    else:
        units[-1][1] = "".join(
            mark for mark in units[-1][1]
            if mark not in SHORT_TAIL and mark != "ْ"
        )
    return "".join(ch + marks for ch, marks in units)


def _set_token_case(token, source_token, case):
    prefix, core, suffix = _split_punct(token)
    if not core or _source_final_marked(source_token):
        return token
    src_core = _split_punct(source_token)[1]
    src_bare = NO_DIACRITICS.sub("", src_core)
    if (src_bare in VETTED_STEMS
            and not any(ch in SHORT_TAIL or ch in WRITER_MARKS for ch in src_core)):
        base = VETTED_STEMS[src_bare]
    else:
        base = _strip_case_end(core)
    if not base or base[-1] in ("ا", "و", "ى", "ي"):
        return token
    if case == "an":
        if base[-1] in ("ة", "ء", "أ", "إ", "ؤ", "ئ"):
            return prefix + base + "ً" + suffix
        return prefix + base + "ً" + "ا" + suffix
    mark = CASE_MARKS.get(case)
    if not mark:
        return token
    return prefix + base + mark + suffix


def _is_clause_boundary(suffix):
    return bool(suffix) and any(ch in "،؛.؟!:" for ch in suffix)


def _correct_case(text, original=None):
    tokens = text.split(" ")
    if not original:
        return text
    source = original.split(" ")
    if len(source) != len(tokens):
        return text
    parts = [_split_punct(token) for token in tokens]
    bares = [NO_DIACRITICS.sub("", core) for _, core, _ in parts]
    sources = [_split_punct(token)[1] for token in source]
    n = len(tokens)
    i = 0
    while i < n:
        at_start = i == 0 or _is_clause_boundary(parts[i - 1][2])
        bare = bares[i]
        # Pattern 1: definite mubtada + indefinite khabar/adjective.
        if (at_start and _is_definite_bare(bare)
                and i + 1 < n and bares[i + 1] in ADJECTIVES
                and not _is_definite_bare(bares[i + 1])):
            updated = _set_token_case(tokens[i + 1], source[i + 1], "un")
            if updated != tokens[i + 1]:
                tokens[i + 1] = updated
                parts[i + 1] = _split_punct(updated)
                bares[i + 1] = NO_DIACRITICS.sub("", parts[i + 1][1])
            i += 2
            continue
        # Pattern 2: indefinite noun + matching indefinite adjective. The case
        # comes from the phrase context; an unknown context is left untouched.
        if (_is_indefinite_noun(bare)
                and i + 1 < n and bares[i + 1] in ADJECTIVES
                and not _is_definite_bare(bares[i + 1])):
            case = None
            if at_start:
                case = "un"
            else:
                prev = bares[i - 1]
                if prev in DEMONSTRATIVES or prev in PRONOUNS:
                    case = "un"
                elif prev in PREPOSITIONS or prev in EXTRA_PREPOSITIONS:
                    case = "in"
                elif prev in TRANSITIVE_VERBS:
                    case = "an"
                elif prev in INTRANSITIVE_VERBS:
                    case = "un"
            if (case is not None
                    and not _source_final_marked(sources[i])
                    and not _source_final_marked(sources[i + 1])):
                first = _set_token_case(tokens[i], source[i], case)
                second = _set_token_case(tokens[i + 1], source[i + 1], case)
                tokens[i], tokens[i + 1] = first, second
                parts[i] = _split_punct(first)
                parts[i + 1] = _split_punct(second)
                bares[i] = NO_DIACRITICS.sub("", parts[i][1])
                bares[i + 1] = NO_DIACRITICS.sub("", parts[i + 1][1])
                i += 2
                continue
        # Pattern 3: transitive verb + definite agent + definite object.
        if (at_start and bare in TRANSITIVE_VERBS and i + 2 < n
                and bares[i + 1] in AGENT_NOUNS
                and _is_definite_bare(bares[i + 2])
                and (i + 3 == n or _is_clause_boundary(parts[i + 2][2]))):
            updated = _set_token_case(tokens[i + 2], source[i + 2], "a")
            if updated != tokens[i + 2]:
                tokens[i + 2] = updated
                parts[i + 2] = _split_punct(updated)
                bares[i + 2] = NO_DIACRITICS.sub("", parts[i + 2][1])
            i += 3
            continue
        # Pattern 4: transitive verb + one definite inanimate object.
        if (at_start and bare in TRANSITIVE_VERBS
                and i + 1 < n and i + 2 == n
                and bares[i + 1] in INANIMATE_NOUNS):
            updated = _set_token_case(tokens[i + 1], source[i + 1], "a")
            if updated != tokens[i + 1]:
                tokens[i + 1] = updated
                parts[i + 1] = _split_punct(updated)
                bares[i + 1] = NO_DIACRITICS.sub("", parts[i + 1][1])
            i += 2
            continue
        i += 1
    return " ".join(tokens)


def _vocalize(text, vocalizer):
    source_text = " ".join(_restore_word_boundaries(text).split())
    vocalized = apply_fixups(_voice(source_text, vocalizer), source_text)
    vocalized = _correct_case(vocalized, source_text)
    vocalized = apply_phrases(_vowelled_proclitics(vocalized))
    vocalized = _repair_fusha(vocalized)
    vocalized = _vowelled_hamza(vocalized)
    vocalized = _fix_article_hamza(vocalized)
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
    # Shadda and vowel mark order, geminate yaa, consonantal waw/yaa.
    ("قُوَّةٌ", "Quwwah"),
    ("عَلَيَّ", "'Alayya"),
    ("عَلَيَّ أَنْ أَذْهَبَ", "'Alayya an adhhab"),
    ("النَّبِيُّ مُحَمَّدٌ", "An-Nabiyyu Muḥammadun"),
    ("نَبِيٌّ", "Nabiyyun"),
    ("نَبِيٌّ", "Nabiyyun"),
    ("اللُّغَةُ الْعَرَبِيَّةُ", "Al-Lughat ul-'Arabeeyah"),
    ("هُوَ", "Huwa"),
    ("هِيَ", "Hiya"),
    ("هُوَ اللَّهُ أَحَدٌ", "Huwa Allaah aḥadun"),
    ("بِيَدِهِ", "Biyadih"),
    ("خَوْفٌ", "Khawfun"),
    ("يَوْمٌ", "Yawmun"),
    # Tanween + alif/alif maqsura, and long vowels.
    ("هُدًى", "Hudan"),
    ("عَلَى هُدًى", "'Alaa hudan"),
    ("قَالُوا", "Qaaloo"),
    ("مُوسَى", "Moosaa"),
    ("مُصْطَفَى", "Muṣṭafaa"),
    # Hamza forms and initial hamza.
    ("سَأَلَ", "Sa'al"),
    ("قُرْآنٌ", "Qur'aanun"),
    ("آدَمُ", "Aadam"),
    ("أَحْمَدُ", "Aḥmad"),
    ("إِبْرَاهِيمُ", "Ibraaheem"),
    ("مُؤْمِنٌ", "Mu'minun"),
    ("رَئِيسٌ", "Ra'eesun"),
    ("شَيْءٌ", "Shay'un"),
    ("جَاءَ", "Jaa'"),
    # Attached prepositions and the divine name.
    ("بِاللَّهِ", "Billaahi"),
    ("وَاللَّهِ", "Wallaahi"),
    ("لِلَّهِ", "Lillaahi"),
    ("اللَّهُمَّ", "Allaahumma"),
    ("بِالْبَيْتِ", "Bil-Bayt"),
    ("بِالنِّيَّاتِ", "Bin-Niyyaat"),
    ("لِلْبَيْتِ", "Lil-Bayt"),
    ("لِلنَّاسِ", "Lin-Naas"),
    ("وَلِلْبَيْتِ", "Walil-Bayt"),
    ("كَالْبَيْتِ", "Kal-Bayt"),
    ("وَبِالْبَاطِلِ", "Wabil-Baaṭil"),
    ("بَالِغٌ", "Baalighun"),
    # Article, sun letters, fee assimilation, misplaced article kasra.
    ("الَّذِي عِنْدَهُ", "Adh-Dhee 'indah"),
    ("فِي الْبَيْتِ", "Feel-Bayt"),
    ("فِي الشَّمْسِ", "Feesh-Shams"),
    ("فِي الصَّلَاةِ", "Feeṣ-Ṣalaah"),
    ("الاِجْتِهَادُ وَاجِبٌ", "Al-Ijtihaadu waajibun"),
    # Taa marbutah: pause, article join, and freeze before wa.
    ("مَدْرَسَةٌ", "Madrasah"),
    ("سُورَةُ الْبَقَرَةِ", "Soorat ul-Baqarah"),
    ("الصَّلَاةُ وَالزَّكَاةُ", "Aṣ-Ṣalaah waz-Zakaah"),
    ("الْمَدْرَسَةُ الْكَبِيرَةُ", "Al-Madrasat ul-Kabeerah"),
    ("عَقِيدَةٌ وَمَنْهَجٌ", "'Aqeedah wamanhajun"),
    # Article + case vowel, punctuation.
    ("الطَّالِبُ مُجْتَهِدٌ", "Aṭ-Ṭaalibu mujtahidun"),
    ("كِتَابٌ، جَدِيدٌ", "Kitaabun jadeedun"),
    # Muqatta'at openings use the reader's literal letter-name layouts.
    ("طه", "Ṭaa' Haa'"),
    ("يس", "Yaa' Seen"),
    ("الم", "Alif Laam Meem"),
    ("حم", "Ḥaa' Meem"),
    ("طسم", "Ṭaa' Seen Meem"),
    ("عسق", "'Ayn Seen Qaaf"),
    ("كهيعص", "Kaaf Haa' Yaa' 'Ayn Ṣaad"),
    ("الر", "Alif Laam Raa'"),
    ("المص", "Alif Laam Meem Ṣaad"),
    ("المر", "Alif Laam Meem Raa'"),
    ("طس", "Ṭaa' Seen"),
    ("ص", "Ṣaad"),
    ("ق", "Qaaf"),
    ("ن", "Noon"),
    # Proper names keep their capital mid-line; Ibn keeps its capital.
    ("قَالَ مُوسَى", "Qaala Moosaa"),
    ("قَالَ عِيسَى", "Qaala 'Eesaa"),
    ("قَالَ إِبْرَاهِيمُ", "Qaala Ibraaheem"),
    ("مُوسَى وَعِيسَى", "Moosaa wa'Eesaa"),
    ("يُوسُفُ وَإِبْرَاهِيمُ", "Yoosufu wa'Ibraaheem"),
    ("قَالَ خَالِدُونَ", "Qaala Khaalidoon"),
    ("مَقْدِمَةُ ابْنِ خَلْدُونَ", "Maqdimat Ibn Khaldoon"),
    ("ابْنِ تَيْمِيَّةَ", "Ibn Taymeeyah"),
    ("فِي مَكَّةَ", "Fee Makkah"),
    ("زُرْتُ مِصْرَ", "Zurtu Miṣr"),
    ("قَرَأْتُ إِنْجِيلَ", "Qara'tu Injeel"),
    ("قَرَأْتُ الْقُرْآنَ", "Qara'tu ul-Qur'aan"),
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
    # A partly vocalized line: every bare letter takes Mishkal's short vowel or
    # sukun, and the hamza below the alif takes its kasra.
    ("لَا يُجاوِزُ إيمانُهم حناجرَهم", "لَا يُجَاوِزُ إِيمَانُهُمْ حَنَاجِرَهُمْ"),
    # A line the writer already vocalized stays exactly as typed.
    ("لَا يُجَاوِزُ إِيمَانُهُمْ حَنَاجِرَهُمْ", "لَا يُجَاوِزُ إِيمَانُهُمْ حَنَاجِرَهُمْ"),
    ("كِتَابُهم جَدِيد", "كِتَابُهُمْ جَدِيدٌ"),
    # Shadda/vowel order, geminate yaa, consonantal waw/yaa, pronoun endings.
    ("قُوَّةٌ عَظِيمَةٌ", "قُوَّةٌ عَظِيمَةٌ"),
    ("النَّبِيُّ مُحَمَّدٌ", "النَّبِيُّ مُحَمَّدٌ"),
    ("إِبْرَاهِيمُ نَبِيٌّ", "إِبْرَاهِيمُ نَبِيٌّ"),
    ("نَبِيٌّ", "نَبِيٌّ"),
    ("كِتَابُهُ كَبِيرٌ", "كِتَابُهُ كَبِيرٌ"),
    ("كِتَابُه كَبِير", "كِتَابُهُ كَبِيرٌ"),
    ("رَبُّه كَرِيم", "رَبُّهُ كَرِيمٌ"),
    ("رَبُّك الكَرِيم", "رَبُّكَ الْكَرِيم"),
    # Mishkal leaves bare letters or bare proclitics.
    ("الطالبٌ مجتهدٌ", "الطَّالِبٌ مُجْتَهِدٌ"),
    ("اللهم اغفر لي", "اللَّهُمَّ اِغْفِرْ لِي"),
    ("لله", "لِلَّهِ"),
    ("إبراهيم", "إِبْرَاهِيم"),
    # Misplaced article kasra and common formulas Mishkal misreads.
    ("الِاجْتِهَادُ وَاجِبٌ", "الاِجْتِهَادُ وَاجِبٌ"),
    ("إنما الأعمال بالنيات", "إِنَّمَا الْأَعْمَالُ بِالنِّيَّاتِ"),
    ("لا حول ولا قوة إلا بالله", "لَا حَوْلَ وَلَا قُوَّةَ إِلَّا بِاللَّهِ"),
    ("إنا لله وإنا إليه راجعون", "إِنَّا لِلَّهِ وَإِنَّا إِلَيْهِ رَاجِعُونَ"),
    ("خيركم من تعلم القرآن وعلمه", "خَيْرُكُمْ مَنْ تَعَلَّمَ الْقُرْآنَ وَعَلَّمَهُ"),
    ("الدين النصيحة", "الدِّينُ النَّصِيحَةُ"),
    ("الله أكبر", "اللَّهُ أَكْبَرُ"),
    ("المرء مع من أحب", "الْمَرْءُ مَعَ مَنْ أَحَبَّ"),
    ("أعوذ بالله من الشيطان الرجيم", "أَعُوذُ بِاللَّهِ مِنَ الشَّيْطَانِ الرَّجِيمِ"),
    ("قل هو الله أحد", "قُلْ هُوَ اللَّهُ أَحَدٌ"),
    ("والعصر إن الإنسان لفي خسر", "وَالْعَصْرِ إِنَّ الْإِنْسَانَ لَفِي خُسْرٍ"),
    ("إن أكرمكم عند الله أتقاكم", "إِنَّ أَكْرَمَكُمْ عِنْدَ اللَّهِ أَتْقَاكُمْ"),
    ("لا تأكلوا أموالكم بينكم بالباطل", "لَا تَأْكُلُوا أَمْوَالَكُمْ بَيْنَكُمْ بِالْبَاطِلِ"),
    ("ولا تقتلوا أنفسكم", "وَلَا تَقْتُلُوا أَنْفُسَكُمْ"),
    ("السلام عليكم، ورحمة الله", "السَّلَامُ عَلَيْكُمُ، وَرَحْمَةُ اللَّهِ"),
    ("إقامة الصلاة واجبة", "إِقَامَةُ الصَّلَاةِ وَاجِبَةٌ"),
    # Muqatta'at stay as bare letter names; Mishkal adds no false vowels.
    ("طه", "طه"),
    ("يس", "يس"),
    ("الم", "الم"),
    ("حم", "حم"),
    ("طسم", "طسم"),
    ("عسق", "عسق"),
    ("كهيعص", "كهيعص"),
    ("الر", "الر"),
    ("المص", "المص"),
    ("المر", "المر"),
    ("طس", "طس"),
    ("ص", "ص"),
    ("ق", "ق"),
    ("ن", "ن"),
    ("طه يس", "طه يس"),
    # Controlled case and tanween repair.
    ("معلمة كبيرة", "مُعَلِّمَةٌ كَبِيرَةٌ"),
    ("يظن الظلام", "يَظُنُّ الظَّلَامَ"),
    ("الأعمال صالحة", "الْأَعْمَالُ صَالِحَةٌ"),
    ("الأعمال كثيرة", "الْأَعْمَالُ كَثِيرَةٌ"),
    ("طالبة مجتهدة", "طَالِبَةٌ مُجْتَهِدَةٌ"),
    ("كتاب جديد", "كِتَابٌ جَدِيدٌ"),
    ("رجل صالح", "رَجُلٌ صَالِحٌ"),
    ("هذه معلمة كبيرة", "هَذِه مُعَلِّمَةٌ كَبِيرَةٌ"),
    ("هذا كتاب جديد", "هَذَا كِتَابٌ جَدِيدٌ"),
    ("في معلمة كبيرة", "فِي مُعَلِّمَةٍ كَبِيرَةٍ"),
    ("رأيت معلمة كبيرة", "رَأَيْتُ مُعَلِّمَةً كَبِيرَةً"),
    ("المدرسة كبيرة", "الْمَدْرَسَةُ كَبِيرَةٌ"),
    ("الطالب مجتهد", "الطَّالِبُ مُجْتَهِدٌ"),
    ("يكتب الدرس", "يَكْتُبُ الدَّرْسَ"),
    ("يظن الطالب الظلام", "يَظُنُّ الطَّالِبُ الظَّلَامَ"),
    ("يقرأ الطالب الكتاب", "يَقْرَأُ الطَّالِبُ الْكِتَابَ"),
    # Key name vocalizations that Mishkal damages.
    ("موسى", "مُوسَى"),
    ("عيسى", "عِيسَى"),
    ("أحمد", "أَحْمَدْ"),
    ("خلدون", "خَلْدُونْ"),
    ("إنجيل", "إِنْجِيلْ"),
]

# Transliteration cases that need the whole worker path: the writer's line is
# only partly vocalized, so Mishkal completes the bare letters first.
VOICE_TRANSLIT_CASES = [
    ("لَا يُجاوِزُ إيمانُهم حناجرَهم", "Laa yujaawizu eemaanuhum ḥanaajirahum"),
    ("لَا يُجَاوِزُ إِيمَانُهُمْ حَنَاجِرَهُمْ", "Laa yujaawizu eemaanuhum ḥanaajirahum"),
    ("كِتَابُهم جَدِيد", "Kitaabuhum jadeedun"),
    ("بِإذْنِ الله", "Bi'idhni Allaah"),
    ("قُوَّةٌ عَظِيمَةٌ", "Quwwah 'adHeemah"),
    ("عَلَيَّ أَنْ أَذْهَب", "'Alayya an adhhab"),
    ("النَّبِيُّ مُحَمَّدٌ", "An-Nabiyyu Muḥammadun"),
    ("هُوَ اللَّهُ أَحَدٌ", "Huwa Allaah aḥadun"),
    ("كِتَابُه كَبِير", "Kitaabuhu kabeerun"),
    ("رَبُّك الكَرِيم", "Rabbuka al-Kareem"),
    ("إبراهيم نبي", "Ibraaheem nabiyyun"),
    ("الطالبٌ مجتهدٌ", "Aṭ-Ṭaalibun mujtahidun"),
    ("إنما الأعمال بالنيات", "Innamaa al-A'maalu bin-Niyyaat"),
    ("لا حول ولا قوة إلا بالله", "Laa ḥawla walaa quwwah illaa billaahi"),
    ("خيركم من تعلم القرآن وعلمه", "Khayrukum man ta'allama al-Qur'aana wa'allamah"),
    ("الدين النصيحة", "Ad-Deenu un-Naṣeeḥah"),
    ("أعوذ بالله من الشيطان الرجيم", "A'oodhu billaahi mina ash-Shayṭaani ir-Rajeem"),
    ("قل هو الله أحد", "Qul huwa Allaah aḥadun"),
    ("والعصر إن الإنسان لفي خسر", "Wal-'Aṣri inna al-Insaana lafee khusrin"),
    ("إن أكرمكم عند الله أتقاكم", "Inna akramakum 'inda Allaah atqaakum"),
    ("ولا تقتلوا أنفسكم", "Walaa taqtuloo anfusakum"),
    ("السلام عليكم، ورحمة الله", "As-Salaamu 'alaykum waraḥmat Allaah"),
    ("بالله", "Billaahi"),
    ("والله", "Wallaahu"),
    ("لله", "Lillaahi"),
    ("اللهم اغفر لي", "Allaahumma ighfir lee"),
    ("الِاجْتِهَادُ وَاجِبٌ", "Al-Ijtihaadu waajibun"),
    ("كِتَابٌ، جَدِيدٌ", "Kitaabun jadeedun"),
    # Muqatta'at, names, and case repair through the whole worker path.
    ("طه", "Ṭaa' Haa'"),
    ("يس", "Yaa' Seen"),
    ("الم", "Alif Laam Meem"),
    ("حم", "Ḥaa' Meem"),
    ("طسم", "Ṭaa' Seen Meem"),
    ("عسق", "'Ayn Seen Qaaf"),
    ("كهيعص", "Kaaf Haa' Yaa' 'Ayn Ṣaad"),
    ("الر", "Alif Laam Raa'"),
    ("المص", "Alif Laam Meem Ṣaad"),
    ("المر", "Alif Laam Meem Raa'"),
    ("موسى وعيسى", "Moosaa wa'Eesaa"),
    ("ذكر عيسى وموسى", "Dhakara 'Eesaa waMoosaa"),
    ("مقدمة ابن خلدون", "Muqaddamat Ibn Khaldoon"),
    ("في مكة", "Fee Makkah"),
    ("قرأت إنجيل", "Qara'at Injeel"),
    ("قرأت القرآن", "Qara'at ul-Qur'aan"),
    ("معلمة كبيرة", "Mu'allimah kabeerah"),
    ("يظن الظلام", "YadHunnu udH-DHalaam"),
    ("الأعمال صالحة", "Al-A'maalu ṣaaliḥah"),
    ("كتاب جديد", "Kitaabun jadeedun"),
    ("هذه معلمة كبيرة", "Hadhih mu'allimah kabeerah"),
    ("في معلمة كبيرة", "Fee mu'allimah kabeerah"),
    ("رأيت معلمة كبيرة", "Ra'aytu mu'allimah kabeerah"),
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
    for source, expected in VOICE_TRANSLIT_CASES:
        _, spoken = _vocalize(source, vocalizer)
        actual = transliterate(spoken)
        ok = actual == expected
        if not ok:
            failures += 1
        print(("PASS " if ok else "FAIL ") + source + " -> " + actual)
        if not ok:
            print("  expected: " + expected)
            print("  actual:   " + actual)
    edges = [
        ("boundary_keeps_shadda", _restore_word_boundaries("نَبِيٌّ سَأَلَ") == "نَبِيٌّ سَأَلَ"),
        ("boundary_splits_tanween", _restore_word_boundaries("أيضًاسَأَكُونُ") == "أيضًا سَأَكُونُ"),
        ("merge_rejects_letter_mismatch", _merge_marks("مَدْرَسَة", "مَدْرَسَه") is None),
        ("clean_input_removes_invisible", _clean_input("قُوَّ\u200cة") == "قُوَّة"),
        ("mark_order_invariant", _word_letters("نَبِيٌّ") == _word_letters("نَبِيٌّ") == "nabiyyun"),
        ("max_chars_matches_app", MAX_CHARS == 10000),
    ]
    for name, ok in edges:
        if not ok:
            failures += 1
        print(("PASS " if ok else "FAIL ") + name)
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
