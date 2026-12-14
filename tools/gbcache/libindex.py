"""Index the asset paths of every Strive mod pak in Config.json -> libindex.json (read-only on the library)."""
import json, os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), 'pakscan'))
from pakindex import list_pak

# The Unverum install folder (Tools/gbcache is two levels below it), or the first argument
ROOT = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.dirname(HERE))
OUT = os.path.join(HERE, 'libindex.json')

def norm(mount, f):
    p = (mount + f).replace('\\', '/')
    while p.startswith('../'):
        p = p[3:]
    return p.lstrip('/')

def main():
    cfg = json.load(open(os.path.join(ROOT, 'Config.json'), encoding='utf-8'))
    ml = cfg['Configs']['Guilty Gear -Strive-']['ModList']
    out = []
    for prio, m in enumerate(ml):
        paks = []
        for pak, on in m['paks'].items():
            ent = dict(pak=pak, on=on)
            try:
                if pak.lower().endswith('.pak'):
                    r = list_pak(pak)
                    ent.update(encrypted=r['encrypted'], files=[norm(r['mount'], f) for f in r['files']])
                else:
                    ent.update(files=[], note='not a .pak')
            except Exception as e:
                ent.update(error=repr(e), files=[])
            paks.append(ent)
        out.append(dict(name=m['name'], enabled=m['enabled'], prio=prio, paks=paks))
    json.dump(out, open(OUT, 'w', encoding='utf-8'), indent=1)
    errs = [(m['name'], p['pak'], p.get('error') or p.get('note') or 'encrypted')
            for m in out for p in m['paks'] if p.get('error') or p.get('note') or p.get('encrypted')]
    print(len(out), 'mods,', sum(len(m['paks']) for m in out), 'paks;', len(errs), 'problems')
    for e in errs:
        print(' ', *e)

if __name__ == '__main__':
    main()
