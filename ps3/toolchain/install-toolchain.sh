#!/bin/bash
# Installs the prebuilt PS3 toolchain (ppu/spu GCC 13.2, newlib, PSL1GHT, ps3libraries
# tools) into /usr/local/ps3dev WITHOUT Docker, by pulling the layers of the Docker Hub
# image hldtux/ps3dev straight from the registry HTTP API, plus NVIDIA's libCg.so
# (needed by PSL1GHT's cgcomp shader compiler).
#
# Tested in an Arch Linux WSL1 distro (no virtualization needed). Needs curl, tar, gzip.
#   wsl -d Arch -u root -- bash /mnt/c/.../ps3/toolchain/install-toolchain.sh
set -euo pipefail

IMG=hldtux/ps3dev
# linux/amd64 manifest of hldtux/ps3dev:latest as pulled on 2026-12-13
DIGEST=sha256:c073b0a4114863b92f24ed26792dd4e9f2515d525c7acea72d6ea403aebaa348
# the layer that holds /usr/local/ps3dev (the 4th layer of that manifest)
TOOLCHAIN_LAYER=sha256:8c1a2eae874c77832f27e92ab8d24457cd2b0fbba7a3fac273a7cad6cafa534c
CG_URL=https://developer.download.nvidia.com/cg/Cg_3.1/Cg-3.1_April2012_x86_64.tgz
CG_SHA256=e8ff01e6cc38d1b3fd56a083f5860737dbd2f319a39037528fb1a74a89ae9878

PREFIX=/usr/local/ps3dev
WORK=${WORK:-/opt/ps3img}
mkdir -p "$WORK"
cd "$WORK"

token() {
    curl -fsS "https://auth.docker.io/token?service=registry.docker.io&scope=repository:$IMG:pull" |
        sed -E 's/.*"token":"([^"]+)".*/\1/'
}

if [ ! -s toolchain-layer.tgz ]; then
    TOKEN=$(token)
    echo "manifest $IMG@$DIGEST"
    curl -fsS -H "Authorization: Bearer $TOKEN" \
        -H "Accept: application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json" \
        "https://registry-1.docker.io/v2/$IMG/manifests/$DIGEST" | tr -d '\n ' > manifest.json
    grep -q "$TOOLCHAIN_LAYER" manifest.json || { echo "layer $TOOLCHAIN_LAYER not in manifest"; exit 1; }
    echo "downloading toolchain layer (~240 MB)"
    curl -fL -H "Authorization: Bearer $TOKEN" -o toolchain-layer.tgz \
        "https://registry-1.docker.io/v2/$IMG/blobs/$TOOLCHAIN_LAYER"
fi
echo "${TOOLCHAIN_LAYER#sha256:}  toolchain-layer.tgz" | sha256sum -c -

rm -rf "$WORK/root" && mkdir -p "$WORK/root"
tar xzf toolchain-layer.tgz -C "$WORK/root" usr/local/ps3dev
rm -rf "$PREFIX"
mv "$WORK/root/usr/local/ps3dev" "$PREFIX"

# NVIDIA Cg Toolkit 3.1 runtime: cgcomp dlopen()s libCg.so
[ -s cg.tgz ] || curl -fL -o cg.tgz "$CG_URL"
echo "$CG_SHA256  cg.tgz" | sha256sum -c -
rm -rf cg && mkdir cg && tar xzf cg.tgz -C cg ./usr/lib64/libCg.so
mkdir -p "$PREFIX/cg/lib64"
cp cg/usr/lib64/libCg.so "$PREFIX/cg/lib64/"

export PATH=$PREFIX/bin:$PREFIX/ppu/bin:$PATH
ppu-gcc --version | head -1
LD_LIBRARY_PATH=$PREFIX/cg/lib64 cgcomp 2>&1 | head -1 || true
echo "installed to $PREFIX"
