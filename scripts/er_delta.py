"""Delta and component-ownership checks across an ER package. Reads XML as data only.
Usage: python -I er_delta.py <folder> <out.json>
"""
import json, os, re, sys, xml.etree.ElementTree as ET
from collections import Counter

folder, out = sys.argv[1], sys.argv[2]
own = Counter()            # component owned by the file's solution vs carried
mod_props = Counter()      # ModifiedProperties values
obj_suffix = Counter()     # text after '}' in Object=
op_order = Counter()       # sequence pattern of op kinds (first 3)
insert_ref_found = Counter()
comps = {}                 # "GUID,N" -> {ids, delta, base, kind, file}
guid = re.compile(r"\{[0-9A-Fa-f-]{36}\}")

for name in sorted(os.listdir(folder)):
    full = os.path.join(folder, name)
    refs = set()
    stack = []
    cur = None
    for ev, el in ET.iterparse(full, events=("start", "end")):
        if ev == "start":
            stack.append(el.tag)
            d = len(stack)
            if d == 5 and stack[1] == "Solution" and el.tag == "Ref.":
                refs.add(el.attrib["ID."].upper())
            elif d == 3 and stack[1] == "Contents.":
                cid = el.attrib.get("ID.", "").upper()
                cur = {"kind": el.tag, "ids": set(), "delta": False, "base": None, "file": name,
                       "inserted": [], "ops": []}
                comps[cid] = cur
                own["owned" if cid.split(",")[0] in refs else "carried"] += 1
            elif cur is not None and d >= 5:
                if d == 5 and el.tag != "Delta" and "Base" in el.attrib and cur["base"] is None:
                    cur["base"] = el.attrib["Base"].upper()
                if "Delta" in stack:
                    cur["delta"] = True
                    if el.tag == "ERObjectOperationModify":
                        cur["ops"].append("M")
                        for p in el.attrib.get("ModifiedProperties", "").split(","):
                            mod_props[p] += 1
                        o = el.attrib.get("Object", "")
                        m = guid.match(o)
                        obj_suffix[o[m.end():] if m else "(no guid)"] += 1
                    elif el.tag == "ERObjectOperationInsert":
                        cur["ops"].append("I")
                    elif el.tag == "ERObjectOperationDelete":
                        cur["ops"].append("D")
                    elif el.tag == "Ref." and "ERObjectOperationInsert" in stack:
                        cur["inserted"].append(el.attrib["ID."].upper())
                else:
                    i = el.attrib.get("ID.")
                    if i:
                        cur["ids"].add(i.upper())
        else:
            stack.pop()
            if len(stack) == 2:
                cur = None
            if len(stack) > 3:
                el.clear()

# checks
sizes = []
for cid, c in comps.items():
    if c["delta"]:
        op_order["".join(sorted(set(c["ops"])))] += 1
        for r in c["inserted"]:
            insert_ref_found["in own content" if r in c["ids"] else "missing"] += 1
        b = comps.get(c["base"]) if c["base"] else None
        if b is not None and c["kind"] == "ERFormatVersion":
            shared = len(c["ids"] & b["ids"])
            sizes.append((len(c["ids"]), len(b["ids"]), shared))
json.dump({
    "ownership": own,
    "modifiedProperties": mod_props.most_common(60),
    "objectSuffix": obj_suffix.most_common(30),
    "opKinds": op_order,
    "insertRefs": insert_ref_found,
    "derivedFormatIdCounts_sample": sizes[:40],
    "derivedFormats_compared": len(sizes),
    "derived_fullCopy": sum(1 for a, b, s in sizes if b and s >= 0.9 * b),
    "derived_partial": sum(1 for a, b, s in sizes if b and s < 0.9 * b),
}, open(out, "w"), indent=1, default=list)
print("done")
