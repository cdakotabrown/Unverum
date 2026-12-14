"""Local, read-only catalogue of GameBanana Guilty Gear -Strive- mods (gbcache.sqlite).

  sync                         catalogue every mod (incremental, resumable)
  verify / changes --days N    re-check every mod, log edits and deletions / list them
  trees / extra                archive file trees / requirements and full text
  index --char MAY [--yes]     download archives, extract .pak only, index, delete

Generic User-Agent, no account or cookies. API calls are spaced API_GAP apart. Download
concurrency adapts (--jobs to --max-jobs) and backs off on 429/503. Nothing downloaded is executed.
"""
import argparse, json, os, re, shutil, sqlite3, subprocess, sys, tempfile, time
import urllib.error, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(os.path.dirname(HERE), 'pakscan'))
from pakindex import list_pak  # noqa: E402
from strive import norm  # noqa: E402

DB = os.path.join(HERE, 'gbcache.sqlite')
GAME = 11534
UA = 'Unverum-gbcache/1.0'
API_GAP = 1.5          # seconds between API calls
DL_GAP = 0.2           # seconds between archive download starts
SEVENZIP = next((p for p in (shutil.which('7z'), shutil.which('7zz'), r'C:\Program Files\7-Zip\7z.exe') if p and os.path.exists(p)), None)
MAX_ARCHIVE = 1_500_000_000
LIST_PROPS = ('_idRow,_sName,_sProfileUrl,_aSubmitter,_tsDateUpdated,_tsDateAdded,_aPreviewMedia,'
              '_aCategory,_aRootCategory,_aFiles,_bIsNsfw,_sDescription')

CAT2CHAR = {
    28458: 'ABA', 13038: 'ANJI', 12988: 'ASUKA', 12982: 'AXL', 16001: 'BAIKEN', 22184: 'BEDMAN',
    18447: 'BRIDGET', 12979: 'CHIPP', 26632: 'ELPHELT', 12977: 'FAUST', 13037: 'GIO',
    12990: 'GOLDLEWIS', 12989: 'CHAOS', 13035: 'INO', 12991: 'JACKO', 44350: 'JAM', 24831: 'JOHNNY',
    12973: 'KY', 13096: 'LEO', 38731: 'LUCY', 12966: 'MAY', 13031: 'MILLIA', 12987: 'NAGO',
    13105: 'POT', 32733: 'DIZZY', 52561: 'RAGNA', 12970: 'RAM', 47031: 'ROBOKY', 12967: 'SEVERAL',
    20127: 'SIN', 29578: 'SLAYER', 12976: 'SOL', 16639: 'TESTAMENT', 37071: 'UNIKA', 35914: 'VENOM',
    13068: 'ZATO',
}
CHAR2CAT = {v: k for k, v in CAT2CHAR.items()}

SCHEMA = """
create table if not exists meta(k text primary key, v text);
create table if not exists mods(
  id integer primary key, name text, cat_id integer, cat_name text, root_cat text,
  submitter_id integer, submitter text, date_added integer, date_updated integer,
  nsfw integer, url text, preview text, description text, fetched_at integer);
create table if not exists files(
  id integer primary key, mod_id integer, name text, size integer, date_added integer,
  download_url text, md5 text, archived integer, description text, analysis text, av text,
  tree text, tree_at integer);
create index if not exists files_mod on files(mod_id);
create table if not exists pakindex(
  file_id integer, file_date integer, md5 text, pak text, version integer, encrypted integer,
  assets text, error text, indexed_at integer, primary key(file_id, pak));
create table if not exists extra(mod_id integer primary key, requirements text, text text, fetched_at integer);
create table if not exists history(ts integer, mod_id integer, kind text, detail text);
create index if not exists history_ts on history(ts);
"""

MIGRATIONS = [
    ('mods', 'status', "alter table mods add column status text default 'live'"),
    ('mods', 'status_at', 'alter table mods add column status_at integer'),
    ('files', 'removed_at', 'alter table files add column removed_at integer'),
]

_last_call = [0.0]


def db():
    con = sqlite3.connect(DB, timeout=60)
    con.executescript(SCHEMA)
    for table, column, sql in MIGRATIONS:
        if column not in [r[1] for r in con.execute('pragma table_info(%s)' % table)]:
            con.execute(sql)
    con.commit()
    return con


