-- modules/sdk_probe.lua
-- Runtime SDK Discovery Probe for Ready or Not (UE5 / UE4SS)
-- Safely inspects live UClass / UProperty names without modifying game state.

local M = {}

local MOD_ID = "sdk_probe"

local function resolveDumpFilePath()
    if debug and debug.getinfo then
        local ok, info = pcall(debug.getinfo, 1, "S")
        if ok and info and type(info.source) == "string" then
            local src = info.source
            if src:sub(1, 1) == "@" then
                src = src:sub(2)
            end
            -- Normalize slashes and step up from Scripts/modules/sdk_probe.lua -> VosienQoL/
            local norm = src:gsub("\\", "/")
            local modRoot = norm:match("^(.*)/Scripts/modules/[^/]+$")
            if modRoot then
                return modRoot .. "/sdk_dump_latest.txt"
            end
        end
    end
    return "Mods/VosienQoL/sdk_dump_latest.txt"
end

local function safeFullName(obj, ue)
    if not ue.IsValidObject(obj) then
        return "<invalid/nil>"
    end
    local ok, name = pcall(function()
        return obj:GetFullName()
    end)
    if ok and name then
        return tostring(name)
    end
    return "<GetFullName failed>"
end

local function safeClassName(obj, ue)
    if not ue.IsValidObject(obj) then
        return "<invalid/nil>"
    end
    local ok, cls = pcall(function()
        local c = obj:GetClass()
        if c and c:IsValid() then
            return c:GetFullName()
        end
        return nil
    end)
    if ok and cls then
        return tostring(cls)
    end
    return "<GetClass failed>"
end

local function collectProperties(obj, ue, maxCount, filterKeyword)
    local results = {}
    if not ue.IsValidObject(obj) then
        return results
    end
    local limit = maxCount or 25
    local ok = pcall(function()
        local cls = obj:GetClass()
        if cls and cls:IsValid() and type(cls.ForEachProperty) == "function" then
            cls:ForEachProperty(function(prop)
                if #results >= limit then
                    return true -- stop iteration if supported
                end
                local pOk, pName = pcall(function()
                    return prop:GetFName():ToString()
                end)
                if pOk and pName then
                    if not filterKeyword or string.find(string.lower(pName), string.lower(filterKeyword), 1, true) then
                        table.insert(results, pName)
                    end
                end
            end)
        end
    end)
    if not ok then
        return results
    end
    return results
end

