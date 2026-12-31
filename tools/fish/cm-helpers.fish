# CatMenu v1.0 Pure-Fish Developer, Basalt, OpenCode & AI Training Suite
# Compatible with fish >= 3.6 (Arch Linux fish 4.9+ and Ubuntu 24.04 VM).
# Strict invariants:
#   - 100% pure fish syntax (zero bashisms)
#   - Preserves real $HOME (never evaluates Toolbox env wrappers)
#   - Zero system package-manager mutations; zero fixed/wildcard /tmp deletions

function __cm_prepare_env
    if not set -q CATMENU_DIR
        set -l this_file (status filename)
        if test -n "$this_file"
            set -l resolved (realpath "$this_file" 2>/dev/null)
            if test -n "$resolved"
                set -gx CATMENU_DIR (realpath (dirname "$resolved")/../..)
            end
        end
    end
    if not set -q CATMENU_DIR; or not test -d "$CATMENU_DIR"
        if test -d "$HOME/Projects/CatMenu"
            set -gx CATMENU_DIR "$HOME/Projects/CatMenu"
        else
            set -gx CATMENU_DIR (pwd)
        end
    end

    if not set -q PROCESSION_GAME_DIR
        set -gx PROCESSION_GAME_DIR "$HOME/.local/share/Steam/steamapps/common/Procession Engine"
    end

    if not set -q CATMENU_BASALT_URL
        set -gx CATMENU_BASALT_URL "http://127.0.0.1:8080/v1"
    end

    if not set -q CATMENU_AI_VAULT_DIR
        if test -d "$PROCESSION_GAME_DIR/BepInEx/config"
            set -gx CATMENU_AI_VAULT_DIR "$PROCESSION_GAME_DIR/BepInEx/config/CatMenu_AI_Vault"
        else
            set -gx CATMENU_AI_VAULT_DIR "$CATMENU_DIR/CatMenu_AI_Vault"
        end
    end

    # Prepend Toolbox/bin and ~/.local/bin while keeping real $HOME intact
    if test -d "$HOME/Projects/Toolbox/bin"
        if not contains -- "$HOME/Projects/Toolbox/bin" $PATH
            set -gx PATH "$HOME/Projects/Toolbox/bin" $PATH
        end
    end
    if test -d "$HOME/.local/bin"
        if not contains -- "$HOME/.local/bin" $PATH
            set -gx PATH "$HOME/.local/bin" $PATH
        end
    end

    # ALWAYS keep $CATMENU_DIR/.venv/bin strictly ahead of ~/Projects/Toolbox/bin at front of PATH
    set -l venv_bin "$CATMENU_DIR/.venv/bin"
    if test -d "$venv_bin"
        set -l filtered_path
        for p in $PATH
            if test "$p" != "$venv_bin"
                set -a filtered_path "$p"
            end
        end
        set -gx PATH "$venv_bin" $filtered_path
    end
end

function _cm_python
    __cm_prepare_env
    if test -x "$CATMENU_DIR/.venv/bin/python"
        echo "$CATMENU_DIR/.venv/bin/python"
    else if test -x "$CATMENU_DIR/.venv/bin/python3"
        echo "$CATMENU_DIR/.venv/bin/python3"
    else
        command -v python3
    end
end

function __cm_python
    _cm_python
end

function _cm_pytest
    __cm_prepare_env
    if test -x "$CATMENU_DIR/.venv/bin/pytest"
        echo "$CATMENU_DIR/.venv/bin/pytest"
    else if test -x "$CATMENU_DIR/.venv/bin/python"; or test -x "$CATMENU_DIR/.venv/bin/python3"
        # Do not fall back to system /usr/bin/pytest when repo .venv exists; let caller run "$py -m pytest"
        return 1
    else
        command -v pytest
    end
end

function cm-sync --description "Fetch origin --prune, display colocated jj/git status, and refresh qmd catmenu-docs"
    __cm_prepare_env
    pushd "$CATMENU_DIR"
    git fetch origin --prune
    set -l rc $status
    if test $rc -ne 0
        popd
        return $rc
    end
    echo "=== Git Branch & Status ==="
    git status -sb
    if command -sq jj; and test -d "$CATMENU_DIR/.jj"
        echo "=== Colocated JJ Status ==="
        jj status
    end
    if command -sq qmd
        echo "=== Updating qmd catmenu-docs ==="
        qmd update
    end
    popd
