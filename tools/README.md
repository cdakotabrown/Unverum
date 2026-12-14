# tools

Python scripts behind the Characters tab's GameBanana catalogue. They don't ship with the app. Run them with `python -I` (needs 7-Zip and curl).

| Script | Does |
|---|---|
| `pakscan/pakindex.py` | Lists the asset paths in a UE4 pak (v1–11) |
| `gbcache/gbcache.py` | `sync`, `verify`, `changes`, `index`: catalogue Strive mods and index their paks into `gbcache.sqlite` |
| `gbcache/backfill.py` | Indexes every skin file, character by character (resumable; `--status`) |
| `gbcache/export.py` | Writes `catalog.json`, which the app reads |
| `gbcache/libindex.py`, `coverage.py`, `report.py` | Index a local library, map its coverage, and report gaps per character |

Downloads are untrusted: only `.pak` files are extracted, nothing is executed, and archives are deleted after indexing.
