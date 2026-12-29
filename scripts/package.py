"""Package the plugin and documentation only. Never include Fan Control's DLLs."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--signed", metavar="PRODUCT_VERSION",
                    help="Verify and package SignPath output for this version+commit on Windows")
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
version = ET.parse(root / "Directory.Build.props").findtext("PropertyGroup/Version")
if not version or not re.fullmatch(r"\d+\.\d+\.\d+", version):
    raise SystemExit("Expected a numeric major.minor.patch in Directory.Build.props")
name = "FanControl.NzxtHub.dll"
plugin = root / "src/FanControl.NzxtHub/bin/Release/netstandard2.0" / name
dest = root / "dist"
if args.signed is not None:
    if not re.fullmatch(re.escape(version) + r"\+[0-9a-f]{40}", args.signed):
        raise SystemExit("Expected the project version and full Git commit SHA")
    plugin = root / "signed" / name
    subprocess.run(["pwsh", "-NoProfile", "-File", str(root / "scripts/verify-signature.ps1"),
                    "-Version", args.signed], check=True)
    dest /= "signed"
elif not plugin.is_file():
    raise SystemExit("Run dotnet build -c Release first.")

dest.mkdir(parents=True, exist_ok=True)
data = plugin.read_bytes()
archive = dest / f"FanControl.NzxtHub-{version}.zip"
with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
    bundle.writestr(name, data)
    for doc in ("README.md", "LICENSE", "docs/protocol.md"):
        bundle.write(root / doc, doc)

def checksum(path):
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    (dest / (path.name + ".sha256")).write_text(f"{digest}  {path.name}\n", encoding="ascii")
    print(f"{path}\nSHA-256: {digest}")

checksum(archive)
if args.signed:
    standalone = dest / name
    standalone.write_bytes(data)
    checksum(standalone)
