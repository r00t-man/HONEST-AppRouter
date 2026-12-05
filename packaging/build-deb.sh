#!/usr/bin/env bash
# Сборка базового пакета. Версия — из единого файла VERSION.
# Xray поставляется вместе с пакетом из проверенного артефакта (XRAY_DIR).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="$(tr -d '[:space:]' < "$ROOT/VERSION")"
DEB_VERSION="${VERSION/-/\~}"
OUT="${1:-$ROOT/dist/linux-deb}"
XRAY_DIR="${XRAY_DIR:-}"
XRAY_SHA256="${XRAY_SHA256:-e87bce586acdb9136aa5b1f1d9c8db9f1ea1d145b6d86368c7f6f662f9f6a66d}"

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/DEBIAN" "$STAGE/opt/honest-approuter/app" "$STAGE/usr/bin" \
         "$STAGE/lib/systemd/system" "$STAGE/usr/share/doc/honest-approuter"

cp -a "$ROOT/dist/linux-x64/." "$STAGE/opt/honest-approuter/app/"
chmod +x "$STAGE/opt/honest-approuter/app/har"
ln -sf /opt/honest-approuter/app/har "$STAGE/usr/bin/har"

if [ -n "$XRAY_DIR" ] && [ -x "$XRAY_DIR/xray" ]; then
  ACTUAL="$(sha256sum "$XRAY_DIR/xray" | awk '{print $1}')"
  if [ "$ACTUAL" != "$XRAY_SHA256" ]; then
    echo "ОШИБКА: sha256 xray не совпадает" >&2
    echo "  ожидалось: $XRAY_SHA256" >&2
    echo "  получено:  $ACTUAL" >&2
    exit 1
  fi
  mkdir -p "$STAGE/opt/honest-approuter/xray"
  cp -a "$XRAY_DIR"/* "$STAGE/opt/honest-approuter/xray/"
  chmod 0755 "$STAGE/opt/honest-approuter/xray/xray"
  echo "xray включён в пакет (sha256 проверен)"
else
  echo "ВНИМАНИЕ: XRAY_DIR не задан — пакет будет без движка (см. packaging/xray-pin.md)" >&2
fi

install -m 0644 "$ROOT/packaging/debian/systemd/honest-approuter.service" \
  "$STAGE/lib/systemd/system/honest-approuter.service"
install -m 0644 "$ROOT/VERSION" "$STAGE/opt/honest-approuter/VERSION"

sed "s/@VERSION@/$DEB_VERSION/g" "$ROOT/packaging/debian/DEBIAN/control" > "$STAGE/DEBIAN/control"
for s in preinst postinst prerm postrm; do
  install -m 0755 "$ROOT/packaging/debian/DEBIAN/$s" "$STAGE/DEBIAN/$s"
  sed -i "s/@VERSION@/$DEB_VERSION/g" "$STAGE/DEBIAN/$s"
done

cp "$ROOT/README.md" "$STAGE/usr/share/doc/honest-approuter/README.md" 2>/dev/null || true

mkdir -p "$OUT"
DEB="$OUT/honest-approuter_${DEB_VERSION}_amd64.deb"
dpkg-deb --root-owner-group -Zxz --build "$STAGE" "$DEB" >/dev/null
echo "built: $DEB"
sha256sum "$DEB"