"""Build DockHouse's fixtures for renaming the iPod with iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod).

Usage (with iOpenPod's dependencies installed):
    python make_ipod_rename_fixtures.py <iOpenPod src dir> <the Fixtures/iTunesDB folder>

It starts from files that make_ipod_fixtures.py made and changes only LibrarySnapshot.device_name. Made with iOpenPod 2.1.4.
First it makes one of the older files again: if that differs, this iOpenPod writes differently and nothing is written.

  mm-style.device-name*.itdb                 the first save of a song list without dataset 2 (short, long and non-English names)
  mm-style.<start>-then-device-name.itdb     from a song list that already has both datasets, out of step or in another order
"""
import dataclasses
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
folder = Path(sys.argv[2])

from iPodDB.library import IPodLibrary  # noqa: E402
from iPodDB.library.writing import WriteChecksum, WriteResources, WriteTarget  # noqa: E402

GUID = bytes.fromhex("0123456789abcdef")


def write(data, change):
    lib = IPodLibrary(data)
    draft = lib.begin_draft(change(lib.snapshot), delete_omissions=True)
    plan = lib.analyze(draft, WriteTarget(checksum=WriteChecksum.HASH58, firewire_guid=GUID))
    result = lib.prepare(plan, WriteResources(pending_playback_sidecars=False, file_inventory=()))
    if result.prepared is None:
        raise SystemExit(f"iOpenPod refused: {result.issues}")
    return result.prepared.itunes


def rename(name):
    return lambda snap: dataclasses.replace(snap, device_name=name)


def read(name):
    return (folder / f"mm-style{name}.itdb").read_bytes()


def rename_mix(snap):
    return dataclasses.replace(snap, playlists=tuple(
        dataclasses.replace(p, name="Mix Renamed") if p.playlist_id == 0xBBBB else p for p in snap.playlists))


if write(read(".extra-ds2-mhod"), rename_mix) != read(".pl-rename-on-companion"):
    raise SystemExit("This iOpenPod doesn't make the older files the same way any more. Nothing was written.")
print("an older file comes out the same")

made = {
    "device-name": write(read(""), rename("Blue iPod")),
    "device-name-long": write(read(""), rename("Zoë’s très long 音楽 🎵 iPod name")),
}
for start in ("remove-3", "pl-create", "extra-ds2-mhod", "ds2-mismatch", "ds-order-2-3", "ds-order-mismatch"):
    made[f"{start}-then-device-name"] = write(read("." + start), rename("Blue iPod"))
for name, data in made.items():
    (folder / f"mm-style.{name}.itdb").write_bytes(data)
    print(name, len(data), IPodLibrary(data).snapshot.device_name.encode("unicode_escape").decode())
