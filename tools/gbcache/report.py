"""Gap report for one Strive character: empty slots + GameBanana candidates that fill them
without overwriting an ENABLED mod. Reads libindex.json (run libindex.py first) and gbcache.sqlite.

  python -I report.py MAY            -> prints a summary, writes report_MAY.md
"""
import collections, json, os, re, sqlite3, sys
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from strive import classify, ignored, loads, norm, PARTS, SLOTS  # noqa: E402
from gbcache import CHAR2CAT, DB  # noqa: E402

NEEDS_RE = re.compile(r'\b(requires?|required|needs?|dependenc\w*|base (mod|pak|file)|must (have|install|use)|'
                      r'install\w* .{0,30}first|only works? with|made for .{0,40}mod)\b', re.I)


def library():
    lib = json.load(open(os.path.join(HERE, 'libindex.json'), encoding='utf-8'))
    enabled, alt = {}, collections.defaultdict(set)
    cov = collections.defaultdict(lambda: dict(slots={}, parts=collections.defaultdict(list), base=[]))
    for m in lib:
        for p in m['paks']:
            if not p['on']:
                continue
            for f in p['files']:
                if ignored(f) or not loads(f):
                    continue
                k = norm(f).lower()
                if m['enabled']:
                    enabled.setdefault(k, m['name'])
                    c, t, d = classify(f)
                    c = c or 'META'
                    if t == 'slot':
                        cov[c]['slots'].setdefault(d.rstrip('*'), set()).add(m['name'])
                    elif t == 'base':
                        cov[c]['base'].append(m['name'])
                    elif m['name'] not in cov[c]['parts'][t]:
                        cov[c]['parts'][t].append(m['name'])
                else:
                    alt[k].add(m['name'])
    return enabled, alt, cov


def analyse_pak(assets, char, enabled, alt):
    touched = collections.defaultdict(set)    # char -> tags
    slots = collections.defaultdict(set)      # char -> slots
    conflicts, alt_conf = set(), set()
    dead = 0
    for a in assets:
        if ignored(a):
            continue
        if not loads(a):
            dead += 1
            continue
        c, t, d = classify(a)
        c = c or 'META'
        if t == 'slot':
            slots[c].add(d.rstrip('*'))
        elif t == 'base':
            slots[c].add('base')
        else:
            touched[c].add(t)
        k = a.lower()
        if k in enabled:
            conflicts.add(enabled[k])
        if k in alt:
            alt_conf |= alt[k]
    return dict(slots={c: sorted(s) for c, s in slots.items()}, parts={c: sorted(s) for c, s in touched.items()},
                conflicts=sorted(conflicts), alt_conflicts=sorted(alt_conf), dead=dead)


def fmt_touch(r):
    bits = []
    for c in sorted(set(r['slots']) | set(r['parts'])):
        s = r['slots'].get(c, [])
        p = r['parts'].get(c, [])
        txt = []
        if 'base' in s:
            txt.append('ALL slots (Material/Base)')
        sl = [x for x in s if x != 'base']
        if sl:
            txt.append('slot ' + ','.join(sl))
        if p:
            txt.append('+'.join(p))
        bits.append('%s: %s' % (c, ' '.join(txt)))
    return '; '.join(bits) or 'nothing that loads'


