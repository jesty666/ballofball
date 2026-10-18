#!/bin/sh
# Runs on the Docker host. All application state lives outside release images.
set -eu
ball_root=${BALL_DEPLOY_ROOT:-/mnt/sata2-4/ballofball}
ball_release=${1:?release id required}
case "$ball_release" in *[!a-zA-Z0-9_-]*|'') echo 'Invalid release id' >&2;exit 2;; esac
ball_owner=xyz.714217.ball
test -f "$ball_root/secrets.env"
test -f "$ball_root/releases/$ball_release/release.json"
mkdir "$ball_root/.deploy-lock" 2>/dev/null || { echo 'Another deployment holds the lock' >&2;exit 1; }
trap 'rmdir "$ball_root/.deploy-lock"' EXIT
for ball_name in ball-business ball-room;do
  if docker inspect "$ball_name" >/dev/null 2>&1;then
    test "$(docker inspect -f '{{index .Config.Labels "ball.owner"}}' "$ball_name")" = "$ball_owner" || {
      echo "Refusing to replace unowned container $ball_name" >&2;exit 1;
    }
  fi
done
test "$(docker image inspect -f '{{index .Config.Labels "ball.release"}}' "ball-business:$ball_release")" = "$ball_release"
test "$(docker image inspect -f '{{index .Config.Labels "ball.release"}}' "ball-room:$ball_release")" = "$ball_release"
# Stop business first so the embedded database closes before the authority.
for ball_name in ball-business ball-room;do
  if docker inspect "$ball_name" >/dev/null 2>&1;then docker stop -t 90 "$ball_name" >/dev/null;fi
done
mkdir -p "$ball_root/backups"
umask 077
ball_backup="$ball_root/backups/before-$ball_release-$(date +%s)-$$.tar.gz"
tar -czf "$ball_backup" -C "$ball_root" data secrets.env
for ball_name in ball-business ball-room;do
  if docker inspect "$ball_name" >/dev/null 2>&1;then docker rm "$ball_name" >/dev/null;fi
done
docker run -d --name ball-room --label "ball.owner=$ball_owner" --label "ball.release=$ball_release" \
  --restart unless-stopped --network host --security-opt no-new-privileges --cap-drop ALL \
  --memory 1536m --cpus 2 --stop-timeout 90 --log-opt max-size=20m --log-opt max-file=3 \
  --env-file "$ball_root/secrets.env" -v "$ball_root/data:/data" "ball-room:$ball_release" >/dev/null
ball_try=0
until curl --noproxy '*' -fs --max-time 3 'http://[::1]:7081/health' >/dev/null;do
  ball_try=$((ball_try+1));test "$ball_try" -lt 60 || { echo 'Room readiness failed; cold backup retained' >&2;exit 1; };sleep 1
done
docker run -d --name ball-business --label "ball.owner=$ball_owner" --label "ball.release=$ball_release" \
  --restart unless-stopped --network host --security-opt no-new-privileges --cap-drop ALL \
  --memory 1024m --cpus 1 --stop-timeout 90 --log-opt max-size=20m --log-opt max-file=3 \
  --env-file "$ball_root/secrets.env" -v "$ball_root/data:/data" "ball-business:$ball_release" >/dev/null
ball_try=0
until curl --noproxy '*' -fs --max-time 5 'http://[::1]:7080/health' > "$ball_root/releases/$ball_release/health.json";do
  ball_try=$((ball_try+1));test "$ball_try" -lt 90 || { echo 'Business readiness failed; cold backup retained' >&2;exit 1; };sleep 1
done
docker exec ball-business node business-health.mjs
ln -sfn "releases/$ball_release" "$ball_root/current"
echo "Game services running: $ball_release"
