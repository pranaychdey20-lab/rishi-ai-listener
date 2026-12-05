"""Build macOS bundles on any host, preserving the original Mach-O modes and symlinks."""
import base64
from copy import copy
import hashlib
from pathlib import Path, PurePosixPath
import plistlib
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
from urllib.request import urlopen
import zipfile

SOURCE = Path(__file__).resolve().parent
ROOT = SOURCE.parent.parent
OUTPUT = ROOT / "macOS"
ELECTRON_VERSION = "42.11.3"
ELECTRON = ROOT / ".work" / "electron"
SPEECH = ROOT / ".work" / "macos-speech"
PACKAGES = ROOT / "tools" / "answer-packages" / "node_modules"
RESOURCES = "Rishi.app/Contents/Resources/"
APP = RESOURCES + "app/"
ARCHES = {
    "arm64": (
        "829a921e166f92c3486a56b2bc3b4b09e3fb9a28dee331f4d5766258528343ec",
        "a13ab869ae25c8d1c30c52c5581d3f441bc9000520303bab9e58349ee28b466c",
    ),
    "x64": (
        "f4809dc727aff78711dd3df6ea31429ff58c101408c0aa4a4d4adbbd3b75334d",
        "97876fa94571324da6afdb30897caa3a739e4f7f0bd8744dfdb9f4edc911446f",
    ),
}
SHERPA_HASHES = {
    "sherpa-onnx-node": "aReA35w32vyoFvX6W1D7nfcN2E7ITOSvs7IU8hjSIN2GaiqIJnjpGhTECC+TwL37DqCTWHqWAMVCQdyBgIC2CA==",
    "sherpa-onnx-darwin-arm64": "PuPsSgMvzKYYBG+/CwEZbbtl4kmztravlpN8KmsQy2jWGJ3WjEJ1NkPzUNgEbrq/9s5xnyd20FFlWJXOIcAHoA==",
    "sherpa-onnx-darwin-x64": "ZFSsikOf0xrnvEl8Xj5Z8IpG0hqWGFDy3HwLFagwV1apftVgh/SVXbwQ+pIf0xFRBrAr+SaR3asvoCEc6DxOSg==",
}


def checked(filename, algorithm, expected):
    with filename.open("rb") as source:
        digest = hashlib.file_digest(source, algorithm)
    actual = base64.b64encode(digest.digest()).decode() if algorithm == "sha512" else digest.hexdigest()
    if actual != expected:
        raise ValueError(f"Checksum mismatch for {filename}.")
    return filename


def fetch(filename, algorithm, expected, url):
    if filename.is_file():
        return checked(filename, algorithm, expected)
    filename.parent.mkdir(parents=True, exist_ok=True)
    temporary = filename.with_suffix(".download")
    try:
        print(f"Downloading {filename.name} to {filename.parent}", flush=True)
        with urlopen(url, timeout=90) as source, temporary.open("wb") as destination:
            shutil.copyfileobj(source, destination, length=1024 * 1024)
        checked(temporary, algorithm, expected).replace(filename)
        return filename
    finally:
        temporary.unlink(missing_ok=True)


def add_bytes(archive, name, data, mode=0o644):
    info = zipfile.ZipInfo(name)
    info.create_system = 3
    info.external_attr = (stat.S_IFREG | mode) << 16
    archive.writestr(info, data, zipfile.ZIP_DEFLATED, compresslevel=3)


def brand_png():
    # The 256-pixel Windows icon frame is a PNG that macOS can use directly.
    icon = (ROOT / "assets/rishi.ico").read_bytes()
    count = struct.unpack_from("<H", icon, 4)[0]
    for index in range(count):
        width, height, _, _, _, _, length, offset = struct.unpack_from("<BBBBHHII", icon, 6 + index * 16)
        if width == height == 0 and icon[offset:offset + 8] == b"\x89PNG\r\n\x1a\n":
            return icon[offset:offset + length]
    raise ValueError("Rishi's 256-pixel app icon is missing.")


def copy_runtime(archive, source):
    with zipfile.ZipFile(source) as runtime:
        for item in runtime.infolist():
            name = item.filename
            if not name.startswith("Electron.app/") or name.endswith("/default_app.asar"):
                continue
            destination = copy(item)
            destination.filename = name.replace("Electron.app/", "Rishi.app/", 1)
            destination.compress_type = zipfile.ZIP_DEFLATED
            if name == "Electron.app/Contents/Info.plist":
                with runtime.open(item) as content:
                    info = plistlib.load(content)
                info.update(CFBundleName="Rishi", CFBundleDisplayName="Rishi", CFBundleIdentifier="com.margin.desktop", CFBundleIconFile="Rishi.icns",
                            NSAudioCaptureUsageDescription="Rishi transcribes system audio when you start listening.",
                            NSMicrophoneUsageDescription="Rishi listens to the microphone when you select it as an audio source.")
                archive.writestr(destination, plistlib.dumps(info))
            else:
                with runtime.open(item) as content, archive.open(destination, "w") as target:
                    shutil.copyfileobj(content, target, length=1024 * 1024)
        for name in ("LICENSE", "LICENSES.chromium.html"):
            if name in runtime.namelist():
                add_bytes(archive, RESOURCES + name, runtime.read(name))


