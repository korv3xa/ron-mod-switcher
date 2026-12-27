-- modules/interaction_speed.lua
-- [Host-Only] Arrest, evidence bagging & lockpick/door interaction speed QoL

local M = {}

local MOD_ID = "interaction_speed"
local durationCache = {}
local lastWorldKey = ""

local CANDIDATE_CLASSES = {
    { className = "InteractableComponent", category = "general" },
    { className = "DoorInteractable",      category = "door" },
    { className = "EvidenceActor",         category = "evidence" },
    { className = "ArrestComponent",       category = "arrest" },
}

local DURATION_PROPS = {
    "InteractDuration",
    "InteractionTime",
    "HoldTime",
    "LockpickTime",
    "Duration",
}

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
        durationCache = {}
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

local function isCategoryEnabled(cfg, category)
    if category == "arrest" then
        return cfg.AffectArrestAndCuffs ~= false
    elseif category == "evidence" then
        return cfg.AffectEvidenceBagging ~= false
    elseif category == "door" then
        return cfg.AffectLockpickAndDoors ~= false
    end
    return true
end

local function applyInteractionSpeeds(ctx)
    local cfg = ctx.config.InteractionAndGear or {}
    if cfg.Enabled ~= true then
        return
    end
    if type(FindAllOf) ~= "function" then
        return
    end

    local ue = ctx.ue
    local logger = ctx.logger

    local pc = ue.FindLocalPlayerController()
    local pawn = ue.SafeGet(pc, "Pawn", nil)
    if not ue.HasHostAuthority(pc, pawn) then
        logger.Debug(MOD_ID, "Skipped interaction speed modification: local player does not have host authority.")
        return
    end

    resetCacheIfMapChanged(ue)

    local mult = ue.Clamp(cfg.GlobalInteractSpeedMultiplier or 1.25, 0.5, 2.5)
    local totalUpdated = 0

    for _, entry in ipairs(CANDIDATE_CLASSES) do
        if isCategoryEnabled(cfg, entry.category) then
            local ok, list = pcall(FindAllOf, entry.className)
            if ok and type(list) == "table" then
                local limit = math.min(#list, 25)
                for i = 1, limit do
                    local obj = list[i]
                    if ue.IsValidObject(obj) then
                        local objKey = getObjectKey(obj)
                        for _, propName in ipairs(DURATION_PROPS) do
                            local cacheKey = objKey .. "::" .. propName
                            if durationCache[cacheKey] == nil then
                                local rawVal = ue.SafeGet(obj, propName, nil)
                                if type(rawVal) == "number" and rawVal > 0 then
                                    durationCache[cacheKey] = rawVal
                                end
                            end

                            local baseDur = durationCache[cacheKey]
                            if type(baseDur) == "number" then
                                local newDur = math.max(0.15, baseDur / mult)
                                if ue.SafeSet(obj, propName, newDur) then
                                    totalUpdated = totalUpdated + 1
                                end
                            end
                        end
                    end
                end
            end
        end
    end

    if totalUpdated == 0 then
        logger.Warn(MOD_ID, "No matching interactable components/properties found. Press F10 (SDK Probe) in a mission to inspect exact class/property names.")
    else
        logger.Info(MOD_ID, string.format("Applied %.2fx interaction speed to %d property instance(s).", mult, totalUpdated))
    end
end

M.definition = {
    id = MOD_ID,
    name = "Interaction Speed (Host-Only)",
    coopSafe = false,
    isEnabled = function(cfg)
        return cfg.InteractionAndGear ~= nil and cfg.InteractionAndGear.Enabled == true
    end,
    init = function(ctx)
        ctx.lifecycle.OnPlayerReady(applyInteractionSpeeds)
        ctx.lifecycle.OnRefresh(applyInteractionSpeeds)
        applyInteractionSpeeds(ctx)
    end
}

return M
