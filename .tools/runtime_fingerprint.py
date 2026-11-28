"""File identities shared by interop refresh and release acceptance."""
import hashlib
import json


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def file_hashes(directory, pattern):
    paths = sorted(path for path in directory.rglob(pattern) if path.is_file())
    if not paths:
        raise FileNotFoundError(f"No {pattern} files in {directory}.")
    return {path.relative_to(directory).as_posix(): digest(path) for path in paths}


def combined_hash(hashes):
    return hashlib.sha256(json.dumps(hashes, sort_keys=True).encode("utf-8")).hexdigest()


def core_hashes(game):
    return file_hashes(game / "BepInEx/core", "*.dll")


def interop_hashes(directory):
    return file_hashes(directory, "*.dll")


def game_hashes(game):
    return {name: digest(game / name) for name in (
        "ZEDZONE.exe", "UnityPlayer.dll", "GameAssembly.dll",
        "ZEDZONE_Data/il2cpp_data/Metadata/global-metadata.dat",
    )}


def loader_hashes(game):
    hashes = {f"BepInEx/core/{name}": sha256 for name, sha256 in core_hashes(game).items()}
    for name in ("winhttp.dll", "doorstop_config.ini", ".doorstop_version"):
        path = game / name
        if path.is_file():
            hashes[name] = digest(path)
    return hashes
