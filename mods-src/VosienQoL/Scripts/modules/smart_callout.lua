-- modules/smart_callout.lua
-- [Client-Safe] Smart compliance callout assistant (Hold/Toggle or AutoSight)

local M = {}

local MOD_ID = "smart_callout"
local holdActive = false
local lastCalloutTime = -100.0
local calledActorsCache = {}
local lastWorldKey = ""
local timerScheduled = false

local YELL_CANDIDATES = {
    "Server_Yell",
    "YellForCompliance",
    "ShoutForCompliance",
    "Yell",
}

local function getWorldKey(ue)
    local world = ue.FindFirstValid("World")
    if not ue.IsValidObject(world) then
        return ""
    end
    local ok, name = pcall(function() return world:GetFullName() end)
    return (ok and name) and tostring(name) or ""
end

local function resetCacheIfMapChanged(ue)
    local w = getWorldKey(ue)
    if w ~= "" and w ~= lastWorldKey then
        calledActorsCache = {}
        holdActive = false
        lastWorldKey = w
    end
end

local function tryTriggerYell(ctx)
    local ue = ctx.ue
    local logger = ctx.logger
    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)

    for _, target in ipairs({ pawn, pc }) do
        if ue.IsValidObject(target) then
            for _, fnName in ipairs(YELL_CANDIDATES) do
                local ok = pcall(function()
                    if type(target[fnName]) == "function" then
                        target[fnName](target)
                        return true
                    end
                    error("missing")
                end)
                if ok then
                    logger.Debug(MOD_ID, "Triggered compliance callout via " .. fnName)
                    return true
                end
            end
        end
    end

    logger.Warn(MOD_ID, "No compatible yell/compliance function found. Press F10 (SDK Probe) in a mission to inspect candidates.")
    return false
end

local function scheduleTick(ctx)
    if timerScheduled then
        return
    end
    if type(ExecuteWithDelay) ~= "function" then
        return
    end

    local cfg = ctx.config.SmartCallout or {}
    if cfg.Enabled ~= true or ctx.lifecycle.IsHqOrLobbyMap(ctx.ue) then
        return
    end

    timerScheduled = true
    local intervalMs = 500
    ExecuteWithDelay(intervalMs, function()
        timerScheduled = false
        local curCfg = ctx.config.SmartCallout or {}
        if curCfg.Enabled ~= true or ctx.lifecycle.IsHqOrLobbyMap(ctx.ue) then
            holdActive = false
            return
        end

        resetCacheIfMapChanged(ctx.ue)
        local cooldown = ctx.ue.Clamp(curCfg.CooldownSec or 2.5, 1.5, 10.0)
        local now = os.clock()

        if curCfg.Mode == "Hold" and holdActive then
            if (now - lastCalloutTime) >= cooldown then
                lastCalloutTime = now
                tryTriggerYell(ctx)
            end
            scheduleTick(ctx)
        elseif curCfg.Mode == "AutoSight" then
            -- Low-frequency sight check only if enabled
            if (now - lastCalloutTime) >= cooldown and type(FindAllOf) == "function" then
                local okA, actors = pcall(FindAllOf, "Character")
                local pc = ctx.ue.FindFirstValid("PlayerController")
                local pawn = ctx.ue.SafeGet(pc, "Pawn", nil)
                if okA and type(actors) == "table" and ctx.ue.IsValidObject(pawn) then
                    local maxDist = ctx.ue.Clamp(curCfg.MaxSightDistance or 1800.0, 500.0, 4000.0)
                    local okLoc, pLoc = pcall(function() return pawn:K2_GetActorLocation() end)
                    if okLoc and pLoc then
                        for i = 1, math.min(#actors, 15) do
                            local act = actors[i]
                            if ctx.ue.IsValidObject(act) and act ~= pawn then
                                local okKey, aKey = pcall(function() return act:GetFullName() end)
                                local key = (okKey and aKey) and tostring(aKey) or tostring(act)
                                local lastSeen = calledActorsCache[key] or -100.0
                                if (now - lastSeen) >= 15.0 then
                                    local okALoc, aLoc = pcall(function() return act:K2_GetActorLocation() end)
                                    if okALoc and aLoc then
                                        local dx = (aLoc.X or 0) - (pLoc.X or 0)
                                        local dy = (aLoc.Y or 0) - (pLoc.Y or 0)
                                        local dz = (aLoc.Z or 0) - (pLoc.Z or 0)
                                        local dist = math.sqrt(dx * dx + dy * dy + dz * dz)
                                        if dist <= maxDist then
                                            calledActorsCache[key] = now
                                            lastCalloutTime = now
                                            tryTriggerYell(ctx)
                                            break
                                        end
                                    end
                                end
                            end
                        end
                    end
                end
            end
            scheduleTick(ctx)
        end
    end)
end

M.definition = {
    id = MOD_ID,
    name = "Smart Callout",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.SmartCallout ~= nil and cfg.SmartCallout.Enabled == true
    end,
    init = function(ctx)
        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.SmartCallout) or "F4"
        ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            local cfg = ctx.config.SmartCallout or {}
            if cfg.Enabled ~= true or ctx.lifecycle.IsHqOrLobbyMap(ctx.ue) then
                return
            end
            if cfg.Mode == "Hold" or cfg.Mode == nil then
                holdActive = not holdActive
                ctx.logger.Info(MOD_ID, "SmartCallout Hold/Toggle: " .. (holdActive and "ACTIVE" or "PAUSED"))
                if holdActive then
                    local cooldown = ctx.ue.Clamp(cfg.CooldownSec or 2.5, 1.5, 10.0)
                    local now = os.clock()
                    if (now - lastCalloutTime) >= cooldown then
                        lastCalloutTime = now
                        tryTriggerYell(ctx)
                    end
                    scheduleTick(ctx)
                end
            end
        end)

        ctx.lifecycle.OnPlayerReady(function()
            resetCacheIfMapChanged(ctx.ue)
            local cfg = ctx.config.SmartCallout or {}
            if cfg.Mode == "AutoSight" and not ctx.lifecycle.IsHqOrLobbyMap(ctx.ue) then
                scheduleTick(ctx)
            end
        end)
    end
}

return M
