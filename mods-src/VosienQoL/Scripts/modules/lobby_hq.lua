-- modules/lobby_hq.lua
-- [Client-Safe] HQ / Lobby movement speed & comfort QoL

local M = {}

local MOD_ID = "lobby_hq"
local cachedBaseWalkSpeed = nil

local function applyHqSpeed(ctx)
    local cfg = ctx.config.LobbyAndHQ or {}
    if cfg.Enabled ~= true or cfg.EnableHqSpeedBoost ~= true then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger
    local lifecycle = ctx.lifecycle

    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.IsValidObject(pawn) then
        pawn = ue.FindFirstValid("Pawn")
    end
    if not ue.IsValidObject(pawn) then
        logger.Debug(MOD_ID, "No valid Pawn found yet.")
        return
    end

    local moveComp = ue.SafeGet(pawn, "CharacterMovement", nil)
    if not ue.IsValidObject(moveComp) then
        logger.Warn(MOD_ID, "CharacterMovement component not found on Pawn.")
        return
    end

    -- Cache original MaxWalkSpeed once so multipliers never compound
    if cachedBaseWalkSpeed == nil then
        local currentSpeed = ue.SafeGet(moveComp, "MaxWalkSpeed", nil)
        if type(currentSpeed) == "number" and currentSpeed > 0 then
            cachedBaseWalkSpeed = currentSpeed
        else
            logger.Warn(MOD_ID, "Could not read valid MaxWalkSpeed from CharacterMovement.")
            return
        end
    end

    local inHq = lifecycle.IsHqOrLobbyMap(ue, cfg.HqMapKeywords)
    if inHq then
        local mult = ue.Clamp(cfg.HqWalkSpeedMultiplier or 1.35, 1.0, 2.0)
        local targetSpeed = cachedBaseWalkSpeed * mult
        if ue.SafeSet(moveComp, "MaxWalkSpeed", targetSpeed) then
            logger.Debug(MOD_ID, string.format("HQ speed boost applied: %.1f (x%.2f)", targetSpeed, mult))
        end
    else
        -- Ensure mission maps always use original base speed
        ue.SafeSet(moveComp, "MaxWalkSpeed", cachedBaseWalkSpeed)
        logger.Debug(MOD_ID, string.format("Mission map detected; MaxWalkSpeed kept at base %.1f", cachedBaseWalkSpeed))
    end
end

M.definition = {
    id = MOD_ID,
    name = "HQ & Lobby QoL",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.LobbyAndHQ ~= nil and cfg.LobbyAndHQ.Enabled == true
    end,
    init = function(ctx)
        ctx.lifecycle.OnPlayerReady(applyHqSpeed)
        ctx.lifecycle.OnRefresh(applyHqSpeed)
        applyHqSpeed(ctx)
    end
}

return M
