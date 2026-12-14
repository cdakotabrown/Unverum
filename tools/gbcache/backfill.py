"""Index every Strive skin file, character by character, re-exporting catalog.json as it goes.

  python -I backfill.py            run until done (resumable)
  python -I backfill.py --status   files and GB left per character
  a file named STOP here           stop after the current chunk

Order: MAY, then characters with the fewest enabled slots, then "Several Characters".
Failed files are retried on the next run.
"""
import json, os, sqlite3, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from gbcache import CHAR2CAT, DB  # noqa: E402

PY = [sys.executable, '-I']
CHUNK = 1000
STOP = os.path.join(HERE, 'STOP')


def run(*args):
    r = subprocess.run(PY + [os.path.join(HERE, args[0])] + list(args[1:]), cwd=HERE)
    return r.returncode


def todo(con, cat):
    """(files, bytes) not yet indexed (or failed retryably) for one category."""
    return con.execute('''
        select count(*), coalesce(sum(f.size), 0) from files f join mods m on m.id = f.mod_id
        where m.cat_id = ? and coalesce(m.status, 'live') = 'live' and f.archived = 0 and f.removed_at is null
          and coalesce(f.av, 'clean') = 'clean'
          and not exists (select 1 from pakindex p where p.file_id = f.id and p.file_date = f.date_added and p.md5 is f.md5
                          group by p.file_id having sum(p.error is not null and p.error != 'no .pak in archive') = 0)''',
                       (cat,)).fetchone()


def order():
    """Characters by how empty they are in the user's library."""
    try:
        cov = json.load(open(os.path.join(HERE, 'coverage.json'), encoding='utf-8'))['chars']
    except (OSError, ValueError):
        cov = {}
    def emptiness(char):
        c = cov.get(char, {})
        slots = len([s for s in c.get('slots', {}) if s.isdigit() and int(s) <= 16])
        body = bool(c.get('parts', {}).get('body'))
        return (slots + (4 if body else 0), char)
    # May is the current focus; then the emptiest characters
    chars = sorted((c for c in CHAR2CAT if c not in ('SEVERAL', 'MAY')), key=emptiness)
    return ['MAY'] + chars + ['SEVERAL']


def status(con):
    total_f = total_b = 0
    for char in order():
        f, b = todo(con, CHAR2CAT[char])
        total_f += f
        total_b += b
        print('%-10s %6d files  %7.1f GB left' % (char, f, b / 2 ** 30))
    done = con.execute('select count(distinct file_id) from pakindex').fetchone()[0]
    print('TOTAL      %6d files  %7.1f GB left · %d files indexed so far' % (total_f, total_b / 2 ** 30, done))


def main():
    con = sqlite3.connect(DB, timeout=60)
    if '--status' in sys.argv:
        status(con)
        return
    if os.path.exists(STOP):
        os.remove(STOP)
    start = time.time()
    print('backfill started %s' % time.strftime('%Y-%m-%d %H:%M'), flush=True)
    run('gbcache.py', 'sync')
    for char in order():
        cat = CHAR2CAT[char]
        before = todo(con, cat)
        if before[0] == 0:
            continue
        print('\n=== %s: %d files, %.1f GB' % (char, before[0], before[1] / 2 ** 30), flush=True)
        while True:
            if os.path.exists(STOP):
                print('STOP file found: stopping', flush=True)
                run('export.py')
                return
            left = todo(con, cat)[0]
            if left == 0:
                break
            run('gbcache.py', 'index', '--char', char, '--limit', str(CHUNK), '--yes')
            run('export.py')
            now = todo(con, cat)[0]
            elapsed = (time.time() - start) / 3600
            print('--- %s: %d left (was %d) · %.1f h elapsed' % (char, now, left, elapsed), flush=True)
            if now >= left:
                print('--- %s: no progress, moving on (failures retry next run)' % char, flush=True)
                break
        run('gbcache.py', 'extra', '--char', char, '--indexed')
        run('export.py')
    status(con)
    print('backfill finished in %.1f h' % ((time.time() - start) / 3600), flush=True)


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    main()