def log_change(con, mod_id, kind, **detail):
    con.execute('insert into history values(?,?,?,?)', (int(time.time()), mod_id, kind, json.dumps(detail, ensure_ascii=False)))


def meta_get(con, k, d=None):
    r = con.execute('select v from meta where k=?', (k,)).fetchone()
    return r[0] if r else d


def meta_set(con, k, v):
    con.execute('insert or replace into meta values(?,?)', (k, None if v is None else str(v)))


def _open(url, timeout=60):
    req = urllib.request.Request(url, headers={'User-Agent': UA, 'Accept': 'application/json'})
    return urllib.request.urlopen(req, timeout=timeout)


def api(url, tries=6):
    """GET JSON politely: spacing, retries with backoff on 429/5xx/network errors."""
    for attempt in range(tries):
        wait = _last_call[0] + API_GAP - time.time()
        if wait > 0:
            time.sleep(wait)
        _last_call[0] = time.time()
        try:
            with _open(url) as r:
                body = r.read()
                return json.loads(body), dict(r.headers)
        except ValueError:  # empty or non-JSON reply (GameBanana hiccup): retry
            delay = min(120, 5 * 2 ** attempt)
            print('  bad JSON reply, retry in %ds' % delay, flush=True)
            time.sleep(delay)
            continue
        except urllib.error.HTTPError as e:
            if e.code in (429, 500, 502, 503, 504):
                ra = e.headers.get('Retry-After')
                delay = int(ra) if ra and ra.isdigit() else min(120, 5 * 2 ** attempt)
                print('  HTTP %d, retry in %ds' % (e.code, delay), flush=True)
                time.sleep(delay)
                continue
            raise
        except (urllib.error.URLError, TimeoutError, ConnectionError) as e:
            delay = min(120, 5 * 2 ** attempt)
            print('  %s, retry in %ds' % (e, delay), flush=True)
            time.sleep(delay)
    raise RuntimeError('giving up on ' + url)


def preview_of(m):
    for p in m.get('_aPreviewMedia') or []:
        if p.get('_sType') == 'image':
            return '%s/%s' % (p['_sBaseUrl'], p.get('_sFile530') or p['_sFile'])
    return None


WATCHED = ('name', 'cat_id', 'submitter', 'description', 'nsfw')


def upsert_mod(con, m, track=True):
    """Store one listing record; with track, log what changed since the stored copy to history."""
    cat = m.get('_aCategory') or {}
    sub = m.get('_aSubmitter') or {}
    mid = m['_idRow']
    new = dict(name=m.get('_sName'), cat_id=cat.get('_idRow'), cat_name=cat.get('_sName'),
               root_cat=(m.get('_aRootCategory') or {}).get('_sName'), submitter_id=sub.get('_idRow'),
               submitter=sub.get('_sName'), date_added=m.get('_tsDateAdded'), date_updated=m.get('_tsDateUpdated'),
               nsfw=int(bool(m.get('_bIsNsfw'))), url=m.get('_sProfileUrl'), preview=preview_of(m),
               description=m.get('_sDescription'), fetched_at=int(time.time()))
    con.row_factory = sqlite3.Row
    old = con.execute('select * from mods where id=?', (mid,)).fetchone()
    con.row_factory = None
    if track:
        if old is None:
            log_change(con, mid, 'added', name=new['name'], cat=new['cat_name'])
        else:
            diff = {k: [old[k], new[k]] for k in WATCHED if old[k] != new[k]}
            if diff:
                log_change(con, mid, 'changed', **diff)
            if old['status'] not in (None, 'live'):
                log_change(con, mid, 'restored', was=old['status'])
    cols = list(new) + ['id', 'status', 'status_at']
    vals = list(new.values()) + [mid, 'live', old['status_at'] if old is not None and old['status'] == 'live' else int(time.time())]
    con.execute('insert or replace into mods(%s) values(%s)' % (','.join(cols), ','.join('?' * len(cols))), vals)

    seen = set()
    for f in m.get('_aFiles') or []:
        fid = int(f['_idRow'])
        seen.add(fid)
        old_f = con.execute('select date_added, md5, tree, tree_at, removed_at, archived, name from files where id=?', (fid,)).fetchone()
        same = old_f and old_f[0] == f.get('_tsDateAdded') and old_f[1] == f.get('_sMd5Checksum')
        if track and old is not None:
            if old_f is None:
                log_change(con, mid, 'file_added', file_id=fid, file=f.get('_sFile'), size=f.get('_nFilesize'))
            elif not same:
                log_change(con, mid, 'file_changed', file_id=fid, file=f.get('_sFile'))
            elif old_f[4] is not None:
                log_change(con, mid, 'file_restored', file_id=fid, file=f.get('_sFile'))
            elif old_f[5] != int(bool(f.get('_bIsArchived'))) and f.get('_bIsArchived'):
                log_change(con, mid, 'file_archived', file_id=fid, file=f.get('_sFile'))
        con.execute('''insert or replace into files(id, mod_id, name, size, date_added, download_url, md5, archived,
                       description, analysis, av, tree, tree_at, removed_at) values(?,?,?,?,?,?,?,?,?,?,?,?,?,null)''', (
            fid, mid, f.get('_sFile'), f.get('_nFilesize'), f.get('_tsDateAdded'),
            f.get('_sDownloadUrl'), f.get('_sMd5Checksum'), int(bool(f.get('_bIsArchived'))),
            f.get('_sDescription'), f.get('_sAnalysisResult'), f.get('_sAvResult'),
            old_f[2] if same else None, old_f[3] if same else None))
    # files no longer listed are kept, marked removed (their pak index stays as history)
    for fid, fname in con.execute('select id, name from files where mod_id=? and removed_at is null', (mid,)).fetchall():
        if fid not in seen:
            con.execute('update files set removed_at=? where id=?', (int(time.time()), fid))
            if track:
                log_change(con, mid, 'file_removed', file_id=fid, file=fname)


