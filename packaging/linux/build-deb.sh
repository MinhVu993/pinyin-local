#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
VERSION="1.0.0"
PKG_NAME="pinyin-vg_${VERSION}_amd64"
STAGE_DIR="${REPO_ROOT}/artifacts/${PKG_NAME}"
OUT_DEB="${REPO_ROOT}/artifacts/${PKG_NAME}.deb"

echo "[1/4] Publishing PinyinIme.Linux (linux-x64, self-contained)..."
rm -rf "${STAGE_DIR}"
mkdir -p "${STAGE_DIR}/DEBIAN"
mkdir -p "${STAGE_DIR}/usr/lib/pinyin-vg"
mkdir -p "${STAGE_DIR}/usr/share/ibus/component"
mkdir -p "${STAGE_DIR}/usr/share/applications"
mkdir -p "${STAGE_DIR}/usr/share/pixmaps"

dotnet publish "${REPO_ROOT}/src/PinyinIme.Linux/PinyinIme.Linux.csproj" \
    -c Release \
    -r linux-x64 \
    --self-contained true \
    -o "${STAGE_DIR}/usr/lib/pinyin-vg"

echo "[2/4] Copying IBus component, desktop entry, icon, and DEBIAN metadata..."
cp "${SCRIPT_DIR}/pinyinvg.xml" "${STAGE_DIR}/usr/share/ibus/component/pinyinvg.xml"
cp "${SCRIPT_DIR}/pinyin-vg.desktop" "${STAGE_DIR}/usr/share/applications/pinyin-vg.desktop"
if [ -f "${REPO_ROOT}/src/PinyinIme.App/logo.png" ]; then
    cp "${REPO_ROOT}/src/PinyinIme.App/logo.png" "${STAGE_DIR}/usr/share/pixmaps/pinyin-vg.png"
fi

cp "${SCRIPT_DIR}/DEBIAN/control" "${STAGE_DIR}/DEBIAN/control"
cp "${SCRIPT_DIR}/DEBIAN/postinst" "${STAGE_DIR}/DEBIAN/postinst"
cp "${SCRIPT_DIR}/DEBIAN/postrm" "${STAGE_DIR}/DEBIAN/postrm"

echo "[3/4] Setting permissions..."
chmod 0755 "${STAGE_DIR}/DEBIAN/postinst" "${STAGE_DIR}/DEBIAN/postrm"
chmod 0755 "${STAGE_DIR}/usr/lib/pinyin-vg/PinyinIme.Linux"

echo "[4/4] Building ${OUT_DEB}..."
dpkg-deb --build "${STAGE_DIR}" "${OUT_DEB}"

echo "Done! Package created at: ${OUT_DEB}"
