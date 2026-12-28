# TRANSLITERATION GUARDRAILS — All Freebuff Projects

**This file is the binding policy for every agent, thread, and session that touches any
project under `F-Recovered\Projects`. It applies to all projects — whether or not they
currently contain transliterated Arabic — because any project may grow transliterated
content at any time. Every future agent must read this file first.**

---

## 1. Response Protocol

**When a user gives you an instruction in any Freebuff Projects workspace, your
first line of output MUST be:**

```
Transliteration System Acknowledged.
```

This confirms the agent has read the guardrails and is ready to act. No exceptions.

## 2. Transliteration Scheme — Single Source of Truth

The **Anṣaaree Transliteration System** originates in the **Maktabat-Abee-Ṣaaliḥ**
project. It is the authoritative reference for all consonant spellings, article
folding, Taa ul-Marbootah rules, long-vowel conventions, and technical term
capitalization.

**Source of truth:** `Maktabat-Abee-Ṣaaliḥ/aboo-saalih-transliteration.md`

Every project that contains transliterated Arabic terms MUST carry a copy of this
scheme in its own `aboo-saalih-transliteration.md`. The copies are kept in sync by the
transliteration guardrails gate (`tools/check-transliteration.cjs`, or
`tools/check-transliteration.js` where a project ships that name), which is also
copied to each project.

### Key rules (summary — see aboo-saalih-transliteration.md for full detail)

| Rule | Spelling | Reject |
|------|----------|--------|
| Ṣaad ص | `ṣ` | `s`, `S` |
| Ḍaad ض | `ḍ` | `d`, `D` |
| Ṭaa ط | `ṭ` | `t`, `T` |
| Ḥaa ح | `ḥ` | `h` (bare) |
| DHD ظ | `dH` | `z`, `dh`, `Dh` |
| ʿAin / Hamzah | `'` (straight ASCII) | `‘` `’` (curly), `ʾ` |
| Sun letters | As-, Ash-, Ad-, etc. | Al-Shams, Al-Sabt |
| Muḍaaf article | `ul-`, `il-`, `ut-` | Al- after a construct noun |
| Taa ul-Marbootah | `-at` (Waqf: `-ah`) | Always `-ah`, always `-at` |
| Long vowels | `aa`, `ee`, `oo` | `ā`, `ī`, `ū`, `â`, `î`, `û` |
| ʿAyn-initial names | `'Eesaa`, `'Eed` (pl. `'Eeds`) | `'Isaa`, `'Id`, `Isa`, `Eid` |
| Soorah construct | Soorat ul-Kahf | Soorah Kahf, Soorat Al-Kahf |
| Technical terms | Imaalah, Naql, Taqleel, Sakt, Ishmaam, Ikhtilaas, Yaa' ul-Iḍaafah, Yaa' Zaa'idah, Haa' al-Kinaayah | Lowercase variants |
| Abd-Allāh standalone | 'Abdullaah (Lām Qamarī) | 'Abdillaah (unless Iḍāfah) |
| Abd-Allāh in Iḍāfah | bin 'Abdillaah (Lām assimilated) | bin 'Abdullaah |
| Diptote + solar letter | as-, an-, at- (fathah base) | is-, in-, it- (kasrah base) |

### Case-vowel Iḍāfah glide before the article (Rule 5)

When a word ending in a short case vowel is followed by the definite article in
Waṣl, the article loses its Alif and takes that vowel before the Laam. This is
not limited to the Muḍaaf noun itself; it also applies to a genitive adjective
after the Muḍaaf Ilayh. The vowel comes from the word immediately before the
article, whether that word is the Muḍaaf head or a genitive adjective later in
the Iḍāfah chain. It is not a blanket replacement of `al-` with `il-` wherever
an Iḍāfah appears:

| Context | Correct | Reject |
|---------|---------|--------|
| Nominative + article | `Ṣaḥeeḥ ul-Bukhaaree` | `Ṣaḥeeḥ al-Bukhaaree` |
| Name's first article word (nominative name) | `Moosaa ul-Ḥajjaawee il-Ḥanbalee` · `Manṣoor ul-Bahootee` | `Moosaa il-Ḥajjaawee il-Ḥanbalee` · `Manṣoor il-Bahootee` |
| Genitive adjective after Iḍāfah | `Ibn Rajab il-Ḥanbalee` | `Ibn Rajab al-Ḥanbalee` |

A name's first article word takes the case vowel of the name before it. A
standalone name such as `Moosaa` or `Manṣoor` is nominative, so its first
article word is written `ul-`, never `il-` (owner ruling, 2026-12-25). `il-` is
not the default for a name; it applies only where the word immediately before
the article is genuinely genitive (a Muḍaaf Ilayh or a genitive adjective in
that chain). That is why the trailing `il-Ḥanbalee` in `Moosaa ul-Ḥajjaawee
il-Ḥanbalee` keeps `il-` while the first article word is `ul-`.