def main(char):
    sys.stdout.reconfigure(encoding='utf-8')
    char = char.upper()
    enabled, alt, cov = library()
    mine = cov[char]
    empty = [s for s in SLOTS if s not in mine['slots']]
    has = {p: mine['parts'].get(p, []) for p in PARTS}
    con = sqlite3.connect(DB)
    cat = CHAR2CAT[char]
    mods = con.execute('select id,name,submitter,date_updated,url,preview,description,nsfw from mods where cat_id=? and coalesce(status, \'live\')=\'live\' order by date_updated desc', (cat,)).fetchall()
    out = []
    unindexed = 0
    for mid, name, sub, upd, url, prev, desc, nsfw in mods:
        files = con.execute('select id,name,size,description from files where mod_id=? and archived=0 and removed_at is null', (mid,)).fetchall()
        ex = con.execute('select requirements,text from extra where mod_id=?', (mid,)).fetchone()
        text = (desc or '') + ' ' + (ex[1] if ex else '')
        reqs = json.loads(ex[0]) if ex and ex[0] else []
        need = [m.group(0) for m in NEEDS_RE.finditer(re.sub('<[^>]+>', ' ', text))]
        rows = []
        for fid, fname, size, fdesc in files:
            paks = con.execute('select pak,assets,error,encrypted from pakindex where file_id=?', (fid,)).fetchall()
            if not paks:
                unindexed += 1
                continue
            for pak, assets, err, enc in paks:
                if err or enc:
                    rows.append(dict(file=fname, fid=fid, pak=pak, error=err or 'encrypted'))
                    continue
                r = analyse_pak(json.loads(assets), char, enabled, alt)
                gap_slots = [s for s in r['slots'].get(char, []) if s in empty]
                fills = []
                if gap_slots:
                    fills.append('slot ' + ','.join(gap_slots))
                if 'base' in r['slots'].get(char, []):
                    fills.append('all-colors recolor')
                for p in ('body', 'head', 'hat', 'weapon', 'fx', 'voice', 'bgm'):
                    if p in r['parts'].get(char, []) and not has[p]:
                        fills.append(p)
                rows.append(dict(file=fname, fid=fid, fdesc=fdesc, pak=pak, fills=fills, **r))
        if not rows:
            continue
        # a colour-only pak in a mod that also ships mesh paks probably needs that mesh pak
        mesh_paks = [r for r in rows if any(t in ('body', 'head', 'hat', 'mesh') for t in r.get('parts', {}).get(char, []))]
        for r in rows:
            if 'slots' in r and mesh_paks and r not in mesh_paks and not r['parts'].get(char):
                r['needs_mesh'] = True
        out.append(dict(id=mid, name=name, sub=sub, url=url, preview=prev, nsfw=nsfw, need=need, reqs=reqs, rows=rows))

    good = [m for m in out if any(r.get('fills') and not r['conflicts'] for r in m['rows'])]
    lines = ['# %s gap report' % char, '',
             '**Enabled slots taken:** ' + (', '.join(sorted(mine['slots'])) or 'none'),
             '', '**Empty slots (01-16):** ' + (', '.join(empty) or 'none'), '']
    for p in PARTS:
        lines.append('- %s: %s' % (p, ', '.join(has[p]) if has[p] else '**none enabled**'))
    if mine['base']:
        lines.append('- all-colors (Material/Base): ' + ', '.join(mine['base']))
    lines += ['', 'Catalogue: %d mods in category; %d indexed; %d non-archived files not indexed yet.' % (len(mods), len(out), unindexed), '',
              '## Candidates that fill a gap with no conflict (%d)' % len(good), '']

    def block(m, only_ok):
        L = ['### [%s](%s)%s' % (m['name'], m['url'], ' (NSFW)' if m['nsfw'] else ''),
             'by %s · preview: %s' % (m['sub'], m['preview'] or 'none')]
        if m['reqs']:
            L.append('- **GameBanana requirements:** %s' % m['reqs'])
        if m['need']:
            L.append('- **Description mentions:** ' + '; '.join(sorted(set(n.lower() for n in m['need']))[:5]))
        for r in m['rows']:
            if 'error' in r:
                L.append('- `%s` %s: %s' % (r['file'], r['pak'], r['error']))
                continue
            if only_ok and not (r['fills'] and not r['conflicts']):
                continue
            flag = []
            if r['conflicts']:
                flag.append('CONFLICTS with enabled: ' + ', '.join(r['conflicts']))
            if r['alt_conflicts']:
                flag.append('overlaps disabled alternate: ' + ', '.join(r['alt_conflicts']))
            if r.get('needs_mesh'):
                flag.append('colour-only pak in a mod that ships a mesh pak: probably needs it')
            if r['dead']:
                flag.append('%d asset(s) outside RED/ (will not load)' % r['dead'])
            L.append('- `%s` → `%s`: **%s**%s%s' % (
                r['file'], r['pak'], fmt_touch(r),
                ' · fills: ' + ', '.join(r['fills']) if r['fills'] else ' · fills nothing new',
                ' · ' + ' · '.join(flag) if flag else ''))
        return L + ['']

    for m in good:
        lines += block(m, False)
    rest = [m for m in out if m not in good]
    lines += ['## Indexed, but no conflict-free gap fill (%d)' % len(rest), '']
    for m in rest:
        lines += block(m, False)
    path = os.path.join(HERE, 'report_%s.md' % char)
    open(path, 'w', encoding='utf-8').write('\n'.join(lines))
    print('\n'.join(lines[:12 + len(PARTS)]))
    print('%d candidates fill a gap conflict-free; full report: %s' % (len(good), path))


if __name__ == '__main__':
    if len(sys.argv) < 2:
        sys.exit('usage: python -I report.py CHAR   (e.g. MAY)')
    main(sys.argv[1])
