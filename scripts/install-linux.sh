#!/usr/bin/env bash
set -Eeuo pipefail

readonly REPOSITORY="${HAR_REPOSITORY:-r00t-man/HONEST-AppRouter}"
readonly VERSION="${HAR_VERSION:-0.3.0-alpha.dev}"
readonly TAG="${HAR_TAG:-v${VERSION}}"
readonly PACKAGE_VERSION="${VERSION/-/~}"
readonly MAIN_PACKAGE="honest-approuter_${PACKAGE_VERSION}_amd64.deb"
readonly AWG_PACKAGE="honest-approuter-awg-engine_${PACKAGE_VERSION}_amd64.deb"
readonly RELEASE_URL="https://github.com/${REPOSITORY}/releases/download/${TAG}"
readonly REPOSITORY_URL="https://raw.githubusercontent.com/${REPOSITORY}/main/release"

with_awg=false

usage() {
  cat <<'EOF'
Usage: install-linux.sh [--with-awg]

Downloads a tagged HONEST AppRouter release, verifies SHA-256 checksums, and
installs it with APT. The optional AWG engine is never enabled automatically.
EOF
}

while (($#)); do
  case "$1" in
    --with-awg) with_awg=true ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
  shift
done

if [[ ${EUID} -ne 0 ]]; then
  echo "Run this installer as root (for example: curl ... | sudo bash)." >&2
  exit 1
fi

case "$(dpkg --print-architecture 2>/dev/null || true)" in
  amd64) ;;
  *) echo "Only Debian/Ubuntu amd64 systems are supported by this release." >&2; exit 1 ;;
esac

for command in curl sha256sum apt-get systemctl; do
  if ! command -v "$command" >/dev/null 2>&1; then
    echo "Required command is missing: $command" >&2
    exit 1
  fi
done

work_dir="$(mktemp -d /tmp/honest-approuter-install.XXXXXX)"
cleanup() {
  rm -f "$work_dir/SHA256SUMS.txt" "$work_dir/$MAIN_PACKAGE" "$work_dir/$AWG_PACKAGE"
  rmdir "$work_dir" 2>/dev/null || true
}
trap cleanup EXIT

# GitHub заменяет "~" в именах ассетов на "."; пробуем оба варианта.
asset_name() {
  printf '%s' "${1//\~/.}"
}

download() {
  local name="$1" sanitized
  sanitized="$(asset_name "$name")"

  echo "Downloading $name..."
  if ! curl --proto '=https' --tlsv1.2 --fail --location --silent --show-error \
    --output "$work_dir/$name" "$RELEASE_URL/$sanitized"; then
    if ! curl --proto '=https' --tlsv1.2 --fail --location --silent --show-error \
      --output "$work_dir/$name" "$RELEASE_URL/$name"; then
      echo "Release asset is not available; using the verified package from main/release."
      curl --proto '=https' --tlsv1.2 --fail --location --silent --show-error \
        --output "$work_dir/$name" "$REPOSITORY_URL/$name"
    fi
  fi
}

# Сумма сверяется по таблице SHA256SUMS: имя в таблице может содержать "~",
# а скачанный ассет — "."; сравниваем именно хеши файла.
verify_checksum() {
  local name="$1" sanitized expected actual
  sanitized="$(asset_name "$name")"

  expected="$(awk -v a="$name" -v b="$sanitized" '$2 == a || $2 == b { print $1; exit }' "$work_dir/SHA256SUMS.txt")"

  if [ -z "$expected" ]; then
    echo "Checksum entry for $name not found in SHA256SUMS.txt" >&2
    exit 1
  fi

  actual="$(sha256sum "$work_dir/$name" | awk '{ print $1 }')"

  if [ "$expected" != "$actual" ]; then
    echo "Checksum mismatch for $name" >&2
    exit 1
  fi

  echo "  verified: $name"
}

download SHA256SUMS.txt
download "$MAIN_PACKAGE"
if [[ "$with_awg" == true ]]; then
  download "$AWG_PACKAGE"
fi

echo "Verifying SHA-256 checksums..."
verify_checksum "$MAIN_PACKAGE"
if [[ "$with_awg" == true ]]; then
  verify_checksum "$AWG_PACKAGE"
fi

echo "Installing HONEST AppRouter $VERSION..."
apt-get install -y "$work_dir/$MAIN_PACKAGE"
systemctl enable --now honest-approuter.service

if [[ "$with_awg" == true ]]; then
  apt-get install -y "$work_dir/$AWG_PACKAGE"
  echo "AWG engine installed but not enabled. Enable it explicitly with: sudo har awg enable"
fi

systemctl is-active --quiet honest-approuter.service
echo "HONEST AppRouter installed successfully. Start the interface with: sudo har tui"
