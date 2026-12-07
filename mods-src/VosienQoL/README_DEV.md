# VosienQoL (Ready or Not All-in-One QoL Mod) — Developer Guide

## 1. Installation Path
Copy the `VosienQoL` folder into your Ready or Not UE4SS Mods directory:
```text
<ReadyOrNotInstall>/ReadyOrNot/Binaries/Win64/ue4ss/Mods/VosienQoL/
```

## 2. `mods.txt` Entry
Ensure `mods.txt` in `ReadyOrNot/Binaries/Win64/ue4ss/Mods/mods.txt` contains:
```text
VosienQoL : 1
```
Also verify `enabled.txt` exists inside `VosienQoL/` (0-byte file).

## 3. Using the SDK Probe (Phase 1)
1. Launch Ready or Not with UE4SS active.
2. Load into the HQ/Lobby or a mission.
3. Press **`F10`** (default `Keybinds.SdkProbeDump` in `Scripts/config.lua`).
4. Check:
   - `ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.log` for `[VosienQoL][INFO][sdk_probe]` lines.
   - `VosienQoL/sdk_dump_latest.txt` for the clean runtime snapshot.

## 4. Phase 3 & 5A Modules & `SafeCoopOnly`
- `gear_tactical` (`coopSafe = true`): Client-side flashlight (`SpotLightComponent`) and NVG exposure clarity.
- `interaction_speed` (`coopSafe = false`): Host-only arrest, evidence, and lockpick/door interaction speedups.
- `instant_retry` (`coopSafe = false`, `DELETE` double-tap): Host-only instant mission restart.
- `smart_callout` (`coopSafe = true`, `F4`): Compliance callout assistant (`Hold` or `AutoSight`).
- `fire_mode_memory` (`coopSafe = true`): Remembers weapon fire mode across missions (`fire_mode_memory.txt`).
- `hq_fast_travel` (`coopSafe = true`, `F3`): Teleports between calibrated HQ stations (`HqFastTravel.Stations`).
- `config.override.lua`: Optional override file merged recursively on top of `config.lua` at startup.
- When `SafeCoopOnly = true` in `Scripts/config.lua`, `module_manager` automatically skips all `coopSafe = false` modules (`interaction_speed`, `instant_retry`).

## 5. Adding a New Module
Create a new file under `Scripts/modules/<my_module>.lua` returning a `definition` table:
```lua
local M = {}

M.definition = {
    id = "my_module",
    name = "My QoL Feature",
    coopSafe = true, -- false if host-only / alters gameplay state
    isEnabled = function(cfg)
        return cfg.MySection ~= nil and cfg.MySection.Enabled == true
    end,
    init = function(ctx)
        -- ctx.config, ctx.logger, ctx.ue
        ctx.logger.Info("my_module", "Initialized!")
    end
}

return M
```
Register it in `Scripts/main.lua`:
```lua
local myMod = require("modules.my_module")
moduleManager.Register(myMod.definition)
```
