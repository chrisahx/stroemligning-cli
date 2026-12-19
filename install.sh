#!/usr/bin/env bash
# Adapted from https://github.com/chrisahx/monta-cli/blob/main/install.sh
# (itself adapted from https://github.com/chrisahx/codehealth/blob/main/install.sh)
#
# MIT License
#
# Copyright (c) 2026 chrisahx
#
# Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
# associated documentation files (the "Software"), to deal in the Software without restriction, including
# without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
# copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
# following conditions:
#
# The above copyright notice and this permission notice shall be included in all copies or substantial
# portions of the Software.
#
# THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
# LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
# EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
# IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
# USE OR OTHER DEALINGS IN THE SOFTWARE.

set -euo pipefail
umask 077

repository_url="${STROEM_REPOSITORY_URL:-https://github.com/chrisahx/stroemligning-cli}"
install_dir="${STROEM_INSTALL_DIR:-${HOME:?HOME must be set}/.local/bin}"
version=latest
work_dir=
staged_link=
staged_bundle=

usage() {
  printf '%s\n' \
    'Install or update Stroem on Linux or macOS.' \
    '' \
    'Usage: bash install.sh [--version vMAJOR.MINOR.PATCH] [--install-dir PATH]' \
    '' \
    'Defaults: latest stable release, installed to ~/.local/bin/stroem.' \
    'Rerun to update. No sudo is invoked.' \
    'Environment: STROEM_INSTALL_DIR, STROEM_REPOSITORY_URL'
}

fail() {
  printf 'Error: %s\n' "$*" >&2
  exit 1
}

cleanup() {
  if [[ -n "$staged_link" ]]; then rm -rf -- "${staged_link%/*}"; fi
  # A signal can arrive just after the command switch; never remove its live bundle.
  if [[ -n "$staged_bundle" && ! "$install_dir/stroem" -ef "$staged_bundle/stroem" ]]; then
    rm -rf -- "$staged_bundle"
  fi
  if [[ -n "$work_dir" ]]; then rm -rf -- "$work_dir"; fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

while (($#)); do
  case "$1" in
    --version|--install-dir)
      option="$1"
      (($# >= 2)) && [[ -n "$2" ]] || fail "$option requires a value."
      if [[ "$option" == --version ]]; then version="$2"; else install_dir="$2"; fi
      shift 2
      ;;
    -h|--help) usage; exit 0 ;;
    *) fail "Unknown argument: $1 (use --help)." ;;
  esac
done

for tool in curl tar mktemp uname chmod mv mkdir ln rm rmdir; do
  command -v "$tool" >/dev/null 2>&1 || fail "Required command not found: $tool"
done
if command -v sha256sum >/dev/null 2>&1; then
  checksum_tool=sha256sum
elif command -v shasum >/dev/null 2>&1; then
  checksum_tool=shasum
else
  fail 'Checksum verification requires sha256sum or shasum.'
fi

case "$(uname -s)" in
  Linux) os=linux ;;
  Darwin) os=osx ;;
  *) fail 'Only Linux and macOS are supported.' ;;
esac
case "$(uname -m)" in
  x86_64|amd64) arch=x64 ;;
  aarch64|arm64) arch=arm64 ;;
  *) fail 'Only x64 and ARM64 are supported.' ;;
esac

