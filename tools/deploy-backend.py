#!/usr/bin/env python3
"""Build an explicit backend release and deploy only owned game containers.

Run after validation. The first deployment requires a cold migrated data/keys
directory on the host; this script never invents keys or replaces account data.
SSH uses the normal known_hosts and agent/password configuration.
"""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import tarfile

ROOT=Path(__file__).resolve().parents[1]

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host',default='root@ball.714217.xyz')
    parser.add_argument('--control-path')
    parser.add_argument('--remote-root',default='/mnt/sata2-4/ballofball')
    parser.add_argument('--dotnet',default=str(Path.home()/'.dotnet/dotnet'))
    parser.add_argument('--node',default='node')
    parser.add_argument('--stage-only',action='store_true',help='Build and upload images, without stopping any service')
    args=parser.parse_args()
    stamp=datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    release=stamp+'-'+os.urandom(3).hex()
    stage=ROOT/'work/backend-releases'/release
    stage.mkdir(parents=True)
    ssh=['ssh','-o','BatchMode=yes']
    if args.control_path:ssh+=['-o','ControlPath='+args.control_path]
    ssh+=[args.host]
    def remote(command,**kwargs):return subprocess.run(ssh+[command],check=True,**kwargs)
    def sources():
        result={}
        for folder,pattern in [('server/room','*.cs'),('server/business/src','*.ts'),('unity_ball/Assets/Ball/Domain','*.cs'),
                           ('server/protocol','*.proto'),('server/protocol','*.cs'),('server/deployment','*')]:
            for path in sorted((ROOT/folder).glob(pattern)):
                if path.is_file():result[str(path.relative_to(ROOT))]=hashlib.sha256(path.read_bytes()).hexdigest()
        for folder in ["server/room","server/domain","server/protocol","server/business"]:
            for path in (ROOT/folder).glob("*.csproj"):
                result[str(path.relative_to(ROOT))]=hashlib.sha256(path.read_bytes()).hexdigest()
        return result
    source=sources()
    # Staging never mutates live DLLs, state or Unity resources.
    with (stage/'build.log').open('w') as log:
        subprocess.run([args.dotnet,'publish',str(ROOT/'server/room/Ball.RoomServer.csproj'),'-c','Release','-r','linux-x64',
            '--self-contained','false','--artifacts-path',str(stage/'build-artifacts'),'-o',str(stage/'context/room')],check=True,stdout=log,stderr=log)
        subprocess.run([args.node,'node_modules/typescript/bin/tsc','--outDir',str(stage/'context/business/dist')],
            cwd=ROOT/'server/business',check=True,stdout=log,stderr=log)
    for name in ['package.json','package-lock.json']:
        shutil.copy2(ROOT/'server/business'/name,stage/'context/business'/name)
    shutil.copytree(ROOT/'server/deployment',stage/'context/deployment')
    files={str(path.relative_to(stage/'context')):hashlib.sha256(path.read_bytes()).hexdigest()
        for path in sorted((stage/'context').rglob('*')) if path.is_file()}
    if source!=sources():raise RuntimeError("Backend source changed during build; nothing uploaded")
    manifest={'release':release,'files':files,'platform':'linux-x64','endpoint':'http://ball.714217.xyz:7080',
        'source':source,
        'rules':{'freePlayers':50,'teams':8,'teamMembers':5,'durationSeconds':720,'minimumLateJoinAiSeats':10,
                 'roundNicknameMaxLength':14,'initialAndRespawnScore':50,'foodScore':1,
                 'accountAvatar':{'catalog':'builtin-name-skin-texture-id-plus-one','count':317,'default':0},
                 'socialNotices':'negotiated-target-player-only-watch30s-cooldown-join-after-attach',
                 'roomVoice':{'codec':'opus-16khz-mono-16kbps','maximumSeconds':5,'maximumBytes':24576,
                    'transport':'scoped-ephemeral-HTTP-with-tiny-reliable-notices','retentionSeconds':30,'spectators':'listen-only',
                    'audience':{'free':'all-current-committed-peers','teams':'authoritative-team-members',
                        'teamSpectators':'pinned-target-team-listen-only'},
                    'floor':'negotiated-channel-exclusive-recording-through-playback','floorLeaseSeconds':15,
                    'channelBudgets':'independent-rate-receipts-and-eight-clip-cache-per-channel'},
                 'freeRejoin':'new-admission-epoch-retain-first-departure-no-duplicate-awards-final-seat-authority',
                 'respawnProtectionSeconds':3,'matchFeedback':'negotiated-reliable-global',
                 'spectatorCounts':'negotiated-live-committed-watch-sessions-zero-hidden',
                 'spectatingBrowser':{'modes':['all','free','teams'],'batchSize':4,'refreshSeconds':5,
                    'source':'committed-live-humans-public-rooms-current-admission','counts':'pinned-target-live-watchers'},'ingestionBanners':'enemy-final-fragment-only','newTeamAiSupport':'feed-split-then-farm-return-at-largest-cell-180',
                 'teamAi':{'unrankedDefault':1,'levels':[1,2,3],'selection':'authoritative-highest-party-member-rank-at-enqueue',
                    'rankTiers':{'low':['bronze','silver','gold','platinum'],'medium':['diamond','master'],'high':['king','supergod']},
                    'manualSelection':False,'strengthControlsVisible':False,'legacyChoiceEndpoint':'authenticated-409-ai_difficulty_automatic',
                    'customTeams':'highest-human-rank-on-explicit-start-after-roster-lock','queueAndRoomStrength':'frozen-until-next-match',
                    'matchmaking':'separate-pool-per-difficulty','humanTeams':'farm-deliver-all-strengths-return-at-largest-cell-180',
                    'pureBotLow':'independent-forage','pureBotMedium':'forage-hunt-safe-split',
                    'pureBotHigh':'stable-pairs-2-2-roaming-supplier-safe-spike-harvest',
                    'legacyMissingDifficulty':0,'trainedModel':False},
                 'teamWorld':{'food':3400,'minimumViruses':18,'foodRefillPerThreeTicks':60,'virusRefillPer25Ticks':6},
                 'freeWorld':{'food':3000,'minimumViruses':14,'foodRefillPerThreeTicks':36,'virusRefillPer25Ticks':2,
                    'botPolicy':'softened-legacy-perception-82-percent-attack-cooldown-5.2-seconds-deterministic-steering-mistakes-rare-human-offer'},
                 'idleParty':'expire-offline-members-captain-kick-queued-roster-cancel-first',
                 'teamCompass':'negotiated-whole-player-center-with-shared-presentation-clock-legacy-body-anchor-fallback',
                 'matchingSearch':{'minimumSeconds':10,'aiFallbackSeconds':20,'offlineAttemptTimeoutSeconds':120},
                 'rankRules':{'version':3,'starSlots':[2,3,3,4,5,5,5],'divisions':[1,1,2,2,3,3,3],'supergodStages':10,'starsPerSupergodStage':100,'lastStageUncapped':True,'supergodFirstOnly':True},
                 'newMatchFeedBoundary':'stop-normal-slide-tangent','ownedPhysicsCodec':2,
                 'spores':{'count':6265,'bundledImages':71,'remoteImages':6194,'remotePacks':14,'free':5,'taskItems':48,'shopItems':6212,'achievementAlternatives':60,'catalogVersion':'spores-20261017-v2','progress':'completed-matchmaking-authoritative-results'}}}
    (stage/'context/release.json').write_text(json.dumps(manifest,indent=2)+'\n')
    archive=stage/'release.tar.gz'
    with tarfile.open(archive,'w:gz') as tar:
        for path in sorted((stage/'context').iterdir()):tar.add(path,arcname=path.name)
    base=shlex.quote(args.remote_root);destination=shlex.quote(args.remote_root+'/releases/'+release)
    remote(f'test -d {base} && mkdir -p {destination}')
    with archive.open('rb') as data:remote(f'tar -xzf - -C {destination}',stdin=data)
    remote_files=remote(f'cd {destination} && sha256sum '+ ' '.join(shlex.quote(name) for name in files),capture_output=True,text=True).stdout
    received={}
    for line in remote_files.splitlines():
        digest,name=line.split(None,1);received[name.strip()]=digest
    if received!=files:raise RuntimeError('Remote release content differs from local artifact manifest')
    label=f'--label ball.owner=xyz.714217.ball --label ball.release={shlex.quote(release)}'
    with (stage/'remote-build.log').open('w') as log:
        remote(f'cd {destination} && docker build {label} -f deployment/room.Dockerfile -t ball-room:{release} .',stdout=log,stderr=log)
        remote(f'cd {destination} && docker build {label} -f deployment/business.Dockerfile -t ball-business:{release} .',stdout=log,stderr=log)
    if not args.stage_only:
        remote(f'BALL_DEPLOY_ROOT={base} sh {destination}/deployment/run-release.sh {shlex.quote(release)}')
    (stage/'result.json').write_text(json.dumps({'release':release,'staged':True,'deployed':not args.stage_only,
        'remoteRoot':args.remote_root,'archiveSha256':hashlib.sha256(archive.read_bytes()).hexdigest()},indent=2)+'\n')
    print(json.dumps({'release':release,'deployed':not args.stage_only,'evidence':str(stage)}))

if __name__=='__main__':main()
