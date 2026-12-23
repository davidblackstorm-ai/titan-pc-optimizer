"""Turns docs/GUIDA.md into a standalone HTML page for the installer ("Apri la guida" opens it in the browser).

A deliberately small Markdown subset (the one GUIDA.md uses): headings, paragraphs, ordered and bullet lists with
continuation lines, **bold**, *italic*, `code`, [links](url) and | tables |. Text is HTML-escaped first; no scripts.
Usage: python ci/guide-html.py docs/GUIDA.md out/GUIDA.html [it|en]
"""
import html
import re
import sys

CSS = """body{font-family:'Segoe UI',sans-serif;max-width:860px;margin:32px auto;padding:0 20px;line-height:1.55;
background:#101318;color:#F2F4F7}h1,h2,h3{color:#FF8A3D;line-height:1.25}a{color:#FFB27F}
code{background:#222A34;padding:1px 5px;border-radius:4px}table{border-collapse:collapse}td,th{border:1px solid #2E3846;
padding:4px 8px;text-align:left}@media (prefers-color-scheme: light){body{background:#FAF8F4;color:#262A30}
code{background:#EEE9E0}a{color:#9A4A12}h1,h2,h3{color:#B5521B}td,th{border-color:#D8D2C6}}"""


def inline(t):
    t = html.escape(t, quote=False)
    t = re.sub(r"`([^`]+)`", r"<code>\1</code>", t)
    t = re.sub(r"\*\*([^*]+)\*\*", r"<strong>\1</strong>", t)
    t = re.sub(r"(?<![*\w])\*([^*]+)\*(?![*\w])", r"<em>\1</em>", t)
    t = re.sub(r"\[([^\]]+)\]\((https?://[^)\s]+)\)", r'<a href="\2">\1</a>', t)
    return t


def convert(md):
    out, para, items, kind, table = [], [], [], None, []

    def flush():
        nonlocal para, items, kind, table
        if para:
            out.append("<p>" + inline(" ".join(para)) + "</p>")
        if items:
            out.append(f"<{kind}>" + "".join("<li>" + inline(" ".join(i)) + "</li>" for i in items) + f"</{kind}>")
        if table:
            rows = [r for r in table if not re.match(r"^\|[\s:|-]+\|$", r)]
            cells = [[c.strip() for c in r.strip("|").split("|")] for r in rows]
            body = "".join("<tr>" + "".join(f"<{'th' if n == 0 else 'td'}>{inline(c)}</{'th' if n == 0 else 'td'}>" for c in row) + "</tr>" for n, row in enumerate(cells))
            out.append("<table>" + body + "</table>")
        para, items, kind, table = [], [], None, []

    for raw in md.splitlines():
        line = raw.rstrip()
        m = re.match(r"^(#{1,3})\s+(.*)", line)
        lm = re.match(r"^\s*(\d+\.|[-*])\s+(.*)", line)
        if not line.strip():
            flush()
        elif m:
            flush()
            n = len(m.group(1))
            out.append(f"<h{n}>{inline(m.group(2))}</h{n}>")
        elif line.startswith("|"):
            if not table:
                flush()
            table.append(line)
        elif lm:
            k = "ol" if lm.group(1)[0].isdigit() else "ul"
            if para or (kind and kind != k):
                flush()
            kind = k
            items.append([lm.group(2)])
        elif items and raw.startswith(" "):
            items[-1].append(line.strip())
        else:
            if items:
                flush()
            para.append(line.strip())
    flush()
    return "\n".join(out)


def main():
    src, dst = sys.argv[1], sys.argv[2]
    lang = sys.argv[3] if len(sys.argv) > 3 else "it"
    title = "Guide" if lang == "en" else "Guida"
    with open(src, encoding="utf-8") as f:
        body = convert(f.read())
    page = f'<!DOCTYPE html>\n<html lang="{lang}"><head><meta charset="utf-8"><title>{title} — PC OPTIMIZER PRO TITAN</title>\n<style>{CSS}</style></head><body>\n{body}\n</body></html>\n'
    with open(dst, "w", encoding="utf-8") as f:
        f.write(page)


if __name__ == "__main__":
    main()
