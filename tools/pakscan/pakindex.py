"""Minimal UE4 .pak index reader (file list only, read-only)."""
import struct, os

MAGIC = 0x5A6F12E1


class PakError(Exception):
    pass


def _read_fstring(buf, pos):
    (n,) = struct.unpack_from('<i', buf, pos)
    pos += 4
    if n == 0:
        return '', pos
    if n < 0:  # UTF-16
        n = -n
        if n > 4096:
            raise PakError('bad fstring len')
        s = buf[pos:pos + 2 * n].decode('utf-16-le', 'replace')
        return s.rstrip('\x00'), pos + 2 * n
    if n > 4096:
        raise PakError('bad fstring len')
    s = buf[pos:pos + n].decode('utf-8', 'replace')
    return s.rstrip('\x00'), pos + n


def read_footer(f, fsize):
    tail_len = min(fsize, 1024)
    f.seek(fsize - tail_len)
    tail = f.read(tail_len)
    m = struct.pack('<I', MAGIC)
    idx = tail.rfind(m)
    # walk back to find a plausible footer: magic, version, offset, size
    while idx >= 0:
        ver, ioff, isize = struct.unpack_from('<iqq', tail, idx + 4)
        if 1 <= ver <= 12 and 0 <= ioff < fsize and 0 < isize <= fsize:
            encrypted = tail[idx - 1] if idx >= 1 else 0
            return ver, ioff, isize, bool(encrypted == 1)
        idx = tail.rfind(m, 0, idx)
    raise PakError('no pak footer magic')


def _skip_entry(buf, pos, ver, cm_size):
    pos += 24  # offset, size, usize
    if ver < 8:
        (cm,) = struct.unpack_from('<i', buf, pos); pos += 4
    else:
        if cm_size == 1:
            cm = buf[pos]; pos += 1
        else:
            (cm,) = struct.unpack_from('<I', buf, pos); pos += 4
    if ver == 1:
        pos += 8  # timestamp
    pos += 20  # sha1
    if ver >= 3:
        if cm != 0:
            (nb,) = struct.unpack_from('<I', buf, pos); pos += 4
            if nb > 1_000_000:
                raise PakError('bad block count')
            pos += 16 * nb
        pos += 1 + 4  # encrypted flag, block size
    return pos


def _parse_legacy(buf, ver, cm_size):
    mount, pos = _read_fstring(buf, 0)
    (count,) = struct.unpack_from('<i', buf, pos); pos += 4
    if count < 0 or count > 1_000_000:
        raise PakError('bad entry count')
    names = []
    for _ in range(count):
        name, pos = _read_fstring(buf, pos)
        pos = _skip_entry(buf, pos, ver, cm_size)
        names.append(name)
    return mount, names


def _parse_v10(f, buf):
    """UE4.26+ path-hash/full-directory index (v10/11). Uses full directory index."""
    mount, pos = _read_fstring(buf, 0)
    (count,) = struct.unpack_from('<i', buf, pos); pos += 4
    pos += 8  # path hash seed
    (has_phi,) = struct.unpack_from('<i', buf, pos); pos += 4
    if has_phi:
        pos += 8 + 8 + 20
    (has_fdi,) = struct.unpack_from('<i', buf, pos); pos += 4
    if not has_fdi:
        raise PakError('no full directory index')
    fdi_off, fdi_size = struct.unpack_from('<qq', buf, pos)
    f.seek(fdi_off)
    d = f.read(fdi_size)
    p = 0
    (ndir,) = struct.unpack_from('<i', d, p); p += 4
    names = []
    for _ in range(ndir):
        dname, p = _read_fstring(d, p)
        (nf,) = struct.unpack_from('<i', d, p); p += 4
        for _ in range(nf):
            fname, p = _read_fstring(d, p)
            p += 4
            names.append((dname + fname).lstrip('/'))
    return mount, names


def list_pak(path):
    """Return dict(version, mount, files[list], encrypted)."""
    fsize = os.path.getsize(path)
    with open(path, 'rb') as f:
        ver, ioff, isize, enc = read_footer(f, fsize)
        if enc:
            return dict(version=ver, mount='', files=[], encrypted=True)
        f.seek(ioff)
        buf = f.read(isize)
        if ver >= 10:
            mount, names = _parse_v10(f, buf)
        else:
            last = None
            for cm_size in ((4, 1) if ver >= 8 else (4,)):
                try:
                    mount, names = _parse_legacy(buf, ver, cm_size)
                    if all(n and n.isprintable() for n in names):
                        break
                except (PakError, struct.error, IndexError) as e:
                    last = e
            else:
                raise PakError('could not parse index: %s' % last)
    return dict(version=ver, mount=mount, files=names, encrypted=False)


if __name__ == '__main__':
    import sys
    for p in sys.argv[1:]:
        r = list_pak(p)
        print('#', p, 'v%d' % r['version'], r['mount'], 'enc' if r['encrypted'] else '')
        for n in r['files']:
            print(r['mount'] + n)
