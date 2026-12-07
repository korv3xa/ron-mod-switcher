-- core/logger.lua
-- Standardized logging for VosienQoL to UE4SS.log

local M = {}

local debugEnabled = false

function M.SetDebug(enabled)
    debugEnabled = (enabled == true)
end

local function formatLine(level, moduleId, msg)
    local modTag = tostring(moduleId or "Core")
    return string.format("[VosienQoL][%s][%s] %s", level, modTag, tostring(msg or ""))
end

local function writeLine(line)
    if type(print) == "function" then
        print(line .. "\n")
    end
end

function M.Info(moduleId, msg)
    writeLine(formatLine("INFO", moduleId, msg))
end

function M.Warn(moduleId, msg)
    writeLine(formatLine("WARN", moduleId, msg))
end

function M.Error(moduleId, msg)
    writeLine(formatLine("ERROR", moduleId, msg))
end

function M.Debug(moduleId, msg)
    if not debugEnabled then
        return
    end
    writeLine(formatLine("DEBUG", moduleId, msg))
end

return M
