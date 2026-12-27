-- modules/hud_ui.lua
-- [Client-Safe] HUD toggle & screen clutter reduction

local M = {}

local MOD_ID = "hud_ui"
local hudHidden = false

local function setHudVisible(ctx, visible)
    local ue = ctx.ue
    local logger = ctx.logger

    local pc = ue.FindFirstValid("PlayerController")
    if not ue.IsValidObject(pc) then
        logger.Debug(MOD_ID, "No valid PlayerController for HUD toggle.")
        return false
    end

    -- Try MyHUD.bShowHUD first
    local myHud = ue.SafeGet(pc, "MyHUD", nil)
    if ue.IsValidObject(myHud) then
        if ue.SafeSet(myHud, "bShowHUD", visible) then
            logger.Info(MOD_ID, "HUD visibility set to: " .. tostring(visible))
            return true
        end
    end

    -- Fallback: PlayerController:SetShowHUD(visible)
    local ok = pcall(function()
        pc:SetShowHUD(visible)
    end)
    if ok then
        logger.Info(MOD_ID, "HUD visibility set via SetShowHUD: " .. tostring(visible))
        return true
    end

    logger.Warn(MOD_ID, "Could not toggle HUD visibility on PlayerController.")
    return false
end

local function applyHudState(ctx)
    setHudVisible(ctx, not hudHidden)
end

M.definition = {
    id = MOD_ID,
    name = "HUD & UI QoL",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.HUDAndUI ~= nil and cfg.HUDAndUI.Enabled == true
    end,
    init = function(ctx)
        local cfg = ctx.config.HUDAndUI or {}
        hudHidden = (cfg.StartWithHudHidden == true)

        local keyName = (ctx.config.Keybinds and ctx.config.Keybinds.ToggleHud) or "OEM_MINUS"
        local bound = ctx.ue.SafeRegisterKeyBind(keyName, {}, function()
            hudHidden = not hudHidden
            setHudVisible(ctx, not hudHidden)
        end)

        if bound then
            ctx.logger.Info(MOD_ID, string.format("Bound HUD toggle to key '%s'.", tostring(keyName)))
        end

        ctx.lifecycle.OnPlayerReady(applyHudState)
        ctx.lifecycle.OnRefresh(applyHudState)
    end
}

return M
