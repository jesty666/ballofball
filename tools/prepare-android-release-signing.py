#!/usr/bin/env python3
"""Create a persistent local Android release identity once; never replace a key."""
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile

directory = Path.home() / '.local/share/ballofball/android-signing'
directory.mkdir(parents=True, mode=0o700, exist_ok=True)
os.chmod(directory, 0o700)
config = directory / 'release-signing.json'
keystore = directory / 'cellgarden-release.keystore'
if config.exists():
    data = json.loads(config.read_text())
    if not Path(data['keystore']).is_file():
        raise SystemExit('Existing signing configuration has no keystore; restore its backup, do not generate a replacement.')
    print('Using existing private signing configuration:', config)
elif keystore.exists():
    raise SystemExit('Existing keystore has no configuration; restore its signing credentials, do not overwrite it.')
else:
    version_file = Path(__file__).resolve().parents[1] / 'unity_ball/ProjectSettings/ProjectVersion.txt'
    version = next(line.split(': ', 1)[1] for line in version_file.read_text().splitlines() if line.startswith('m_EditorVersion:'))
    keytool = Path('/Applications/Unity/Hub/Editor') / version / 'PlaybackEngines/AndroidPlayer/OpenJDK/bin/keytool'
    password = secrets.token_urlsafe(36)
    environment = dict(os.environ, BALL_RELEASE_STORE_PASSWORD=password, BALL_RELEASE_KEY_PASSWORD=password)
    with tempfile.TemporaryDirectory(prefix='create-', dir=directory) as temporary:
        created = Path(temporary) / 'release.keystore'
        subprocess.run([str(keytool), '-genkeypair', '-noprompt', '-storetype', 'JKS', '-keystore', str(created),
                        '-alias', 'cellgarden', '-keyalg', 'RSA', '-keysize', '3072', '-validity', '10000',
                        '-dname', 'CN=BallOfBall,OU=Indie,O=CellGarden,C=CN',
                        '-storepass:env', 'BALL_RELEASE_STORE_PASSWORD', '-keypass:env', 'BALL_RELEASE_KEY_PASSWORD'],
                       env=environment, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        os.chmod(created, 0o600)
        created.rename(keystore)
    descriptor = os.open(config, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(descriptor, 'w') as file:
        json.dump({'keystore': str(keystore), 'alias': 'cellgarden', 'storePassword': password, 'keyPassword': password}, file)
    (directory / 'README.txt').write_text('Android release signing identity for org.cellgarden.offline.\n'
        'Back up this entire directory privately, including the keystore and release-signing.json.\n'
        'Keep the same identity for every future APK update. Never commit or share its credentials.\n')
    print('Created persistent private signing configuration:', config)
