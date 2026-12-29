"""Package only versioned sources, user-facing docs and the two verified builds."""
from hashlib import sha256
import json
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parent.parent
version = '0.4.2'
dist = root / 'dist' / version
windows = 'SoundLink-Windows-x64'
app = dist / windows
apk = dist / 'Installers' / 'Android' / f'SoundLink-{version}-Android-debug.apk'
installer = dist / 'Installers' / 'Windows' / f'SoundLink-{version}-Windows-x64-Setup.exe'
desktop_zip = dist / f'SoundLink-{version}-Windows-x64.zip'
source_zip = dist / f'SoundLink-{version}-source.zip'
exclude = {'.gradle', '.kotlin', 'build', 'bin', 'obj', '.idea', '.vs', '__pycache__', 'local.properties'}
protected = {'.keystore', '.jks', '.pfx', '.p12', '.pem', '.key', '.dat', '.user', '.log', '.env'}

for item in [app/'SoundLink.exe', app/'SoundLink.dll', app/'coreclr.dll', apk, root/'README.md', root/'LICENSE',
             root/'docs'/'PROTOCOL.md', root/'docs'/'TESTS.md', root/'docs'/'QUICKSTART.md']:
    if not item.is_file():
        raise SystemExit(f'Missing build output or document: {item}')

license_text = (root/'LICENSE').read_bytes()
if not license_text.strip() or (app/'LICENSE').read_bytes() != license_text:
    raise SystemExit('Windows LICENSE missing or outdated. Publish the desktop app again.')
with ZipFile(apk) as z:
    if z.read('assets/LICENSE') != license_text:
        raise SystemExit('Android LICENSE outdated. Build the APK again.')

def put(z, f, name):
    if (f.is_symlink() or f.suffix.lower() in protected | {'.dpapi', '.revoked', '.tmp'}
            or f.name.lower().startswith('client_secret') or f.name.lower() in {'credentials.json', 'tokens.json'}):
        raise SystemExit(f'Unexpected file: {f}')
    z.write(f, name)

with ZipFile(desktop_zip, 'w', ZIP_DEFLATED, compresslevel=6) as z:
    for f in sorted(app.rglob('*')):
        if f.is_file() and f.suffix != '.pdb':
            put(z, f, f.relative_to(dist).as_posix())
    put(z, root/'docs'/'QUICKSTART.md', windows+'/QUICKSTART.md')
    assets = json.loads((root/'windows/SoundLink/obj/project.assets.json').read_text(encoding='utf-8-sig'))
    libraries = json.loads((app/'SoundLink.deps.json').read_text(encoding='utf-8-sig'))['libraries']
    for item in libraries:
        relative = item.removeprefix('runtimepack.').lower()
        for folder in assets['packageFolders']:
            package = Path(folder)/relative
            if not package.is_dir():
                continue
            for f in sorted(package.iterdir()):
                if f.is_file() and f.name.lower().startswith(('license', 'third-party-notice')):
                    put(z, f, windows+'/notices/'+relative+'/'+f.name)
            break

with ZipFile(source_zip, 'w', ZIP_DEFLATED, compresslevel=6) as z:
    for name in ['.gitignore', '.gitattributes', '.github/workflows/release.yml', 'README.md', 'LICENSE', 'android', 'windows', 'docs', 'scripts', 'tests']:
        entry = root / name
        for f in sorted(entry.rglob('*')) if entry.is_dir() else [entry]:
            relative = f.relative_to(root)
            if f.is_file() and not exclude.intersection(relative.parts):
                put(z, f, 'SoundLink/'+relative.as_posix())

installer.parent.mkdir(exist_ok=True, parents=True)
with TemporaryDirectory(dir=dist) as temporary:
    work = Path(temporary)
    with ZipFile(desktop_zip) as z:
        z.extractall(work)
    # Uninstall only files from this build. Preserve user-added files and settings.
    payload = work / windows
    entries = sorted(payload.rglob('*'), reverse=True)
    def nsis_path(p):
        path = str(p.relative_to(payload)).replace('/', '\\')
        if any(c in path for c in '$"\r\n'):
            raise ValueError(path)
        return '"$INSTDIR\\' + path + '"'
    removal = [('Delete ' if p.is_file() else 'RMDir ') + nsis_path(p) for p in entries]
    (work / 'remove.nsh').write_text('\n'.join(removal), encoding='utf-8-sig')
    subprocess.run(['makensis', '-V2', '-DWORK=' + str(work), '-DOUTPUT=' + str(installer),
                    '-DVERSION=' + version, str(root / 'scripts' / 'installer.nsi')], check=True)
    with installer.open('rb') as binary:
        if binary.read(2) != b'MZ':
            raise SystemExit('Missing Windows installer')

checksums = []
for f in (apk, installer, desktop_zip, source_zip):
    if f != installer:
        with ZipFile(f) as z:
            bad = z.testzip()
            if bad:
                raise SystemExit(f'Unreadable archive member: {bad}')
            license_path = {apk: 'assets/LICENSE', desktop_zip: windows+'/LICENSE', source_zip: 'SoundLink/LICENSE'}[f]
            if z.read(license_path) != license_text:
                raise SystemExit(f'License mismatch in {f}')
            if f == source_zip and 'SoundLink/android/gradle/wrapper/gradle-wrapper.jar' not in z.namelist():
                raise SystemExit('Missing Gradle wrapper')
    checksums.append(f'{sha256(f.read_bytes()).hexdigest()}  {f.relative_to(dist).as_posix()}\n')
(dist/'SHA256SUMS.txt').write_text(''.join(checksums), encoding='utf-8')
print(''.join(checksums), end='')
