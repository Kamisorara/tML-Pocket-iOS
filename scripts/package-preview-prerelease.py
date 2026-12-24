#!/usr/bin/env python3
"""Package bundled and game-free Preview IPAs for re-signing by a sideloader."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import plistlib
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def verify_input(ipa):
    channels = json.loads((ROOT / 'scripts/launcher-channels.json').read_text())
    expected = channels['preview']['artifact_sha256']
    with ipa.open('rb') as stream:
        digest = hashlib.file_digest(stream, 'sha256').hexdigest()
    if digest != expected:
        raise ValueError('Game input must match preview.artifact_sha256 in launcher-channels.json')
    subprocess.run([sys.executable, str(ROOT / 'scripts/verify-legacy-baseline.py'), str(ipa)], check=True)


def add_game(ipa, app):
    with zipfile.ZipFile(ipa) as archive:
        prefix = 'Payload/RotatingArtLauncher.iOS.app/BundledGames/'
        for item in archive.infolist():
            if not item.filename.startswith(prefix) or item.is_dir():
                continue
            relative = PurePosixPath(item.filename[len(prefix):])
            if relative.is_absolute() or '..' in relative.parts:
                raise ValueError('Invalid game archive path')
            if any(part.startswith('._') for part in relative.parts):
                continue
            target = app / 'BundledGames' / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            with archive.open(item) as source, target.open('wb') as destination:
                shutil.copyfileobj(source, destination)
            if mode := (item.external_attr >> 16) & 0o777:
                target.chmod(mode)


def stage_jit_script(app):
    source = ROOT / 'scripts/stikdebug/tml-jit26.js'
    target = app / 'JIT' / source.name
    if not target.is_file():
        raise ValueError('The app must bundle JIT/tml-jit26.js')
    source_data = source.read_bytes().replace(b'\r\n', b'\n')
    target_data = target.read_bytes().replace(b'\r\n', b'\n')
    expected = hashlib.sha256(source_data).hexdigest()
    actual = hashlib.sha256(target_data).hexdigest()
    if actual != expected:
        raise ValueError('Bundled tml-jit26.js does not match the repository script')
    target.write_bytes(source_data)
    (target.parent / f'{target.name}.sha256').write_text(expected + '\n')


def sign_for_sideloading(app):
    # No developer identity, team ID, device UDIDs or signing secrets in releases.
    for profile in app.rglob('embedded.mobileprovision'):
        profile.unlink()
    for signature in sorted(app.rglob('_CodeSignature'), reverse=True):
        shutil.rmtree(signature)
    for library in sorted(app.rglob('*.dylib')):
        subprocess.run(['codesign', '--force', '--sign', '-', '--timestamp=none', str(library)], check=True)
    for framework in sorted(app.rglob('*.framework'), key=lambda path: len(path.parts), reverse=True):
        subprocess.run(['codesign', '--force', '--sign', '-', '--timestamp=none', str(framework)], check=True)
    entitlements = app.parent.parent / 'sideload.entitlements'
    entitlements.write_bytes(plistlib.dumps({
        'get-task-allow': True,
        'com.apple.developer.kernel.increased-memory-limit': True,
    }))
    subprocess.run(['codesign', '--force', '--sign', '-', '--entitlements', str(entitlements),
                    '--generate-entitlement-der', '--timestamp=none', str(app)], check=True)
    subprocess.run(['codesign', '--verify', '--deep', '--strict', str(app)], check=True)


def package(app, output):
    subprocess.run(['xattr', '-cr', str(app)], check=True)
    sign_for_sideloading(app)
    with zipfile.ZipFile(output, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in sorted(app.rglob('*')):
            if path.is_symlink():
                raise ValueError('Unexpected symlink in app bundle')
            if path.is_file():
                archive.write(path, 'Payload/' + app.name + '/' + path.relative_to(app).as_posix())
    limit = json.loads((ROOT / 'scripts/legacy-baseline.json').read_text())['max_ipa_bytes']
    if output.stat().st_size > limit:
        raise ValueError(f'{output.name} exceeds {limit} bytes')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--verify-input', type=Path)
    parser.add_argument('--app', type=Path)
    parser.add_argument('--game-source', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--game-free-only', action='store_true',
                        help='Package the dual-runtime app without a bundled game input')
    parser.add_argument('--debug-bundled', action='store_true', help='Package an app already containing the pinned local Terraria 1.3 debug payload (JITless or dual runtime)')
    args = parser.parse_args()
    if args.verify_input:
        verify_input(args.verify_input)
        return
    if args.game_free_only:
        if args.game_source:
            parser.error('--game-free-only cannot be combined with --game-source')
        if not args.app or not args.output:
            parser.error('--game-free-only requires --app and --output')
        channels = json.loads((ROOT / 'scripts/launcher-channels.json').read_text())['preview']
        info = plistlib.loads((args.app / 'Info.plist').read_bytes())
        if info['CFBundleIdentifier'] != channels['bundle_id'] or info['CFBundleDisplayName'] != channels['name']:
            raise ValueError('Game-free packages must retain the Preview identity')
        if not (args.app / 'Frameworks/CoreCLR/libcoreclr.dylib').is_file():
            raise ValueError('Expected the dual JIT/JITless Preview build')
        if not (args.app / 'Assets/PocketGameFonts').is_dir():
            raise ValueError('Expected the native gameplay font assets')
        if (args.app / 'BundledGames').exists():
            raise ValueError('Game-free-only packaging requires a game-free build input')
        args.output.mkdir(parents=True, exist_ok=True)
        version = info['CFBundleShortVersionString']
        build = info['CFBundleVersion']
        output = args.output / f'tModLoader-Preview-{version}-{build}-game-free.ipa'
        with tempfile.TemporaryDirectory(prefix='ral-game-free-') as temporary:
            app = Path(temporary) / 'Payload' / args.app.name
            app.parent.mkdir()
            shutil.copytree(args.app, app)
            stage_jit_script(app)
            package(app, output)
        (args.output / 'SHA256SUMS.txt').write_text(
            f'{hashlib.sha256(output.read_bytes()).hexdigest()}  {output.name}\n')
        print('Packaged game-free dual-runtime Preview:', output)
        return
    if args.debug_bundled:
        if not args.app or not args.output:
            parser.error('--debug-bundled requires --app and --output')
        channels = json.loads((ROOT / 'scripts/launcher-channels.json').read_text())['preview']
        info = plistlib.loads((args.app / 'Info.plist').read_bytes())
        if info['CFBundleIdentifier'] != channels['bundle_id'] or info['CFBundleDisplayName'] != channels['name']:
            raise ValueError('Debug packages must retain the private Preview identity')
        if not (args.app / 'BundledGames/tModLoader-1.3/tModLoader.Legacy.exe').is_file():
            raise ValueError('Build with the pinned local debug game payload first')
        args.output.mkdir(parents=True, exist_ok=True)
        output = args.output / f"tModLoader-Preview-{info['CFBundleShortVersionString']}-{info['CFBundleVersion']}-swiftui-debug-bundled.ipa"
        if output.exists():
            raise FileExistsError(f'Refusing to overwrite an existing debug artifact: {output}')
        with tempfile.TemporaryDirectory(prefix='ral-debug-preview-') as temporary:
            app = Path(temporary) / 'Payload' / args.app.name
            app.parent.mkdir()
            shutil.copytree(args.app, app)
            stage_jit_script(app)
            pending = output.with_suffix('.ipa.pending')
            if pending.exists():
                raise FileExistsError(pending)
            try:
                package(app, pending)
                subprocess.run([sys.executable, str(ROOT / 'scripts/verify-legacy-baseline.py'), str(pending)], check=True)
                pending.replace(output)
            finally:
                pending.unlink(missing_ok=True)
        print('Packaged private bundled debug Preview:', output)
        return
    if not all((args.app, args.game_source, args.output)):
        parser.error('Provide --app, --game-source and --output')
    verify_input(args.game_source)
    channels = json.loads((ROOT / 'scripts/launcher-channels.json').read_text())['preview']
    info = plistlib.loads((args.app / 'Info.plist').read_bytes())
    if info['CFBundleIdentifier'] != channels['bundle_id'] or info['CFBundleDisplayName'] != channels['name']:
        raise ValueError('Only the separate tModLoader Preview channel may be packaged')
    if not (args.app / 'Frameworks/CoreCLR/libcoreclr.dylib').is_file():
        raise ValueError('Expected the dual JIT/JITless Preview build')
    if (args.app / 'BundledGames').exists():
        raise ValueError('Build input must be game-free; bundled assets come only from the pinned IPA')
    args.output.mkdir(parents=True, exist_ok=True)
    version = info['CFBundleShortVersionString']
    build = info['CFBundleVersion']
    name = f'tModLoader-Preview-{version}-{build}'
    outputs = []
    with tempfile.TemporaryDirectory(prefix='ral-prerelease-') as temporary:
        app = Path(temporary) / 'Payload' / args.app.name
        app.parent.mkdir()
        shutil.copytree(args.app, app)
        stage_jit_script(app)
        for variant in ('game-free', 'bundled'):
            if variant == 'bundled':
                add_game(args.game_source, app)
            output = args.output / f'{name}-{variant}.ipa'
            package(app, output)
            if variant == 'bundled':
                subprocess.run([sys.executable, str(ROOT / 'scripts/verify-legacy-baseline.py'), str(output)], check=True)
            else:
                with zipfile.ZipFile(output) as archive:
                    if any('/BundledGames/' in entry or entry.endswith('.mobileprovision') for entry in archive.namelist()):
                        raise ValueError('Game payload or provisioning profile in game-free IPA')
            outputs.append(output)
    (args.output / 'SHA256SUMS.txt').write_text(''.join(
        f'{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}\n' for path in outputs))
    print('Packaged both Preview variants:', *(str(path) for path in outputs))


if __name__ == '__main__':
    main()
