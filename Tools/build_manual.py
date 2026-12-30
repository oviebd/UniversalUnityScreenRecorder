#!/usr/bin/env python3
"""Makes Manual.pdf from Manual.md. Run it after every change to the manual. Needs Google Chrome.

Knows only the Markdown that the manual uses: headings, paragraphs, lists, tables, code blocks,
pictures, links, bold and inline code. It stops at a link to a heading that does not exist.
"""
import html
import re
import shutil
import subprocess
import tempfile
from pathlib import Path

FOLDER = Path(__file__).resolve().parent.parent / "Packages/com.sunshine.camerarecorder/Documentation~"
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
STYLE = """
@page { size: A4; margin: 18mm 16mm; }
body { font: 10.5pt/1.5 -apple-system, "Helvetica Neue", Arial, sans-serif; color: #1d2330; }
h1 { font-size: 25pt; margin: 0; }
h2 { font-size: 17pt; border-bottom: 1px solid #ccd2dc; padding-bottom: 4px; margin-top: 28px; }
h3 { font-size: 12.5pt; margin: 20px 0 6px; }
h2, h3 { break-after: avoid; }
code { font: 9pt Menlo, monospace; background: #eef1f5; padding: 1px 3px; border-radius: 3px; white-space: nowrap; }
pre { background: #eef1f5; padding: 10px 12px; border-radius: 5px; break-inside: avoid; white-space: pre-wrap; }
pre code { padding: 0; white-space: inherit; }
table { border-collapse: collapse; width: 100%; margin: 10px 0; }
th, td { border: 1px solid #ccd2dc; padding: 4px 8px; text-align: left; vertical-align: top; }
th { background: #e4e8ef; }
tr, img { break-inside: avoid; }
img { max-width: 100%; max-height: 105mm; }
a { color: #1f5fbf; text-decoration: none; }
"""


def slug(heading):
    """The name that GitHub and most Markdown viewers give to a heading."""
    return re.sub(r"[^\w\- ]", "", heading.lower()).replace(" ", "-")


def inline(text):
    parts = re.split(r"(`[^`]+`)", text)
    for i, part in enumerate(parts):
        if part.startswith("`"):
            parts[i] = f"<code>{html.escape(part[1:-1])}</code>"
            continue
        part = html.escape(part)
        part = re.sub(r"!\[([^\]]*)\]\(([^)]+)\)", r'<img alt="\1" src="\2">', part)
        part = re.sub(r"\[([^\]]+)\]\(([^)]+)\)", r'<a href="\2">\1</a>', part)
        parts[i] = part
    return re.sub(r"\*\*(.+?)\*\*", r"<b>\1</b>", "".join(parts))


def table(lines):
    rows = [[inline(cell.strip()) for cell in re.split(r"(?<!\\)\|", line.strip().strip("|"))] for line in lines]
    head = "".join(f"<th>{cell}</th>" for cell in rows[0])
    body = "".join("<tr>" + "".join(f"<td>{cell}</td>" for cell in row) + "</tr>" for row in rows[2:])
    return f"<table><thead><tr>{head}</tr></thead><tbody>{body}</tbody></table>"


def blocks(markdown):
    """Splits at empty lines, except inside code."""
    for i, part in enumerate(re.split(r"(?ms)^(```.*?^```)$", markdown)):
        yield from [part] if i % 2 else filter(None, (block.strip() for block in part.split("\n\n")))


def convert(markdown):
    result = []
    for block in blocks(markdown):
        lines = block.split("\n")
        heading = re.match(r"(#+) (.+)", block)
        if block.startswith("```"):
            result.append(f"<pre><code>{html.escape(chr(10).join(lines[1:-1]))}</code></pre>")
        elif heading:
            level = len(heading[1])
            result.append(f'<h{level} id="{slug(heading[2])}">{inline(heading[2])}</h{level}>')
        elif block.startswith("|"):
            result.append(table(lines))
        elif re.match(r"- |\d+\. ", block):
            tag = "ul" if block.startswith("- ") else "ol"
            items = "".join(f"<li>{inline(re.sub(r'^(- |[0-9]+[.] )', '', line))}</li>" for line in lines)
            result.append(f"<{tag}>{items}</{tag}>")
        else:
            result.append(f"<p>{inline(' '.join(lines))}</p>")
    return "\n".join(result)


def main():
    body = convert((FOLDER / "Manual.md").read_text(encoding="utf-8"))
    for target in re.findall(r'href="#([^"]+)"', body):
        if f'id="{target}"' not in body:
            raise SystemExit(f"Manual.md links to #{target}, but no heading has that name.")
    with tempfile.TemporaryDirectory() as temporary:
        page = Path(temporary) / "Manual.html"
        shutil.copytree(FOLDER / "images", Path(temporary) / "images")
        page.write_text(f'<!DOCTYPE html><html lang="en"><head><meta charset="utf-8">'
                        f"<title>Camera Recorder Manual</title><style>{STYLE}</style></head><body>{body}</body></html>",
                        encoding="utf-8")
        subprocess.run([CHROME, "--headless", "--no-pdf-header-footer", f"--user-data-dir={temporary}/chrome",
                        f"--print-to-pdf={FOLDER / 'Manual.pdf'}", page.as_uri()], check=True, capture_output=True, timeout=60)
    print(f"Wrote {FOLDER / 'Manual.pdf'}")


if __name__ == "__main__":
    main()
