"""Make a small, base-version-specific update from two released installer ZIPs."""
import argparse
import re
import stat
from pathlib import Path, PurePosixPath
from zipfile import ZIP_DEFLATED, ZipFile

VERSION = re.compile(r"v[0-9]+\.[0-9]+\.[0-9]+\Z")
MAC_APP = "Rishi.app/Contents/Resources/app/"
PACKAGES = {"Windows": "Windows/", "Apple-Silicon": MAC_APP, "Intel": MAC_APP}


def files(archive):
    index = {}
    for item in archive.infolist():
        if item.is_dir():
            continue
        path = PurePosixPath(item.filename)
        if (path.is_absolute() or ".." in path.parts or "\\" in item.filename or ":" in item.filename
                or item.filename != path.as_posix() or item.filename.casefold() in index):
            raise ValueError(f"Invalid or duplicate archive path: {item.filename}")
        index[item.filename.casefold()] = item
    return index


def make_patch(platform, base, target, previous, current, output):
    if not VERSION.fullmatch(base) or not VERSION.fullmatch(target):
        raise ValueError("Expected release versions in vMAJOR.MINOR.PATCH form.")
    if tuple(map(int, base[1:].split("."))) >= tuple(map(int, target[1:].split("."))):
        raise ValueError("Patch target must be newer than its base.")
    prefix = PACKAGES[platform]
    version_file = prefix + "version.txt"
    with ZipFile(previous) as old, ZipFile(current) as new:
        if (old.read(version_file).decode().strip(), new.read(version_file).decode().strip()) != (base, target):
            raise ValueError("Installer version stamps do not match.")
        before, after = files(old), files(new)
        if before.keys() - after.keys():
            return False
        changed = []
        for key, item in after.items():
            earlier = before.get(key)
            if earlier and earlier.filename != item.filename:
                return False
            if earlier and (earlier.CRC, earlier.file_size, earlier.external_attr) == (item.CRC, item.file_size, item.external_attr):
                continue
            if item.filename == "README.md":
                continue
            if not item.filename.startswith(prefix) or stat.S_IFMT(item.external_attr >> 16) not in (0, stat.S_IFREG):
                return False
            changed.append(item.filename)
        with ZipFile(output, "w", ZIP_DEFLATED) as patch:
            for name in changed:
                patch.writestr(new.getinfo(name), new.read(name), compress_type=ZIP_DEFLATED)
    if output.stat().st_size >= current.stat().st_size * .8:
        output.unlink()
        return False
    return True


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=PACKAGES)
    parser.add_argument("base")
    parser.add_argument("target")
    for file in ("previous", "current", "output"):
        parser.add_argument(file, type=Path)
    args = parser.parse_args()
    output = make_patch(**vars(args))
    print(f"{args.platform}: {'patch ready' if output else 'full installer required'}")
