#!/usr/bin/env python3
"""Writes EditorConfigAnalyzerCatalog.cs: every CA and IDE rule with its title, category, description,
default severity, the AnalysisMode that turns it into a build warning and its options.

Sources (pass their paths):
  net_md      dotnet/sdk src/Microsoft.CodeAnalysis.NetAnalyzers/src/Microsoft.CodeAnalysis.NetAnalyzers.md (MIT)
  sdk_dir     an installed SDK's Sdks/Microsoft.NET.Sdk folder (the analysislevel*.globalconfig files)
  quality_md  dotnet/docs docs/fundamentals/code-analysis/quality-rules/index.md (CC BY 4.0, for older rules only)
  style_md    dotnet/docs docs/fundamentals/code-analysis/style-rules/index.md (CC BY 4.0, IDE titles and options)
  cat_dir     folder with dotnet/docs quality-rules/<category>-warnings.md, saved as cat-<category>.md
  ide_dir     folder with dotnet/docs style-rules/ide*.md (CC BY 4.0: titles, overviews, options, languages)
  options_md  dotnet/docs docs/fundamentals/code-analysis/code-quality-rule-options.md (CC BY 4.0)
  sc_dir      folder with StyleCopAnalyzers documentation/<Category>Rules.md (MIT)
  out         the .cs file to write
"""
import glob, os, re, sys

net_md, sdk_dir, quality_md, style_md, cat_dir, ide_dir, options_md, sc_dir, out = sys.argv[1:10]
SEV = {"Hidden": "silent", "Info": "suggestion", "Warning": "warning", "Error": "error"}


def plain(md):
    md = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", md)
    md = md.replace("**", "").replace("<br/>", " ").replace("</br>", " ").replace("\\", "").replace("`", "")
    md = md.replace(".;", ";").replace("..", ".")
    return re.sub(r"\s+", " ", md).strip()


def globalconfig(path):
    rules = {}
    if not os.path.exists(path):
        return rules
    title = None
    for line in open(path, encoding="utf-8-sig"):
        m = re.match(r"#\s*((?:CA|IDE)\d{4}):\s*(.*)", line)
        if m:
            title = m.group(2).strip()
            continue
        m = re.match(r"dotnet_diagnostic\.((?:CA|IDE)\d{4})\.severity\s*=\s*(\w+)", line)
        if m:
            rules[m.group(1)] = (m.group(2), title)
    return rules


entries = {}

# CA rules of the .NET SDK analyzers.
text = open(net_md, encoding="utf-8").read()
for block in re.split(r"\n(?=## \[)", text):
    m = re.match(r"## \[(CA\d{4})\]\([^)]*\): (.*)", block)
    if not m:
        continue
    rule_id, title = m.group(1), plain(m.group(2))
    body = block.split("\n", 1)[1]
    desc = plain(body.split("|Item|Value|")[0])
    item = dict(re.findall(r"^\|(\w+)\|([^|]*)\|", body, re.M))
    default = SEV.get(item.get("Severity", ""), None) if item.get("Enabled") == "True" else "none"
    entries[rule_id] = dict(id=rule_id, title=title, group=item.get("Category", "Other"), desc=desc, default=default, mode=None, options=[])

an = os.path.join(sdk_dir, "analyzers/build/config")
levels = sorted({int(m) for m in re.findall(r"analysislevel_(\d+)_all", " ".join(os.listdir(an)))})
top = levels[-1]
for mode in ["all", "recommended", "minimum"]:
    for rule_id, (sev, title) in globalconfig(os.path.join(an, f"analysislevel_{top}_{mode}.globalconfig")).items():
        if rule_id in entries and sev in ("warning", "error"):
            entries[rule_id]["mode"] = mode.capitalize()

# Older CA rules the docs still list (no longer in the SDK analyzers).
category_of = {}
for path in glob.glob(os.path.join(cat_dir, "cat-*.md")):
    name = os.path.basename(path)[4:-3].capitalize()
    for rule_id in re.findall(r"\[(CA\d{4})", open(path, encoding="utf-8").read()):
        category_of.setdefault(rule_id, name)
