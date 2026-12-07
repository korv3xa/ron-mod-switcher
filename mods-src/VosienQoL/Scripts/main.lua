-- main.lua
-- Entry point for VosienQoL (Ready or Not UE4SS All-in-One QoL Mod)

local logger = require("core.logger")
local ue = require("core.safe_ue")
local lifecycle = require("core.lifecycle")
local moduleManager = require("core.module_manager")

local function deepMerge(base, override)
    if type(base) ~= "table" or type(override) ~= "table" then
        return override
    end
    for k, v in pairs(override) do
        if type(v) == "table" and type(base[k]) == "table" then
            deepMerge(base[k], v)
        else
            base[k] = v
        end
    end
    return base
end

local SCRIPT_DIR = (debug and debug.getinfo and (debug.getinfo(1, "S").source:match("@?(.*[\\/])") or "")) or ""

local function safeLoadLuaTable(filePath, fallbackModule)
    if SCRIPT_DIR ~= "" and io and io.open then
        local f = io.open(filePath, "r")
        if f then
            f:close()
            local ok, res = pcall(dofile, filePath)
            if ok and type(res) == "table" then
                return res, nil
            end
            return nil, ok and "expected table" or tostring(res)
        end
    end
    if fallbackModule then
        local ok, res = pcall(require, fallbackModule)
        if ok and type(res) == "table" then
            return res, nil
        end
    end
    return nil, nil
end

local config, baseErr = safeLoadLuaTable(SCRIPT_DIR .. "config.lua", "config")
if type(config) ~= "table" then
    logger.Error("Core", "Failed to load config.lua: " .. tostring(baseErr))
    return
end

-- Optional config.override.lua recursive deep-merge
local overrideCfg, overrideErr = safeLoadLuaTable(SCRIPT_DIR .. "config.override.lua", nil)
if type(overrideCfg) == "table" then
    deepMerge(config, overrideCfg)
    logger.Info("Core", "Merged config.override.lua into config.")
elseif overrideErr then
    logger.Warn("Core", "config.override.lua failed to load (using defaults): " .. tostring(overrideErr))
end

logger.SetDebug(config.DebugLogging == true)
ue.SetLogger(logger)

logger.Info("Core", "VosienQoL Phase 5A initializing...")

local ctx = {
    config = config,
    logger = logger,
    ue = ue,
    lifecycle = lifecycle,
}

lifecycle.Init(ctx)

-- Register modules
local sdkProbe = require("modules.sdk_probe")
local lobbyHq = require("modules.lobby_hq")
local visualsPp = require("modules.visuals_postprocess")
local hudUi = require("modules.hud_ui")
local quickActions = require("modules.quick_actions")
local gearTactical = require("modules.gear_tactical")
local interactionSpeed = require("modules.interaction_speed")
local instantRetry = require("modules.instant_retry")
local smartCallout = require("modules.smart_callout")
local fireModeMemory = require("modules.fire_mode_memory")
local hqFastTravel = require("modules.hq_fast_travel")

moduleManager.Register(sdkProbe.definition)
moduleManager.Register(lobbyHq.definition)
moduleManager.Register(visualsPp.definition)
moduleManager.Register(hudUi.definition)
moduleManager.Register(quickActions.definition)
moduleManager.Register(gearTactical.definition)
moduleManager.Register(interactionSpeed.definition)
moduleManager.Register(instantRetry.definition)
moduleManager.Register(smartCallout.definition)
moduleManager.Register(fireModeMemory.definition)
moduleManager.Register(hqFastTravel.definition)

-- Boot all registered modules with fault isolation
moduleManager.Boot(ctx)
