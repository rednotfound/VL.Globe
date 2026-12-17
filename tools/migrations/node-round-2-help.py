# Node round 2 (2026-12-17): migrates VL.Globe's help patches in place, anchored on pin ids.
#  - a longitude/latitude pair becomes one Coordinate pin; inputs fed by a Coordinate node (NTS), outputs read by
#    a Split (NTS), the IOBoxes and links the user placed kept and re-pointed
#  - angles in degrees become cycles (GlobeCamera, FlyTo; IOBoxes feeding them)
#  - Status becomes Error Message (same id, so IOBoxes stay linked) with Success before it
#  - Field Of View -> Vertical Field Of View, Degrees Per Screen -> Turn Per Screen, FlyTo Duration 0 -> 3
# Usage: python tools\migrations\node-round-2-help.py [--dry]   (run once on 2026-12-17; kept as the pattern)
import glob, os, re, sys, random, string
import xml.etree.ElementTree as ET

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "help")
DRY = "--dry" in sys.argv
rnd = random.Random(1217)
# vvvv's shape (tools\New-VLId.ps1): 22 characters, the first in A-V
def new_id(): return rnd.choice('ABCDEFGHIJKLMNOPQRSTUV') + ''.join(rnd.choice(string.ascii_letters + string.digits) for _ in range(21))
def local(tag): return tag.split('}')[-1]

# node -> list of (lon pin, lat pin, new name, kind)
PAIRS = {
    "GlobeCamera": [("Initial Longitude", "Initial Latitude", "Initial Center", "in")],
    "CenterOn": [("Longitude", "Latitude", "Center", "in")],
    "FlyTo": [("Longitude", "Latitude", "Center", "in")],
    "GroundHeight": [("Longitude", "Latitude", "Coordinate", "in")],
    "GlobePositionComponent": [("Longitude", "Latitude", "Coordinate", "in")],
    "ToGlobe": [("Longitude", "Latitude", "Coordinate", "in")],
    "GlobeToScreen": [("Longitude", "Latitude", "Coordinate", "in")],
    "ScreenToGlobe": [("Longitude", "Latitude", "Coordinate", "out")],
    "Pick": [("Longitude", "Latitude", "Coordinate", "out")],
    "FromGlobe": [("Longitude", "Latitude", "Coordinate", "out")],
    "GlobeViewInfo": [("Center Longitude", "Center Latitude", "Center", "out")],
}
ANGLES = {"GlobeCamera": ["Initial Heading", "Initial Tilt", "Max Tilt"], "FlyTo": ["Heading", "Tilt"]}
RENAMES = {("GlobeCamera", "Field Of View"): "Vertical Field Of View",
           ("DragRotate", "Degrees Per Screen"): "Turn Per Screen"}
STATUS = {"GlobeWindow", "Globe", "VectorTiles", "TileCache"}

def cycles(v):
    x = float(v) / 360
    s = f"{x:.4f}".rstrip('0').rstrip('.')
    return s if s not in ("-0", "") else "0"

NTS_DEP = '  <NugetDependency Id="{id}" Location="VL.NetTopologySuite" Version="0.0.10-alpha" />'

def coordinate_node(nid, x, y, xid, yid, rid, xdv, ydv, ind):
    def pin(pid, name, dv):
        if dv is None:
            return f'{ind}  <Pin Id="{pid}" Name="{name}" Kind="InputPin" />'
        return (f'{ind}  <Pin Id="{pid}" Name="{name}" Kind="InputPin" DefaultValue="{dv}">\n'
                f'{ind}    <p:TypeAnnotation LastCategoryFullName="Primitive" LastDependency="VL.CoreLib.vl">\n'
                f'{ind}      <Choice Kind="TypeFlag" Name="Float64" />\n'
                f'{ind}    </p:TypeAnnotation>\n{ind}  </Pin>')
    return "\n".join([
        f'{ind}<Node Bounds="{x},{y},80,19" Id="{nid}">',
        f'{ind}  <p:NodeReference LastCategoryFullName="NetTopologySuite.Geometry" LastDependency="VL.NetTopologySuite.vl">',
        f'{ind}    <Choice Kind="NodeFlag" Name="Node" Fixed="true" />',
        f'{ind}    <Choice Kind="OperationCallFlag" Name="Coordinate" />',
        f'{ind}    <PinReference Kind="InputPin" Name="X" />',
        f'{ind}    <PinReference Kind="InputPin" Name="Y" />',
        f'{ind}  </p:NodeReference>',
        pin(xid, "X", xdv), pin(yid, "Y", ydv),
        f'{ind}  <Pin Id="{rid}" Name="Result" Kind="OutputPin" />',
        f'{ind}</Node>'])

