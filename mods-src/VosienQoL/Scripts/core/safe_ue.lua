-- core/safe_ue.lua
-- Defensive UE4SS wrapper layer to prevent crashes across game updates

local M = {}

local logger = nil

function M.SetLogger(loggerInstance)
    logger = loggerInstance
end

local function logWarn(msg)
    if logger and logger.Warn then
        logger.Warn("SafeUE", msg)
    end
end

local function logDebug(msg)
    if logger and logger.Debug then
        logger.Debug("SafeUE", msg)
    end
end

function M.IsValidObject(obj)
    if obj == nil then
        return false
    end
    local ok, valid = pcall(function()
        return obj:IsValid()
    end)
    return ok and valid == true
end

function M.SafeGet(obj, propName, defaultVal)
    if not M.IsValidObject(obj) then
        return defaultVal
    end
    local ok, val = pcall(function()
        return obj[propName]
    end)
    if not ok then
        logDebug(string.format("SafeGet failed for property '%s': %s", tostring(propName), tostring(val)))
        return defaultVal
    end
    if val == nil then
        return defaultVal
    end
    return val
end

function M.SafeSet(obj, propName, value)
    if not M.IsValidObject(obj) then
        return false
    end
    local ok, err = pcall(function()
        obj[propName] = value
    end)
    if not ok then
        logWarn(string.format("SafeSet failed for property '%s': %s", tostring(propName), tostring(err)))
        return false
    end
    return true
end

function M.Clamp(val, minVal, maxVal)
    if type(val) ~= "number" then
        return minVal
    end
    if val < minVal then
        return minVal
    end
    if val > maxVal then
        return maxVal
    end
    return val
end

function M.SafeRegisterHook(ufunctionPath, callback)
    if type(RegisterHook) ~= "function" then
        logWarn("RegisterHook is not available in this environment.")
        return false, nil
    end
    if type(ufunctionPath) ~= "string" or ufunctionPath == "" then
        logWarn("SafeRegisterHook called with invalid ufunctionPath.")
        return false, nil
    end
    if type(callback) ~= "function" then
        logWarn("SafeRegisterHook called with non-function callback.")
        return false, nil
    end
    local wrappedCallback = function(...)
        local callOk, callErr = xpcall(callback, debug and debug.traceback or tostring, ...)
        if not callOk then
            logWarn(string.format("Hook callback error for '%s': %s", ufunctionPath, tostring(callErr)))
        end
    end
    local ok, preId, postId = pcall(RegisterHook, ufunctionPath, wrappedCallback)
    if not ok then
        logWarn(string.format("Hook registration failed for '%s': %s", ufunctionPath, tostring(preId)))
        return false, nil
    end
    return true, { preId = preId, postId = postId }
end

local KEY_ALIASES = {
    INSERT        = { names = { "INS", "INSERT" }, vk = 0x2D },
    INS           = { names = { "INS", "INSERT" }, vk = 0x2D },
    DELETE        = { names = { "DEL", "DELETE" }, vk = 0x2E },
    DEL           = { names = { "DEL", "DELETE" }, vk = 0x2E },
    SPACEBAR      = { names = { "SPACE", "SPACEBAR" }, vk = 0x20 },
    SPACE         = { names = { "SPACE", "SPACEBAR" }, vk = 0x20 },
    ENTER         = { names = { "RETURN", "ENTER" }, vk = 0x0D },
    PAGE_UP       = { names = { "PAGE_UP", "PRIOR" }, vk = 0x21 },
    PAGE_DOWN     = { names = { "PAGE_DOWN", "NEXT" }, vk = 0x22 },
    UP            = { names = { "UP_ARROW", "UP" }, vk = 0x26 },
    UP_ARROW      = { names = { "UP_ARROW", "UP" }, vk = 0x26 },
    DOWN          = { names = { "DOWN_ARROW", "DOWN" }, vk = 0x28 },
    DOWN_ARROW    = { names = { "DOWN_ARROW", "DOWN" }, vk = 0x28 },
    LEFT          = { names = { "LEFT_ARROW", "LEFT" }, vk = 0x25 },
    LEFT_ARROW    = { names = { "LEFT_ARROW", "LEFT" }, vk = 0x25 },
    RIGHT         = { names = { "RIGHT_ARROW", "RIGHT" }, vk = 0x27 },
    RIGHT_ARROW   = { names = { "RIGHT_ARROW", "RIGHT" }, vk = 0x27 },
    OEM_4         = { names = { "OEM_FOUR", "OEM_4", "LEFT_BRACKET" }, vk = 0xDB },
    OEM_FOUR      = { names = { "OEM_FOUR", "OEM_4", "LEFT_BRACKET" }, vk = 0xDB },
    LEFT_BRACKET  = { names = { "OEM_FOUR", "OEM_4", "LEFT_BRACKET" }, vk = 0xDB },
    OEM_6         = { names = { "OEM_SIX", "OEM_6", "RIGHT_BRACKET" }, vk = 0xDD },
    OEM_SIX       = { names = { "OEM_SIX", "OEM_6", "RIGHT_BRACKET" }, vk = 0xDD },
    RIGHT_BRACKET = { names = { "OEM_SIX", "OEM_6", "RIGHT_BRACKET" }, vk = 0xDD },
    HYPHEN        = { names = { "OEM_MINUS", "HYPHEN" }, vk = 0xBD },
    OEM_MINUS     = { names = { "OEM_MINUS", "HYPHEN" }, vk = 0xBD },
    EQUALS        = { names = { "OEM_PLUS", "EQUALS" }, vk = 0xBB },
    OEM_PLUS      = { names = { "OEM_PLUS", "EQUALS" }, vk = 0xBB },
    BACKSLASH     = { names = { "OEM_FIVE", "BACKSLASH" }, vk = 0xDC },
    SEMICOLON     = { names = { "OEM_ONE", "SEMICOLON" }, vk = 0xBA },
    APOSTROPHE    = { names = { "OEM_SEVEN", "APOSTROPHE" }, vk = 0xDE },
    COMMA         = { names = { "OEM_COMMA", "COMMA" }, vk = 0xBC },
    PERIOD        = { names = { "OEM_PERIOD", "PERIOD" }, vk = 0xBE },
    SLASH         = { names = { "OEM_TWO", "SLASH" }, vk = 0xBF },
    PAUSE         = { names = { "PAUSE" }, vk = 0x13 },
    SCROLL_LOCK   = { names = { "SCROLL_LOCK", "SCROLL" }, vk = 0x91 },
    BACKSPACE     = { names = { "BACKSPACE", "BACK" }, vk = 0x08 },
}

