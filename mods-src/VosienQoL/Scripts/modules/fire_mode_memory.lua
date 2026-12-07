-- modules/fire_mode_memory.lua
-- [Client-Safe] Remembers preferred fire mode per weapon class

local M = {}

local MOD_ID = "fire_mode_memory"
local memoryTable = {}

local function resolveMemoryFilePath()
    if debug and debug.getinfo then
        local ok, info = pcall(debug.getinfo, 1, "S")
        if ok and info and type(info.source) == "string" then
            local src = info.source
            if src:sub(1, 1) == "@" then src = src:sub(2) end
            local norm = src:gsub("\\", "/")
            local modRoot = norm:match("^(.*)/Scripts/modules/[^/]+$")
            if modRoot then
                return modRoot .. "/fire_mode_memory.txt"
            end
        end
    end
    return "Mods/VosienQoL/fire_mode_memory.txt"
end

local function loadFromFile(logger)
    if not (io and io.open) then return end
    local path = resolveMemoryFilePath()
    local f = io.open(path, "r")
    if not f then return end
    for line in f:lines() do
        local k, v = line:match("^([^=]+)=(.+)$")
        if k and v then
            local num = tonumber(v)
            memoryTable[k] = num or v
        end
    end
    f:close()
    logger.Debug(MOD_ID, "Loaded fire mode preferences from " .. path)
end

local function saveToFile(logger)
    if not (io and io.open) then return end
    local path = resolveMemoryFilePath()
    local f, err = io.open(path, "w")
    if not f then
        logger.Warn(MOD_ID, "Failed to save fire_mode_memory.txt: " .. tostring(err))
        return
    end
    for k, v in pairs(memoryTable) do
        f:write(string.format("%s=%s\n", tostring(k), tostring(v)))
    end
    f:close()
end

local function getActiveWeapon(ue)
    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.IsValidObject(pawn) then return nil end

    local weapon = ue.SafeGet(pawn, "CurrentWeapon", nil)
        or ue.SafeGet(pawn, "EquippedWeapon", nil)
        or ue.SafeGet(pawn, "ActiveWeapon", nil)
    if ue.IsValidObject(weapon) then
        return weapon
    end
    return nil
end

local function getWeaponClassKey(weapon, ue)
    local ok, cls = pcall(function()
        local c = weapon:GetClass()
        return (c and c:IsValid()) and c:GetFullName() or nil
    end)
    if ok and cls then return tostring(cls) end
    return nil
end

local function restoreFireMode(ctx)
    local cfg = ctx.config.FireModeMemory or {}
    if cfg.Enabled ~= true then return end

    local ue = ctx.ue
    local logger = ctx.logger
    local weapon = getActiveWeapon(ue)
    if not ue.IsValidObject(weapon) then return end

    local classKey = getWeaponClassKey(weapon, ue)
    if not classKey then return end

    -- Skip single-fire weapons if AvailableFireModes is readable and <= 1
    local modes = ue.SafeGet(weapon, "AvailableFireModes", nil)
    if type(modes) == "table" and #modes <= 1 then
        logger.Debug(MOD_ID, "Skipping single-fire weapon: " .. classKey)
        return
    end

    local savedMode = memoryTable[classKey]
    if savedMode == nil then
        -- Record initial preference
        local cur = ue.SafeGet(weapon, "CurrentFireMode", nil) or ue.SafeGet(weapon, "FireMode", nil)
        if cur ~= nil then
            memoryTable[classKey] = cur
            if cfg.PersistToFile ~= false then saveToFile(logger) end
        end
        return
    end

    local currentMode = ue.SafeGet(weapon, "CurrentFireMode", nil) or ue.SafeGet(weapon, "FireMode", nil)
    if currentMode ~= nil and currentMode ~= savedMode then
        local applied = ue.SafeSet(weapon, "CurrentFireMode", savedMode)
            or ue.SafeSet(weapon, "FireMode", savedMode)
        if applied then
            logger.Info(MOD_ID, string.format("Restored fire mode '%s' for %s", tostring(savedMode), classKey))
        end
    end
end

M.definition = {
    id = MOD_ID,
    name = "Fire Mode Memory",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.FireModeMemory ~= nil and cfg.FireModeMemory.Enabled == true
    end,
    init = function(ctx)
        local cfg = ctx.config.FireModeMemory or {}
        if cfg.PersistToFile ~= false then
            loadFromFile(ctx.logger)
        end

        ctx.lifecycle.OnPlayerReady(function()
            local delayMs = math.floor(ctx.ue.Clamp(cfg.RestoreDelaySec or 1.0, 0.2, 5.0) * 1000)
            if type(ExecuteWithDelay) == "function" then
                ExecuteWithDelay(delayMs, function()
                    pcall(restoreFireMode, ctx)
                end)
            else
                restoreFireMode(ctx)
            end
        end)

        ctx.lifecycle.OnRefresh(restoreFireMode)
    end
}

return M