repository_url="${repository_url%/}"
[[ "$repository_url" == https://* ]] || fail 'The release repository URL must use HTTPS.'
if [[ "$version" == latest ]]; then
  # GitHub redirects this route to the latest stable release's tagged page.
  release_url="$(curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
    --output /dev/null --write-out '%{url_effective}' "$repository_url/releases/latest")"
  version="${release_url##*/}"
fi
[[ "$version" =~ ^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$ ]] || \
  fail 'Could not determine a valid release tag; use --version vMAJOR.MINOR.PATCH.'

if [[ "$version" == *-* ]]; then
  IFS=. read -r -a identifiers <<< "${version#*-}"
  for identifier in "${identifiers[@]}"; do
    [[ ! "$identifier" =~ ^0[0-9]+$ ]] || fail 'Numeric prerelease identifiers must not have leading zeroes.'
  done
fi

# Release assets are named with the version without the tag's leading v.
asset="stroem-cli-${version#v}-$os-$arch.tar.gz"
work_dir="$(mktemp -d)"
base_url="$repository_url/releases/download/$version"
printf 'Downloading Stroem %s (%s-%s)...\n' "$version" "$os" "$arch"
curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' "$base_url/$asset" --output "$work_dir/$asset"
curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' "$base_url/SHA256SUMS" --output "$work_dir/SHA256SUMS"

expected=
while read -r digest filename; do
  if [[ "$filename" == "$asset" ]]; then
    [[ -z "$expected" ]] || fail 'Duplicate checksum entry.'
    expected="$digest"
  fi
done < "$work_dir/SHA256SUMS"
[[ "$expected" =~ ^[0-9a-fA-F]{64}$ ]] || fail "Missing or invalid checksum for $asset."
if [[ "$checksum_tool" == sha256sum ]]; then
  actual="$(sha256sum "$work_dir/$asset")"
else
  actual="$(shasum -a 256 "$work_dir/$asset")"
fi
actual="${actual%% *}"
[[ "$actual" == "$expected" ]] || fail 'Checksum mismatch; the existing installation has not been changed.'

# Validate the bundle before extracting. The archive is a complete standalone
# publish directory (runtime, dependencies, satellite resources, licenses/),
# so regular files and directories are allowed at any depth; reject traversal,
# duplicates, links and special files, and require the executable and license
# provenance.
tar -tzf "$work_dir/$asset" > "$work_dir/members"
tar -tvzf "$work_dir/$asset" > "$work_dir/details"
seen=$'\n'
found_executable=
found_license=
found_provenance=
while IFS= read -r member; do
  case "$member" in
    /* | .. | ../* | */.. | */../*) fail "Unsafe archive entry: $member" ;;
  esac
  [[ "$seen" != *$'\n'"$member"$'\n'* ]] || fail "Duplicate archive entry: $member"
  seen+="$member"$'\n'
  case "$member" in
    stroem) found_executable=1 ;;
    LICENSE) found_license=1 ;;
    licenses/PROVENANCE.json) found_provenance=1 ;;
  esac
done < "$work_dir/members"
while IFS= read -r detail; do
  case "$detail" in
    -?* | d?*) ;;
    *) fail 'Archive entries must be regular files or directories.' ;;
  esac
done < "$work_dir/details"
[[ -n "$found_executable" ]] || fail 'Archive is missing stroem.'
[[ -n "$found_license" ]] || fail 'Archive is missing LICENSE.'
[[ -n "$found_provenance" ]] || fail 'Archive is missing licenses/PROVENANCE.json.'

mkdir -p -- "$install_dir"
install_dir="$(cd -- "$install_dir" && pwd -P)"
[[ ! -d "$install_dir/stroem" ]] || fail "$install_dir/stroem is a directory."
bundle_root="$install_dir/.stroem-bundles"
[[ ! -L "$bundle_root" ]] || fail "$bundle_root must not be a symlink."
mkdir -p -- "$bundle_root"
staged_bundle="$(mktemp -d "$bundle_root/$version-$os-$arch.XXXXXX")"
tar -xzf "$work_dir/$asset" -C "$staged_bundle" --no-same-owner --no-same-permissions
chmod 755 "$staged_bundle/stroem"
# No user selection data is touched by installer checks.
reported="$("$staged_bundle/stroem" --version)"
[[ "$reported" == "${version#v}" ]] || fail 'The executable version does not match the release tag.'
"$staged_bundle/stroem" --help > /dev/null

# Replace either an old single binary or an earlier bundle link atomically.
# Keep prior bundles intact so running processes and failed updates remain safe.
link_dir="$(mktemp -d "$install_dir/.stroem-link.XXXXXX")"
staged_link="$link_dir/stroem"
ln -s "$staged_bundle/stroem" "$staged_link"
mv -f -- "$staged_link" "$install_dir/stroem"
staged_bundle=
rmdir "$link_dir"
staged_link=
printf 'Installed Stroem %s to %s/stroem\n' "$version" "$install_dir"
case ":${PATH:-}:" in
  *":$install_dir:"*) ;;
  *) printf 'Add this directory to your PATH: %s\n' "$install_dir" ;;
esac