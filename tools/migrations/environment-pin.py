"""GlobeWindow's Environment pin (2026-12-21, docs/DESIGN-NODES-3.md): run once from the repository's root.

VL.Globe.vl: Update pins in the order Input, Terrain, Scene, Environment, Camera, Title, Background, Enabled; Scene no
longer optional; Environment linked into the window's RootScene as its fifth child.
Help patches: Scene shown on every GlobeWindow; a light (SunLight, DirectionalLight) wired into Scene moves to Environment.
Line endings are kept per file, the BOM kept; every replacement must match exactly once.
"""
import io, glob, os, random, re, string

random.seed(202612211)
ALPHA = string.ascii_letters + string.digits
def new_id(): return random.choice('ABCDEFGHIJKLMNOPQRSTUV') + ''.join(random.choice(ALPHA) for _ in range(21))

def load(p):
    raw = open(p, 'rb').read()
    bom = raw.startswith(b'\xef\xbb\xbf')
    return raw.decode('utf-8-sig'), bom
def save(p, s, bom):
    open(p, 'wb').write((b'\xef\xbb\xbf' if bom else b'') + s.encode('utf-8'))

def once(s, old, new):
    assert s.count(old) == 1, (old[:90], s.count(old))
    return s.replace(old, new)

# --- the definition --------------------------------------------------------------------------------------------------
p = 'VL.Globe.vl'
s, bom = load(p)
nl = '\r\n' if '\r\n' in s else '\n'
m = re.search(r'(<Patch Id="[^"]+" Name="Update" ManuallySortedPins="true">)([\s\S]*?)(</Patch>)', s)
body = m.group(2)
def pin_block(name):
    pm = re.search(r'[ \t]*<Pin Id="[^"]+" Name="' + re.escape(name) + r'" Kind="InputPin"[^>]*?(/>|>[\s\S]*?</Pin>)\r?\n', body)
    assert pm, name
    return pm.group(0)
blocks = {n: pin_block(n) for n in ['Input', 'Terrain', 'Camera', 'Title', 'Background', 'Scene', 'Enabled']}
indent = re.match(r'[ \t]*', blocks['Scene']).group(0)
env_pin = new_id()
blocks['Scene'] = blocks['Scene'].replace(' Visibility="Optional"', '')
blocks['Environment'] = f'{indent}<Pin Id="{env_pin}" Name="Environment" Kind="InputPin" />{nl}'
start = min(body.index(pin_block(n)) for n in ['Input'])
end_enabled = body.index(pin_block('Enabled')) + len(pin_block('Enabled'))
inputs_new = ''.join(blocks[n] for n in ['Input', 'Terrain', 'Scene', 'Environment', 'Camera', 'Title', 'Background', 'Enabled'])
body2 = body[:start] + inputs_new + body[end_enabled:]
s = s[:m.start(2)] + body2 + s[m.end(2):]

child5 = new_id()
s = once(s, '<Pin Id="C57eMcGYfG5dWKorSzBKOo" Name="Child 4" Kind="InputPin" />',
         '<Pin Id="C57eMcGYfG5dWKorSzBKOo" Name="Child 4" Kind="InputPin" />' + nl +
         '              <Pin Id="' + child5 + '" Name="Child 5" Kind="InputPin" />')
s = once(s, '<Link Id="Rlpt6Ia5u2yTfLIRIDobIs" Ids="BkhcgPbNYsum7T136ojfmH,KG0Tjc73RJ3qZLGo8J6zvR" IsHidden="true" />',
         '<Link Id="Rlpt6Ia5u2yTfLIRIDobIs" Ids="BkhcgPbNYsum7T136ojfmH,KG0Tjc73RJ3qZLGo8J6zvR" IsHidden="true" />' + nl +
         re.match(r'[ \t]*', s[s.rfind(nl, 0, s.index('<Link Id="Rlpt6Ia5u2yTfLIRIDobIs"')) + len(nl):]).group(0) +
         '<Link Id="' + new_id() + '" Ids="' + env_pin + ',' + child5 + '" IsHidden="true" />')
s = once(s, 'Scene: Stride entities shown with the globe.',
         'Scene: your own Stride entities - a model, a plane, a particle emitter - stood on the globe with GlobePositionComponent.&#xD;&#xA;'
         'Environment: the light (SunLight, DirectionalLight); without one the buildings have DirectionalLight\'s defaults.')
save(p, s, bom)
print('VL.Globe.vl: Environment', env_pin, 'Child 5', child5)

# --- the help patches ------------------------------------------------------------------------------------------------
LIGHTS = ('SunLight', 'DirectionalLight')
for p in glob.glob(os.path.join('help', '**', '*.vl'), recursive=True):
    s, bom = load(p)
    nl = '\r\n' if '\r\n' in s else '\n'
    sm = re.search(r'([ \t]*)<Pin Id="([^"]+)" Name="Scene" Kind="InputPin"( IsHidden="true")? />', s)
    if not sm: continue
    indent, scene = sm.group(1), sm.group(2)
    line = sm.group(0)
    shown = line.replace(' IsHidden="true"', '')
    env = new_id()
    s = once(s, line, shown + nl + f'{indent}<Pin Id="{env}" Name="Environment" Kind="InputPin" />')
    moved = 0
    for lm in list(re.finditer(r'<Link Id="([^"]+)" Ids="([^",]+),' + scene + '"', s)):
        src = lm.group(2)
        at = s.index(f'Id="{src}"')
        node = s[s.rfind('<Node ', 0, at):at]
        if re.search(r'Name="(' + '|'.join(LIGHTS) + r')" />', node):
            s = once(s, lm.group(0), lm.group(0).replace(',' + scene + '"', ',' + env + '"'))
            moved += 1
    save(p, s, bom)
    print(f'{os.path.basename(p)}: Scene shown, Environment added, {moved} light(s) moved')
