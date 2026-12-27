-- modules/gear_tactical.lua
-- [Client-Safe] Flashlight & NVG visual clarity improvements

local M = {}

local MOD_ID = "gear_tactical"
local lightCache = {}
local lastWorldKey = ""

local function getWorldKey(ue)
    local world = ue.FindFirstValid("World")
    if not ue.IsValidObject(world) then
        return ""
    end
    local ok, name = pcall(function()
        return world:GetFullName()
    end)
    return (ok and name) and tostring(name) or ""
end

local function resetCacheIfMapChanged(ue)
    local currentWorld = getWorldKey(ue)
    if currentWorld ~= "" and currentWorld ~= lastWorldKey then
        lightCache = {}
        lastWorldKey = currentWorld
    end
end

local function getObjectKey(obj)
    local ok, name = pcall(function()
        return obj:GetFullName()
    end)
    if ok and name then
        return tostring(name)
    end
    return tostring(obj)
end

local function applyFlashlightBoost(ctx, cfg)
    if cfg.EnableFlashlightBoost ~= true then
        return
    end
    if type(FindAllOf) ~= "function" then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger
    local intensityMult = ue.Clamp(cfg.FlashlightIntensityMultiplier or 1.35, 0.5, 3.0)
    local attenMult = ue.Clamp(cfg.FlashlightAttenuationMultiplier or 1.25, 0.5, 2.5)
    local coneBonus = ue.Clamp(cfg.FlashlightOuterConeBonus or 5.0, 0.0, 25.0)

    local localPawn = ue.FindLocalPawn()
    if not ue.IsValidObject(localPawn) then
        return
    end
    local localPawnKey = getObjectKey(localPawn)

    local function isOwnedByLocalPawn(comp)
        local okOwner, owner = pcall(function()
            return comp.GetOwner ~= nil and comp:GetOwner() or nil
        end)
        if not okOwner or not ue.IsValidObject(owner) then
            return false
        end
        if getObjectKey(owner) == localPawnKey then
            return true
        end
        local okParent, parentOwner = pcall(function()
            return owner.GetOwner ~= nil and owner:GetOwner() or nil
        end)
        return okParent and ue.IsValidObject(parentOwner) and getObjectKey(parentOwner) == localPawnKey
    end

    local ok, lights = pcall(FindAllOf, "SpotLightComponent")
    if not ok or type(lights) ~= "table" then
        return
    end

    local limit = math.min(#lights, 64)
    local updated = 0

    for i = 1, limit do
        local light = lights[i]
        if ue.IsValidObject(light) and isOwnedByLocalPawn(light) then
            local key = getObjectKey(light)
            if lightCache[key] == nil then
                lightCache[key] = {
                    Intensity = ue.SafeGet(light, "Intensity", nil),
                    AttenuationRadius = ue.SafeGet(light, "AttenuationRadius", nil),
                    OuterConeAngle = ue.SafeGet(light, "OuterConeAngle", nil),
                }
            end

            local base = lightCache[key]
            if type(base.Intensity) == "number" then
                ue.SafeSet(light, "Intensity", base.Intensity * intensityMult)
            end
            if type(base.AttenuationRadius) == "number" then
                ue.SafeSet(light, "AttenuationRadius", base.AttenuationRadius * attenMult)
            end
            if type(base.OuterConeAngle) == "number" then
                ue.SafeSet(light, "OuterConeAngle", ue.Clamp(base.OuterConeAngle + coneBonus, 1.0, 89.0))
            end
            updated = updated + 1
        end
    end

    logger.Debug(MOD_ID, string.format("Applied flashlight boost to %d SpotLightComponent(s).", updated))
end

local function applyNvgClarity(ctx, cfg)
    if cfg.EnableNvgClarity ~= true then
        return
    end

    local ue = ctx.ue
    local offset = ue.Clamp(cfg.NvgExposureOffset or 0.25, -1.0, 1.5)
    local pc = ue.FindFirstValid("PlayerController")
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.IsValidObject(pawn) then
        return
    end

    local cam = ue.SafeGet(pawn, "FirstPersonCamera", nil)
        or ue.SafeGet(pawn, "CameraComponent", nil)
    if ue.IsValidObject(cam) then
        local pp = ue.SafeGet(cam, "PostProcessSettings", nil)
        if pp ~= nil then
            ue.SafeSet(pp, "bOverride_AutoExposureBias", true)
            ue.SafeSet(pp, "AutoExposureBias", offset)
        end
    end
end

local function applyGearTactical(ctx)
    local cfg = ctx.config.GearTactical or {}
    if cfg.Enabled ~= true then
        return
    end

    resetCacheIfMapChanged(ctx.ue)
    applyFlashlightBoost(ctx, cfg)
    applyNvgClarity(ctx, cfg)
end

M.definition = {
    id = MOD_ID,
    name = "Gear & Tactical Visuals",
    coopSafe = true,
    isEnabled = function(cfg)
        return cfg.GearTactical ~= nil and cfg.GearTactical.Enabled == true
    end,
    init = function(ctx)
        ctx.lifecycle.OnPlayerReady(applyGearTactical)
        ctx.lifecycle.OnRefresh(applyGearTactical)
        applyGearTactical(ctx)
    end
}

return M