local function sampleFindAll(className, ue, maxItems)
    local out = {}
    if type(FindAllOf) ~= "function" then
        return out
    end
    local limit = maxItems or 5
    pcall(function()
        local list = FindAllOf(className)
        if type(list) == "table" then
            for i = 1, math.min(#list, limit) do
                local item = list[i]
                if ue.IsValidObject(item) then
                    table.insert(out, safeFullName(item, ue))
                end
            end
        end
    end)
    return out
end

local function runProbe(ctx)
    local logger = ctx.logger
    local ue = ctx.ue
    local cfg = ctx.config

    local lines = {}
    local function add(line)
        table.insert(lines, line)
    end

    add("================================================================")
    add("[VosienQoL SDK Probe] Runtime Dump - " .. os.date("%Y-%m-%d %H:%M:%S"))
    add("================================================================")

    -- 1. PlayerController
    local pc = ue.FindFirstValid("PlayerController")
    add("")
    add("[1] PlayerController:")
    add("  FullName : " .. safeFullName(pc, ue))
    add("  Class    : " .. safeClassName(pc, ue))

    -- 2. Pawn & CharacterMovement
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.IsValidObject(pawn) then
        pawn = ue.FindFirstValid("Pawn")
    end
    add("")
    add("[2] Active Pawn / Character:")
    add("  FullName : " .. safeFullName(pawn, ue))
    add("  Class    : " .. safeClassName(pawn, ue))

    local moveComp = ue.SafeGet(pawn, "CharacterMovement", nil)
    add("  CharacterMovement:")
    add("    FullName : " .. safeFullName(moveComp, ue))
    add("    Class    : " .. safeClassName(moveComp, ue))
    if ue.IsValidObject(moveComp) then
        add("    MaxWalkSpeed         : " .. tostring(ue.SafeGet(moveComp, "MaxWalkSpeed", "<n/a>")))
        add("    MaxWalkSpeedCrouched : " .. tostring(ue.SafeGet(moveComp, "MaxWalkSpeedCrouched", "<n/a>")))
        local walkProps = collectProperties(moveComp, ue, 15, "Walk")
        if #walkProps > 0 then
            add("    Walk-related Props   : " .. table.concat(walkProps, ", "))
        end
    end

    -- 3. GameState & World / Map
    local gs = ue.FindFirstValid("GameStateBase")
    local world = ue.FindFirstValid("World")
    add("")
    add("[3] GameState & World:")
    add("  GameState : " .. safeFullName(gs, ue))
    add("  GS Class  : " .. safeClassName(gs, ue))
    add("  World     : " .. safeFullName(world, ue))

    -- 4. Camera / PlayerCameraManager / PostProcess
    local camMgr = ue.SafeGet(pc, "PlayerCameraManager", nil)
    if not ue.IsValidObject(camMgr) then
        camMgr = ue.FindFirstValid("PlayerCameraManager")
    end
    add("")
    add("[4] Camera & PostProcess:")
    add("  PlayerCameraManager : " .. safeFullName(camMgr, ue))
    add("  CameraMgr Class     : " .. safeClassName(camMgr, ue))
    local ppVolumes = sampleFindAll("PostProcessVolume", ue, 3)
    add("  PostProcessVolumes (sample up to 3): " .. (#ppVolumes > 0 and table.concat(ppVolumes, " | ") or "<none>"))

    -- 5. Gear / Weapon / NVG / Headwear hints on Pawn
    add("")
    add("[5] Pawn Gear / Weapon / NVG Property Hints:")
    local gearProps = collectProperties(pawn, ue, 25, nil)
    if #gearProps > 0 then
        add("  Sample Pawn Properties (first 25): " .. table.concat(gearProps, ", "))
    else
        add("  ForEachProperty returned 0 items or is unavailable.")
    end

    -- 6. Flashlight / SpotLightComponents (max 5)
    add("")
    add("[6] Flashlight / SpotLightComponents (sample up to 5):")
    if type(FindAllOf) == "function" then
        local okL, lights = pcall(FindAllOf, "SpotLightComponent")
        if okL and type(lights) == "table" and #lights > 0 then
            for i = 1, math.min(#lights, 5) do
                local l = lights[i]
                if ue.IsValidObject(l) then
                    add(string.format("  [%d] %s | Intensity=%s | Atten=%s | OuterCone=%s",
                        i,
                        safeFullName(l, ue),
                        tostring(ue.SafeGet(l, "Intensity", "<n/a>")),
                        tostring(ue.SafeGet(l, "AttenuationRadius", "<n/a>")),
                        tostring(ue.SafeGet(l, "OuterConeAngle", "<n/a>"))
                    ))
                end
            end
        else
            add("  <none found>")
        end
    end

    -- 7. Interactable Components (max 5)
    add("")
    add("[7] Interactable Components (sample up to 5):")
    local interactSamples = sampleFindAll("InteractableComponent", ue, 5)
    if #interactSamples > 0 then
        for i, name in ipairs(interactSamples) do
            add(string.format("  [%d] %s", i, name))
        end
    else
        add("  <InteractableComponent not found; try inspecting Door/Evidence actors>")
    end

    -- 8. NVG / Headgear Hints
    add("")
    add("[8] NVG / Headgear Property Hints:")
    local nvgProps = collectProperties(pawn, ue, 15, "NVG")
    local headProps = collectProperties(pawn, ue, 15, "Head")
    add("  NVG-related Pawn Props  : " .. (#nvgProps > 0 and table.concat(nvgProps, ", ") or "<none>"))
    add("  Head-related Pawn Props : " .. (#headProps > 0 and table.concat(headProps, ", ") or "<none>"))

    -- 9. HQ Coordinates & Rotation (ready-to-copy Lua format)
    add("")
    add("[9] HQ Coordinates & Rotation (copy into HqFastTravel.Stations):")
    local okLoc, loc = pcall(function() return pawn:K2_GetActorLocation() end)
    local okRot, rot = pcall(function() return pawn:K2_GetActorRotation() end)
    if okLoc and loc then
        local yawVal = (okRot and rot and rot.Yaw) or 0.0
        add(string.format("  { X = %.2f, Y = %.2f, Z = %.2f, Yaw = %.2f }",
            tonumber(loc.X) or 0.0, tonumber(loc.Y) or 0.0, tonumber(loc.Z) or 0.0, tonumber(yawVal) or 0.0))
    else
        add("  <K2_GetActorLocation unavailable>")
    end

    -- 10. Active Weapon & FireMode
    add("")
    add("[10] Active Weapon & FireMode:")
    local weapon = ue.SafeGet(pawn, "CurrentWeapon", nil)
        or ue.SafeGet(pawn, "EquippedWeapon", nil)
        or ue.SafeGet(pawn, "ActiveWeapon", nil)
    add("  Weapon          : " .. safeFullName(weapon, ue))
    add("  Weapon Class    : " .. safeClassName(weapon, ue))
    if ue.IsValidObject(weapon) then
        add("  CurrentFireMode : " .. tostring(ue.SafeGet(weapon, "CurrentFireMode", "<n/a>")))
        add("  FireMode        : " .. tostring(ue.SafeGet(weapon, "FireMode", "<n/a>")))
    end

    -- 11. GameMode & Yell/Restart Hints
    add("")
    add("[11] GameMode & Yell/Restart Hints:")
    local gm = ue.FindFirstValid("GameModeBase") or ue.FindFirstValid("GameMode")
    add("  GameMode        : " .. safeFullName(gm, ue))
    add("  GameMode Class  : " .. safeClassName(gm, ue))

    add("================================================================")

    -- Write to UE4SS.log
    for _, line in ipairs(lines) do
        logger.Info(MOD_ID, line)
    end

    -- Write to sdk_dump_latest.txt if enabled
    local writeToFile = cfg.SdkProbe and (cfg.SdkProbe.WriteToFile == true)
    if writeToFile and io and io.open then
        local outPath = resolveDumpFilePath()
        local f, err = io.open(outPath, "w")
        if f then
            f:write(table.concat(lines, "\n") .. "\n")
            f:close()
            logger.Info(MOD_ID, "SDK dump written to: " .. outPath)
        else
            logger.Warn(MOD_ID, "Could not write SDK dump file '" .. outPath .. "': " .. tostring(err))
        end
    end
end

M.definition = {
    id = MOD_ID,
    name = "SDK Discovery Probe",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.SdkProbe ~= nil and cfg.SdkProbe.Enabled == true
    end,
    init = function(ctx)
        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.SdkProbeDump) or "PAUSE"
        local bound = ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            local ok, err = pcall(runProbe, ctx)
            if not ok then
                ctx.logger.Error(MOD_ID, "Probe execution error: " .. tostring(err))
            end
        end)
        if bound then
            ctx.logger.Info(MOD_ID, string.format("Bound SDK Probe dump to key '%s'.", tostring(keyName)))
        else
            ctx.logger.Warn(MOD_ID, string.format("Failed to bind SDK Probe dump to key '%s'.", tostring(keyName)))
        end
    end
}

return M
