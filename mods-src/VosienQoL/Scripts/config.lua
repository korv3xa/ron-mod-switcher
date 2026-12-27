-- VosienQoL Configuration
-- Pure static Lua table (no functions, no require, no dynamic code).
-- Compatible with RoN Mod Switcher (VosienModsConfigService.cs).

return {
    Enabled = true,
    DebugLogging = false,
    SafeCoopOnly = false, -- If true, only modules with coopSafe = true will load

    Keybinds = {
        SdkProbeDump = "PAUSE",     -- Dump runtime UClass/UProperty info (only when SdkProbe.Enabled = true)
        ToggleHud = "OEM_MINUS",    -- Toggle in-game HUD visibility ('-' key, conflict-free with all Vosien mods)
        ReapplyQoL = "OEM_PLUS",    -- Manually re-apply all active QoL settings ('=' key, conflict-free)
        SmartCallout = "F4",        -- Toggle/hold smart compliance callout
        HqFastTravelCycle = "F3",   -- Cycle HQ fast travel stations
        InstantRetry = "DEL",       -- Double-tap to restart mission (Host-Only)
    },

    SdkProbe = {
        Enabled = false,
        WriteToFile = true,
    },

    -- [Client-Safe] HQ & Lobby movement comfort (never active in mission maps)
    LobbyAndHQ = {
        Enabled = true,
        EnableHqSpeedBoost = true,
        HqWalkSpeedMultiplier = 1.35, -- Safe range: 1.0 - 2.0
        HqMapKeywords = { "Lobby", "HQ", "PoliceStation", "Station" },
    },

    -- [Client-Safe] Visual clarity & PostProcess cleanup
    VisualsAndPostProcess = {
        Enabled = true,
        DisableVignette = true,
        DisableChromaticAberration = true,
        DisableFilmGrain = true,
        DisableMotionBlur = true,
        ReduceLensFlares = false,
        ClearMaskVignette = true,
        EnableFovOverride = false,
        TargetFov = 95.0, -- Safe range: 70.0 - 120.0
    },

    -- [Client-Safe] HUD visibility & clutter reduction
    HUDAndUI = {
        Enabled = true,
        StartWithHudHidden = false,
    },

    -- [Client-Safe] Flashlight & NVG visual clarity
    GearTactical = {
        Enabled = false,
        EnableFlashlightBoost = true,
        FlashlightIntensityMultiplier = 1.35,   -- Safe range: 0.5 - 3.0
        FlashlightAttenuationMultiplier = 1.25, -- Safe range: 0.5 - 2.5
        FlashlightOuterConeBonus = 5.0,         -- Safe range: 0.0 - 25.0
        EnableNvgClarity = false,
        NvgExposureOffset = 0.25,               -- Safe range: -1.0 - 1.5
    },

    -- [Host-Only] Interaction speed (arrest, evidence, lockpick/doors)
    -- Automatically skipped when SafeCoopOnly = true
    InteractionAndGear = {
        Enabled = false,
        GlobalInteractSpeedMultiplier = 1.25, -- Safe range: 0.5 - 2.5 (duration = base / mult, min 0.15s)
        AffectArrestAndCuffs = true,
        AffectEvidenceBagging = true,
        AffectLockpickAndDoors = true,
    },

    -- [Host-Only] Double-tap instant mission restart
    -- Automatically skipped when SafeCoopOnly = true
    InstantRetry = {
        Enabled = false,
        DoubleTapWindowSec = 1.5, -- Safe range: 0.5 - 4.0
        DisableInHq = true,
    },

    -- [Client-Safe] Smart compliance callout assistant
    SmartCallout = {
        Enabled = false,
        Mode = "Hold",             -- "Hold" (toggle rhythmic) or "AutoSight"
        CooldownSec = 2.5,         -- Safe range: 1.5 - 10.0
        MaxSightDistance = 1800.0, -- Safe range: 500.0 - 4000.0
    },

    -- [Client-Safe] Weapon fire mode memory across missions
    FireModeMemory = {
        Enabled = false,
        RestoreDelaySec = 1.0, -- Safe range: 0.2 - 5.0
        PersistToFile = true,
    },

    -- [Client-Safe] HQ fast travel between stations
    -- Press F10 (SDK Probe) at each station in HQ to copy exact X/Y/Z/Yaw coordinates
    HqFastTravel = {
        Enabled = false,
        CycleOrder = { "Loadout", "Briefing", "ShootingRange", "Training" },
        Stations = {
            Loadout       = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
            Briefing      = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
            ShootingRange = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
            Training      = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
        },
    },
}
