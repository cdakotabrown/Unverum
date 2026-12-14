"""Coverage map of ENABLED Strive mods (from libindex.json) -> coverage.json + printed table."""
import json, os, sys, collections
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from strive import classify, ignored, loads, norm, CODE2CHAR, PARTS, SLOTS

HERE = os.path.dirname(os.path.abspath(__file__))

def summarize(mod):
    """Per-char coverage dict for one mod (all its switched-on paks)."""
    cov = collections.defaultdict(lambda: collections.defaultdict(set))
    for p in mod['paks']:
        if not p['on']:
            continue
        for f in p['files']:
            if ignored(f) or not loads(f):
                continue
            char, tag, det = classify(f)
            cov[char or 'META'][tag].add(det)
    return cov

def main():
    lib = json.load(open(os.path.join(HERE, 'libindex.json'), encoding='utf-8'))
    owner = {}            # enabled asset path (lower) -> mod name
    overlaps = []
    chars = collections.defaultdict(lambda: dict(slots={}, base=[], parts={k: [] for k in PARTS + ['sfx', 'mesh']}, notes=[]))
    alternates = []
    for mod in lib:
        cov = summarize(mod)
        brief = {c: {t: sorted(v) for t, v in d.items()} for c, d in cov.items()}
        if not mod['enabled']:
            alternates.append(dict(name=mod['name'], touches=brief))
            continue
        for p in mod['paks']:
            if not p['on']:
                continue
            for f in p['files']:
                k = norm(f).lower()
                if ignored(f) or not loads(f):
                    continue
                if k in owner and owner[k] != mod['name']:
                    overlaps.append((owner[k], mod['name'], f))
                owner.setdefault(k, mod['name'])
        for c, d in cov.items():
            ch = chars[c]
            for s in d.get('slot', ()):
                ch['slots'].setdefault(s.rstrip('*'), []).append(mod['name'] + (' [Materials/ plural dir]' if s.endswith('*') else ''))
            if 'base' in d:
                ch['base'].append(mod['name'])
            for t in PARTS + ['sfx', 'mesh']:
                if t in d:
                    ch['parts'][t].append(mod['name'])
    json.dump(dict(chars=chars, alternates=alternates, owner=owner, overlaps=overlaps),
              open(os.path.join(HERE, 'coverage.json'), 'w', encoding='utf-8'), indent=1, default=list)
    order = sorted(chars, key=lambda c: (c == 'META', c))
    print('%-10s %-16s %s' % ('CHAR', 'slots 01-16', '  '.join(PARTS) + '  (# = replaced)'))
    for c in order:
        ch = chars[c]
        row = ''.join('#' if s in ch['slots'] else '.' for s in SLOTS)
        extra = sorted(s for s in ch['slots'] if s not in SLOTS)
        parts = '  '.join(('#' if ch['parts'][t] else '-').center(len(t)) for t in PARTS)
        print('%-10s %s %s%s%s' % (c, row, parts, '  base:%d' % len(ch['base']) if ch['base'] else '',
                                   '  extra slots:' + ','.join(extra) if extra else ''))
    print('\nenabled overlaps:', len(overlaps))
    for o in overlaps[:20]:
        print('  ', *o)

if __name__ == '__main__':
    main()