for m in re.finditer(r"^> \| \[(CA\d{4}): ([^\]]+)\]\([^)]*\) \| (.*) \|\s*$", open(quality_md, encoding="utf-8").read(), re.M):
    rule_id = m.group(1)
    if rule_id not in entries:
        entries[rule_id] = dict(id=rule_id, title=plain(m.group(2)), group=category_of.get(rule_id, "Other"),
                                desc=plain(m.group(3)) + " Only older (FxCop) analyzers report it: the current .NET SDK doesn't.",
                                default=None, mode=None, options=[])

# IDE rules: titles from the SDK's code-style files, then the docs index (titles and options).
style = os.path.join(sdk_dir, "codestyle")
ide = {}
for lang in ["cs", "vb"]:
    for mode in ["all", "recommended", "minimum"]:
        for rule_id, (sev, title) in globalconfig(os.path.join(style, lang, "build/config", f"analysislevelstyle_{mode}.globalconfig")).items():
            e = ide.setdefault(rule_id, dict(id=rule_id, title=title.rstrip("."), group="Style", desc="", default=None, mode=None, options=[]))
            if sev in ("warning", "error"):
                e["mode"] = mode.capitalize()
for m in re.finditer(r"^> \| \[(IDE\d{4})\]\([^)]*\) \|([^|]*)\|(.*)\|\s*$", open(style_md, encoding="utf-8").read(), re.M):
    rule_id, title, opts = m.group(1), plain(m.group(2)), m.group(3)
    e = ide.setdefault(rule_id, dict(id=rule_id, title=title, group="Style", desc="", default=None, mode=None, options=[]))
    if title:
        e["title"] = title
    e["options"] = sorted(set(re.findall(r"\[([a-z_][a-z0-9_]+)\]", opts)))

