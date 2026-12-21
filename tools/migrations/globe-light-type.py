"""GlobeLight (2026-12-21, docs/DESIGN-NODES-3.md): run once from the repository's root, after environment-pin.py.

VL.Globe.vl: GlobeWindow's Environment goes to its Globe node's new Environment pin, no longer into the RootScene
(Child 5 removed): Globe hangs the light under its own entity and lights the buildings by it alone.
Help patches: SunLight's and DirectionalLight's output is Light (a GlobeLight), was Entity; the pin keeps its id, so
its link to Environment stays.
"""
import glob, os, random, re, string

random.seed(202612212)
ALPHA = string.ascii_letters + string.digits
def new_id(): return random.choice('ABCDEFGHIJKLMNOPQRSTUV') + ''.join(random.choice(ALPHA) for _ in range(21))
def load(p):
    raw = open(p, 'rb').read()
    return raw.decode('utf-8-sig'), raw.startswith(b'\xef\xbb\xbf')
def save(p, s, bom): open(p, 'wb').write((b'\xef\xbb\xbf' if bom else b'') + s.encode('utf-8'))
def once(s, old, new):
    assert s.count(old) == 1, (old[:90], s.count(old))
    return s.replace(old, new)

p = 'VL.Globe.vl'
s, bom = load(p)
nl = '\r\n' if '\r\n' in s else '\n'
env_pin, child5 = 'I543xZy6uBJR1zpTtKu9JN', 'K0miL0SqIi5B8YxyUnVq8n'
s = re.sub(r'[ \t]*<Pin Id="' + child5 + r'" Name="Child 5" Kind="InputPin" />\r?\n', '', s, count=1)
link = re.search(r'([ \t]*)<Link Id="([^"]+)" Ids="' + env_pin + ',' + child5 + r'" IsHidden="true" />', s)
globe_env = new_id()
s = s.replace(link.group(0), f'{link.group(1)}<Link Id="{link.group(2)}" Ids="{env_pin},{globe_env}" IsHidden="true" />')
s = once(s, '<Pin Id="GjdEP0smYdX2Bsu7edmvH3" Name="Terrain" Kind="InputPin" />',
         '<Pin Id="GjdEP0smYdX2Bsu7edmvH3" Name="Terrain" Kind="InputPin" />' + nl +
         '              <Pin Id="' + globe_env + '" Name="Environment" Kind="InputPin" />')
save(p, s, bom)
print('VL.Globe.vl: Environment -> Globe.Environment', globe_env)

for p in glob.glob(os.path.join('help', '**', '*.vl'), recursive=True):
    s, bom = load(p)
    n = 0
    for name in ('SunLight', 'DirectionalLight'):
        for m in list(re.finditer(r'<Choice Kind="ProcessAppFlag" Name="' + name + r'" />', s)):
            end = s.index('</Node>', m.end())
            block = s[m.end():end]
            fixed = block.replace('Name="Entity" Kind="OutputPin"', 'Name="Light" Kind="OutputPin"')
            if fixed != block:
                s = s[:m.end()] + fixed + s[end:]
                n += 1
    if n:
        save(p, s, bom)
        print(f'{os.path.basename(p)}: {n} light output(s) renamed')
