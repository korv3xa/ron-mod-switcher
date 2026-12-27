-- modules/visuals_postprocess.lua
-- [Client-Safe] PostProcess & visual clarity tweaks

local M = {}

local MOD_ID = "visuals_postprocess"

local function applyToPostProcessSettings(ppSettings, cfg, ue)
    if ppSettings == nil then
        return
    end

    if cfg.DisableVignette == true then
        ue.SafeSet(ppSettings, "bOverride_VignetteIntensity", true)
        ue.SafeSet(ppSettings, "VignetteIntensity", 0.0)
    end

    if cfg.DisableChromaticAberration == true then
        ue.SafeSet(ppSettings, "bOverride_SceneFringeIntensity", true)
        ue.SafeSet(ppSettings, "SceneFringeIntensity", 0.0)
    end

    if cfg.DisableFilmGrain == true then
        ue.SafeSet(ppSettings, "bOverride_FilmGrainIntensity", true)
        ue.SafeSet(ppSettings, "FilmGrainIntensity", 0.0)
    end

    if cfg.DisableMotionBlur == true then
        ue.SafeSet(ppSettings, "bOverride_MotionBlurAmount", true)
        ue.SafeSet(ppSettings, "MotionBlurAmount", 0.0)
    end

    if cfg.ReduceLensFlares == true then
        ue.SafeSet(ppSettings, "bOverride_LensFlareIntensity", true)
        ue.SafeSet(ppSettings, "LensFlareIntensity", 0.0)
    end
end

local function applyVisuals(ctx)
    local cfg = ctx.config.VisualsAndPostProcess or {}
    if cfg.Enabled ~= true then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger

    -- 1. Active Pawn CameraComponent (local player only)
    local pc = ue.FindLocalPlayerController()
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if ue.IsValidObject(pawn) then
        local cam = ue.SafeGet(pawn, "FirstPersonCamera", nil)
            or ue.SafeGet(pawn, "CameraComponent", nil)
            or ue.SafeGet(pawn, "FollowCamera", nil)
        if ue.IsValidObject(cam) then
            local pp = ue.SafeGet(cam, "PostProcessSettings", nil)
            applyToPostProcessSettings(pp, cfg, ue)
            if cfg.ClearMaskVignette == true then
                ue.SafeSet(cam, "PostProcessBlendWeight", 0.0)
            end
        end
    end

    -- 2. Bounded PostProcessVolume scan (max 10 volumes)
    if type(FindAllOf) == "function" then
        local ok, volumes = pcall(FindAllOf, "PostProcessVolume")
        if ok and type(volumes) == "table" then
            local limit = math.min(#volumes, 10)
            for i = 1, limit do
                local vol = volumes[i]
                if ue.IsValidObject(vol) then
                    local settings = ue.SafeGet(vol, "Settings", nil)
                    applyToPostProcessSettings(settings, cfg, ue)
                end
            end
            logger.Debug(MOD_ID, string.format("Applied PostProcess clarity to %d volume(s).", limit))
        end
    end
end

M.definition = {
    id = MOD_ID,
    name = "Visuals & PostProcess",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.VisualsAndPostProcess ~= nil and cfg.VisualsAndPostProcess.Enabled == true
    end,
    init = function(ctx)
        ctx.lifecycle.OnPlayerReady(applyVisuals)
        ctx.lifecycle.OnRefresh(applyVisuals)
        applyVisuals(ctx)
    end
}

return M
