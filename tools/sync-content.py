"""Refresh the audited content bundle from its pinned upstreams."""
import base64
import hashlib
import io
import json
import tarfile
from zipfile import ZipFile
from pathlib import Path
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1] / "web" / "extensions"
CAT = ROOT / "curated"
catalog = json.loads((CAT / "catalog.js").read_text("utf-8-sig").split("=", 1)[1].strip().rstrip(";"))

def fetch(url):
    with urlopen(Request(url, headers={"User-Agent": "Qiyao-catalog-sync"}), timeout=45) as response:
        return response.read()

def source_files(key, src):
    repo, commit = src["repo"], src["commit"]
    data = fetch(f"https://codeload.github.com/{repo}/zip/{commit}")
    with ZipFile(io.BytesIO(data)) as archive:
        prefix = archive.namelist()[0]
        files = [(CAT / (key + "-LICENSE"), archive.read(prefix + "LICENSE"))]
        for item in catalog["items"]:
            provider, slug = item["method"].split(":")
            if provider == key:
                matches = [path for path in archive.namelist() if path.endswith(f"/skills/{slug}/SKILL.md")]
                if len(matches) != 1:
                    raise ValueError((repo, slug, matches))
                files.append((CAT / "guides" / (item["id"] + ".md"), archive.read(matches[0])))
        return files

def pptx_files():
    version = "4.0.1"
    registry = "https://registry.npmjs.org/pptxgenjs"
    integrity = "sha512-TeJISr8wouAuXw4C1F/mC33xbZs/FuEG6nH9FG1Zj+nuPcGMP5YRHl6X+j3HSUnS1f3at6k75ZZXPMZlA5Lj9A=="
    archive = fetch(registry + "/-/pptxgenjs-" + version + ".tgz")
    if "sha512-" + base64.b64encode(hashlib.sha512(archive).digest()).decode() != integrity:
        raise ValueError("PptxGenJS package integrity mismatch")
    with tarfile.open(fileobj=io.BytesIO(archive), mode="r:gz") as bundle:
        return [(ROOT / "pptxgenjs" / Path(path).name, bundle.extractfile("package/" + path).read())
                for path in ["dist/pptxgen.bundle.js", "LICENSE"]]

def third_party_notices():
    url = "https://raw.githubusercontent.com/gitbrent/PptxGenJS/v4.0.1/package-lock.json"
    packages = json.loads(fetch(url))["packages"]
    names = ["jszip", "lie", "immediate", "pako", "setimmediate", "readable-stream",
             "inherits", "string_decoder", "process-nextick-args", "safe-buffer",
             "util-deprecate", "isarray", "core-util-is"]
    notices = []
    for name in names:
        entry = packages["node_modules/" + name]
        data = fetch(entry["resolved"])
        algo, digest = entry["integrity"].split("-", 1)
        if base64.b64encode(hashlib.new(algo, data).digest()).decode() != digest:
            raise ValueError(name + " integrity mismatch")
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
            paths = [p for p in archive.getnames() if p.count("/") == 1 and
                     Path(p).name.lower().startswith(("licen", "copying", "notice"))]
            if not paths:
                paths = [p for p in archive.getnames() if p.lower()=="package/readme.md"]
            if not paths:
                raise ValueError(name + " license missing")
            notices.append(name + " " + entry["version"])
            notices.extend(archive.extractfile(path).read().decode("utf-8", "replace") for path in paths)
    return ROOT / "pptxgenjs" / "THIRD-PARTY.txt", "\n\n".join(notices).encode()

def write_guide_lock():
    digests = {}
    for item in catalog["items"]:
        if item["method"].startswith("profile:"):
            continue
        text = (CAT / "guides" / (item["id"] + ".md")).read_text("utf-8-sig")
        digests[item["id"]] = hashlib.sha256(text.encode("utf-8")).hexdigest()
    (CAT / "guide-lock.js").write_text(
        "window.QyGuideLock = Object.freeze(" + json.dumps(digests, indent=2) + ");\n", "utf-8")

if __name__ == "__main__":
    files = []
    for key, source in catalog["sources"].items():
        files.extend(source_files(key, source))
    files.extend(pptx_files())
    files.append(third_party_notices())
    for path, data in files:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    write_guide_lock()
    print("Synchronized", len(files), "files")
