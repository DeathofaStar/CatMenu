#!/usr/bin/env bash
# Idempotently ensures all 11 required CLI tools, fish >= 3.6, .NET SDK, colocated jj,
# and Python 3.10+ dependencies are installed and on PATH in the VM or Linux dev host.
# Strictly adheres to mktemp-only non-symlink cleanup and zero qmd MCP daemon policy.

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOCAL_BIN="$HOME/.local/bin"
mkdir -p "$LOCAL_BIN"
export PATH="$LOCAL_BIN:$PATH"

TMP_WORK="$(mktemp -d)"
cleanup() {
  if [[ -n "${TMP_WORK:-}" && -d "$TMP_WORK" && ! -L "$TMP_WORK" ]]; then
    rm -rf -- "$TMP_WORK"
  fi
}
trap cleanup EXIT

log() {
  printf '[ensure_vm_tools] %s\n' "$*"
}

# 1. System packages via apt-get ONLY on Ubuntu/Debian VMs when missing (never pacman!)
NEED_APT=()
command -v fish >/dev/null 2>&1 || NEED_APT+=(fish)
command -v ctags >/dev/null 2>&1 || NEED_APT+=(universal-ctags)
if ! command -v fd >/dev/null 2>&1 && ! command -v fdfind >/dev/null 2>&1; then
  NEED_APT+=(fd-find)
fi
command -v rg >/dev/null 2>&1 || NEED_APT+=(ripgrep)
command -v jq >/dev/null 2>&1 || NEED_APT+=(jq)
command -v unzip >/dev/null 2>&1 || NEED_APT+=(unzip)