end

function cm-build --description "Compile CatMenu (-c Release) preserving real HOME; pass --deploy to install into Procession Engine"
    __cm_prepare_env
    set -l do_deploy 0
    for arg in $argv
        if test "$arg" = "--deploy"
            set do_deploy 1
        end
    end

    pushd "$CATMENU_DIR"
    dotnet build CatMenu.csproj -c Release -v minimal --nologo -p:GameDir="$PROCESSION_GAME_DIR"
    set -l build_rc $status
    if test $build_rc -ne 0
        popd
        return $build_rc
    end

    if test $do_deploy -eq 1
        if not test -d "$PROCESSION_GAME_DIR"
            echo "[cm-build] PROCESSION_GAME_DIR not found: $PROCESSION_GAME_DIR" >&2
            popd
            return 1
        end
        set -l plugin_dir "$PROCESSION_GAME_DIR/BepInEx/plugins/CatMenu"
        mkdir -p "$plugin_dir"
        cp -f "$CATMENU_DIR/bin/Release/net6.0/CatMenu.dll" "$plugin_dir/CatMenu.dll"
        if test -f "$CATMENU_DIR/bin/Release/net6.0/Microsoft.ML.OnnxRuntime.dll"
            cp -f "$CATMENU_DIR/bin/Release/net6.0/Microsoft.ML.OnnxRuntime.dll" "$plugin_dir/"
        end
        if test -f "$CATMENU_DIR/artifacts/CatMenu_Brain.onnx"
            cp -f "$CATMENU_DIR/artifacts/CatMenu_Brain.onnx" "$plugin_dir/CatMenu_Brain.onnx"
        end
        echo "[cm-build] Deployed CatMenu v1.0 to $plugin_dir"
    end
    popd
end

function cm-audit --description "Run the 100% read-only CatMenu safeguard auditor"
    __cm_prepare_env
    set -l py (_cm_python)
    "$py" "$CATMENU_DIR/tools/audit_safeguards.py" $argv
end

