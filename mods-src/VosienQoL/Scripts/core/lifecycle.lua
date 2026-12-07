-- core/lifecycle.lua
-- Event-driven map change & player spawn lifecycle manager (no polling loops)

local M = {}

local readyCallbacks = {}
local refreshCallbacks = {}
local lastReadyTime = -10.0
local DEBOUNCE_SECONDS = 1.0
local initialized = false

local function getWorldName(ue)
    local world = ue.FindFirstValid("World")
    if not ue.IsValidObject(world) then
        return ""
    end
    local ok, name = pcall(function()
        return world:GetFullName()
    end)
    if ok and name then
        return tostring(name)
    end
    return ""
end

function M.IsHqOrLobbyMap(ue, keywords)
    local worldName = string.lower(getWorldName(ue))
    if worldName == "" then
        return false
    end
    local list = keywords or { "Lobby", "HQ", "PoliceStation", "Station" }
    for _, kw in ipairs(list) do
        if type(kw) == "string" and kw ~= "" then
            if string.find(worldName, string.lower(kw), 1, true) then
                return true
            end
        end
    end
    return false
end

function M.OnPlayerReady(fn)
    if type(fn) == "function" then
        table.insert(readyCallbacks, fn)
    end
end

function M.OnRefresh(fn)
    if type(fn) == "function" then
        table.insert(refreshCallbacks, fn)
    end
end

local function dispatchReady(ctx, sourceTag)
    local now = os.clock()
    if (now - lastReadyTime) < DEBOUNCE_SECONDS then
        ctx.logger.Debug("Lifecycle", string.format("Debounced %s event.", tostring(sourceTag)))
        return
    end
    lastReadyTime = now
    ctx.logger.Debug("Lifecycle", string.format("Dispatching OnPlayerReady (%s).", tostring(sourceTag)))

    for _, fn in ipairs(readyCallbacks) do
        local ok, err = xpcall(function()
            fn(ctx)
        end, function(e)
            return tostring(e)
        end)
        if not ok then
            ctx.logger.Warn("Lifecycle", "OnPlayerReady callback error: " .. tostring(err))
        end
    end
end

function M.TriggerManualRefresh(ctx)
    ctx.logger.Info("Lifecycle", "Manual QoL refresh triggered.")
    local count = 0
    for _, fn in ipairs(refreshCallbacks) do
        local ok, err = xpcall(function()
            fn(ctx)
        end, function(e)
            return tostring(e)
        end)
        if ok then
            count = count + 1
        else
            ctx.logger.Warn("Lifecycle", "Refresh callback error: " .. tostring(err))
        end
    end
    ctx.logger.Info("Lifecycle", string.format("Manual refresh complete (%d callbacks executed).", count))
    return count
end

function M.Init(ctx)
    if initialized then
        return
    end
    initialized = true

    local ue = ctx.ue
    local logger = ctx.logger

    -- Hook PlayerController:ClientRestart (fires on level load / respawn)
    local okRestart = ue.SafeRegisterHook("/Script/Engine.PlayerController:ClientRestart", function()
        dispatchReady(ctx, "ClientRestart")
    end)

    -- Hook Pawn:ReceivePossessed as secondary event
    local okPossess = ue.SafeRegisterHook("/Script/Engine.Pawn:ReceivePossessed", function()
        dispatchReady(ctx, "ReceivePossessed")
    end)

    -- Optional NotifyOnNewObject fallback if available
    if not okRestart and not okPossess and type(NotifyOnNewObject) == "function" then
        pcall(NotifyOnNewObject, "/Script/Engine.PlayerController", function()
            dispatchReady(ctx, "NotifyOnNewObject")
        end)
    end

    logger.Info("Lifecycle", "Event-driven lifecycle manager initialized.")
end

return M
