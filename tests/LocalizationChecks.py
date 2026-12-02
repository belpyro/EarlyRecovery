"""Check source language, localization coverage and placeholder consistency."""
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
sources = [*ROOT.joinpath("src").glob("*.cs"), *ROOT.joinpath("tests").glob("*.cs"),
           *ROOT.joinpath("tests").glob("*.mjs"), *ROOT.joinpath("tests").glob("*.py"), ROOT / "build.py"]
for source in sources:
    if re.search(r"[\u0400-\u04ff]", source.read_text()):
        raise AssertionError(f"Non-English source text outside localization: {source.name}")
fragment = (ROOT / "settings-draft.html").read_text()
for script in re.findall(r"<script>([\s\S]*?)</script>", fragment):
    if re.search(r"[\u0400-\u04ff]", script):
        raise AssertionError("Mockup executable code must use localization data.")
catalogs = {}
for language in ("en-us", "ru"):
    text = (ROOT / f"GameData/EarlyRecovery/Localization/{language}.cfg").read_text()
    pairs = re.findall(r"^\s*(#EarlyRecovery_\w+)\s*=\s*(.*)$", text, re.MULTILINE)
    assert len(dict(pairs)) == len(pairs), f"Duplicate localization keys in {language}"
    catalogs[language] = dict(pairs)
assert catalogs["en-us"].keys() == catalogs["ru"].keys(), "Language catalog keys differ"
for key in catalogs["en-us"]:
    expected = sorted(re.findall(r"<<\d+>>", catalogs["en-us"][key]))
    assert expected == sorted(re.findall(r"<<\d+>>", catalogs["ru"][key])), f"Placeholder mismatch: {key}"
for source in ROOT.joinpath("src").glob("*.cs"):
    text = source.read_text()
    keys = re.findall(r'Text.Get\("(\w+)"', text)
    keys += re.findall(r'"#EarlyRecovery_(\w+)"', text)
    for key in keys:
        if key:
            assert "#EarlyRecovery_" + key in catalogs["en-us"], f"Missing localization: {key}"
for direction in ("Any", "Descending", "Ascending"):
    assert "#EarlyRecovery_Direction" + direction in catalogs["en-us"]
print(f"Localization checks passed: English source, {len(catalogs['en-us'])} matching keys, placeholders and code references.")
