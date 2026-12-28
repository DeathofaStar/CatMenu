# CatMenu Engineering Gotchas (`docs/learned/gotchas.md`)

Curated LRU (`< 200` lines) of verified failure modes escalated into runtime hooks (`tools/hooks/`) and static gates (`tools/audit_safeguards.py`).

## 1. Procession Engine IL2CPP & Harmony Gotchas
- **`PlaceWall` Crash**: Hooking `PlaceWall` via Harmony corrupts IL2CPP marshaling and immediately crashes combat. Hook `TugOfWar.UI.WallButtonUI.{CheapestWallPrice,CheapestWallCost}` for cost multipliers and trigger wall placements via `FightActions.Sink` / UI controller.
- **`IsLockedNow` By-Ref Crash**: `MetaProgress` / `UnlockTable.IsLockedNow` takes a `by-ref` `entry` struct that crashes IL2CPP trampolines when patched. Patch only boolean `HasSeen*` / `Is*Unlocked` getters + `AccordDiscovery.IsRevealed`.
- **Generic `IEnumerator` Bad-Pointer Reads**: Calling `GetEnumerator()` on arbitrary `Il2CppSystem.Collections.Generic.*` collections can dereference uninitialized native vtable slots. Always index via `Count` / `Length` + `get_Item(i)`.
- **`BattlefieldConditions.DisplayName` / `Description` Fight-Startup Crash**: Invoking localization getters on `BattlefieldConditions` while `StartBattle` is transitioning crashes native string tables. Derive fallback display names from PascalCase static property names and warm descriptions exclusively while safely on the campaign map (`Game.InFight == false`).
- **`MaxConditions = 6` Hard Ceiling**: Applying `7+` simultaneous battlefield conditions overflows combat announcement/effect state; clamp at `6` outside explicit `SaveRealm.AiIsolated` stress harnesses.
- **Bazaar Zero-Price Corruption**: Faking shop item prices to `0` breaks Bazaar purchase state. Keep prices untouched, display `99,999` wallet gold while storing `RealGold` in a shadow purse, and restore `RealGold` cleanly when toggled off or exiting shop.
- **Vanilla Chronicle Dual-Store Resync**: Procession Engine stores completed runs in BOTH local `RunTelemetry` and Steam Cloud `Saves/Chronicle/<device>.jsonl`. Removing a modded run from only one causes the other to restore it; always use `RunTelemetry.DropRunRow` + `ChronicleCloud.DropRun` (or block logging up front in `SaveRealm.AiIsolated`).

## 2. Save-Realm Isolation (`SaveRealm.Human` vs `SaveRealm.AiIsolated`)
- **Mid-Run Coach -> Active AI Handover**: Read-only `CoachOnly` (`0` AI actions) is safe in `SaveRealm.Human`. The instant an AI mode executes `>= 1` action on a human run, `SaveRealmManager.ForkHumanRunToAiVault()` must clone `RunSave.ToJson()` into `CatMenu_AI_Vault/ai_active_run.json` and switch to `SaveRealm.AiIsolated` BEFORE dispatching the action, freezing the human save untouched.
- **SeparateModded vs AI Chronicles**: `BepInEx/config/CatMenu_modded_chronicle.jsonl` is strictly for **human-played** modded runs (`MOD` pill in vanilla `RunHistoryScreen`). AI runs write exclusively to `CatMenu_AI_Vault/ai_chronicle.jsonl` and render only in CatMenu's `AI Vault Chronicle`.

## 3. `jesdga95/basalt` v0.7+ & `opencode` Gotchas
- **`n > 1` Rejection**: Basalt v0.7+ rejects `/v1/chat/completions` payloads with `n > 1`. Always set `n = 1` and fan out concurrent requests through `asyncio.Semaphore(max_parallel_slots)` with distinct `seed` integers across `--parallel` / `--max-running` server slots.
- **Snake-Case `reasoning_effort` & `<think>` Blocks**: Pass `"reasoning_effort": "none"` for `< 80 ms` HUD/IR structured calls and `"low"|"high"|"xhigh"` for deep System-2/Eureka reasoning; always strip `<think>...</think>` tags before JSON fallback parsing in case a thinking model emits inline reasoning.
- **Basalt Structured-Output Regex Grammar**: Basalt's grammar compiler rejects word boundaries `\b`, lookarounds `(?...)`, and negated character-class shorthands (`\D`, `\W`, `\S` inside `[...]`). Every Pydantic schema sent in `response_format` must pass `validate_basalt_json_schema()`.
- **OpenCode `"encoding": "none"` & Context Window**: Custom local OpenAI-compatible providers in `opencode.jsonc` default to small context assumptions or tokenizer mismatches unless `"encoding": "none"` and explicit `context` / `output` token limits (`262144` or `/v1/models`-discovered limit) are configured.

## 4. Proton `/dev/shm`, Arch `Toolbox`, & Linux Shell Gotchas
- **Proton Shared Memory Path**: Under Proton on Arch Linux, Linux `/dev/shm/catmenu_rl_0` maps inside the Wine/Windows process as `Z:\dev\shm\catmenu_rl_0` (falling back automatically to `127.0.0.1` loopback TCP if `Z:\dev\shm` is unmounted inside a custom container).
- **Toolbox `$HOME` Hijack**: Evaluating `~/Projects/Toolbox`'s `env.sh` sets `HOME="$ROOT/home"`, hiding `~/.config/gh`, `~/.config/opencode`, `~/.config/fish`, and Steam directories. Prepend `~/Projects/Toolbox/bin` to `PATH` only.
- **Linux `sg` Shadowing**: `sg` on Linux is `/usr/bin/sg` (`setgroups`/`newgrp`), not `ast-grep`. Always invoke `ast-grep`.
