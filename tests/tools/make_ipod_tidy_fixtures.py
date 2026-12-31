"""Build DockHouse's fixtures for playlists with empty entries, with iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod).

Usage (with iOpenPod's dependencies installed):
    python make_ipod_tidy_fixtures.py <iOpenPod src dir> <the Fixtures/iTunesDB folder>

An empty entry names a song that isn't in the song list. iOpenPod keeps such entries and DockHouse takes them out, so they can't be
compared directly. Instead, for two starting lists:
  <start>.empty.itdb              playlist 0xBBBB's second entry names song 99999, which doesn't exist
  <start>.tidied.itdb             the same list with that entry taken out (done here, byte by byte)
  <start>.tidied-then-<x>.itdb    what iOpenPod makes of the tidied list for each change
DockHouse must turn the first into the second, and the first plus a change into the third. Made with iOpenPod 2.1.4.
"""
import dataclasses
import struct
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
folder = Path(sys.argv[2])

from iPodDB.library import IPodLibrary  # noqa: E402
from iPodDB.library.writing import WriteChecksum, WriteResources, WriteTarget  # noqa: E402

GUID = bytes.fromhex("0123456789abcdef")
MIX = 0xBBBB


def write(data, change):
    lib = IPodLibrary(data)
    draft = lib.begin_draft(change(lib.snapshot), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(pending_playback_sidecars=False, file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def on_mix(**changes):
    return lambda s: dataclasses.replace(s, playlists=tuple(
        dataclasses.replace(p, **changes) if p.playlist_id == MIX else p for p in s.playlists))


def u32(b, at):
    return struct.unpack_from("<I", b, at)[0]


def entries(b):
    """(where the mhsd starts, where the mhyp starts, [where each entry starts]) for every copy of the playlist."""
    at = u32(b, 4)
    for _ in range(u32(b, 20)):
        if u32(b, at + 12) in (2, 3):
            lists = at + u32(b, at + 4)
            row = lists + u32(b, lists + 4)
            for _ in range(u32(b, lists + 8)):
                end, child, items = row + u32(b, row + 8), row + u32(b, row + 4), []
                while child < end:
                    if b[child:child + 4] == b"mhip":
                        items.append(child)
                    child += u32(b, child + 8)
                if struct.unpack_from("<Q", b, row + 0x1C)[0] == MIX:
                    yield at, row, items
                row = end
        at += u32(b, at + 8)


def with_empty(data):
    b = bytearray(data)
    for _, _, items in entries(b):
        struct.pack_into("<I", b, items[1] + 0x18, 99999)
    return bytes(b)


def tidied(data):
    b = bytearray(data)
    for copy in range(len(list(entries(b)))):
        dataset, row, items = list(entries(b))[copy]
        size = u32(b, items[1] + 8)
        for place, item in enumerate(items[2:], 1):       # the entries after it move up one place
            child, end = item + u32(b, item + 4), item + u32(b, item + 8)
            while child < end:
                if b[child:child + 4] == b"mhod" and u32(b, child + 12) == 100:
                    struct.pack_into("<I", b, child + u32(b, child + 4), place)
                child += u32(b, child + 8)
        for at in (0, dataset, row):                      # everything around it gets shorter
            struct.pack_into("<I", b, at + 8, u32(b, at + 8) - size)
        struct.pack_into("<I", b, row + 0x10, u32(b, row + 0x10) - 1)
        del b[items[1]:items[1] + size]
    return bytes(b)


def drop_song(snap):
    return dataclasses.replace(snap, tracks=tuple(t for t in snap.tracks if t.track_id != 1), playlists=tuple(
        dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id != 1)) for p in snap.playlists))


def read(name):
    return (folder / f"mm-style{name}.itdb").read_bytes()


if write(read(".extra-ds2-mhod"), on_mix(name="Mix Renamed")) != read(".pl-rename-on-companion"):
    raise SystemExit("This iOpenPod doesn't make the older files the same way any more. Nothing was written.")
print("an older file comes out the same")

for start in ("", ".pl-create"):
    empty = with_empty(read(start))
    tidy = tidied(empty)
    mix = next(p for p in IPodLibrary(tidy).snapshot.playlists if p.playlist_id == MIX)
    made = {
        "empty": empty,
        "tidied": tidy,
        "tidied-then-rename": write(tidy, on_mix(name="Mix Renamed")),
        "tidied-then-reorder": write(tidy, on_mix(entries=tuple(reversed(mix.entries)))),
        "tidied-then-remove-1": write(tidy, drop_song),
    }
    for name, data in made.items():
        (folder / f"mm-style{start}.{name}.itdb").write_bytes(data)
        lists = IPodLibrary(data).snapshot.playlists
        print(start, name, len(data), [e.track_id for p in lists if p.playlist_id == MIX for e in p.entries])