function cm-verify --description "Consolidated verification pass: dotnet build, pytest, fish -n, and cm-audit"
    __cm_prepare_env
    pushd "$CATMENU_DIR"

    echo "[cm-verify 1/4] dotnet build -c Release -v minimal --nologo"
    dotnet build CatMenu.csproj -c Release -v minimal --nologo -p:GameDir="$PROCESSION_GAME_DIR"
    set -l rc $status
    if test $rc -ne 0
        popd
        return $rc
    end

    echo "[cm-verify 2/4] pytest -q"
    set -l py (_cm_python)
    set -l pt (_cm_pytest)
    if test -n "$pt"; and test -x "$pt"
        "$pt" -q
    else
        "$py" -m pytest -q
    end
    set rc $status
    if test $rc -ne 0
        echo "[cm-verify] Tip: ensure .venv has ML/test deps: $py -m pip install torch numpy onnx onnxruntime pydantic httpx duckdb pytest pytest-asyncio" >&2
        popd
        return $rc
    end

    echo "[cm-verify 3/4] fish -n tools/fish/*.fish"
    for f in "$CATMENU_DIR"/tools/fish/*.fish
        fish -n "$f"
        set rc $status
        if test $rc -ne 0
            popd
            return $rc
        end
    end

    echo "[cm-verify 4/4] cm-audit (read-only safeguard gates)"
    "$py" "$CATMENU_DIR/tools/audit_safeguards.py"
    set rc $status
    popd
    return $rc
end

function cm-crash --description "Inspect recent BepInEx LogOutput.log, Unity Player.log, and CatMenu_AI_Vault logs"
    __cm_prepare_env
    set -l bep_log "$PROCESSION_GAME_DIR/BepInEx/LogOutput.log"
    set -l err_log "$PROCESSION_GAME_DIR/ErrorLog.log"
    set -l unity_log "$HOME/.config/unity3d/Player.log"
    set -l vault_log_dir "$CATMENU_AI_VAULT_DIR/logs"

    echo "=== CatMenu Targeted Crash & Hook Diagnostics ==="
    if test -f "$bep_log"
        echo "--- BepInEx LogOutput.log (last 40 CatMenu/Error lines) ---"
        rg -i "(\\[CatMenu\\]|\\[Patch\\]|\\[Game\\]|\\[SaveRealm\\]|\\[AI\\]|Exception|Error)" "$bep_log" | tail -n 40
    else
        echo "[info] No BepInEx LogOutput.log at $bep_log"
    end

    if test -f "$err_log"
        echo "--- Game ErrorLog.log (tail -n 25) ---"
        tail -n 25 "$err_log"
    end

    if test -f "$unity_log"
        echo "--- Unity Player.log (tail -n 25) ---"
        tail -n 25 "$unity_log"
    end

    if test -d "$vault_log_dir"
        echo "--- CatMenu_AI_Vault/logs ---"
        for lf in "$vault_log_dir"/*.log
            if test -f "$lf"
                echo "File: $lf"
                tail -n 20 "$lf"
            end
        end
    end
end

function cm-basalt --description "Inspect basalt-start models, probe /v1/models on :8080, or start basalt-start"
    __cm_prepare_env
    set -l sub "status"
    if test (count $argv) -ge 1
        set sub $argv[1]
    end
    set -l py (__cm_python)

    if test "$sub" = "start"
        set -l rest
        if test (count $argv) -ge 2
            set rest $argv[2..-1]
        end
        if curl -fsS --connect-timeout 2 "$CATMENU_BASALT_URL/models" >/dev/null 2>&1
            echo "[cm-basalt] Basalt server is already listening at $CATMENU_BASALT_URL"
            "$py" -m trainer.basalt.model_registry --status
            return 0
        end
        if functions -q basalt-start
            echo "[cm-basalt] Delegating to user fish function `basalt-start`..."
            basalt-start $rest
            return $status
        else
            echo "[cm-basalt] `basalt-start` fish function is not defined in this shell session." >&2
            return 1
        end
    else if test "$sub" = "models"
        set -l fish_def ""
        if functions -q basalt-start
            set fish_def (functions basalt-start | string collect)
        end
        set -lx CATMENU_BASALT_FISH_DEF "$fish_def"
        "$py" -m trainer.basalt.model_registry --list-models
    else if test "$sub" = "probe"
        "$py" -m trainer.basalt.model_registry --probe
    else
        set -l fish_def ""
        if functions -q basalt-start
            set fish_def (functions basalt-start | string collect)
        end
        set -lx CATMENU_BASALT_FISH_DEF "$fish_def"
        "$py" -m trainer.basalt.model_registry --status
    end
end

function cm-opencode --description "Sync active basalt-start model + catmenu-live MCP into opencode.jsonc and launch opencode"
    __cm_prepare_env
    set -l sub "sync"
    if test (count $argv) -ge 1
        set sub $argv[1]
    end
    set -l py (__cm_python)

    set -l fish_def ""
    if functions -q basalt-start
        set fish_def (functions basalt-start | string collect)
    end
    set -lx CATMENU_BASALT_FISH_DEF "$fish_def"

    pushd "$CATMENU_DIR"
    "$py" -m trainer.opencode.sync_opencode_config
    set -l sync_rc $status
    if test $sync_rc -ne 0
        popd
        return $sync_rc
    end

    if test "$sub" = "chat"
        if command -sq opencode
            opencode --agent catmenu-copilot
        else
            echo "[cm-opencode] opencode binary not found on PATH; running built-in interactive copilot CLI..."
            "$py" -m trainer.opencode.chat_bridge --interactive
        end
    else if test "$sub" = "serve"
        if command -sq opencode
            opencode serve
        else
            "$py" -m trainer.opencode.catmenu_mcp_server --http --port 8766
        end
    end
    popd
end

function cm-train --description "Launch Gumbel Stochastic MuZero trainer (pass --live to play & train visually in Steam Procession Engine)"
    __cm_prepare_env
    set -l py (__cm_python)
    pushd "$CATMENU_DIR"
    set -lx CATMENU_AI_WORKER 1
    "$py" -m trainer.muzero.learner --vault-dir "$CATMENU_AI_VAULT_DIR" $argv
    set -l rc $status
    popd
    return $rc
end

function cm-bench --description "Run isolated SaveRealm.AiIsolated batch balance/regression playtests and emit Markdown + DuckDB report"
    __cm_prepare_env
    set -l py (__cm_python)
    pushd "$CATMENU_DIR"
    set -lx CATMENU_AI_WORKER 1
    "$py" -m trainer.league.accel_curriculum --bench --vault-dir "$CATMENU_AI_VAULT_DIR" $argv
    set -l rc $status
    popd
    return $rc
end
