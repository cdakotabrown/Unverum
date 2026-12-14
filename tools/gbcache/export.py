"""Write catalog.json (read by Unverum's Characters tab): one entry per indexed pak of a
current file, with only the assets that load (RED/ cooked assets, no shader/registry filler).
"""
import json, os, re, sqlite3, sys
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from strive import classify, ignored, loads  # noqa: E402
from gbcache import DB  # noqa: E402
from report import NEEDS_RE  # noqa: E402

OUT = os.path.join(HERE, 'catalog.json')


def needs_note(con, mod_id, desc):
    ex = con.execute('select requirements, text from extra where mod_id=?', (mod_id,)).fetchone()
    notes = []
    if ex and ex[0]:
        reqs = json.loads(ex[0])
        if reqs and not (isinstance(reqs[0], list) and reqs[0] and reqs[0][0] == '_error'):
            notes.append('GameBanana requirements: ' + '; '.join(' '.join(map(str, r)) if isinstance(r, list) else str(r) for r in reqs))
    text = re.sub('<[^>]+>', ' ', (desc or '') + ' ' + (ex[1] if ex and ex[1] else ''))
    hits = sorted({m.group(0).lower() for m in NEEDS_RE.finditer(text)})
    if hits:
        notes.append('description mentions: ' + ', '.join(hits[:4]))
    return ' / '.join(notes) or None


def main():
    con = sqlite3.connect(DB)
    rows = con.execute('''select m.id, m.name, m.url, m.preview, m.submitter, m.nsfw, m.description,
                                 f.id, f.name, f.size, f.description, p.pak, p.assets
                          from pakindex p join files f on f.id = p.file_id join mods m on m.id = f.mod_id
                          where f.archived = 0 and f.removed_at is null and coalesce(m.status, 'live') = 'live' and p.error is null and coalesce(p.encrypted, 0) = 0
                                and p.file_date = f.date_added''').fetchall()
    out, needs = [], {}
    for mid, mname, url, prev, sub, nsfw, desc, fid, fname, fsize, fdesc, pak, assets in rows:
        keep = [a for a in json.loads(assets) if loads(a) and not ignored(a)]
        if not any(classify(a)[0] for a in keep):
            continue
        if mid not in needs:
            needs[mid] = needs_note(con, mid, desc)
        out.append(dict(mod_id=mid, file_id=fid, mod=mname, file=fname, size=fsize, file_description=fdesc, pak=pak, url=url, preview=prev,
                        submitter=sub, nsfw=bool(nsfw), needs=needs[mid], assets=keep))
    tmp = OUT + '.tmp'
    with open(tmp, 'w', encoding='utf-8') as f:
        json.dump(out, f, ensure_ascii=False)
    os.replace(tmp, OUT)
    print('exported %d paks from %d mods to %s' % (len(out), len({e['mod_id'] for e in out}), OUT))


if __name__ == '__main__':
    main()
