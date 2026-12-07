-- modules/instant_retry.lua
-- [Host-Only] Double-tap instant mission restart

local M = {}

local MOD_ID = "instant_retry"
local lastTapTime = -100.0

local function hasHostAuthority(pc, pawn, ue)
    if ue.IsValidObject(pc) then
        local okAuth, isAuth = pcall(function()
            if type(pc.HasAuthority) == "function" then
                return pc:HasAuthority()
            end
            return nil
        end)
        if okAuth and type(isAuth) == "boolean" then
            return isAuth
        end
        local role = ue.SafeGet(pc, "Role", nil)
        if type(role) == "number" then
            return role == 3 -- ROLE_Authority in UE
        end
    end
    if ue.IsValidObject(pawn) then
        local okAuth, isAuth = pcall(function()
            if type(pawn.HasAuthority) == "function" then
                return pawn:HasAuthority()
            end
            return nil
        end)
        if okAuth and type(isAuth) == "boolean" then
            return isAuth
        end
    end
    -- Single-player / fallback if authority API unavailable
    return true
end

local function tryRestartMission(ctx)
    local ue = ctx.ue
    local logger = ctx.logger

    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)

    if not hasHostAuthority(pc, pawn, ue) then
        logger.Warn(MOD_ID, "Restart cancelled: Co-Op client does not have host authority.")
        return
    end

    if ue.IsValidObject(pc) then
        local ok1 = pcall(function() pc:RestartLevel() end)
        if ok1 then
            logger.Info(MOD_ID, "Triggered PlayerController:RestartLevel().")
            return
        end
        local ok2 = pcall(function() pc:ServerRestartGame() end)
        if ok2 then
            logger.Info(MOD_ID, "Triggered PlayerController:ServerRestartGame().")
            return
        end
    end

    local gm = ue.FindFirstValid("GameModeBase") or ue.FindFirstValid("GameMode")
    if ue.IsValidObject(gm) then
        local ok3 = pcall(function() gm:RestartGame() end)
        if ok3 then
            logger.Info(MOD_ID, "Triggered GameMode:RestartGame().")
            return
        end
    end

    logger.Warn(MOD_ID, "No compatible restart function succeeded. Press F10 (SDK Probe) to inspect GameMode restart functions.")
end

local function onInstantRetryKey(ctx)
    local cfg = ctx.config.InstantRetry or {}
    if cfg.Enabled ~= true then
        return
    end

    local logger = ctx.logger
    local ue = ctx.ue

    if cfg.DisableInHq ~= false and ctx.lifecycle.IsHqOrLobbyMap(ue) then
        logger.Info(MOD_ID, "InstantRetry is disabled in HQ/Lobby maps.")
        return
    end

    local windowSec = ue.Clamp(cfg.DoubleTapWindowSec or 1.5, 0.5, 4.0)
    local now = os.clock()

    if (now - lastTapTime) <= windowSec then
        lastTapTime = -100.0
        tryRestartMission(ctx)
    else
        lastTapTime = now
        logger.Info(MOD_ID, string.format("Press again within %.1fs to restart mission.", windowSec))
    end
end

M.definition = {
    id = MOD_ID,
    name = "Instant Retry (Host-Only)",
    coopSafe = false,
    isEnabled = function(cfg)
        return cfg.InstantRetry ~= nil and cfg.InstantRetry.Enabled == true
    end,
    init = function(ctx)
        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.InstantRetry) or "DELETE"
        local bound = ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            onInstantRetryKey(ctx)
        end)
        if bound then
            ctx.logger.Info(MOD_ID, string.format("Bound InstantRetry (double-tap) to key '%s'.", tostring(keyName)))
        end
    end
}

return M
