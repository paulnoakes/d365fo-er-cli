"""Inventory of ER configuration exports. Reads XML as data only.

Usage: python -I er_inventory.py <folder> <out_dir>
Writes:
  files.jsonl   one line per file: solution, version, components
  tags.json     global counts: tag -> {count, files, attrs{name: count}}
  paths.json    structural paths (depth-limited) -> number of files containing it
  functions.json  formula function names -> count (from ExpressionAsString)
"""
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict

folder, out_dir = sys.argv[1], sys.argv[2]
os.makedirs(out_dir, exist_ok=True)

tag_count = Counter()
tag_files = Counter()
tag_attrs = defaultdict(Counter)
path_files = Counter()
func_count = Counter()
func_re = re.compile(r"\b([A-Z][A-Z0-9_]{1,40})\s*\(")
PATH_DEPTH = 9

def short(tag):
    return tag

files_out = open(os.path.join(out_dir, "files.jsonl"), "w", encoding="utf-8")
names = sorted(n for n in os.listdir(folder) if n.lower().endswith(".xml"))
for i, name in enumerate(names):
    full = os.path.join(folder, name)
    rec = {"file": name, "size": os.path.getsize(full), "components": []}
    seen_tags = set()
    seen_paths = set()
    stack = []
    comp = None
    try:
        for ev, el in ET.iterparse(full, events=("start", "end")):
            if ev == "start":
                stack.append(el.tag)
                depth = len(stack)
                t = el.tag
                tag_count[t] += 1
                seen_tags.add(t)
                for a in el.attrib:
                    tag_attrs[t][a] += 1
                if depth <= PATH_DEPTH:
                    seen_paths.add("/".join(stack))
                if depth == 1:
                    rec["root"] = dict(el.attrib)
                elif t == "ERSolution" and depth == 3:
                    rec["solution"] = {k: v for k, v in el.attrib.items()}
                elif t == "ERVendor" and depth == 5 and "vendor" not in rec:
                    rec["vendor"] = el.attrib.get("Name")
                elif depth == 3 and stack[1] == "Contents.":
                    comp = {"kind": t, **{k: v for k, v in el.attrib.items() if k in ("ID.", "Number", "Description")}}
                    rec["components"].append(comp)
                elif depth == 5 and comp is not None and stack[1] == "Contents.":
                    # the component itself (ERDataModel, ERModelMapping, ERFormat...)
                    comp["inner"] = t
                    comp["innerAttrs"] = dict(el.attrib)
                elif depth == 7 and comp is not None and stack[1] == "Contents." and "firstChildren" in comp and len(comp["firstChildren"]) < 12:
                    comp["firstChildren"].append(stack[5] + "/" + t)
                if depth == 5 and comp is not None and stack[1] == "Contents.":
                    comp["firstChildren"] = []
                e = el.attrib.get("ExpressionAsString")
                if e:
                    for f in func_re.findall(e):
                        func_count[f] += 1
            else:
                stack.pop()
                if len(stack) > 3:
                    el.clear()
    except ET.ParseError as ex:
        rec["error"] = str(ex)
    for t in seen_tags:
        tag_files[t] += 1
    for p in seen_paths:
        path_files[p] += 1
    files_out.write(json.dumps(rec) + "\n")
    if i % 200 == 0:
        print(i, name, flush=True)
files_out.close()

json.dump({t: {"count": tag_count[t], "files": tag_files[t], "attrs": dict(tag_attrs[t])}
           for t in sorted(tag_count)}, open(os.path.join(out_dir, "tags.json"), "w"), indent=1)
json.dump(dict(path_files.most_common()), open(os.path.join(out_dir, "paths.json"), "w"), indent=1)
json.dump(dict(func_count.most_common()), open(os.path.join(out_dir, "functions.json"), "w"), indent=1)
print("done", len(names))