def mark_gone(con, mid, why):
    row = con.execute('select name, status from mods where id=?', (mid,)).fetchone()
    if row and row[1] == 'live':
        con.execute("update mods set status='gone', status_at=? where id=?", (int(time.time()), mid))
        log_change(con, mid, 'gone', name=row[0], why=why)


def cmd_sync(con, args):
    """Walk the listing newest-updated first; stop once past the previous high-water mark."""
    per = 50
    hwm = int(meta_get(con, 'hwm', 0))
    page = int(meta_get(con, 'sync_page', 1))
    new_hwm = int(meta_get(con, 'sync_new_hwm', 0))
    if page > 1:
        print('resuming at page', page)
    n = 0
    while True:
        url = ('https://gamebanana.com/apiv6/Mod/ByGame?_aGameRowIds[]=%d&_csvProperties=%s'
               '&_nPerpage=%d&_sOrderBy=_tsDateUpdated,DESC&_nPage=%d' % (GAME, LIST_PROPS, per, page))
        rows, hdr = api(url)
        total = int(hdr.get('X-GbApi-Metadata_nRecordCount') or hdr.get('x-gbapi-metadata_nrecordcount') or 0)
        if not rows:
            break
        for m in rows:
            upsert_mod(con, m, track=hwm > 0)
            new_hwm = max(new_hwm, m.get('_tsDateUpdated') or 0)
        n += len(rows)
        oldest = min(m.get('_tsDateUpdated') or 0 for m in rows)
        meta_set(con, 'sync_page', page + 1)
        meta_set(con, 'sync_new_hwm', new_hwm)
        con.commit()
        print('page %d/%d  (%d mods, oldest update %s)' % (page, -(-total // per), len(rows),
              time.strftime('%Y-%m-%d', time.localtime(oldest))), flush=True)
        if oldest < hwm or len(rows) < per:
            break
        page += 1
    meta_set(con, 'hwm', new_hwm)
    meta_set(con, 'sync_page', None)
    meta_set(con, 'sync_new_hwm', None)
    meta_set(con, 'last_sync', int(time.time()))
    con.execute("delete from meta where v is null")
    con.commit()
    print('synced %d listing rows; catalogue now has %d mods, %d files' % (
        n, con.execute('select count(*) from mods').fetchone()[0],
        con.execute('select count(*) from files').fetchone()[0]))


def select_mods(con, args):
    q, p = "select id from mods where coalesce(status, 'live')='live'", []
    if getattr(args, 'root', None):
        q += ' and root_cat=?'; p.append(args.root)
    if args.char:
        q += ' and cat_id=?'; p.append(CHAR2CAT[args.char.upper()])
    if args.ids:
        ids = [int(x) for x in args.ids.split(',')]
        q += ' and id in (%s)' % ','.join('?' * len(ids)); p += ids
    return [r[0] for r in con.execute(q + ' order by date_updated desc', p)]


def cmd_trees(con, args):
    mods = select_mods(con, args)
    todo = con.execute('select id, name from files where archived=0 and removed_at is null and tree_at is null and mod_id in (%s)'
                       % ','.join(map(str, mods)) if mods else 'select 1 where 0').fetchall()
    print('%d files need an archive tree (~%.0f min)' % (len(todo), len(todo) * API_GAP / 60))
    for i, (fid, name) in enumerate(todo, 1):
        try:
            d, _ = api('https://gamebanana.com/apiv11/File/%d?_csvProperties=_aArchiveFileTree' % fid)
            tree = d.get('_aArchiveFileTree')
        except urllib.error.HTTPError as e:
            tree = {'_error': e.code}
        con.execute('update files set tree=?, tree_at=? where id=?', (json.dumps(tree), int(time.time()), fid))
        if i % 20 == 0 or i == len(todo):
            con.commit(); print('  %d/%d' % (i, len(todo)), flush=True)
    con.commit()


def tree_names(tree):
    out = []
    def walk(t, pre):
        if isinstance(t, dict):
            for k, v in t.items():
                walk(v, pre + k + '/')
        elif isinstance(t, list):
            for x in t:
                if isinstance(x, (dict, list)):
                    walk(x, pre)
                else:
                    out.append(pre + str(x))
    walk(tree, '')
    return out


ARCH = ('.zip', '.rar', '.7z')


def worth_downloading(tree_json):
    """None = unknown; True if the tree lists a .pak or a nested archive."""
    if not tree_json:
        return None
    t = json.loads(tree_json)
    if not t or (isinstance(t, dict) and '_error' in t):
        return None
    names = [n.lower() for n in tree_names(t)]
    return any(n.endswith('.pak') or n.endswith(ARCH) for n in names)


def index_todo(con, args):
    mods = select_mods(con, args)
    if not mods:
        return []
    rows = con.execute('''select f.id, f.mod_id, f.name, f.size, f.date_added, f.md5, f.download_url, f.tree, f.analysis, f.av
                          from files f join mods m on m.id = f.mod_id
                          where f.archived=0 and f.removed_at is null and f.mod_id in (%s)
                          order by m.date_updated desc, f.date_added desc''' % ','.join(map(str, mods))).fetchall()
    todo = []
    for r in rows:
        # done unless it failed for a reason a retry could fix (an archive with no pak stays done)
        done = con.execute('''select 1 from pakindex where file_id=? and file_date=? and md5 is ?
                              group by file_id having sum(error is not null and error != 'no .pak in archive') = 0''',
                           (r[0], r[4], r[5])).fetchone()
        if done:
            continue
        if worth_downloading(r[7]) is False:
            continue
        if r[9] and r[9] not in ('clean',):
            print('  skip file %d (%s): AV result %s' % (r[0], r[2], r[9]))
            continue
        todo.append(r)
    return todo


def extract_paks(archive, dest, depth=0):
    """Extract only *.pak (and one level of nested archives) with 7-Zip. Nothing is executed."""
    subprocess.run([SEVENZIP, 'x', '-y', '-bso0', '-bsp0', '-o' + dest, archive, '*.pak', '*.zip', '*.rar', '*.7z', '-r'],
                   check=False, stdin=subprocess.DEVNULL, capture_output=True, timeout=600)
    found = []
    for root, _, files in os.walk(dest):
        for fn in files:
            p = os.path.join(root, fn)
            if fn.lower().endswith('.pak'):
                found.append(p)
            elif fn.lower().endswith(ARCH) and depth == 0:
                sub = tempfile.mkdtemp(dir=dest, prefix='nested_')
                found += extract_paks(p, sub, depth + 1)
    return sorted(set(found))


CURL = shutil.which('curl') or shutil.which('curl.exe')


def download(url, path):
    """Download with curl (happy-eyeballs IPv4/IPv6, resumable transfers); urllib stalls ~20 s per file here."""
    if CURL:
        r = subprocess.run([CURL, '-sSL', '--fail', '--retry', '3', '--retry-delay', '5', '--connect-timeout', '30',
                            '--max-time', '1800', '--speed-limit', '1024', '--speed-time', '90', '--max-filesize', str(MAX_ARCHIVE), '-A', UA, '-o', path, url],
                           stdin=subprocess.DEVNULL, capture_output=True, timeout=1900)
        if r.returncode != 0:
            raise RuntimeError('curl exit %d: %s' % (r.returncode, r.stderr.decode('utf-8', 'replace').strip()[:200]))
        return os.path.getsize(path)
    req = urllib.request.Request(url, headers={'User-Agent': UA})
    with urllib.request.urlopen(req, timeout=120) as r, open(path, 'wb') as f:
        n = 0
        while True:
            b = r.read(1 << 20)
            if not b:
                break
            n += len(b)
            if n > MAX_ARCHIVE:
                raise RuntimeError('archive larger than limit')
            f.write(b)
    return n


_start_lock = __import__('threading').Lock()
_last_start = [0.0]


_pause = {'until': 0.0, 'backoff': 60.0}


def _polite_start():
    """Space download starts DL_GAP apart across all workers, and wait out any throttling pause."""
    with _start_lock:
        while True:
            wait = max(_last_start[0] + DL_GAP, _pause['until']) - time.time()
            if wait <= 0:
                break
            time.sleep(min(wait, 5))
        _last_start[0] = time.time()


def _throttled(message):
    """GameBanana pushed back (429/503): pause every worker, doubling up to 15 min."""
    with _start_lock:
        if _pause['until'] > time.time():
            return
        _pause['until'] = time.time() + _pause['backoff']
        print('  throttled (%s): pausing downloads %d s' % (message[:80], _pause['backoff']), flush=True)
        _pause['backoff'] = min(_pause['backoff'] * 2, 900)


def _ok():
    with _start_lock:
        _pause['backoff'] = 60.0


def fetch_and_list(row, base):
    """Worker: download one file, extract its paks, list them. No DB access. -> (rows for pakindex, log line)."""
    fid, mid, name, sz, fdate, md5, url = row[:7]
    work = os.path.join(base, str(fid))
    os.makedirs(work)
    arc = os.path.join(work, 'archive' + os.path.splitext(name or '')[1].lower())
    now = int(time.time())
    try:
        _polite_start()
        t0 = time.time()
        n = download(url, arc)
        dt = max(time.time() - t0, 0.001)
        if sz and n != sz:
            raise RuntimeError('downloaded %d bytes, GameBanana lists %d' % (n, sz))
        paks = extract_paks(arc, os.path.join(work, 'x'))
        rows = []
        if not paks:
            rows.append((fid, fdate, md5, '', None, None, '[]', 'no .pak in archive', now))
        for pk in paks:
            rel = os.path.relpath(pk, os.path.join(work, 'x')).replace('\\', '/')
            try:
                r = list_pak(pk)
                assets = [norm(r['mount'] + f) for f in r['files']]
                rows.append((fid, fdate, md5, rel, r['version'], int(r['encrypted']), json.dumps(assets), None, now))
            except Exception as e:
                rows.append((fid, fdate, md5, rel, None, None, '[]', repr(e), now))
        _ok()
        return rows, '%s (%.1f MB, %.1f MB/s): %d pak(s)' % (name, n / 2 ** 20, n / 2 ** 20 / dt, len(paks))
    except Exception as e:
        if re.search(r'\b(429|503)\b', str(e)):
            _throttled(str(e))
        return [(fid, fdate, md5, '', None, None, '[]', 'download/extract failed: %r' % e, now)], '%s: failed: %s' % (name, e)
    finally:
        shutil.rmtree(work, ignore_errors=True)


class Throttle:
    """Adaptive download concurrency (AIMD): +STEP per window while files/min improves,
    halve on a throttle signal (429/503) or a burst of failures."""
    STEP, WINDOW = 4, 60.0

    def __init__(self, start, ceiling):
        import threading
        self.limit, self.ceiling = start, ceiling
        self.active = 0
        self.cond = threading.Condition()
        self.window_start = time.time()
        self.done = self.failed = 0
        self.best_rate = 0.0
        self.throttle_seen = False
        self.draining = False  # all files started: completions no longer measure capacity

    def acquire(self):
        with self.cond:
            while self.active >= self.limit:
                self.cond.wait(1)
            self.active += 1

    def release(self, ok, throttled):
        with self.cond:
            self.active -= 1
            self.done += 1
            self.failed += 0 if ok else 1
            self.throttle_seen |= throttled
            self.cond.notify_all()

    def tick(self):
        """Called by the main thread; adjusts the limit once per window. Returns a log line or None."""
        with self.cond:
            span = time.time() - self.window_start
            if (span < self.WINDOW or self.draining) and not self.throttle_seen:
                return None
            rate = self.done / span * 60
            old = self.limit
            if self.throttle_seen or (self.done >= 8 and self.failed / self.done > 0.25):
                self.limit = max(4, self.limit // 2)
                why = 'throttled' if self.throttle_seen else '%d/%d failed' % (self.failed, self.done)
            elif rate > self.best_rate * 1.05 and self.limit < self.ceiling:
                self.limit = min(self.ceiling, self.limit + self.STEP)
                why = 'faster'
            else:
                why = 'holding'
            self.best_rate = max(self.best_rate * 0.98, rate)
            self.window_start, self.done, self.failed, self.throttle_seen = time.time(), 0, 0, False
            self.cond.notify_all()
            return '  ~ %.1f files/min at %d parallel -> %d (%s)' % (rate, old, self.limit, why)


def cmd_index(con, args):
    import queue, threading
    todo = index_todo(con, args)
    if args.min_mb:
        todo = sorted((r for r in todo if (r[3] or 0) >= args.min_mb * 2 ** 20), key=lambda r: -(r[3] or 0))
    if args.limit:
        todo = todo[:args.limit]
    if not args.min_mb:
        # a mod's files share one file server: spread parallel downloads across servers
        __import__('random').shuffle(todo)
    size = sum(r[3] or 0 for r in todo)
    start_jobs = max(1, min(args.jobs, args.max_jobs))
    print('%d files to download, %.1f MB total, %d parallel to start (adaptive up to %d)'
          % (len(todo), size / 2 ** 20, start_jobs, args.max_jobs), flush=True)
    if not args.yes:
        print('(dry run: pass --yes to download)')
        return
    base = tempfile.mkdtemp(prefix='gbcache-dl-')
    t0 = time.time()
    gate = Throttle(start_jobs, args.max_jobs)
    results = queue.Queue()

    def worker(row):
        try:
            rows, line = fetch_and_list(row, base)
            ok = not (rows and rows[0][7] and rows[0][7].startswith('download/extract failed'))
            results.put((row, rows, line))
            gate.release(ok, bool(re.search(r'\b(429|503)\b', line)))
        except Exception as e:  # never lose a slot
            results.put((row, [], 'worker error: %r' % e))
            gate.release(False, False)

    def feeder():
        for row in todo:
            gate.acquire()
            threading.Thread(target=worker, args=(row,), daemon=True).start()
        gate.draining = True

    threading.Thread(target=feeder, daemon=True).start()
    try:
        for i in range(1, len(todo) + 1):
            while True:
                try:
                    row, rows, line = results.get(timeout=5)
                    break
                except queue.Empty:
                    msg = gate.tick()
                    if msg:
                        print(msg, flush=True)
            # all DB writes stay on this thread
            if rows:
                con.execute('delete from pakindex where file_id=?', (row[0],))
                con.executemany('insert or replace into pakindex values(?,?,?,?,?,?,?,?,?)', rows)
                con.commit()
            print('[%d/%d] mod %d file %d %s' % (i, len(todo), row[1], row[0], line), flush=True)
            msg = gate.tick()
            if msg:
                print(msg, flush=True)
    finally:
        shutil.rmtree(base, ignore_errors=True)
    print('done in %.1f min (%.1f files/min)' % ((time.time() - t0) / 60, len(todo) / max((time.time() - t0) / 60, 0.01)))


def cmd_extra(con, args):
    """Requirements + full text for selected mods (apiv11 ProfilePage), for 'needs another mod' flags."""
    mods = select_mods(con, args)
    if getattr(args, 'indexed', False):
        have = {r[0] for r in con.execute('select distinct f.mod_id from pakindex p join files f on f.id = p.file_id')}
        mods = [m for m in mods if m in have]
    mods = [m for m in mods
            if not con.execute('select 1 from extra e join mods m on m.id=e.mod_id where e.mod_id=? and e.fetched_at>=m.date_updated', (m,)).fetchone()]
    print('%d mods need requirements (~%.0f min)' % (len(mods), len(mods) * API_GAP / 60))
    for i, mid in enumerate(mods, 1):
        try:
            d, _ = api('https://gamebanana.com/apiv11/Mod/%d/ProfilePage' % mid)
            req, text = d.get('_aRequirements') or [], d.get('_sText') or ''
        except urllib.error.HTTPError as e:
            req, text = [['_error', e.code]], ''
        con.execute('insert or replace into extra values(?,?,?,?)', (mid, json.dumps(req), text, int(time.time())))
        if i % 20 == 0:
            con.commit()
    con.commit()


def cmd_verify(con, args):
    """Re-read every live mod through Mod/Multi (20 per request, as Unverum's update check does):
    refreshes changed mods and marks ones GameBanana no longer returns as gone."""
    q = "select id from mods where status='live'" + (' and cat_id=%d' % CHAR2CAT[args.char.upper()] if args.char else '')
    ids = [r[0] for r in con.execute(q + ' order by id')]
    print('verifying %d mods (~%.0f min)' % (len(ids), -(-len(ids) // 20) * API_GAP / 60), flush=True)
    for i in range(0, len(ids), 20):
        batch = ids[i:i + 20]
        while batch:
            url = 'https://gamebanana.com/apiv6/Mod/Multi?_csvProperties=%s&_csvRowIds=%s' % (LIST_PROPS, ','.join(map(str, batch)))
            try:
                rows, _ = api(url)
            except urllib.error.HTTPError as e:
                body = e.read().decode('utf-8', 'replace')
                m = re.search(r'Mod\.(\d+)', body) if 'NO_SUCH_RECORD' in body else None
                if e.code == 400 and m and int(m.group(1)) in batch:
                    mark_gone(con, int(m.group(1)), 'NO_SUCH_RECORD')
                    batch.remove(int(m.group(1)))
                    continue
                raise
            got = set()
            for m in rows or []:
                if m and m.get('_idRow'):
                    got.add(m['_idRow'])
                    upsert_mod(con, m, track=True)
            for mid in batch:
                if mid not in got:
                    mark_gone(con, mid, 'not returned')
            break
        con.commit()
        if (i // 20) % 25 == 0:
            print('  %d/%d' % (min(i + 20, len(ids)), len(ids)), flush=True)
    meta_set(con, 'last_verify', int(time.time()))
    con.commit()


def cmd_changes(con, args):
    """Triage list: what changed on GameBanana in the last --days days."""
    since = int(time.time() - (args.days or 7) * 86400)
    rows = con.execute('''select h.ts, h.mod_id, h.kind, h.detail, m.name, m.cat_name from history h
                          left join mods m on m.id = h.mod_id where h.ts >= ? order by h.ts''', (since,)).fetchall()
    counts = {}
    for ts, mid, kind, detail, name, cat in rows:
        counts[kind] = counts.get(kind, 0) + 1
        d = json.loads(detail)
        if kind == 'changed' and 'description' in d:
            d['description'] = '(edited)'
        print('%s  %-13s %-28s %s  %s' % (time.strftime('%Y-%m-%d', time.localtime(ts)), kind, (cat or '')[:28],
                                         name, json.dumps(d, ensure_ascii=False)[:160]))
    print('\n' + ', '.join('%s: %d' % kv for kv in sorted(counts.items())) if counts else 'no changes')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('cmd', choices=['sync', 'trees', 'index', 'extra', 'verify', 'changes'])
    ap.add_argument('--days', type=float, help='changes: how far back')
    ap.add_argument('--root', help="only mods in this root category, e.g. Skins")
    ap.add_argument('--indexed', action='store_true', help='extra: only mods with indexed paks')
    ap.add_argument('--char')
    ap.add_argument('--ids')
    ap.add_argument('--limit', type=int)
    ap.add_argument('--min-mb', type=float, help='index: only files at least this big, biggest first')
    ap.add_argument('--yes', action='store_true')
    ap.add_argument('--jobs', type=int, default=8, help='index: parallel downloads to start with')
    ap.add_argument('--max-jobs', type=int, default=32, help='index: adaptive ceiling for parallel downloads')
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')
    con = db()
    dict(sync=cmd_sync, trees=cmd_trees, index=cmd_index, extra=cmd_extra, verify=cmd_verify, changes=cmd_changes)[a.cmd](con, a)


if __name__ == '__main__':
    main()
