"""Build DockHouse's fixtures for the iPod's own playlist files (On-The-Go and saved Genius playlists), with iOpenPod
(GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod).

Usage (with iOpenPod's dependencies installed):
    python make_ipod_playlist_file_fixtures.py <iOpenPod src dir> <the Fixtures/iTunesDB folder>

Writes ipod-playlist-files.json:
  positions   OTGPlaylistInfo files before and after the song list changed (remap_playback_sidecar)
  genius      GeniusPlaylist_N.plist files likewise (remap_genius_playlist); result null = the file goes
  saves       whole writes of a song list with On-The-Go files present (gzip + base64)
  rows        whole writes that remove songs from a list with a Genius playlist in it
Everything is random but seeded, and every name is made up. Made with iOpenPod 2.1.4.
"""
import base64
import dataclasses
import datetime
import gzip
import json
import plistlib
import random
import struct
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
folder = Path(sys.argv[2])

from iPodDB.library import IPodLibrary, PlaybackSidecar, Track, TrackMetadata  # noqa: E402
from iPodDB.library.media import AudioEncoding, prepared_audio  # noqa: E402
from iPodDB.library.playlists import Playlist, playlist_entries  # noqa: E402
from iPodDB.library.genius import reconcile_genius_playlists  # noqa: E402
from iPodDB.library.writing import FileDependency, WriteChecksum, WriteResources, WriteTarget  # noqa: E402
from iPodDB.sidecars import GeniusPlaylist, create_genius_playlist, remap_genius_playlist, remap_playback_sidecar  # noqa: E402

GUID = bytes.fromhex("0123456789abcdef")


def b64(data):
    return base64.b64encode(data).decode()


def pack(data):
    return b64(gzip.compress(data, 9, mtime=0))


def otg(positions, header=20, width=4, big=False, tail=b"", r=None):
    e = ">" if big else "<"
    noise = (lambda n: bytes(r.randrange(256) for _ in range(n))) if r else bytes
    out = (b"ophm" if big else b"mhpo") + struct.pack(e + "III", header, width, len(positions)) + noise(header - 16)
    for p in positions:
        out += struct.pack(e + "I", p) + noise(width - 4)
    return out + tail


def changed(r, before, reorder=True):
    after = [i for i in before if r.random() > 0.3]
    if reorder and r.random() < 0.4:
        r.shuffle(after)
    return after + [max(before) + 1 + n for n in range(r.randrange(3))]


def positions():
    r, cases = random.Random(1), []
    for _ in range(40):
        before = r.sample(range(1, 500), r.randrange(1, 14))
        after = changed(r, before)
        data = otg([r.randrange(len(before)) for _ in range(r.randrange(9))], r.choice([20, 20, 28, 96]), r.choice([4, 4, 12]),
                   r.random() < 0.3, r.choice([b"", b"", b"tail"]), r)
        cases.append({"data": b64(data), "before": before, "after": after, "result": b64(remap_playback_sidecar(data, tuple(before), tuple(after)))})
    return cases


def genius():
    r, cases = random.Random(2), []

    def case(data, before, after):
        result = remap_genius_playlist(data, tuple(before), tuple(after))
        cases.append({"data": b64(data), "before": [str(i) for i in before], "after": [str(i) for i in after], "result": None if result is None else b64(result)})

    for n in range(60):
        before = [r.randrange(1, 1 << 64) for _ in range(r.randrange(2, 14))]
        after = changed(r, before) if n % 6 else before + [7]
        after = [i for i in after if 0 < i < 1 << 64]
        places = [r.randrange(len(before)) for _ in range(r.randrange(10))]
        nano = r.random() < 0.3
        made = create_genius_playlist(GeniusPlaylist(
            r.randrange(1, 9), r.choice(["Gym", "Größe & <Mehr>", "🎵 Nacht"]), before[r.randrange(len(before))], r.randrange(1 << 32),
            None if nano else tuple(places), tuple(before[p] for p in places), 0, r.randrange(1, 1 << 64) if nano else None), binary=r.random() < 0.5).source_bytes
        if r.random() < 0.6:       # things iOpenPod doesn't know either
            more = plistlib.loads(made) | {
                "madeOn": datetime.datetime(2025, 3, 4, 5, 6, 7), "weight": 0.25, "picture": bytes(range(40)), "isNew": True, "isOld": False,
                "extra": {"list": [1, "two", [3.5, 300, 70000, 1 << 40, -5]], "long": "x" * 300, "none": []}}
            made = plistlib.dumps(more, fmt=plistlib.FMT_BINARY if made.startswith(b"bplist") else plistlib.FMT_XML, sort_keys=False)
        case(made, before, after)

    ids = [0x1001, 0xFFFFFFFFFFFFF002, 0x1003, 0x1004]
    by_hand = b"""<?xml version='1.0' encoding="UTF-8" standalone='yes'?>
<!-- trackMasterIndexes: <key>not here</key> -->
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0" >\r\n<dict  >
  <key>version</key><integer>0</integer> <key>note</key><string>a > b, <![CDATA[<key>trackPersistentIDs</key>]]></string>
  <key>trackMasterIndexes</key ><array ><integer>3</integer><!-- here --><integer>0x1</integer><integer>0</integer></array >
  <key>savedIndex</key><integer>2</integer>
  <key>trackPersistentIDs</key>
    <array><integer>4100</integer><integer>-4094</integer><integer>4097</integer></array>
  <key>name</key><string/><key>DBTimestampMacOSDate</key><integer>3800000000</integer>
  <!-- last --><key>seedTrackPersistentID</key><integer>-4094</integer>
</dict>
</plist>
<!-- bye -->
"""
    empty = by_hand.replace(b"<array ><integer>3</integer><!-- here --><integer>0x1</integer><integer>0</integer></array >", b"<array/>").replace(
        b"<array><integer>4100</integer><integer>-4094</integer><integer>4097</integer></array>", b"<array />")
    for after in ([ids[0], ids[2], ids[3]], [ids[3], ids[0], ids[1]], [ids[2]], [ids[2], ids[1]], ids):
        case(by_hand, ids, after)
        case(empty, ids, after)
    return cases


