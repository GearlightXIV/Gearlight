"""Cross-check: every Loc.T("key") literal in code has a translation in each Localization/*.json, placeholders match."""
import io, json, re, glob, sys
# CI consoles use cp1252: print texts with arrows / accents without crashing
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

def cs_unescape(s):
    return s.encode('utf-8').decode('unicode_escape').encode('latin-1').decode('utf-8')

keys = {}
for f in glob.glob('**/*.cs', recursive=True):
    if f.endswith('Loc.cs'): continue
    if f.startswith(('obj', 'bin')): continue
    for m in re.finditer(r'Loc\.T\("((?:[^"\\]|\\.)*)"', io.open(f, encoding='utf-8').read()):
        keys.setdefault(cs_unescape(m.group(1)), f)

bad = 0
for lf in sorted(glob.glob('Localization/*.json')):
    d = json.load(io.open(lf, encoding='utf-8'))
    missing = [k for k in keys if k not in d]
    orphan = [k for k in d if not k.startswith('_') and k not in keys]
    holes = lambda s: sorted(re.findall(r'(?<!\{)\{(\d+)(?:[:,][^}]*)?\}', s))
    mismatch = [k for k in keys if k in d and holes(k) != holes(d[k])]
    print(f'{lf}: {len(keys)} keys in code | missing {len(missing)} | orphan {len(orphan)} | placeholder mismatch {len(mismatch)}')
    for k in missing: print('   MISSING:', k[:100], '<-', keys[k])
    for k in mismatch: print('   HOLES:', k[:80], '=>', d[k][:80])
    for k in orphan: print('   ORPHAN:', k[:100])
    bad += len(missing) + len(mismatch)
sys.exit(1 if bad else 0)
