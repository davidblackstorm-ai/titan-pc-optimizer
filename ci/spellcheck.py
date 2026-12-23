#!/usr/bin/env python3
"""Spell check of every user-visible string (it_IT and en_US) with Hunspell. Fails on any unknown word.

Placeholders ({0}), paths, file names, URLs and environment variables are skipped; Italian elisions
(dell’, l’, un’…) are split before the check; ci/spelling-whitelist.txt holds product names and technical terms.
Also fails on: ASCII apostrophes between letters (use ’), wrong Italian accents (perchè, poichè, nè…), double spaces,
and the old names of concepts that now have one term (duplicati → copie identiche).
"""
import json, re, subprocess, sys, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
LOC = ROOT / "src/Titan.Presentation/Localization"
WHITE = {l.strip() for l in (ROOT / "ci/spelling-whitelist.txt").read_text(encoding="utf-8").splitlines() if l.strip() and not l.startswith("#")}
ELIDED = re.compile(r"^(?:l|L|un|Un|dell|Dell|dall|Dall|nell|Nell|all|All|sull|Sull|quest|Quest|quell|Quell|c|C|d|D|s|S|dov|Dov|com|Com|COM|cos|Cos|tutt|Tutt|nessun|Nessun|po)[’']", re.U)
SKIP = re.compile(r"\{\d+[^}]*\}|https?://\S+|[A-Za-z]:\\\S*|%\w+%|\\\\\S+|\S+\.(?:exe|json|dll|txt|csv|html|log|ps1|reg|iso|zip|png|als|flp|rpp|vst3|vst|clap|msi|lnk|bat|cmd)\b|\b\w+\.\w+\.\w+\b", re.I)
WRONG_IT = re.compile(r"\b(perchè|poichè|affinchè|benchè|finchè|nè|sè|cioé|piú|puó|perche'|piu'|e'\s)", re.I)
OLD_TERMS = {"it": re.compile(r"duplicat", re.I), "en": re.compile(r"\bduplicates?\b(?! of)", re.I)}

def words(text):
    text = SKIP.sub(" ", text)
    for raw in re.findall(r"[A-Za-zÀ-ÿ’']+", text):
        w = ELIDED.sub("", raw).strip("’'")
        if len(w) >= 2:
            yield w

def main():
    failures = []
    for lang, dic in (("it", "it_IT"), ("en", "en_US")):
        data = json.loads((LOC / f"strings.{lang}.json").read_text(encoding="utf-8"))
        rules = json.loads((ROOT / "src/Titan.Core/Cleaning/cleaner-rules.v1.json").read_text(encoding="utf-8"))
        for r in rules["rules"]:
            for field in ("name", "description", "notActionableReason"):
                if r.get(field):
                    data[f"rules:{r['id']}.{field}"] = r[field][lang]
        where = {}
        for key, value in data.items():
            if key.endswith(".keywords"):
                continue
            if re.search(r"(?<=[A-Za-zÀ-ÿ])'(?=[A-Za-zÀ-ÿ])", value):
                failures.append(f"{lang}:{key}: ASCII apostrophe, use ’")
            if "  " in value:
                failures.append(f"{lang}:{key}: double space")
            if lang == "it" and WRONG_IT.search(value):
                failures.append(f"{lang}:{key}: wrong accent «{WRONG_IT.search(value).group(0)}»")
            if OLD_TERMS[lang].search(value):
                failures.append(f"{lang}:{key}: use one term per concept (copie identiche / identical copies), found «{OLD_TERMS[lang].search(value).group(0)}»")
            for w in words(value):
                where.setdefault(w.replace("’", "'"), key)
        candidates = [w for w in where if w not in WHITE and w.replace("'", "’") not in WHITE]
        out = subprocess.run(["hunspell", "-d", dic, "-l"], input="\n".join(candidates), capture_output=True, text=True, check=True).stdout
        unknown = sorted(set(out.split()))
        for w in unknown:
            failures.append(f"{lang}:{where.get(w, '?')}: unknown word «{w}»")
        print(f"{lang}: {len(where)} distinct words checked, {len(unknown)} unknown")
    if failures:
        print("\n".join(failures))
        sys.exit(1)
    print("spell check ok")

if __name__ == "__main__":
    main()
