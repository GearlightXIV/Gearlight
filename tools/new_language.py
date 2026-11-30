"""Create Localization/<code>.json for a new UI language, pre-filled with the English texts to translate.

Usage:  python tools/new_language.py fr "Français"
Then translate every value (keys are the pt-BR source texts, keep {0}, {1:N0}, %d, %% and \n as they are),
rebuild, and the language appears in the plugin's language selector automatically.
"""
import io, json, sys, os

if len(sys.argv) < 3:
    raise SystemExit(__doc__)
code, name = sys.argv[1], sys.argv[2]
src = json.load(io.open('Localization/en.json', encoding='utf-8'))
dst_path = f'Localization/{code}.json'
if os.path.exists(dst_path):
    raise SystemExit(f'{dst_path} already exists')
out = {'_language': name, '_code': code}
out.update({k: v for k, v in src.items() if not k.startswith('_')})
io.open(dst_path, 'w', encoding='utf-8', newline='\n').write(json.dumps(out, ensure_ascii=False, indent=2) + '\n')
print(f'Created {dst_path} with {len(out) - 2} texts to translate.')
