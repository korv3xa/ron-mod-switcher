-- core/module_manager.lua
-- Fault-isolated modular loader for VosienQoL

local M = {}

local registeredModules = {}

function M.Register(modDef)
    if type(modDef) ~= "table" or type(modDef.id) ~= "string" or type(modDef.init) ~= "function" then
        return false
    end
    table.insert(registeredModules, modDef)
    return true
end

function M.Boot(ctx)
    local cfg = ctx.config or {}
    local logger = ctx.logger

    if cfg.Enabled == false then
        logger.Info("Core", "VosienQoL is disabled in config.lua (Enabled = false). Skipping module boot.")
        return { loaded = 0, skipped = #registeredModules, failed = 0 }
    end

    local loadedCount = 0
    local skippedCount = 0
    local failedCount = 0
    local safeCoopOnly = (cfg.SafeCoopOnly == true)

    for _, modDef in ipairs(registeredModules) do
        local modId = modDef.id
        local modName = modDef.name or modId

        if safeCoopOnly and modDef.coopSafe == false then
            logger.Info(modId, string.format("Skipped '%s' because SafeCoopOnly = true and coopSafe = false.", modName))
            skippedCount = skippedCount + 1
        else
            local enabled = true
            if type(modDef.isEnabled) == "function" then
                local okCheck, checkResult = pcall(modDef.isEnabled, cfg)
                if not okCheck then
                    logger.Warn(modId, string.format("isEnabled() check failed for '%s': %s", modName, tostring(checkResult)))
                    enabled = false
                else
                    enabled = (checkResult == true)
                end
            end

            if not enabled then
                logger.Debug(modId, string.format("Module '%s' is disabled in config.", modName))
                skippedCount = skippedCount + 1
            else
                local okInit, errInit = xpcall(function()
                    modDef.init(ctx)
                end, function(err)
                    if debug and debug.traceback then
                        return debug.traceback(tostring(err), 2)
                    end
                    return tostring(err)
                end)

                if okInit then
                    logger.Info(modId, string.format("Loaded '%s'.", modName))
                    loadedCount = loadedCount + 1
                else
                    logger.Error(modId, string.format("Failed to initialize '%s': %s", modName, tostring(errInit)))
                    failedCount = failedCount + 1
                end
            end
        end
    end

    logger.Info("Core", string.format(
        "Boot complete: %d loaded, %d skipped/disabled, %d failed.",
        loadedCount, skippedCount, failedCount
    ))

    return {
        loaded = loadedCount,
        skipped = skippedCount,
        failed = failedCount
    }
end

return M