function M.ResolveKeyCode(keyName)
    if type(keyName) ~= "string" or keyName == "" then
        return nil, ""
    end
    local normalized = keyName:upper():gsub("^%s+", ""):gsub("%s+$", ""):gsub("^KEY%.", ""):gsub("[%s%-]+", "_")
    if normalized == "" then
        return nil, ""
    end
    if type(Key) ~= "table" then
        return nil, normalized
    end
    local alias = KEY_ALIASES[normalized]
    if alias then
        for _, cand in ipairs(alias.names) do
            if Key[cand] ~= nil then
                return Key[cand], normalized
            end
        end
        return alias.vk, normalized
    end
    return Key[normalized], normalized
end

function M.SafeRegisterKeyBind(keyName, modifiers, callback)
    if type(RegisterKeyBind) ~= "function" then
        logWarn("RegisterKeyBind is not available in this environment.")
        return false
    end
    if type(keyName) ~= "string" or keyName == "" then
        logWarn("SafeRegisterKeyBind called with empty keyName.")
        return false
    end
    if type(Key) ~= "table" then
        logWarn("UE4SS Key enum table is not available.")
        return false
    end

    local keyCode, normalized = M.ResolveKeyCode(keyName)
    if keyCode == nil then
        logWarn(string.format("Invalid key name '%s' (not found in UE4SS Key enum).", tostring(keyName)))
        return false
    end

    local mods = modifiers or {}
    local safeCallback = function()
        if type(ExecuteInGameThread) == "function" then
            ExecuteInGameThread(function()
                local okCb, errCb = pcall(callback)
                if not okCb then
                    logWarn(string.format("Keybind callback error for '%s': %s", normalized, tostring(errCb)))
                end
            end)
        else
            local okCb, errCb = pcall(callback)
            if not okCb then
                logWarn(string.format("Keybind callback error for '%s': %s", normalized, tostring(errCb)))
            end
        end
    end

    local ok, err = pcall(RegisterKeyBind, keyCode, mods, safeCallback)
    if not ok then
        logWarn(string.format("RegisterKeyBind failed for '%s': %s", normalized, tostring(err)))
        return false
    end
    return true
end

function M.FindFirstValid(className)
    if type(FindFirstOf) ~= "function" then
        return nil
    end
    local ok, obj = pcall(FindFirstOf, className)
    if not ok then
        logDebug(string.format("FindFirstOf('%s') threw error: %s", tostring(className), tostring(obj)))
        return nil
    end
    if M.IsValidObject(obj) then
        return obj
    end
    return nil
end

function M.FindLocalPlayerController()
    if type(FindAllOf) == "function" then
        local ok, pcs = pcall(FindAllOf, "PlayerController")
        if ok and type(pcs) == "table" then
            for i = 1, #pcs do
                local pc = pcs[i]
                if M.IsValidObject(pc) then
                    local okLocal, isLocal = pcall(function()
                        if pc.IsLocalPlayerController ~= nil then
                            return pc:IsLocalPlayerController()
                        end
                        return false
                    end)
                    if okLocal and isLocal == true then
                        return pc
                    end
                end
            end
        end
    end
    return nil
end

function M.FindLocalPawn()
    local pc = M.FindLocalPlayerController()
    if not M.IsValidObject(pc) then
        return nil
    end
    local pawn = M.SafeGet(pc, "Pawn", nil)
    if M.IsValidObject(pawn) then
        return pawn
    end
    return nil
end

function M.HasHostAuthority(pc, pawn)
    if M.IsValidObject(pc) then
        local okAuth, isAuth = pcall(function()
            if pc.HasAuthority ~= nil then
                return pc:HasAuthority()
            end
            return nil
        end)
        if okAuth and type(isAuth) == "boolean" then
            return isAuth
        end
        local role = M.SafeGet(pc, "Role", nil)
        if type(role) == "number" then
            return role == 3
        end
    end
    if M.IsValidObject(pawn) then
        local okAuth, isAuth = pcall(function()
            if pawn.HasAuthority ~= nil then
                return pawn:HasAuthority()
            end
            return nil
        end)
        if okAuth and type(isAuth) == "boolean" then
            return isAuth
        end
        local role = M.SafeGet(pawn, "Role", nil)
        if type(role) == "number" then
            return role == 3
        end
    end
    return false
end

return M
