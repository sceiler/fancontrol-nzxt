"""Download the public plugin API and HID references from an official release.

For compilation only. These files are ignored by Git and excluded from the plugin
output; Fan Control supplies both assemblies at runtime.
"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import urllib.request
import zipfile

URL = "https://github.com/Rem0o/FanControl.Releases/releases/download/V291/FanControl_291_net_10_0.zip"
SHA256 = "18d33a4761fd29b51ec60a0c8706e303930303d347b58ccf27a22d9eb827a398"
FILES = {
    "FanControl.Plugins.dll": "6cc972e02b7f5915a67105cffd06cca5e730b438e6bb2f48c6235ece080ed62f",
    "HidSharp.dll": "79f2bc8ddff102e6dbede84b2c211a3aea2ed675bf762fa0f02ecb65f61ee812",
}


def latest_release():
    # Compatibility checks only. Release builds always use the reviewed pins above.
    request = urllib.request.Request("https://api.github.com/repos/Rem0o/FanControl.Releases/releases/latest")
    if os.getenv("GITHUB_TOKEN"):
        request.add_header("Authorization", "Bearer " + os.environ["GITHUB_TOKEN"])
    with urllib.request.urlopen(request, timeout=30) as response:
        release = json.load(response)
    tag = release["tag_name"]
    if not re.fullmatch(r"V[0-9]+", tag):
        raise RuntimeError(f"Unexpected Fan Control version: {tag}")
    name = f"FanControl_{tag[1:]}_net_10_0.zip"
    url = f"https://github.com/Rem0o/FanControl.Releases/releases/download/{tag}/{name}"
    assets = [asset for asset in release["assets"] if asset["browser_download_url"] == url]
    if len(assets) != 1 or not re.fullmatch(r"sha256:[0-9a-f]{64}", assets[0].get("digest") or ""):
        raise RuntimeError(f"Missing unique {name} with a GitHub SHA-256 digest")
    return tag, url, assets[0]["digest"][7:]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--latest", action="store_true", help="Test the latest stable host without editing the pins")
    args = parser.parse_args()
    tag, url, digest = latest_release() if args.latest else ("V291", URL, SHA256)
    print(f"Checking Fan Control {tag} ({digest})")
    target = Path(__file__).resolve().parents[1] / "lib"
    if not args.latest and all((target / name).exists() and hashlib.sha256((target / name).read_bytes()).hexdigest() == expected
                               for name, expected in FILES.items()):
        print("Verified existing V291 reference assemblies.")
        return
    with urllib.request.urlopen(url, timeout=60) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != digest:
        raise RuntimeError("Fan Control archive SHA-256 mismatch")
    target.mkdir(exist_ok=True)
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        references = {}
        for name, expected in FILES.items():
            matches = [entry for entry in archive.namelist() if Path(entry).name == name]
            if len(matches) != 1:
                raise RuntimeError(f"Expected one {name}, found {len(matches)}")
            content = archive.read(matches[0])
            if (not args.latest or tag == "V291") and hashlib.sha256(content).hexdigest() != expected:
                raise RuntimeError(f"Reference SHA-256 mismatch: {name}")
            references[name] = content
        for name, content in references.items():
            (target / name).write_bytes(content)
    print(f"Verified {tag} reference assemblies. Do not redistribute lib/.")


if __name__ == "__main__":
    main()