# Each IDE page: its rule tables (ID, title, languages, options) and the first paragraph of its overview.
def first_paragraph(text, heading):
    m = re.search(r"^## " + heading + r"\s*\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    if not m:
        return ""
    paras = [p.strip() for p in re.split(r"\n\s*\n", m.group(1)) if p.strip()]
    if not paras or paras[0].startswith((">", "|", "```", "#")):
        return ""
    text = paras[0]
    if text.endswith(":") and len(paras) > 1 and paras[1].startswith("-"):
        items = [plain(i) for i in re.findall(r"^-\s+(.*)", paras[1], re.M)]
        text = text[:-1] + ": " + "; ".join(items) + "."
    return plain(text)


for path in sorted(glob.glob(os.path.join(ide_dir, "ide*.md"))):
    text = open(path, encoding="utf-8").read()
    overview = first_paragraph(text, "Overview")
    for table in re.findall(r"((?:^\|.*\|\s*\n)+)", text, re.M):
        props = {k.strip(): v.strip() for k, v in re.findall(r"^\|\s*\*\*([^*]+)\*\*\s*\|([^|]*)\|", table, re.M)}
        rule_id = props.get("Rule ID", "")
        if not re.fullmatch(r"IDE\d{4}", rule_id) or plain(props.get("Applicable languages", "")) == "F#":
            continue
        e = ide.setdefault(rule_id, dict(id=rule_id, title="", group="Style", desc="", default=None, mode=None, options=[]))
        e["title"] = plain(props.get("Title", e["title"])).replace("`", "")
        desc = overview
        langs = plain(props.get("Applicable languages", ""))
        if langs and langs not in ("C# and Visual Basic", "C#, Visual Basic"):
            desc = (desc + " " if desc else "") + f"Applies to {langs}."
        e["desc"] = desc
        opts = re.findall(r"([a-z]+_[a-z0-9_]+)", props.get("Options", ""))
        if opts:
            e["options"] = sorted(set(opts))
entries.update(ide)

# StyleCop.Analyzers (a separate package): ID, name and description of each rule.
for path in sorted(glob.glob(os.path.join(sc_dir, "*Rules.md"))):
    category = os.path.basename(path)[:-3]
    for m in re.finditer(r"^\[(SA\d{4}|SX\d{4})\]\([^)]*\)\s*\|\s*([^|]+?)\s*\|\s*(.*?)\s*$", open(path, encoding="utf-8").read(), re.M):
        name = re.sub(r"(?<=[a-z])(?=[A-Z])", " ", m.group(2)).capitalize()
        entries[m.group(1)] = dict(id=m.group(1), title=name, group="StyleCop", desc=plain(m.group(3)) + f" StyleCop.CSharp.{category}: reported only by the StyleCop.Analyzers package.",
                                   default=None, mode=None, options=[])


# Options of the CA rules (dotnet_code_quality.<option>).
options = []
for m in re.finditer(r"^### ([A-Za-z_]+)\s*\n\s*\n(?:<!--.*-->\s*\n)?\|[^\n]*\n\|[-| ]+\|\s*\n\|(.*)\|\s*$", open(options_md, encoding="utf-8").read(), re.M):
    cells = [c.strip() for c in m.group(2).split("|")]
    if len(cells) < 4:
        continue
    desc, allowed, default, rules = cells[0], " | ".join(cells[1:-2]), cells[-2], cells[-1]
    default = re.sub(r"\*", "", default)
    if len(default) > 40 or "(" in default or default in ("None", "-") or re.search("Specific|Depends", default):
        default = ""
    values = re.findall(r"`([^`]+)`", allowed)
    closed = bool(values) and not re.search(r"\.\.\.|separated|name|symbol|\|", allowed.replace("`", ""), re.I) and all(re.fullmatch(r"[A-Za-z0-9_]+", v) for v in values)
    default = re.sub(r" for most rules$", "", default)
    if closed and default and default not in values:
        default = ""
    options.append(dict(name=m.group(1), desc=plain(desc), values=values if closed else [], example=values[0] if values and not closed and not values[0].endswith(":") else None,
                        default=plain(default) if default not in ("", "-") else None, rules=sorted(set(re.findall(r"(CA\d{4})", rules)))))


def cs(s):
    return "null" if s is None else '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"'


lines = [
    "// <auto-generated>",
    "// Written by tools/editorconfig-catalog/generate.py. CA rules: dotnet/sdk Microsoft.CodeAnalysis.NetAnalyzers.md (MIT) and",
    f"// the SDK's analysislevel_{top}_*.globalconfig files. IDE rules and older CA rules: the .NET docs (dotnet/docs, CC BY 4.0).",
    "// </auto-generated>",
    "#nullable enable",
    "namespace DevToolsHub.Repos.Core;",
    "",
    "internal static class EditorConfigAnalyzerCatalog",
    "{",
    "    /// <summary>A rule: Mode is the AnalysisMode (Minimum, Recommended, All) that makes it a build warning, Default its severity when nothing sets it.</summary>",
    "    internal sealed record Entry(string Id, string Title, string Group, string Description, string? Default, string? Mode, string[] Options);",
    "",
    "    internal static Entry[] Entries { get; } =",
    "    [",
]
for e in sorted(entries.values(), key=lambda e: ({"CA": 0, "ID": 1, "SA": 2, "SX": 2}.get(e["id"][:2], 3), e["id"])):
    opts = "[" + ", ".join(cs(o) for o in e["options"]) + "]"
    lines.append(f"        new({cs(e['id'])}, {cs(e['title'])}, {cs(e['group'])}, {cs(e['desc'])}, {cs(e['default'])}, {cs(e['mode'])}, {opts}),")
lines += [
    "    ];",
    "",
    "    /// <summary>An option of the CA rules: Values is empty when it takes free text (Example shows one).</summary>",
    "    internal sealed record Option(string Name, string Description, string[] Values, string? Example, string? Default, string[] Rules);",
    "",
    "    internal static Option[] Options { get; } =",
    "    [",
]
for o in options:
    lines.append(f"        new({cs(o['name'])}, {cs(o['desc'])}, [{', '.join(cs(v) for v in o['values'])}], {cs(o['example'])}, {cs(o['default'])}, [{', '.join(cs(r) for r in o['rules'])}]),")
lines += ["    ];", "}", ""]
open(out, "w", encoding="utf-8").write("\n".join(lines))
print(len(entries), "rules,", len(options), "options,", sum(1 for e in entries.values() if e["id"].startswith("CA")), "CA,", len(ide), "IDE")