`Ibn Rajab il-Ḥanbalee` follows `Ibn(u) Rajab(i)l-Ḥanbalee`: `Rajab` is
genitive after `Ibn`, and its `i` glides into the article. Do not apply the
glide at Waqf or where the article is not connected in Waṣl. Nor does it apply
to the name `Ibn ul-Qayyim`: nothing stands before al-Qayyim to make it `il-`
(owner, 2026-12-16), so it keeps the plain `ul-`.

## 3. Iḍāfah-Dependent Name: 'Abdullaah vs 'Abdillaah

The name **ʿAbdullāh** (عبد الله) changes its transliteration depending on its grammatical
position. This is the most common source of over-correction — agents have previously done
a blanket find-replace of every 'Abdullaah → 'Abdillaah, which is wrong.

### The rule

| Context | Correct form | Reason |
|---------|-------------|--------|
| **Standalone** (kunya, narrator, no preceding Iḍāfah) | **'Abdullaah** | Lām of Allāh is Qamarī — not assimilated |
| **Muḍāf Ilayh** (after `bin` / `ibn`, or after a preposition like `fee`, `li-`, `min`) | **'Abdillaah** | Lām assimilates into the preceding Lām or Nūn |

### Examples

| Phrase | Correct | Why |
|--------|---------|-----|
| Ṣaaliḥ bin 'Abdillaah il-'Uṣaymee | ✅ `'Abdillaah` | `bin` creates Iḍāfah — Lām assimilates |
| Aboo 'Abdullaah (kunya) | ✅ `'Abdullaah` | Standalone — no Iḍāfah |
| Narrated 'Abdullaah ibn 'Umar | ✅ `'Abdullaah` | Narrator name — no Iḍāfah |
| fee 'Abdillaah | ✅ `'Abdillaah` | Preposition `fee` creates Iḍāfah |
| Jaabir bin 'Abdillaah | ✅ `'Abdillaah` | `bin` creates Iḍāfah |

### Anti-pattern

❌ **NEVER** do a blanket `sed` / find-replace of 'Abdullaah → 'Abdillaah across the
codebase. Each instance must be evaluated in context. The `'Abdillaah` form is ONLY
correct when the name sits as the second element of an Iḍāfah (Muḍāf Ilayh).

## 4. Taa' ul-Marbootah Exceptions: Wa-Construction and Rhyming Titles

The general rule is that Taa' ul-Marbootah takes **-at** when followed by another word
in Waṣl, and **-ah** at Waqf (pause). However, there are two specific exceptions where
**-ah** is retained even though another word follows.

### Exception A — Wa-construction (`wa(l)-`)

When two nouns are joined by **wa** or **wal-** ("and"), the first noun's Taa' ul-Marbootah
keeps **-ah** — the conjunction is not treated as a triggering context for the -at ending.

| Title | Correct | Reject |
|-------|---------|--------|
| At-Tazkeeyah wal-Akhlaaq | ✅ `-ah` | ❌ At-Tazkeeyat wal-Akhlaaq |
| Al-Fiqh wan-Naḥw | ✅ `-ah` | ❌ Al-Fiqhat wan-Naḥw |
| As-Seerah was-Siyar | ✅ `-ah` | ❌ As-Seerat was-Siyar |

### Exception B — Rhyming title scheme

When a work's title deliberately mirrors a rhyming pattern (e.g., two words ending in the
same suffix for rhetorical effect), the first word keeps **-ah** to preserve the rhyme.

| Title | Correct | Reject |
|-------|---------|--------|
| Ad-Durar us-Saneeyah feel-Ajwibat in-Najdeeyah | ✅ `-ah` on Saneeyah | ❌ Ad-Durar us-Saneeyat… |

### Anti-pattern

❌ **NEVER** change `-ah` to `-at` on a Taa' ul-Marbootah word solely because another
word follows it in a wa-construction or rhyming title. Evaluate the syntactic context:
only Iḍāfah and standard Waṣl (non-conjunction) trigger the -at ending.

## 5. Enforcement Policy

### For agents writing or editing content:

1. **Before writing any transliterated Arabic term**, check it against the scheme in
   `aboo-saalih-transliteration.md`. If the term is not in the scheme, derive it by the consonant
   and article-folding rules — do not invent spellings.
2. **When adding or editing a file** that contains transliterated text, run the
   applicable check script after your edit:
   - `node tools/check-alif-laam.js` — article folding, Soorah construct, name spellings
   - `node tools/check-transliteration.cjs` — full transliteration corpus scan
     (`.js` in Anṣaar-us-Sunnah-International-Waqf)
   - `node tools/check-strict-scheme.js` — rejects any term outside the scheme
