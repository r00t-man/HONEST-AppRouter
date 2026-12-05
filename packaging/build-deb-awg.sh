#!/usr/bin/env bash
# Сборка необязательного модуля AmneziaWG. Версия базы — из VERSION (жёсткая совместимость).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="$(tr -d '[:space:]' < "$ROOT/VERSION")"
DEB_VERSION="${VERSION/-/\~}"
OUT="${1:-$ROOT/dist/linux-deb}"
ENGINE_BIN="${ENGINE_BIN:-/opt/honest-approuter/awg/mihomo}"
ENGINE_VERSION_RAW="$("$ENGINE_BIN" -v 2>/dev/null | head -1 || echo unknown)"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/DEBIAN" "$STAGE/opt/honest-approuter/awg" "$STAGE/lib/systemd/system" \
         "$STAGE/usr/share/doc/honest-approuter-awg-engine"

install -m 0755 "$ENGINE_BIN" "$STAGE/opt/honest-approuter/awg/mihomo"
install -m 0644 "$ROOT/installer/systemd/honest-approuter-awg.service" \
  "$STAGE/lib/systemd/system/honest-approuter-awg.service"

cat > "$STAGE/opt/honest-approuter/awg/MODULE.json" <<JSON
{
  "module": "honest-approuter-awg-engine",
  "appVersion": "$DEB_VERSION",
  "engine": "mihomo",
  "engineVersion": "$ENGINE_VERSION_RAW",
  "license": "GPL-3.0",
  "source": "https://github.com/MetaCubeX/mihomo",
  "installedUtc": "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
}
JSON

sed "s/@VERSION@/$DEB_VERSION/g" "$ROOT/packaging/awg/DEBIAN/control" > "$STAGE/DEBIAN/control"
for f in postinst prerm postrm; do install -m 0755 "$ROOT/packaging/awg/DEBIAN/$f" "$STAGE/DEBIAN/$f"; done
cp "$ROOT/THIRD-PARTY-NOTICES.md" "$STAGE/usr/share/doc/honest-approuter-awg-engine/" 2>/dev/null || true

mkdir -p "$OUT"
DEB="$OUT/honest-approuter-awg-engine_${DEB_VERSION}_amd64.deb"
dpkg-deb --root-owner-group -Zxz --build "$STAGE" "$DEB" >/dev/null
echo "built: $DEB"
sha256sum "$DEB"