def write(lib, change=lambda s: s, media=()):
    draft = lib.begin_draft(change(lib.snapshot), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(media=tuple(media), pending_playback_sidecars=False, file_inventory=tuple(m.audio for m in media)))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def without(ids, more=()):
    def change(s):
        return dataclasses.replace(s, tracks=tuple(t for t in s.tracks if t.track_id not in ids), playlists=(*(
            dataclasses.replace(p, entries=tuple(e for e in p.entries if e.track_id not in ids)) for p in s.playlists), *more))
    return change


def saves():
    r, cases = random.Random(3), []
    for start in ("mm-style.itdb", "mm-style.pl-create.itdb", "mm-style.ds-order-2-3.itdb", "mm-style.ds2-mismatch.itdb"):
        data = (folder / start).read_bytes()
        count = len(IPodLibrary(data).snapshot.tracks)
        for files in ({"OTGPlaylistInfo": otg([2, 0, 5])}, {"OTGPlaylistInfo": b"", "OTGPlaylistInfo_1": otg([count - 1, 3, 3, 1], 28, 12, r=r), "OTGPlaylistInfo_10": otg([4], big=True),
                       "OTGPlaylistInfo_2": otg([])}):
            sidecars = tuple(PlaybackSidecar(n, d) for n, d in files.items())
            for remove, create in (((), False), ((1, 4), False), ((), True), ((3,), True)):
                lib = IPodLibrary(data).with_sidecars(sidecars)
                more = (Playlist(-900, "Made at home", entries=playlist_entries([2, 6])),) if create else ()
                cases.append({"start": start, "files": {n: b64(d) for n, d in files.items()}, "remove": remove, "create": create,
                              "result": pack(write(lib, without(remove, more)))})
    return cases


def u32(b, at):
    return struct.unpack_from("<I", b, at)[0]


def with_seed(data, playlist, seed):
    """Makes a playlist a Genius one: an MHOD 54 after its other details, in every copy."""
    b = bytearray(data)
    mhod = b"mhod" + struct.pack("<IIIII", 24, 32, 54, 0, 0) + struct.pack("<Q", seed)
    at = u32(b, 4)
    for _ in range(u32(b, 20)):
        size = u32(b, at + 8)
        if u32(b, at + 12) in (2, 3):
            lists = at + u32(b, at + 4)
            row = lists + u32(b, lists + 4)
            for _ in range(u32(b, lists + 8)):
                end = row + u32(b, row + 8)
                if struct.unpack_from("<Q", b, row + 0x1C)[0] == playlist:
                    spot = row + u32(b, row + 4)
                    while spot < end and b[spot:spot + 4] == b"mhod":
                        spot += u32(b, spot + 8)
                    b[spot:spot] = mhod
                    for header in (0, at, row):
                        struct.pack_into("<I", b, header + 8, u32(b, header + 8) + len(mhod))
                    struct.pack_into("<I", b, row + 12, u32(b, row + 12) + 1)
                    end, size = end + len(mhod), size + len(mhod)
                row = end
        at += size
    return bytes(b)


def rows():
    made = []
    for start, seed in (("mm-style.itdb", 0x1007), ("mm-style.pl-create.itdb", 0x1007), ("mm-style.pl-create.itdb", 0x1002)):
        data = with_seed((folder / start).read_bytes(), 0xBBBB, seed)
        cases = []
        for remove in ((), (7,), (3, 7), (2,), (12,), (1, 3, 7, 11)):
            if seed == 0x1002 and remove == (2,):
                continue       # only the song it was made from goes, none of its own: iOpenPod refuses its own result
            lib = IPodLibrary(data)
            cases.append({"remove": remove, "result": pack(write(lib, lambda s: reconcile_genius_playlists(s, without(remove)(s))))})
        made.append({"start": pack(data), "cases": cases})
    return made


result = {"positions": positions(), "genius": genius(), "saves": saves(), "rows": rows()}
(folder / "ipod-playlist-files.json").write_text(json.dumps(result, indent=1), encoding="utf-8", newline="\n")
print({k: len(v) for k, v in result.items()}, [c["result"] is None for c in result["genius"]].count(True), "gone")
