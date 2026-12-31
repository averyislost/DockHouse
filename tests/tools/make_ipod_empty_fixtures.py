"""Writes Fixtures/iPodEmpty.json: iOpenPod's empty song list for each iPod model (IpodSetupTests must get the same bytes).
Usage: python make_ipod_empty_fixtures.py <iOpenPod src dir> <output file>
Same iOpenPod commit as make_ipod_fixtures.py. Packages an empty song list doesn't need may be missing."""
import base64, gzip, importlib.abc, importlib.machinery, json, sys, types

sys.path.insert(0, sys.argv[1])
sys.dont_write_bytecode = True


class Anything(type):
    def __getattr__(cls, name):
        if name.startswith("__"):
            raise AttributeError(name)
        return cls


class Missing(importlib.abc.MetaPathFinder, importlib.abc.Loader):
    """Stands in for packages that aren't installed; using one of them for real fails."""
    def find_spec(self, name, path=None, target=None):
        if name.split(".")[0] in ("PIL", "whenever", "numpy", "mutagen", "wasmtime", "cryptography", "Crypto"):
            return importlib.machinery.ModuleSpec(name, self, is_package=True)

    def create_module(self, spec):
        m = types.ModuleType(spec.name)
        m.__getattr__ = lambda k: (_ for _ in ()).throw(AttributeError(k)) if k.startswith("__") else Anything(k, (Exception,), {})
        return m

    def exec_module(self, module):
        pass


sys.meta_path.append(Missing())
import iPodDB.library.creation as creation  # noqa: E402
from device_registry.data import catalog  # noqa: E402
from iPodDB.library.writing import WriteChecksum, WriteTarget  # noqa: E402

GUID = bytes.fromhex("0123456789abcdef")
IDS = [0x1122334455667788, 0x99AABBCCDDEEFF01, 0x0F1E2D3C4B5A6978]
result = {}
for p in catalog._profiles():
    db = p.capabilities.database
    if db.supports_compressed_database or db.uses_sqlite_database:
        continue
    ids = iter(IDS)
    creation.randbits = lambda n: next(ids)
    signed = db.checksum.value != "none"
    made = creation.create_empty_library("Größe iPod", WriteTarget(checksum=WriteChecksum(db.checksum.value), firewire_guid=GUID if signed else b"",
        database_version=db.binary_version, max_database_bytes=db.max_database_bytes), supports_podcasts=p.capabilities.audio.supports_podcasts)
    if made.prepared is None:
        raise SystemExit(f"{p.family} {p.generation}: iOpenPod refused: {made.issues}")
    key = f"{db.binary_version}|{db.checksum.value}|{p.capabilities.audio.supports_podcasts}"
    result.setdefault(key, {"models": [], "data": base64.b64encode(gzip.compress(made.prepared.itunes, 9, mtime=0)).decode()})["models"].append(f"{p.family} {p.generation}")
json.dump(result, open(sys.argv[2], "w", encoding="utf-8", newline="\n"), indent=1, ensure_ascii=False)
