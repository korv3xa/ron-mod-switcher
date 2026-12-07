-- modules/hq_fast_travel.lua
-- [Client-Safe] Fast travel between HQ stations (Loadout, Briefing, ShootingRange, Training)

local M = {}

local MOD_ID = "hq_fast_travel"
local currentIndex = 0

local function cycleStation(ctx)
    local cfg = ctx.config.HqFastTravel or {}
    if cfg.Enabled ~= true then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger

    if not ctx.lifecycle.IsHqOrLobbyMap(ue) then
        return
    end

    local order = cfg.CycleOrder or { "Loadout", "Briefing", "ShootingRange", "Training" }
    local stations = cfg.Stations or {}
    if #order == 0 then
        return
    end

    currentIndex = (currentIndex % #order) + 1
    local stationName = order[currentIndex]
    local coords = stations[stationName]

    if type(coords) ~= "table" then
        logger.Warn(MOD_ID, string.format("Station '%s' not defined in config.HqFastTravel.Stations.", tostring(stationName)))
        return
    end

    local x = tonumber(coords.X) or 0.0
    local y = tonumber(coords.Y) or 0.0
    local z = tonumber(coords.Z) or 0.0
    local yaw = tonumber(coords.Yaw) or 0.0

    if x == 0.0 and y == 0.0 and z == 0.0 then
        logger.Warn(MOD_ID, string.format(
            "Station '%s' has uncalibrated coordinates (0, 0, 0). Stand at the station in HQ and press F10 (SDK Probe) to copy exact X/Y/Z/Yaw.",
            tostring(stationName)
        ))
        return
    end

    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.IsValidObject(pawn) then
        logger.Warn(MOD_ID, "No valid Pawn found for HQ fast travel.")
        return
    end

    local loc = { X = x, Y = y, Z = z }
    local rot = { Pitch = 0.0, Yaw = yaw, Roll = 0.0 }

    local ok = pcall(function()
        pawn:K2_SetActorLocationAndRotation(loc, rot, false, {}, true)
    end)
    if not ok then
        ok = pcall(function()
            pawn:K2_TeleportTo(loc, rot)
        end)
    end

    if ok then
        logger.Info(MOD_ID, string.format("Teleported to HQ station: %s (%.1f, %.1f, %.1f)", stationName, x, y, z))
    else
        logger.Warn(MOD_ID, "Teleport call failed on Pawn.")
    end
end

M.definition = {
    id = MOD_ID,
    name = "HQ Fast Travel",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.HqFastTravel ~= nil and cfg.HqFastTravel.Enabled == true
    end,
    init = function(ctx)
        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.HqFastTravelCycle) or "F3"
        local bound = ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            cycleStation(ctx)
        end)
        if bound then
            ctx.logger.Info(MOD_ID, string.format("Bound HQ Fast Travel cycle to key '%s'.", tostring(keyName)))
        end
    end
}

return M