def split_node(nid, x, y, cid, xid, yid, zid, ind):
    return "\n".join([
        f'{ind}<Node Bounds="{x},{y},65,19" Id="{nid}">',
        f'{ind}  <p:NodeReference LastCategoryFullName="NetTopologySuite.Geometry" LastDependency="VL.NetTopologySuite.vl">',
        f'{ind}    <Choice Kind="NodeFlag" Name="Node" Fixed="true" />',
        f'{ind}    <Choice Kind="OperationCallFlag" Name="Split" />',
        f'{ind}  </p:NodeReference>',
        f'{ind}  <Pin Id="{cid}" Name="Coordinate" Kind="InputPin" />',
        f'{ind}  <Pin Id="{xid}" Name="X" Kind="OutputPin" />',
        f'{ind}  <Pin Id="{yid}" Name="Y" Kind="OutputPin" />',
        f'{ind}  <Pin Id="{zid}" Name="Z" Kind="OutputPin" />',
        f'{ind}</Node>'])

def pin_re(pid):
    # a Pin element by id, self-closing or with children (a Pin never holds a Pin)
    return re.compile(r'[ \t]*<Pin Id="' + pid + r'"[^>]*?(?:/>|>.*?</Pin>)\n', re.S)

def migrate(path):
    raw = open(path, encoding='utf-8-sig', newline='').read()
    crlf = '\r\n' in raw
    s = raw.replace('\r\n', '\n')
    root = ET.fromstring(s)
    log = []

    # every element's box, for placing new nodes where nothing is
    boxes = []
    for e in root.iter():
        b = e.get("Bounds")
        if b and local(e.tag) in ("Node", "Pad"):
            v = [float(t) for t in b.split(",")]
            if len(v) == 2: v += [60, 15]
            boxes.append(v)
    def free(x, y, w=80, h=19):
        return all(x + w + 6 < bx or bx + bw + 6 < x or y + h + 4 < by or by + bh + 4 < y for bx, by, bw, bh in boxes)
    def place(x, y, cands, w=80):
        for dx, dy in cands:
            if free(x + dx, y + dy, w):
                boxes.append([x + dx, y + dy, w, 19]); return int(x + dx), int(y + dy)
        dx, dy = cands[0]; boxes.append([x + dx, y + dy, w, 19]); return int(x + dx), int(y + dy)

    links = [(l.get("Id"), l.get("Ids").split(",")) for l in root.iter() if local(l.tag) == "Link"]
    pads = {p.get("Id"): p for p in root.iter() if local(p.tag) == "Pad"}
    # the indentation of a node's siblings, read from the text
    def indent_of(node_id):
        m = re.search(r'\n([ \t]*)<Node [^>]*Id="' + node_id + '"', s)
        return m.group(1)
    def node_end(node_id):
        # the text position after the node's closing tag (nodes in a canvas do not nest in help patches; a region's
        # inner nodes are deeper, found by counting)
        m = re.search(r'\n[ \t]*<Node [^>]*Id="' + node_id + '"[^>]*>', s)
        i, depth = m.end(), 1
        for t in re.finditer(r'<Node[ >]|</Node>|<Node [^>]*/>', s[i:]):
            if t.group(0) == '</Node>': depth -= 1
            elif t.group(0).endswith('/>'): continue
            else: depth += 1
            if depth == 0: return i + t.end()
        raise Exception("unclosed node " + node_id)

    edits = []      # (kind, args) applied in order on text
    new_links = []  # (id, a, b)
    relink = {}     # pin id -> replacement pin id, per link end
    drop_links = set()
    inserts = []    # (after node id, text)
    need_nts = False

    for node in root.iter():
        if local(node.tag) != "Node": continue
        ref = next((c for c in node if local(c.tag) == "NodeReference"), None)
        if ref is None: continue
        names = [c.get("Name") for c in ref.iter() if local(c.tag) == "Choice"]
        name = names[-1] if names else None
        pins = {p.get("Name"): p for p in node if local(p.tag) == "Pin"}
        bv = [float(t) for t in node.get("Bounds").split(",")]
        bx, by, bw, bh = bv if len(bv) == 4 else bv + [80, 19]

        for lon_n, lat_n, new_n, kind in PAIRS.get(name, []):
            lon, lat = pins.get(lon_n), pins.get(lat_n)
            if lon is None and lat is None: continue
            keep = lon if lon is not None else lat
            kid = keep.get("Id")
            ind = indent_of(node.get("Id"))
            edits.append(("replace_pin", kid, f'{ind}  <Pin Id="{kid}" Name="{new_n}" Kind="{"InputPin" if kind == "in" else "OutputPin"}" />\n'))
            other = lat if keep is lon else lon
            if other is not None and other is not keep: edits.append(("remove_pin", other.get("Id")))
            lon_id = lon.get("Id") if lon is not None else None
            lat_id = lat.get("Id") if lat is not None else None
            linked = [l for l in links if lon_id in l[1] or lat_id in l[1]]
            dvs = (lon.get("DefaultValue") if lon is not None else None, lat.get("DefaultValue") if lat is not None else None)
            if kind == "in":
                if not linked and dvs == (None, None):
                    log.append(f"{name}.{new_n}: unconnected"); continue
                nid, xid, yid, rid = new_id(), new_id(), new_id(), new_id()
                x, y = place(bx, by, [(0, -30), (-90, -30), (0, -55), (-90, 0), (-180, -30)])
                inserts.append((node.get("Id"), coordinate_node(nid, x, y, xid, yid, rid, dvs[0], dvs[1], ind)))
                for lid, (a, b) in linked:
                    for end in (a, b):
                        if end == lon_id: relink.setdefault(lid, {})[end] = xid
                        if end == lat_id: relink.setdefault(lid, {})[end] = yid
                new_links.append((new_id(), rid, kid))
                need_nts = True
                log.append(f"{name}.{new_n} <- Coordinate({dvs[0]}, {dvs[1]}) + {len(linked)} links re-pointed")
            else:
                if not linked:
                    log.append(f"{name}.{new_n}: output, unread"); continue
                nid, cid, xid, yid, zid = new_id(), new_id(), new_id(), new_id(), new_id()
                x, y = place(bx, by, [(0, 30), (bw + 10, 30), (0, 55), (bw + 10, 0)], 65)
                inserts.append((node.get("Id"), split_node(nid, x, y, cid, xid, yid, zid, ind)))
                for lid, (a, b) in linked:
                    for end in (a, b):
                        if end == lon_id: relink.setdefault(lid, {})[end] = xid
                        if end == lat_id: relink.setdefault(lid, {})[end] = yid
                new_links.append((new_id(), kid, cid))
                need_nts = True
                log.append(f"{name}.{new_n} -> Split + {len(linked)} links re-pointed")

        for a_n in ANGLES.get(name, []):
            p = pins.get(a_n)
            if p is None: continue
            if p.get("DefaultValue") is not None:
                edits.append(("attr", p.get("Id"), "DefaultValue", cycles(p.get("DefaultValue"))))
                log.append(f"{name}.{a_n} {p.get('DefaultValue')} -> {cycles(p.get('DefaultValue'))}")
            for lid, (a, b) in links:
                o = b if a == p.get("Id") else a if b == p.get("Id") else None
                if o in pads and pads[o].get("Value") not in (None, ""):
                    edits.append(("pad", o, cycles(pads[o].get("Value"))))
                    log.append(f"{name}.{a_n} IOBox {pads[o].get('Value')} -> {cycles(pads[o].get('Value'))}")
        if name == "FlyTo" and "Duration" in pins and pins["Duration"].get("DefaultValue") in ("0", "0.0"):
            edits.append(("attr", pins["Duration"].get("Id"), "DefaultValue", "3"))
            log.append("FlyTo.Duration 0 -> 3 (0 jumps now)")
        for (nn, old), new in RENAMES.items():
            if nn == name and old in pins:
                edits.append(("rename", pins[old].get("Id"), new)); log.append(f"{name}.{old} -> {new}")
        if name in STATUS and "Status" in pins:
            sid = pins["Status"].get("Id")
            ind = indent_of(node.get("Id"))
            edits.append(("rename", sid, "Error Message"))
            edits.append(("before_pin", sid, f'{ind}  <Pin Id="{new_id()}" Name="Success" Kind="OutputPin" />\n'))
            log.append(f"{name}.Status -> Success + Error Message")

    if not log: return None
    # text edits
    for e in edits:
        if e[0] in ("replace_pin", "remove_pin", "before_pin"):
            r = pin_re(e[1]); m = r.search(s); assert m, (path, e)
            if e[0] == "replace_pin": s = s[:m.start()] + e[2] + s[m.end():]
            elif e[0] == "remove_pin": s = s[:m.start()] + s[m.end():]
            else: s = s[:m.start()] + e[2] + s[m.start():]
        elif e[0] in ("attr", "rename"):
            m = re.search(r'<Pin Id="' + e[1] + r'"[^>]*>', s); assert m, (path, e)
            tag = m.group(0)
            if e[0] == "attr": new = re.sub(e[2] + r'="[^"]*"', f'{e[2]}="{e[3]}"', tag)
            else: new = re.sub(r'Name="[^"]*"', f'Name="{e[2]}"', tag, count=1)
            s = s[:m.start()] + new + s[m.end():]
        elif e[0] == "pad":
            m = re.search(r'<Pad Id="' + e[1] + r'"[^>]*>', s); assert m, (path, e)
            s = s[:m.start()] + re.sub(r'Value="[^"]*"', f'Value="{e[2]}"', m.group(0)) + s[m.end():]
    for after, text in inserts:
        i = node_end(after)
        s = s[:i] + "\n" + text + s[i:]
    for lid, ends in relink.items():
        m = re.search(r'<Link Id="' + lid + r'" Ids="([^"]*)"', s); assert m, (path, lid)
        a, b = m.group(1).split(",")
        a, b = ends.get(a, a), ends.get(b, b)
        s = s[:m.start(1)] + f"{a},{b}" + s[m.end(1):]
    if new_links:
        # after the last Link of the canvas the new nodes sit in: the top patch's last <Link>
        last = list(re.finditer(r'\n([ \t]*)<Link [^\n]*/>', s))
        # choose the link list that belongs to the document's main canvas: the one with the shallowest indent
        ind = min((m.group(1) for m in last), key=len)
        pos = [m for m in last if m.group(1) == ind][-1].end()
        s = s[:pos] + "".join(f'\n{ind}<Link Id="{i}" Ids="{a},{b}" />' for i, a, b in new_links) + s[pos:]
    if need_nts and 'Location="VL.NetTopologySuite"' not in s:
        m = list(re.finditer(r'\n  <NugetDependency [^\n]*/>', s))[-1]
        s = s[:m.end()] + "\n" + NTS_DEP.format(id=new_id()) + s[m.end():]
        log.append("+ VL.NetTopologySuite dependency")
    ET.fromstring(s)   # still XML
    if not DRY:
        out = s.replace('\n', '\r\n') if crlf else s
        bom = raw.startswith('\ufeff') or open(path, 'rb').read(3) == b'\xef\xbb\xbf'
        open(path, 'w', encoding='utf-8-sig' if bom else 'utf-8', newline='').write(out)
    return log

for f in sorted(glob.glob(os.path.join(ROOT, "**", "*.vl"), recursive=True)):
    r = migrate(f)
    if r:
        print("==", os.path.relpath(f, ROOT))
        for l in r: print("   ", l)