3. **Reject any transliteration that violates the scheme.** This includes:
   - Bare `h` where `ḥ` is required
   - `dh` where `dH` is required (or vice versa)
   - `Al-` before a sun letter (should be `As-`, `Ash-`, `Ad-`, etc.)
   - `Al-` after a Muḍaaf noun (should be `ul-`, `il-`, etc.)
   - `-ah` on a Taa ul-Marbootah word in Waṣl context (should be `-at`)
   - Curly apostrophes (`'` `'`) instead of straight ASCII (`'`)
   - Macrons or circumflexes (`ā`, `â`) instead of doubled vowels (`aa`)
   - Inconsistent capitalization of technical terms

### For agents reviewing content:

4. **Screenshot-based auditing**: When the user asks you to audit or guard "the entire
   Mushaf", "the whole site", or any other comprehensive scope, your audit MUST include:
   - **Screenshotting EVERYTHING** the user asked about — every page, every screen,
     every view — and analyzing each screenshot for errors.
   - Text-only code review is not sufficient when the user requests a visual audit.
   - Use the preview server and `preview_screenshot` / `preview_snapshot` tools to
     capture every page, then verify against the transliteration scheme.
5. **When the user says something is fixed or guarded**, verify by re-checking the
   specific items — do not assume the fix persisted without evidence. Check for:
   - Regression: old errors reappearing
   - Repetition: the same mistake in new locations
   - Drift: a correct spelling reverting to an incorrect form

## 6. Projects Currently Under This Policy

| Project | Transliterated Arabic | aboo-saalih-transliteration.md | aboo-saalih-transliteration-guardrails.md | check-transliteration gate |
|---------|-----------------------|--------------------|-------------------------------|----------------------------|
| Maktabat-Abee-Ṣaaliḥ | ✓ | ✓ | ✓ | ✓ |
| Anṣaar-us-Sunnah-International-Waqf | ✓ | ✓ | ✓ | ✓ |
| Qalam | ✓ | ✓ | ✓ | — |
| RizqAssess | ✓ | ✓ | ✓ | ✓ |
| yt-dlp | ✓ | ✓ | ✓ | — |
| KernSifter | — | — | ✓ | — |
| freebuff | — | — | ✓ | — |
| Tajdeed Initiative | ✓ | ✓ | ✓ | — |

Projects marked "—" do not currently use transliterated Arabic but MUST still observe
this policy: if they ever add transliterated content, it must conform to the scheme.

### Project-specific notes

- **Anṣaar-us-Sunnah-International-Waqf** ships the gate as `tools/check-transliteration.js`
  (`.js`, not `.cjs`). Every other project that ships it uses the `.cjs` name.
- **yt-dlp** carries `TRANSLITERATION_AUDIT_D.md` and `MP3-AUDIT-RESULT.md`, which audit the
  Latin Arabic folder names and author attributions under `D:/AUDIO/MP3` against
  `aboo-saalih-transliteration.md`. Those names and authors must conform to the scheme. The yt-dlp
  codebase does not ship the gate, so its audit is run by hand with `mp3-audit.py` (which
  reads the authoritative MAP in `mutoon/copy-to-d.sh`) — hence the "—" in the tools column.

## 7. Syncing the Scheme

To propagate a change to the transliteration scheme across all projects:

1. Edit `Maktabat-Abee-Ṣaaliḥ/aboo-saalih-transliteration.md` or
   `Maktabat-Abee-Ṣaaliḥ/aboo-saalih-transliteration-guardrails.md` (the source of truth).
2. Copy the change to every project that carries it, from the `Maktabat-Abee-Ṣaaliḥ`
   project:
   ```
   node tools/sync-transliteration-docs.mjs
   ```
   The tool copies `aboo-saalih-transliteration.md` to Anṣaar-us-Sunnah-International-Waqf, Qalam,
   RizqAssess, yt-dlp and Tajdeed Initiative, and `aboo-saalih-transliteration-guardrails.md` to
   all five plus KernSifter and freebuff.
3. Verify, writing nothing: `node tools/sync-transliteration-docs.mjs --check`
   It names every copy that drifted and exits non-zero.

## 8. Glossary

- **Muḍaaf**: a construct noun ("X of the Y") — the article after it drops Alif and
  becomes `ul-` (or `il-` after Kasrah). A name's first article word takes `ul-`;
  `il-` is not a default for a name.
- **Iḍaafah**: the construct state itself.
- **Waṣl**: the joining of words; the article loses its Alif in speech.
- **Waqf**: pausing at the end of a word or phrase.
- **Taa ul-Marbootah** (ة): the "tied Taa" — keeps `-t` in Waṣl, `-ah` in pause.
- **Ḥuroof ush-Shamseeyah**: the 14 sun letters that assimilate the article's Laam.
- **Ḥuroof uqmoon**: the 14 moon letters that keep the article's Laam.

---

*This file is versioned in every Freebuff Projects workspace. It must not be modified except
by a human with knowledge of the scheme or by an agent acting on their explicit
instruction.*