def copy_sherpa(archive, architecture):
    for name in ("sherpa-onnx-node", "sherpa-onnx-darwin-" + architecture):
        filename = fetch(SPEECH / (name + ".tgz"), "sha512", SHERPA_HASHES[name],
                         f"https://registry.npmjs.org/{name}/-/{name}-2.0.3.tgz")
        with tarfile.open(filename, "r:gz") as package:
            for item in package.getmembers():
                parts = PurePosixPath(item.name).parts
                if parts[:1] != ("package",) or len(parts) < 2 or ".." in parts:
                    raise ValueError(f"Unexpected path in Sherpa package: {item.name}")
                if item.isfile():
                    app_path = APP + "node_modules/" + name + "/" + "/".join(parts[1:])
                    with package.extractfile(item) as source:
                        add_bytes(archive, app_path, source.read(), 0o755 if item.name.endswith((".node", ".dylib")) else 0o644)


def copy_shared(archive):
    for item in (ROOT / "shared").rglob("*"):
        if item.is_file():
            add_bytes(archive, APP + item.relative_to(ROOT).as_posix(), item.read_bytes())
    for target, source in {
        "markdown-it.min.js": PACKAGES / "markdown-it/dist/markdown-it.min.js",
        "markdown-it.LICENSE": PACKAGES / "markdown-it/LICENSE",
        "katex/katex.min.js": PACKAGES / "katex/dist/katex.min.js",
        "katex/katex.min.css": PACKAGES / "katex/dist/katex.min.css",
        "katex/LICENSE": PACKAGES / "katex/LICENSE",
    }.items():
        add_bytes(archive, APP + "shared/answer-view/" + target, source.read_bytes())
    for font in (PACKAGES / "katex/dist/fonts").glob("*.woff2"):
        add_bytes(archive, APP + "shared/answer-view/katex/fonts/" + font.name, font.read_bytes())


def build(arch):
    electron_hash, whisper_hash = ARCHES[arch]
    runtime = fetch(ELECTRON / (arch + ".zip"), "sha256", electron_hash,
                    f"https://github.com/electron/electron/releases/download/v{ELECTRON_VERSION}/electron-v{ELECTRON_VERSION}-darwin-{arch}.zip")
    variant = "arm64-metal" if arch == "arm64" else "x86_64-accelerate"
    whisper = fetch(SPEECH / ("whisper-" + arch + ".zip"), "sha256", whisper_hash,
                    f"https://github.com/derektu/whisper-cpp-macos-bin/releases/download/v1.8.2/whisper-cpp-v1.8.2-macos-{variant}.zip")
    output = OUTPUT / ("Rishi-Apple-Silicon.zip" if arch == "arm64" else "Rishi-Intel.zip")
    partial = output.with_suffix(".partial")
    pdf = OUTPUT / (".pdf-text-" + arch)
    cpu = "x86_64" if arch == "x64" else arch
    subprocess.run(["xcrun", "swiftc", "-O", "-target", cpu + "-apple-macos12.0",
                    str(SOURCE / "pdf-text.swift"), "-o", str(pdf)], check=True)
    try:
        with zipfile.ZipFile(partial, "w", zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
            copy_runtime(archive, runtime)
            copy_shared(archive)
            copy_sherpa(archive, arch)
            add_bytes(archive, APP + "bin/pdf-text", pdf.read_bytes(), 0o755)
            add_bytes(archive, APP + "version.txt", (ROOT / "VERSION").read_bytes())
            with zipfile.ZipFile(whisper) as voice:
                add_bytes(archive, APP + "voice/bin/whisper-cli", voice.read("whisper-cli"), 0o755)
            for item in SOURCE.iterdir():
                if item.suffix in (".cjs", ".js", ".html", ".css", ".json"):
                    add_bytes(archive, APP + item.name, item.read_bytes())
                elif item.suffix == ".command":
                    add_bytes(archive, item.name, item.read_bytes().replace(b"\r\n", b"\n"), 0o755)
            icon = brand_png()
            add_bytes(archive, APP + "tray.png", icon)
            frame = struct.pack(">4sI", b"ic08", len(icon) + 8) + icon
            add_bytes(archive, RESOURCES + "Rishi.icns", struct.pack(">4sI", b"icns", len(frame) + 8) + frame)
        with zipfile.ZipFile(partial) as check:
            if check.testzip() is not None:
                raise ValueError(f"Unable to verify {output}.")
        partial.replace(output)
        print(f"Built {output}")
    finally:
        partial.unlink(missing_ok=True)
        pdf.unlink(missing_ok=True)


if __name__ == "__main__":
    OUTPUT.mkdir(exist_ok=True)
    for architecture in sys.argv[1:] or ARCHES:
        build(architecture)