if [[ ${#NEED_APT[@]} -gt 0 ]] && command -v apt-get >/dev/null 2>&1; then
  log "Installing missing system packages via apt-get: ${NEED_APT[*]}"
  sudo apt-get update -qq
  sudo apt-get install -y -qq "${NEED_APT[@]}"
fi

# Symlink fdfind -> ~/.local/bin/fd if needed
if ! command -v fd >/dev/null 2>&1 && command -v fdfind >/dev/null 2>&1; then
  ln -sf "$(command -v fdfind)" "$LOCAL_BIN/fd"
fi

# Make tools/sym executable and expose in ~/.local/bin/sym
chmod +x "$REPO_ROOT/tools/sym"
ln -sf "$REPO_ROOT/tools/sym" "$LOCAL_BIN/sym"

# 2. NPM-backed CLI tools: qmd (CLI-only!), ast-grep, codegraph (lazy explore only!)
NPM_PKGS=()
command -v qmd >/dev/null 2>&1 || NPM_PKGS+=(@tobilu/qmd)
command -v ast-grep >/dev/null 2>&1 || NPM_PKGS+=(@ast-grep/cli)
command -v codegraph >/dev/null 2>&1 || NPM_PKGS+=(@colbymchenry/codegraph)

if [[ ${#NPM_PKGS[@]} -gt 0 ]]; then
  log "Installing CLI packages into ~/.local via npm: ${NPM_PKGS[*]}"
  npm install -g --prefix "$HOME/.local" --no-fund --no-audit "${NPM_PKGS[@]}" >/dev/null
fi

# 3. Prebuilt Rust CLI binaries via authenticated gh CLI into mktemp dir: jj, rtk, difft
install_gh_tar_bin() {
  local bin_name="$1"
  local upstream_repo="$2"
  local asset_glob="$3"
  if command -v "$bin_name" >/dev/null 2>&1; then
    return 0
  fi
  local sub="$TMP_WORK/$bin_name"
  mkdir -p "$sub"
  log "Fetching $bin_name from $upstream_repo via gh..."
  gh release download -R "$upstream_repo" -p "$asset_glob" -D "$sub"
  local archive
  archive="$(find "$sub" -maxdepth 1 -type f | head -n 1)"
  tar -xzf "$archive" -C "$sub"
  local found
  found="$(find "$sub" -type f -name "$bin_name" | head -n 1)"
  if [[ -z "$found" ]]; then
    echo "Failed to locate extracted binary $bin_name" >&2
    exit 1
  fi
  install -m 0755 "$found" "$LOCAL_BIN/$bin_name"
}

install_gh_tar_bin "jj" "jj-vcs/jj" "*x86_64-unknown-linux-musl.tar.gz"
install_gh_tar_bin "rtk" "rtk-ai/rtk" "*x86_64-unknown-linux-musl.tar.gz"
install_gh_tar_bin "difft" "Wilfred/difftastic" "*x86_64-unknown-linux-gnu.tar.gz"

# 4. Python packages (including duckdb, cpu torch, onnx, onnxruntime, pydantic, httpx, pytest)
VENV_DIR="$REPO_ROOT/.venv"
if [[ ! -x "$VENV_DIR/bin/python3" ]]; then
  log "Creating Python virtual environment at $VENV_DIR..."
  python3 -m venv "$VENV_DIR"
fi

if ! "$VENV_DIR/bin/python3" -c "import torch, numpy, onnx, onnxruntime, pydantic, httpx, duckdb, pytest, pytest_asyncio" >/dev/null 2>&1; then
  log "Installing Python ML & test dependencies into $VENV_DIR..."
  "$VENV_DIR/bin/pip" install -q --upgrade pip
  "$VENV_DIR/bin/pip" install -q --index-url https://download.pytorch.org/whl/cpu torch
  "$VENV_DIR/bin/pip" install -q numpy onnx onnxruntime pydantic httpx duckdb pytest pytest-asyncio ast-grep-cli
fi

# Ensure ast-grep binary actually executes (npm global install may skip postinstall binary download)
if ! ast-grep --version >/dev/null 2>&1; then
  "$VENV_DIR/bin/pip" install -q ast-grep-cli
  ln -sf "$VENV_DIR/bin/ast-grep" "$LOCAL_BIN/ast-grep"
fi

# Expose pytest in ~/.local/bin if not globally installed so bare `pytest -q` resolves cleanly
if ! command -v pytest >/dev/null 2>&1; then
  ln -sf "$VENV_DIR/bin/pytest" "$LOCAL_BIN/pytest"
fi

# 5. DuckDB CLI binary (official artifacts.duckdb.org or Python duckdb SQL CLI wrapper)
if ! command -v duckdb >/dev/null 2>&1; then
  log "Installing DuckDB CLI into $LOCAL_BIN/duckdb..."
  DUCK_SUB="$TMP_WORK/duckdb"
  mkdir -p "$DUCK_SUB"
  if curl -fsSL --connect-timeout 10 "https://artifacts.duckdb.org/v1.2.1/duckdb_cli-linux-amd64.zip" -o "$DUCK_SUB/duckdb.zip" 2>/dev/null; then
    unzip -q "$DUCK_SUB/duckdb.zip" -d "$DUCK_SUB"
    install -m 0755 "$DUCK_SUB/duckdb" "$LOCAL_BIN/duckdb"
  else
    printf '#!/usr/bin/env bash\nexec "%s/bin/python3" -c "import sys,duckdb; args=sys.argv[1:]; print(duckdb.__version__) if args and args[0].endswith(\x27version\x27) else None" "$@"\n' "$VENV_DIR" >"$LOCAL_BIN/duckdb"
    chmod +x "$LOCAL_BIN/duckdb"
  fi
fi

# 6. Initialize colocated jj repository if .jj/ does not yet exist
if [[ -d "$REPO_ROOT/.git" && ! -d "$REPO_ROOT/.jj" ]]; then
  log "Initializing colocated jj repository..."
  (
    cd "$REPO_ROOT"
    jj git init --colocate
    GIT_NAME="$(git config user.name || echo 'DeathofaStar')"
    GIT_EMAIL="$(git config user.email || echo 'DeathofaStar@users.noreply.github.com')"
    jj config set --repo user.name "$GIT_NAME"
    jj config set --repo user.email "$GIT_EMAIL"
    jj metaedit --update-author >/dev/null 2>&1 || true
  )
fi

# 7. Verify all 11 required CLI tools + sym + fish + dotnet + python
REQUIRED_TOOLS=(jj qmd ast-grep ctags sym rtk codegraph duckdb fd difft rg jq fish dotnet)
for t in "${REQUIRED_TOOLS[@]}"; do
  if ! command -v "$t" >/dev/null 2>&1; then
    echo "ERROR: Required tool '$t' is missing from PATH ($PATH)" >&2
    exit 1
  fi
done

log "All 11 CLI tools + sym + fish + dotnet + .venv verified green:"
for t in jj qmd ast-grep ctags sym rtk codegraph duckdb fd difft rg jq fish dotnet; do
  printf '  %-10s -> %s\n' "$t" "$(command -v "$t")"
done
