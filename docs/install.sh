#!/bin/sh
# Installs calterm, or updates it, on macOS, Linux and Windows (from Git Bash):
#   curl -fsSL https://moien.dev/calterm/install.sh | sh
# Puts it in ~/.local/bin; set CALTERM_BIN for another folder. No sudo needed.
set -eu

fail() { echo "calterm: $*" >&2; exit 1; }
has() { command -v "$1" >/dev/null 2>&1; }

fetch() { # URL FILE
  if has curl; then curl -fsSL --retry 3 -o "$2" "$1"
  elif has wget; then wget -qO "$2" "$1"
  else fail "curl or wget is needed."
  fi || fail "could not download $1"
}

# in a function, so that a download cut off halfway runs nothing
main() {
  os=$(uname -s) arch=$(uname -m)
  case $os in
    Darwin)
      # under Rosetta, uname says Intel on Apple silicon too
      [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ] && arch=arm64
      os=osx ;;
    Linux) os=linux ;;
    MINGW* | MSYS* | CYGWIN*)
      exec powershell.exe -NoProfile -ExecutionPolicy Bypass -Command 'irm https://moien.dev/calterm/install.ps1 | iex' ;;
    *) fail "there is no build for $os." ;;
  esac
  case $arch in
    arm64 | aarch64) arch=arm64 ;;
    x86_64 | amd64) arch=x64 ;;
    *) fail "there is no build for $arch processors." ;;
  esac

  from=${CALTERM_DOWNLOAD:-https://github.com/MoienTajik/calterm/releases/latest/download}
  bin=${CALTERM_BIN:-$HOME/.local/bin}
  file=calterm-$os-$arch.tar.gz
  tmp=$(mktemp -d)
  trap 'rm -rf "$tmp"' EXIT

  echo "Downloading calterm for $os-$arch"
  fetch "$from/$file" "$tmp/$file"
  fetch "$from/SHA256SUMS" "$tmp/SHA256SUMS"
  want=$(awk -v f="$file" '$2 == f { print $1 }' "$tmp/SHA256SUMS")
  if has sha256sum; then got=$(sha256sum "$tmp/$file"); else got=$(shasum -a 256 "$tmp/$file"); fi
  [ -n "$want" ] && [ "$want" = "${got%% *}" ] || fail "the download is damaged. Nothing was installed; try again."

  tar -xzf "$tmp/$file" -C "$tmp"
  version=$("$tmp/calterm" --version) || fail "it doesn't run on this computer. Nothing was installed."
  mkdir -p "$bin"
  # move into place in one step, so that a running calterm isn't disturbed
  cp "$tmp/calterm" "$bin/.calterm.new"
  chmod 755 "$bin/.calterm.new"
  mv -f "$bin/.calterm.new" "$bin/calterm"
  echo "Installed $version in $bin"

  case ":$PATH:" in
    *":$bin:"*)
      found=$(command -v calterm || true)
      if [ "$found" = "$bin/calterm" ]; then echo "Try it: calterm --demo"
      else echo "Another calterm comes first on your PATH: $found. Remove it to use this one."
      fi ;;
    *) add_to_path ;;
  esac
}

add_to_path() {
  line="export PATH=\"$bin:\$PATH\""
  case ${SHELL:-} in
    */zsh) profile=${ZDOTDIR:-$HOME}/.zshrc ;;
    */bash)
      profile=$HOME/.bashrc
      if [ "$os" = osx ]; then
        # a new .bash_profile would make bash ignore an existing .profile
        profile=$HOME/.bash_profile
        [ -f "$profile" ] || [ ! -f "$HOME/.profile" ] || profile=$HOME/.profile
      fi ;;
    */fish) profile=${XDG_CONFIG_HOME:-$HOME/.config}/fish/conf.d/calterm.fish line="set -gx PATH \"$bin\" \$PATH" ;;
    *) profile=$HOME/.profile ;;
  esac
  if ! grep -qsF "$line" "$profile"; then
    mkdir -p "$(dirname "$profile")"
    printf '\n# calterm\n%s\n' "$line" >>"$profile"
    echo "Added $bin to your PATH in $profile"
  fi
  echo "Open a new terminal, then try it: calterm --demo"
}

main
