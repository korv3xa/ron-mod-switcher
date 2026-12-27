-- modules/quick_actions.lua
-- [Client-Safe] Manual QoL refresh & optional FOV override

local M = {}

local MOD_ID = "quick_actions"

local function applyFovOverride(ctx)
    local cfg = ctx.config.VisualsAndPostProcess or {}
    if cfg.EnableFovOverride ~= true then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger
    local targetFov = ue.Clamp(cfg.TargetFov or 95.0, 70.0, 120.0)

    local pc = ue.FindFirstValid("PlayerController")
    if ue.IsValidObject(pc) then
        local ok = pcall(function()
            pc:FOV(targetFov)
        end)
        if ok then
            logger.Debug(MOD_ID, string.format("Applied FOV override: %.1f", targetFov))
            return
        end
    end

    local camMgr = ue.FindFirstValid("PlayerCameraManager")
    if ue.IsValidObject(camMgr) then
        ue.SafeSet(camMgr, "DefaultFOV", targetFov)
    end
end

M.definition = {
    id = MOD_ID,
    name = "Quick Actions & FOV",
    coopSafe = true,
    isEnabled = function(cfg)
        return true
    end,
    init = function(ctx)
        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.ReapplyQoL) or "OEM_PLUS"
        local bound = ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            ctx.lifecycle.TriggerManualRefresh(ctx)
        end)

        if bound then
            ctx.logger.Info(MOD_ID, string.format("Bound manual QoL refresh to key '%s'.", tostring(keyName)))
        end

        ctx.lifecycle.OnPlayerReady(applyFovOverride)
        ctx.lifecycle.OnRefresh(applyFovOverride)
        applyFovOverride(ctx)
    end
}

return M
