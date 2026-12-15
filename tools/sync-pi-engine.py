"""Rebuild the offline browser engine on Windows x64 from verified npm distributions."""
import base64
import hashlib
import io
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request
from pathlib import Path

DEST = Path(__file__).resolve().parents[1] / 'web' / 'vendor' / 'pi'
PACKAGES = {
    'pi-coding-agent': '+VSb95N4PB+G7TLceg7wkbJT31BEeIBnUT9500g9a1rOsCx78CUw1YFGtLcRhS6jj8pdfm0fFwrakrMLu6lVAQ==',
    'pi-agent-core': '1pkZKTaO1sSY0xVw/W45ULLQRg0rOOt6oJdeTG06upAeIq1UGHA0o+MR9UN6efPi7yW48uVinlFId7fwQilxvg==',
    'pi-ai': 'EyorgVyA2s4MxNl7YOapzOpdxrc8HUgxHEIOo8QRMK35P7PCOsSiWzMLf6ixKl3/obkg7I3wGJWHq+FdbUz43g==',
    'pi-schema': 'Q/6W4IiDdIQUochCuvXFpglTByNTFTuMYvMqXjcRiOnxOl/3mQYLAZpZTpBSRWiS4WgeV7NyH/8dQp6ipYZeNg==',
    'win32-x64': 'alJC0uCZpTFrSL0CCDjcgleBXPnCrEAhTBILpeAp7M/OFgoqtAetfBzX0xM00MUsVVPpVjlPuMbREqnZCXaTnA==',
}

def fetch(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()

def rebuild(root):
    for name, digest in PACKAGES.items():
        scope, version = ('@esbuild', '0.25.12') if name == 'win32-x64' else ('@earendil-works', '1.6.1')
        data = fetch(f'https://registry.npmjs.org/{scope}/{name}/-/{name}-{version}.tgz')
        if base64.b64encode(hashlib.sha512(data).digest()).decode() != digest:
            raise ValueError(f'Integrity mismatch: {name}')
        with tarfile.open(fileobj=io.BytesIO(data)) as archive:
            for member in archive:
                if member.isfile():
                    path = (root / name / Path(member.name).relative_to('package')).resolve()
                    if not path.is_relative_to(root / name):
                        raise ValueError('Unexpected archive path')
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_bytes(archive.extractfile(member).read())
    # Select the upstream browser-safe modules. Model transport stays in the native host.
    modules = ['identity', 'event-stream', 'transcript', 'validation', 'text', 'retry', 'uuid']
    (root / 'ai.js').write_text('\n'.join(f'export * from "./pi-ai/dist/utils/{m}.js";' for m in modules))
    # Only the portable compaction functions are bundled. Qiyao owns session I/O
    # and supplies the model stream; the CLI's filesystem and providers stay out.
    unavailable = 'throw Error("Use the Qiyao session and model transport.");'
    (root / 'pi-coding-agent/dist/core/session-manager.js').write_text(
        f'export function buildSessionProjection() {{ {unavailable} }}\n'
        f'export function sessionEntryToContextMessages() {{ {unavailable} }}\n')
    (root / 'no-provider.js').write_text(f'export function completeSimple() {{ {unavailable} }}\n')
    (root / 'entry.js').write_text('export {runAgentLoop} from "./pi-agent-core/dist/agent-loop.js";\n'
                                  'export {createAssistantMessageEventStream} from "./ai.js";\n'
                                  'export {retryAssistantCall} from "./ai.js";\n'
                                  'export {estimateTokens, shouldCompact, generateSummary} '
                                  'from "./pi-coding-agent/dist/core/compaction/compaction.js";')
    subprocess.run([str(root / 'win32-x64/esbuild.exe'), 'entry.js', '--bundle', '--format=iife',
                    '--global-name=QyPiCore', '--target=chrome120', '--outfile=pi-core.js',
                    '--alias:@earendil-works/pi-ai/compat=./no-provider.js',
                    '--alias:@earendil-works/pi-ai=./ai.js',
                    '--alias:@earendil-works/pi-schema/formats=./pi-schema/dist/formats/index.js',
                    '--alias:@earendil-works/pi-schema=./pi-schema/dist/index.js'], cwd=root, check=True)
    license_text = fetch('https://raw.githubusercontent.com/earendil-works/pi/v1.6.1/LICENSE')
    if hashlib.sha256(license_text).hexdigest() != '0457f5bcec3b3b211605dfb5d1a49042fd638f3686a410fe099c24a25af13c48':
        raise ValueError('Upstream license changed')
    DEST.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(root / 'pi-core.js', DEST / 'pi-core.js')
    (DEST / 'LICENSE').write_bytes(license_text)
    shutil.copytree(root / 'pi-schema/THIRD_PARTY_NOTICES', DEST / 'THIRD_PARTY_NOTICES', dirs_exist_ok=True)

if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as tmp:
        rebuild(Path(tmp).resolve())
