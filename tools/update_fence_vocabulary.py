"""Rebuild Tern's offline keyword tables with Pygments 2.19.1."""

import re
from pathlib import Path
from importlib.metadata import distribution

from pygments.lexer import words
from pygments.lexers import get_lexer_by_name
from pygments.token import Keyword
from pygments.util import ClassNotFound


root = Path(__file__).resolve().parents[1]
markdown = root / "src/Tern.Markdown"
package = distribution("pygments")
if package.version != "2.19.1":
    raise SystemExit("Install Pygments 2.19.1 to regenerate the vocabulary.")

# These short names have multiple meanings across lexer registries.
ambiguous = {"m", "s", "b", "k", "ml", "idl", "nu", "inform", "basic", "mdx"}
identifier = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
rows = []
for line in (markdown / "fence-languages.txt").read_text(encoding="utf-8").splitlines():
    if not line or line.startswith("//"):
        continue
    names, syntax, *_ = line.split("|")
    name = names.split(";")[0]
    if syntax.startswith("=") or name in ambiguous:
        continue
    try:
        lexer = get_lexer_by_name(name, stripnl=False, ensurenl=False)
    except ClassNotFound:
        continue
    candidates = set()
    for rules in getattr(lexer, "tokens", {}).values():
        for rule in rules:
            if not isinstance(rule, tuple):
                continue
            pattern = rule[0]
            if isinstance(pattern, words):
                candidates.update(w for w in pattern.words if identifier.fullmatch(w))
            elif isinstance(pattern, str):
                candidates.update(identifier.findall(pattern.replace(r"\b", " ")))
    categories = [[], [], []]
    for word in sorted(candidates):
        tokens = list(lexer.get_tokens(word))
        if len(tokens) != 1 or tokens[0][1] != word:
            continue
        token = tokens[0][0]
        if token in Keyword.Type:
            categories[1].append(word)
        elif token in Keyword.Constant:
            categories[2].append(word)
        elif token in Keyword:
            categories[0].append(word)
    if any(categories):
        rows.append("|".join([name, *(" ".join(group) for group in categories)]))

(markdown / "fence-vocabulary.txt").write_bytes(("\n".join(rows) + "\n").encode())
license_file = next(file for file in package.files if str(file).endswith(".dist-info/licenses/LICENSE"))
notice = root / "licenses/upstream/Pygments/LICENSE"
notice.parent.mkdir(parents=True, exist_ok=True)
notice.write_bytes(package.locate_file(license_file).read_bytes())
