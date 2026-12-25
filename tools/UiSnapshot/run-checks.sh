#!/usr/bin/env bash
# 화면 검사(Checks/*Checks.cs)를 한 기기 배치로 돌린다 — 검사마다 새 가짜 서버를 띄운다. 먼저 tools/UiSnapshot 을 빌드한다.
#   tools/UiSnapshot/run-checks.sh desktop|tablet|mobile [검사 이름…]
# 환경 변수: CONFIG(Debug) · OUT(캡처와 로그, shots) · JOBS(함께 돌릴 수, 3) · PORT(첫 포트, 20000) · LIMIT(검사 하나의 제한 시간 초, 1800)
set -u
cd "$(dirname "$0")/../.."
export MODE=${1:?desktop · tablet · mobile 가운데 하나}
export CONFIG=${CONFIG:-Debug} LIMIT=${LIMIT:-1800}
OUT=$(realpath -m "${OUT:-shots}") # 검사 도중 현재 폴더가 바뀐다
export OUT
shift
checks=("$@")
[ $# -gt 0 ] || mapfile -t checks < <(basename -a tools/UiSnapshot/Checks/*Checks.cs | sed 's/Checks\.cs$//')

run_check() {
  local port=$1 name=$2 out=$OUT/$MODE-$2
  mkdir -p "$out"
  python3 -I tools/FakePve/fake_pve.py "$port" > "$out/fakepve.log" 2>&1 &
  fake=$!
  trap 'kill "$fake" 2>/dev/null' EXIT
  for _ in $(seq 1 60); do grep -q '^listening' "$out/fakepve.log" && break; sleep 0.5; done
  timeout "$LIMIT" dotnet "tools/UiSnapshot/bin/$CONFIG/net10.0/UiSnapshot.dll" --port "$port" --out "$out" \
    --mode "$MODE" --target "check:$name" --serverlog "$out/fakepve.log" > "$out/log.txt" 2>&1
  grep -q '^DONE ok' "$out/log.txt" && { echo "통과 $MODE $name"; return 0; }

  echo "::error::화면 검사 $MODE/$name 실패 — $(grep '^DONE' "$out/log.txt" || echo '끝까지 돌지 못함')"
  grep '실패 |$' "$out/log.txt" || tail -n 30 "$out/log.txt"
  return 1
}
export -f run_check

port=${PORT:-20000}
for name in "${checks[@]}"; do
  echo "$port $name"
  port=$((port + 2)) # 접속 검사가 다음 포트를 꺼진 서버로 쓴다
done | xargs -P "${JOBS:-3}" -L 1 bash -c 'run_check "$@"' _
