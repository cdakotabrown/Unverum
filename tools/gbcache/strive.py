"""Strive asset-path rules shared by the gbcache tools."""
import re

CODE2CHAR = {
    'ABA': 'ABA', 'ANJ': 'ANJI', 'ASK': 'ASUKA', 'AXL': 'AXL', 'BKN': 'BAIKEN', 'BED': 'BEDMAN',
    'BGT': 'BRIDGET', 'COS': 'CHAOS', 'CHP': 'CHIPP', 'DZY': 'DIZZY', 'ELP': 'ELPHELT', 'FAU': 'FAUST',
    'GIO': 'GIO', 'GLD': 'GOLDLEWIS', 'INO': 'INO', 'JKO': 'JACKO', 'USG': 'JAM', 'JHN': 'JOHNNY',
    'KYK': 'KY', 'LEO': 'LEO', 'MAY': 'MAY', 'MLL': 'MILLIA', 'NAG': 'NAGO', 'POT': 'POT', 'RAM': 'RAM',
    'SIN': 'SIN', 'SOL': 'SOL', 'TST': 'TESTAMENT', 'UNI': 'UNIKA', 'VEN': 'VENOM', 'ZAT': 'ZATO',
    'SLY': 'SLAYER', 'LUC': 'LUCY', 'DKY': 'DKY',
}
CHAR2CODE = {v: k for k, v in CODE2CHAR.items()}
PARTS = ['body', 'head', 'hat', 'weapon', 'fx', 'voice', 'bgm']
SLOTS = ['%02d' % i for i in range(1, 17)]

def norm(path):
    p = path.replace('\\', '/')
    while p.startswith('../'):
        p = p[3:]
    return p.lstrip('/')

def ignored(path):
    """Packing filler that never counts as a conflict."""
    low = path.lower()
    name = low.rsplit('/', 1)[-1]
    if name.startswith(('shaderarchive-', 'shaderassetinfo-')) or 'assetregistry' in name:
        return True
    if re.match(r'^red/content/untitled[^/]*$', low) or re.match(r'^content/untitled', low):
        return True
    return False

def loads(path):
    """Only cooked assets under RED/ load in game."""
    low = path.lower()
    return low.startswith('red/') and low.endswith(('.uasset', '.uexp', '.ubulk', '.umap', '.awb', '.acb'))

RE_CHARA = re.compile(r'^RED/Content/Chara/([A-Za-z]{3})/', re.I)
RE_COLOR = re.compile(r'/Costume\d+/(Materials?)/Color(\d{1,2})/', re.I)
RE_BASE = re.compile(r'/Costume\d+/(Materials?)/Base/', re.I)
RE_BGM = re.compile(r'^RED/Content/Audio/BGM/\d{3}_([a-z]{3})\.', re.I)

def classify(path):
    """-> (CHAR or None, tag, detail).  tag in slot/base/body/head/hat/weapon/fx/sfx/voice/bgm/ui/other."""
    p = norm(path)
    m = RE_CHARA.match(p)
    code = m.group(1).upper() if m else None
    char = CODE2CHAR.get(code, code)
    low = p.lower()
    cm = RE_COLOR.search(p)
    if cm:
        return char, 'slot', '%02d' % int(cm.group(2)) + ('*' if cm.group(1).lower() == 'materials' else '')
    if RE_BASE.search(p):
        return char, 'base', ''
    bm = RE_BGM.match(p)
    if bm:
        c = bm.group(1).upper()
        return CODE2CHAR.get(c, c), 'bgm', ''
    if low.startswith('red/content/audio/bgm'):
        return None, 'bgm', 'shared'
    if code and ('/mesh/' in low or '/costume01/head/' in low):
        stem = low.rsplit('/', 1)[-1].rsplit('.', 1)[0]
        c = code.lower()
        if re.match(c + r'w_', stem) or 'weapon' in stem:
            return char, 'weapon', stem
        if re.search(r'hat|hood|cap|helmet|halo', stem):
            return char, 'hat', stem
        if '/head/' in low or re.search(r'head|hair|mask|goggle|afro', stem):
            return char, 'head', stem
        if re.search(r'body|siwa|mantle|cloth|thigh', stem):
            return char, 'body', stem
        return char, 'mesh', stem
    if code and '/common/effect' in low:
        return char, 'fx', ''
    if code and '/common/audio/voice' in low:
        return char, 'voice', ''
    if code and '/common/audio/' in low:
        return char, 'sfx', ''
    if '/ui/' in low or '/localization/' in low:
        return char, 'ui', ''
    if '/common/data/' in low:
        return char, 'gameplay', ''
    return char, 'other', ''
