import { formatT, loadLocale, hasTranslation, SUPPORTED_LANGUAGES } from "./i18n.js";

const DISCORD_URL = "https://discord.gg/F9dSFqwCxV";

let snapshot = null;
let currentLang = "en";
let activeTab = "control";
let modFilter = "all";
let categoryFilter = "all";
let searchQuery = "";
let pendingDeleteMod = null;
let pendingEditMetaMod = null;
let lastRenderKey = "";
let isActionBusy = false;
let launchCooldownUntil = 0;
let lastFilteredModIds = [];
const vosienDrafts = new Map();
let activeKeyCaptureCleanup = null;

function cancelActiveKeyCapture() {
  if (typeof activeKeyCaptureCleanup === "function") {
    const cleanup = activeKeyCaptureCleanup;
    activeKeyCaptureCleanup = null;
    cleanup();
  }
}

function isUserEditingVosien() {
  if (activeKeyCaptureCleanup !== null) return true;
  const listEl = document.getElementById("vosienModsList");
  const active = document.activeElement;
  if (!listEl || !active || !listEl.contains(active)) return false;
  const tag = active.tagName;
  return tag === "INPUT" || tag === "SELECT" || tag === "TEXTAREA";
}

function isLaunchCoolingDown() {
  return Date.now() < launchCooldownUntil;
}

function triggerLaunchCooldown() {
  launchCooldownUntil = Date.now() + 6000;
  lastRenderKey = "";
  if (snapshot) applySnapshot(snapshot, true);
  setTimeout(() => {
    lastRenderKey = "";
    if (snapshot) applySnapshot(snapshot, true);
  }, 6100);
}

const pendingRequests = new Map();
let reqCounter = 0;

function t(key, vars = {}) {
  return formatT(currentLang, key, vars);
}

function sendBridge(action, payload = {}, additionalObjects = null) {
  if (!window.chrome?.webview) {
    return Promise.resolve(null);
  }
  return new Promise((resolve, reject) => {
    const id = `req_${++reqCounter}`;
    pendingRequests.set(id, { resolve, reject });
    const msg = JSON.stringify({ id, action, payload });

    try {
      if (additionalObjects && additionalObjects.length > 0 && window.chrome.webview.postMessageWithAdditionalObjects) {
        window.chrome.webview.postMessageWithAdditionalObjects(msg, additionalObjects);
      } else {
        window.chrome.webview.postMessage(msg);
      }
    } catch (err) {
      pendingRequests.delete(id);
      reject(err);
    }
  });
}

window.chrome?.webview?.addEventListener("message", (event) => {
  const data = typeof event.data === "string" ? JSON.parse(event.data) : event.data;
  if (!data) return;

  if (data.snapshot) {
    applySnapshot(data.snapshot);
  }

  if (data.id && pendingRequests.has(data.id)) {
    const { resolve } = pendingRequests.get(data.id);
    pendingRequests.delete(data.id);
    resolve(data);
  } else if (data.action === "nxmReceived" && data.result) {
    handleActionResponse(data);
  }
});

function showToast(message, kind = "ok") {
  if (!message) return;
  const stack = document.getElementById("toastStack");
  if (!stack) return;

  // Replace existing 'ok' toasts or identical messages so rapid clicks never pile up
  for (const existing of Array.from(stack.children)) {
    if (existing.textContent === message || (kind === "ok" && existing.classList.contains("is-ok"))) {
      existing.remove();
    }
  }

  // Cap visible stack at 2 toasts max
  while (stack.children.length >= 2) {
    stack.firstElementChild?.remove();
  }

  const el = document.createElement("div");
  el.className = `toast is-${kind}`;
  el.textContent = message;
  stack.appendChild(el);

  const durationMs = kind === "ok" ? 2200 : 3800;
  setTimeout(() => {
    el.remove();
  }, durationMs);
}

function handleActionResponse(res, silentIfCancelled = true) {
  if (!res?.result) return;
  const { success, code, message, warnings } = res.result;

  if (silentIfCancelled && code === "CANCELLED") return;

  const opKey = code ? `opCode_${code}` : "";
  const localizedMsg = (opKey && hasTranslation(currentLang, opKey)) ? t(opKey) : message;

  if (!success) {
    if (code === "GAME_RUNNING") {
      showToast(t("toastGameRunningErr"), "err");
    } else if (code === "LAUNCH_COOLDOWN") {
      showToast(t("toastLaunchCooldown"), "warn");
    } else {
      showToast(localizedMsg || t("opCode_GENERIC_ERROR"), "err");
    }
    return;
  }

  if (code !== "STATE_READY" && code !== "NOTICE_DISMISSED") {
    showToast(localizedMsg, "ok");
  }

  if (Array.isArray(warnings)) {
    for (const w of warnings) {
      showToast(w, "warn");
    }
  }
}

function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return "0 MB";
  const mb = bytes / (1024 * 1024);
  if (mb >= 1024) {
    return `${(mb / 1024).toFixed(2)} GB`;
  }
  return mb >= 10 ? `${mb.toFixed(1)} MB` : `${mb.toFixed(2)} MB`;
}

function applyStaticTranslations() {
  document.documentElement.lang = currentLang;
  for (const el of document.querySelectorAll("[data-i18n]")) {
    const key = el.getAttribute("data-i18n");
    if (key) {
      el.textContent = t(key);
    }
  }

  const searchInput = document.getElementById("modSearchInput");
  if (searchInput) searchInput.placeholder = t("searchPlaceholder");

  const nameInput = document.getElementById("inputProfileName");
  if (nameInput) nameInput.placeholder = t("fieldProfileNamePlaceholder");

  const descInput = document.getElementById("inputProfileDesc");
  if (descInput) descInput.placeholder = t("fieldProfileDescPlaceholder");

  const shareInput = document.getElementById("shareImportInput");
  if (shareInput) shareInput.placeholder = t("sharePastePlaceholder");

  const updateEl = document.getElementById("updateStatusText");
  if (updateEl && !updateEl.hidden) {
    updateEl.textContent = t("updateCurrentText");
  }

  const langSelect = document.getElementById("langSelect");
  if (langSelect) {
    langSelect.value = snapshot?.settings?.language || "auto";
  }

  const discordRpcToggle = document.getElementById("toggleDiscordRpc");
  if (discordRpcToggle) {
    discordRpcToggle.checked = snapshot?.settings?.enableDiscordRpc !== false;
  }
}

let lastLangForCascade = null;
let langCascadePhase = "";

async function applySnapshot(nextSnap, force = false) {
  snapshot = nextSnap;
  const resolvedLang = SUPPORTED_LANGUAGES.includes(nextSnap.resolvedLanguage) ? nextSnap.resolvedLanguage : "en";
  const langChanged = lastLangForCascade !== null && lastLangForCascade !== resolvedLang;
  lastLangForCascade = resolvedLang;
  currentLang = resolvedLang;
  await loadLocale(currentLang);

  if (langChanged) {
    const shell = document.querySelector(".workspace-shell");
    if (shell) {
      langCascadePhase = langCascadePhase === "a" ? "b" : "a";
      shell.classList.remove("lang-cascade-a", "lang-cascade-b");
      shell.classList.add(langCascadePhase === "a" ? "lang-cascade-a" : "lang-cascade-b");
    }
  }

  const signature = JSON.stringify({
    lang: currentLang,
    gameRunning: nextSnap.gameRunning,
    install: nextSnap.activeInstallation,
    detected: nextSnap.detectedInstallations,
    mods: nextSnap.modSummary,
    checksum: nextSnap.checksum,
    profiles: nextSnap.profiles,
    vosienMods: nextSnap.vosienMods,
    ue4ssLoaderState: nextSnap.ue4ssLoaderState,
    settings: nextSnap.settings,
    notice: nextSnap.legacyMigrationNotice,
    nxmStatus: nextSnap.nxmStatus,
    pendingNxmLinks: nextSnap.pendingNxmLinks,
    nexusAccount: nextSnap.nexusAccount,
    downloadProgress: nextSnap.downloadProgress
  });

  if (!force && signature === lastRenderKey) {
    return;
  }
  lastRenderKey = signature;

  applyStaticTranslations();
  renderTopStatus();
  renderBanners();
  renderMissionControl();
  renderModsTab();
  if (force || !isUserEditingVosien()) {
    renderVosienTab();
  } else {
    const vosienMods = snapshot?.vosienMods || [];
    const counterEl = document.getElementById("vosienTabCounter");
    if (counterEl) {
      counterEl.textContent = String(vosienMods.filter(m => m.isEnabled).length);
    }
  }
  renderSettingsTab();
}

function renderTopStatus() {
  const versionEl = document.getElementById("appVersionBadge");
  if (versionEl && snapshot?.appVersion) {
    versionEl.textContent = `v${snapshot.appVersion}`;
  }

  const pChip = document.getElementById("platformChip");
  const pDot = document.getElementById("platformDot");
  const pLabel = document.getElementById("platformChipLabel");

  if (snapshot?.activeInstallation) {
    pChip.classList.remove("is-warn");
    pDot.className = "status-dot is-autumn";
    pLabel.textContent = snapshot.activeInstallation.displayLabel;
    pChip.setAttribute("data-tooltip", snapshot.activeInstallation.installPath);
  } else {
    pChip.classList.add("is-warn");
    pDot.className = "status-dot is-red";
    pLabel.textContent = t("statusNoInstall");
    pChip.removeAttribute("data-tooltip");
  }

  const gChip = document.getElementById("gameRunChip");
  const gDot = document.getElementById("gameRunDot");
  const gLabel = document.getElementById("gameRunLabel");

  if (snapshot?.gameRunning) {
    gChip.classList.add("is-danger");
    gDot.className = "status-dot is-red";
    gLabel.textContent = t("statusGameRunning");
  } else {
    gChip.classList.remove("is-danger");
    gDot.className = "status-dot";
    gLabel.textContent = t("statusReady");
  }

  const totalMods = snapshot?.modSummary?.mods?.length ?? 0;
  document.getElementById("modsTabCounter").textContent = String(totalMods);
}

function renderBanners() {
  const migBanner = document.getElementById("migrationBanner");
  const migText = document.getElementById("migrationBannerText");
  if (snapshot?.legacyMigrationNotice) {
    migText.textContent = snapshot.legacyMigrationNotice;
    migBanner.hidden = false;
  } else {
    migBanner.hidden = true;
  }

  const noInstall = document.getElementById("noInstallBanner");
  noInstall.hidden = Boolean(snapshot?.activeInstallation);
}

function renderMissionControl() {
  const modeCard = document.getElementById("heroModeCard");
  const modeTitle = document.getElementById("heroModeTitle");
  const modeStats = document.getElementById("heroModeStats");
  const btnQuickToggle = document.getElementById("btnQuickToggleMode");
  const btnLaunch = document.getElementById("btnLaunchGameHero");

  const modSummary = snapshot?.modSummary;
  const hasInstall = Boolean(snapshot?.activeInstallation);
  const coolingDown = isLaunchCoolingDown();
  const locked = Boolean(snapshot?.gameRunning) || !hasInstall;

  btnQuickToggle.disabled = locked || coolingDown;
  btnLaunch.disabled = !hasInstall || Boolean(snapshot?.gameRunning) || coolingDown;
  const heroLaunchSpan = btnLaunch.querySelector("span[data-i18n]");
  if (heroLaunchSpan) {
    heroLaunchSpan.textContent = coolingDown ? t("launchingText") : t("btnLaunchGame");
  }

  const currentLaunchMode = snapshot?.settings?.launchMode || "platformUri";
  for (const apiBtn of document.querySelectorAll(".api-btn[data-launch-mode]")) {
    apiBtn.classList.toggle("is-active", apiBtn.dataset.launchMode === currentLaunchMode);
    apiBtn.disabled = coolingDown;
  }

  modeCard.classList.remove("is-modded", "is-vanilla", "is-mixed");

  if (!modSummary) {
    modeTitle.textContent = "—";
    modeStats.textContent = t("noInstallDesc");
    btnQuickToggle.textContent = t("btnQuickToggleToVanilla");
  } else {
    const mode = modSummary.workspaceMode;
    if (mode === "modded") {
      modeCard.classList.add("is-modded");
      modeTitle.textContent = t("modeModded");
      btnQuickToggle.textContent = t("btnQuickToggleToVanilla");
    } else if (mode === "vanilla") {
      modeCard.classList.add("is-vanilla");
      modeTitle.textContent = t("modeVanilla");
      btnQuickToggle.textContent = t("btnQuickToggleToModded");
    } else if (mode === "mixed") {
      modeCard.classList.add("is-mixed");
      modeTitle.textContent = t("modeMixed");
      btnQuickToggle.textContent = t("btnQuickToggleToVanilla");
    } else {
      modeTitle.textContent = t("modeClean");
      btnQuickToggle.textContent = t("btnQuickToggleToModded");
    }

    const parts = [
      t("activeModsCount", { count: modSummary.activePakCount }),
      t("stashedModsCount", { count: modSummary.stashedPakCount }),
      t("singleDisabledCount", { count: modSummary.singleDisabledCount })
    ];
    if (modSummary.totalActiveSizeBytes > 0) {
      parts.push(formatBytes(modSummary.totalActiveSizeBytes));
    }
    modeStats.textContent = parts.join(" · ");
  }

  const csTitle = document.getElementById("heroChecksumTitle");
  const btnCs = document.getElementById("btnToggleChecksum");
  const cs = snapshot?.checksum;

  if (!cs || !cs.configFound) {
    csTitle.textContent = t("checksumMissing");
    btnCs.disabled = true;
  } else {
    csTitle.textContent = cs.serverSideChecksum ? t("checksumOn") : t("checksumOff");
    btnCs.disabled = locked;
  }

  // Profiles Grid (Clean Architectural Cards without Pill Clutter)
  const grid = document.getElementById("profilesGrid");
  grid.replaceChildren();

  const profiles = snapshot?.profiles ?? [];
  const activeProfileId = snapshot?.settings?.activeProfileId;
  const totalKnownMods = modSummary?.mods?.length ?? 0;

  profiles.forEach((prof, idx) => {
    const card = document.createElement("article");
    const isActive = activeProfileId && activeProfileId.toLowerCase() === prof.id.toLowerCase();
    const isVanilla = prof.builtInType === "vanilla" || !prof.isModdedMode;

    card.className = "profile-card";
    if (isActive) card.classList.add("is-active");
    if (isVanilla) card.classList.add("is-vanilla");

    const topWrap = document.createElement("div");

    const headRow = document.createElement("div");
    headRow.className = "profile-card-head";

    const indexEl = document.createElement("span");
    indexEl.className = "profile-index";
    indexEl.textContent = String(idx + 1).padStart(2, "0");
    headRow.appendChild(indexEl);

    if (isActive) {
      const actEl = document.createElement("span");
      actEl.className = "profile-active-label";
      actEl.textContent = t("badgeActiveProfile");
      headRow.appendChild(actEl);
    }

    const title = document.createElement("h4");
    title.className = "profile-name";
    title.textContent = resolveProfileTitle(prof);

    const desc = document.createElement("p");
    desc.className = "profile-desc";
    desc.textContent = resolveProfileDesc(prof);

    topWrap.append(headRow, title, desc);

    const metaLine = document.createElement("div");
    metaLine.className = "profile-meta-line";

    let modsText;
    if (!prof.isModdedMode) {
      modsText = t("metaNoMods");
    } else if (prof.trackNewModsAsEnabled) {
      const enabledCount = Math.max(0, totalKnownMods - (prof.disabledModIds?.length ?? 0));
      modsText = t("metaAllMods", { count: enabledCount });
    } else {
      modsText = t("metaModsIncluded", { count: prof.enabledModIds?.length ?? 0 });
    }

    const csText = prof.disableChecksum ? t("metaChecksumOff") : t("metaChecksumOn");
    const modIoText = prof.enableModIo ? t("metaModIoOn") : t("metaModIoOff");
    metaLine.textContent = `${modsText}  ·  ${csText}  ·  ${modIoText}`;

    const actions = document.createElement("div");
    actions.className = "profile-actions";

    const btnApply = document.createElement("button");
    btnApply.type = "button";
    btnApply.className = "btn btn-outline btn-sm";
    btnApply.textContent = t("btnApplyProfile");
    btnApply.disabled = locked || coolingDown;
    btnApply.addEventListener("click", async () => {
      if (isActionBusy) return;
      isActionBusy = true;
      try {
        const res = await sendBridge("applyProfile", { profileId: prof.id, launchAfter: false });
        handleActionResponse(res);
      } finally {
        isActionBusy = false;
      }
    });

    const btnApplyLaunch = document.createElement("button");
    btnApplyLaunch.type = "button";
    btnApplyLaunch.className = isActive ? "btn btn-solid btn-sm" : "btn btn-autumn btn-sm";
    btnApplyLaunch.textContent = coolingDown ? t("launchingText") : `${t("btnApplyAndLaunch")} →`;
    btnApplyLaunch.disabled = locked || coolingDown;
    btnApplyLaunch.addEventListener("click", async () => {
      if (isActionBusy || isLaunchCoolingDown()) return;
      isActionBusy = true;
      try {
        const res = await sendBridge("applyProfile", { profileId: prof.id, launchAfter: true });
        if (res?.result?.success) triggerLaunchCooldown();
        handleActionResponse(res);
      } finally {
        isActionBusy = false;
      }
    });

    actions.append(btnApply, btnApplyLaunch);

    if (prof.isModdedMode) {
      const btnSaveSel = document.createElement("button");
      btnSaveSel.type = "button";
      btnSaveSel.className = "btn btn-ghost btn-sm";
      btnSaveSel.textContent = t("btnSaveSelectionToProfile");
      btnSaveSel.setAttribute("data-tooltip", t("btnSaveSelectionHint"));
      btnSaveSel.disabled = !hasInstall;
      btnSaveSel.addEventListener("click", async () => {
        const res = await sendBridge("saveProfileSelection", { profileId: prof.id });
        handleActionResponse(res);
      });
      actions.appendChild(btnSaveSel);
    }

    if (!prof.isBuiltIn) {
      const btnDel = document.createElement("button");
      btnDel.type = "button";
      btnDel.className = "btn btn-ghost btn-sm";
      btnDel.textContent = t("btnDeleteProfile");
      btnDel.addEventListener("click", async () => {
        const res = await sendBridge("deleteProfile", { profileId: prof.id });
        handleActionResponse(res);
      });
      actions.appendChild(btnDel);
    }

    card.append(topWrap, metaLine, actions);
    grid.appendChild(card);
  });
}

function resolveProfileTitle(prof) {
  if (prof.builtInType === "coop") return t("profileCoopName");
  if (prof.builtInType === "solo") return t("profileSoloName");
  if (prof.builtInType === "vanilla") return t("profileVanillaName");
  return prof.name;
}

function resolveProfileDesc(prof) {
  if (prof.builtInType === "coop") return t("profileCoopDesc");
  if (prof.builtInType === "solo") return t("profileSoloDesc");
  if (prof.builtInType === "vanilla") return t("profileVanillaDesc");
  return prof.description || "";
}

let animateNextModListRender = false;
let modListAnimTimer = null;

function renderModsTab() {
  const listEl = document.getElementById("modsList");
  listEl.replaceChildren();

  const hasInstall = Boolean(snapshot?.activeInstallation);
  const locked = Boolean(snapshot?.gameRunning) || !hasInstall;
  const isNexusAuthed = Boolean(snapshot?.nexusAccount?.isAuthenticated);

  renderDownloadProgress(snapshot?.downloadProgress);

  const btnCheckUpd = document.getElementById("btnCheckUpdatesMods");
  if (btnCheckUpd && !btnCheckUpd.dataset.checking) {
    btnCheckUpd.disabled = !hasInstall;
  }

  const nxmBox = document.getElementById("nxmQueueContainer");
  const nxmList = document.getElementById("nxmQueueList");
  const pendingNxm = snapshot?.pendingNxmLinks || [];
  if (nxmBox && nxmList) {
    nxmList.replaceChildren();
    if (pendingNxm.length === 0) {
      nxmBox.hidden = true;
    } else {
      nxmBox.hidden = false;
      for (const link of pendingNxm) {
        const row = document.createElement("div");
        row.className = "nxm-queue-item";

        const info = document.createElement("strong");
        info.textContent = t("nxmModLabel", { modId: link.modId, fileId: link.fileId });

        const btns = document.createElement("div");
        btns.className = "toolbar-group";

        const openBtn = document.createElement("button");
        openBtn.type = "button";
        openBtn.className = "btn btn-outline btn-sm";
        openBtn.textContent = t("btnOpenNexusPage");
        openBtn.addEventListener("click", () => {
          sendBridge("openExternalUrl", { url: `https://www.nexusmods.com/readyornot/mods/${link.modId}` });
        });

        const dlBtn = document.createElement("button");
        dlBtn.type = "button";
        dlBtn.className = "btn btn-autumn btn-sm";
        dlBtn.textContent = t("btnDownloadInstallNxm");
        dlBtn.disabled = locked || !isNexusAuthed;
        dlBtn.addEventListener("click", async () => {
          const res = await sendBridge("installNxmLink", { modId: link.modId, fileId: link.fileId });
          handleActionResponse(res);
        });

        const dismissBtn = document.createElement("button");
        dismissBtn.type = "button";
        dismissBtn.className = "btn btn-ghost btn-sm";
        dismissBtn.textContent = t("btnDismissNxm");
        dismissBtn.addEventListener("click", async () => {
          const res = await sendBridge("dismissPendingNxm", { modId: link.modId, fileId: link.fileId });
          handleActionResponse(res);
        });

        btns.append(dlBtn, openBtn, dismissBtn);
        row.append(info, btns);
        nxmList.appendChild(row);
      }
    }
  }

  const conflictBar = document.getElementById("conflictSummaryBar");
  const conflictDot = document.getElementById("conflictBarDot");
  const conflictTitle = document.getElementById("conflictBarTitle");
  const conflictSub = document.getElementById("conflictBarSub");
  const btnInspectConflicts = document.getElementById("btnInspectConflicts");
  const conflictSummary = snapshot?.modSummary?.conflicts;
  const hasActiveMods = (snapshot?.modSummary?.activePakCount ?? 0) > 0 || (snapshot?.modSummary?.modIoActiveCount ?? 0) > 0;

  if (conflictBar) {
    const highPairs = Number(
      conflictSummary?.highSeverityPairCount ??
      Math.max(0, (conflictSummary?.totalConflictPairs ?? 0) - (conflictSummary?.lowSeverityPairCount ?? 0))
    );
    const lowPairs = Number(conflictSummary?.lowSeverityPairCount ?? 0);
    const hasHighConflicts = highPairs > 0;
    const onlyLowConflicts = !hasHighConflicts && lowPairs > 0;

    if (!hasInstall || !hasActiveMods || !conflictSummary || onlyLowConflicts) {
      conflictBar.hidden = true;
    } else {
      conflictBar.hidden = false;
      conflictBar.classList.toggle("is-warn", hasHighConflicts);
      conflictBar.classList.toggle("is-clean", !hasHighConflicts);
      if (conflictDot) {
        conflictDot.className = `status-dot ${hasHighConflicts ? "is-autumn" : ""}`;
      }
      if (conflictTitle) {
        conflictTitle.textContent = hasHighConflicts
          ? t("conflictBarFound", { pairs: highPairs })
          : t("conflictBarClean");
      }
      if (conflictSub) {
        conflictSub.textContent = hasHighConflicts
          ? t("conflictBarFoundSub", { assets: conflictSummary.totalOverlappingAssets })
          : t("conflictBarCleanSub");
      }
      if (btnInspectConflicts) {
        btnInspectConflicts.hidden = !hasHighConflicts && conflictSummary.unreadableFilesCount === 0;
      }
    }
  }

  document.getElementById("btnAddMods").disabled = locked;
  document.getElementById("btnOpenModsFolder").disabled = !hasInstall;

  const mods = snapshot?.modSummary?.mods ?? [];
  const q = searchQuery.trim().toLowerCase();

  const matchesCategory = (m) => {
    if (categoryFilter === "all") return true;
    const cats = Array.isArray(m.categories) ? m.categories : [];
    return cats.some((c) => String(c).toLowerCase() === categoryFilter);
  };

  const visibleForBulk = mods.filter((m) => {
    if (modFilter === "enabled" && !m.isEnabled) return false;
    if (modFilter === "disabled" && m.isEnabled) return false;
    if (!matchesCategory(m)) return false;
    if (!q) return true;
    return (
      (m.displayName || "").toLowerCase().includes(q) ||
      (m.rawName || "").toLowerCase().includes(q)
    );
  });
  lastFilteredModIds = visibleForBulk.map((m) => m.id);

  const btnEnableAll = document.getElementById("btnEnableAllMods");
  if (btnEnableAll) {
    btnEnableAll.disabled = locked || !visibleForBulk.some((m) => !m.isEnabled);
  }
  const btnDisableAll = document.getElementById("btnDisableAllMods");
  if (btnDisableAll) {
    btnDisableAll.disabled = locked || !visibleForBulk.some((m) => m.isEnabled);
  }

  const filtered = mods.filter((m) => {
    if (modFilter === "enabled" && !m.isEnabled) return false;
    if (modFilter === "disabled" && m.isEnabled) return false;
    if (!matchesCategory(m)) return false;
    if (q) {
      const hay = `${m.displayName} ${m.rawName}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  if (filtered.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-box";
    const h = document.createElement("h4");
    h.textContent = t("emptyModsTitle");
    const p = document.createElement("p");
    p.textContent = t("emptyModsDesc");
    empty.append(h, p);
    listEl.appendChild(empty);
  } else {
    let rowIndex = 0;
    for (const mod of filtered) {
      const row = document.createElement("div");
      row.className = `mod-row ${mod.isEnabled ? "" : "is-off"}`;
      row.style.setProperty("--row-index", String(rowIndex++));

      const info = document.createElement("div");
      info.className = "mod-info";

      const titleLine = document.createElement("div");
      titleLine.className = "mod-title-line";

      const bar = document.createElement("span");
      bar.className = "mod-state-bar";
      if (mod.bucket === "vanillaStashed") bar.classList.add("is-stashed");
      else if (!mod.isEnabled) bar.classList.add("is-off");
      titleLine.appendChild(bar);

      const nameSpan = document.createElement("span");
      nameSpan.className = "mod-name";
      nameSpan.textContent = mod.displayName;
      titleLine.appendChild(nameSpan);

      const tagParts = [];
      if (mod.pakChunkOrder !== null && mod.pakChunkOrder !== undefined) {
        tagParts.push(`#${mod.pakChunkOrder}`);
      }
      if (mod.hasIoStoreFiles) tagParts.push(t("badgeIoStore"));
      if (mod.isDirectory) tagParts.push(t("badgeDirectory"));
      if (mod.bucket === "vanillaStashed") tagParts.push(t("badgeStashedVanilla"));

      if (tagParts.length > 0) {
        const tag = document.createElement("span");
        tag.className = `mod-tag ${mod.bucket === "vanillaStashed" ? "is-autumn" : ""}`;
        tag.textContent = tagParts.join(" · ");
        titleLine.appendChild(tag);
      }

      if (mod.hasHealthWarning && mod.healthWarningCode) {
        const warnKeyMap = {
          EMPTY_FILE: "warnEmptyFile",
          MISSING_UTOC: "warnMissingUtoc",
          MISSING_UCAS: "warnMissingUcas",
          EMPTY_FOLDER: "warnEmptyFolder"
        };
        const warnKey = warnKeyMap[mod.healthWarningCode];
        if (warnKey) {
          const warnPill = document.createElement("span");
          warnPill.className = "mod-warn-pill";
          warnPill.textContent = t(warnKey);
          titleLine.appendChild(warnPill);
        }
      }

      if (mod.conflictCount > 0) {
        const confBtn = document.createElement("button");
        confBtn.type = "button";
        confBtn.className = "mod-conflict-pill";
        confBtn.textContent = t("badgeConflictCount", { count: mod.conflictCount });
        confBtn.addEventListener("click", () => openConflictModal(mod.id));
        titleLine.appendChild(confBtn);
      }

      if (mod.metadata && (mod.metadata.nexusModId || mod.metadata.version)) {
        const metaParts = [];
        if (mod.metadata.version) metaParts.push(`v${mod.metadata.version}`);
        if (mod.metadata.nexusModId) metaParts.push(`Nexus #${mod.metadata.nexusModId}`);
        const metaPill = document.createElement("span");
        metaPill.className = "mod-meta-pill";
        metaPill.textContent = metaParts.join(" · ");
        titleLine.appendChild(metaPill);
      }

      if (mod.updateInfo?.status === "updateAvailable") {
        const updPill = document.createElement("span");
        updPill.className = "mod-update-pill";
        updPill.textContent = t("badgeUpdateAvail", {
          from: mod.metadata?.version || "?",
          to: mod.updateInfo.latestVersion || "?"
        });
        titleLine.appendChild(updPill);

        if (mod.metadata?.nexusModId) {
          const updBtn = document.createElement("button");
          updBtn.type = "button";
          updBtn.className = "btn btn-autumn btn-sm";
          updBtn.style.marginLeft = "6px";
          updBtn.textContent = t("btnUpdateMod");
          updBtn.addEventListener("click", async () => {
            if (snapshot?.nexusAccount?.isPremium) {
              const uRes = await sendBridge("updateSingleMod", {
                modId: mod.id,
                nexusModId: mod.metadata.nexusModId,
                fileId: mod.updateInfo.latestFileId || 0
              });
              handleActionResponse(uRes);
            } else {
              await sendBridge("openExternalUrl", {
                url: `https://www.nexusmods.com/readyornot/mods/${mod.metadata.nexusModId}?tab=files`
              });
              showToast(t("toastFreeUpdateGuide"), "ok");
            }
          });
          titleLine.appendChild(updBtn);
        }
      }

      if (mod.compatibilityStatus === "potentiallyOutdated") {
        const outPill = document.createElement("span");
        outPill.className = "mod-outdated-pill";
        outPill.textContent = t("badgeOutdatedRisk");
        const dateMatch = String(mod.outdatedReason || "").match(/(\d{4}-\d{2}-\d{2})/);
        let formattedDate = "";
        if (dateMatch) {
          const parsed = new Date(`${dateMatch[1]}T00:00:00`);
          formattedDate = Number.isNaN(parsed.getTime()) ? dateMatch[1] : parsed.toLocaleDateString();
        } else if (mod.lastModifiedUtc) {
          formattedDate = new Date(mod.lastModifiedUtc).toLocaleDateString();
        } else {
          formattedDate = "—";
        }
        outPill.dataset.tooltipTitle = t("outdatedTooltipTitle");
        outPill.dataset.tooltipBody = t("outdatedTooltipBody", { date: formattedDate });
        titleLine.appendChild(outPill);
      }

      if (mod.metadata?.isLoadOrderOverridden) {
        const prioPill = document.createElement("span");
        prioPill.className = "mod-priority-pill";
        prioPill.textContent = t("badgePrioritized");
        titleLine.appendChild(prioPill);
      }

      const catKeyMap = {
        weapons: "catWeapons",
        maps: "catMaps",
        audio: "catAudio",
        ai: "catAi",
        gear: "catGear",
        visuals: "catVisuals",
        gameplay: "catGameplay"
      };
      for (const cat of (mod.categories || [])) {
        const key = catKeyMap[String(cat).toLowerCase()];
        if (key) {
          const catPill = document.createElement("span");
          catPill.className = "mod-cat-pill";
          catPill.textContent = t(key);
          titleLine.appendChild(catPill);
        }
      }

      const raw = document.createElement("div");
      raw.className = "mod-raw";
      raw.textContent = mod.rawName + (mod.files?.length > 1 ? ` (+${mod.files.length - 1})` : "");
      raw.dataset.tooltipBody = mod.files?.join("\n") || mod.rawName;

      info.append(titleLine, raw);

      const controls = document.createElement("div");
      controls.className = "mod-controls";

      const sizeEl = document.createElement("span");
      sizeEl.className = "mod-size";
      sizeEl.textContent = formatBytes(mod.totalSizeBytes);

      const metaBtn = document.createElement("button");
      metaBtn.type = "button";
      metaBtn.className = "icon-btn";
      metaBtn.dataset.tooltipBody = t("btnEditMetaTooltip");
      metaBtn.setAttribute("aria-label", `${t("btnEditMetaTooltip")}: ${mod.displayName}`);
      metaBtn.innerHTML = `<svg viewBox="0 0 24 24" width="15" height="15" fill="currentColor" aria-hidden="true"><path d="M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z"/></svg>`;
      metaBtn.addEventListener("click", () => {
        pendingEditMetaMod = mod;
        document.getElementById("editMetadataModName").textContent = `${mod.displayName} (${mod.rawName})`;
        document.getElementById("inputMetaNexusId").value = mod.metadata?.nexusModId ? String(mod.metadata.nexusModId) : "";
        document.getElementById("inputMetaVersion").value = mod.metadata?.version || "";
        document.getElementById("editMetadataDialog").showModal();
      });
      controls.appendChild(metaBtn);

      if (mod.metadata?.isLoadOrderOverridden) {
        const resetBtn = document.createElement("button");
        resetBtn.type = "button";
        resetBtn.className = "btn btn-ghost btn-sm";
        resetBtn.textContent = t("btnResetPriority");
        resetBtn.disabled = locked;
        resetBtn.addEventListener("click", async () => {
          const res = await sendBridge("resetModPriority", { modId: mod.id });
          handleActionResponse(res);
        });
        controls.appendChild(resetBtn);
      }

      if (mod.updateInfo?.status === "updateAvailable" && mod.metadata?.nexusModId) {
        const updBtn = document.createElement("button");
        updBtn.type = "button";
        updBtn.className = "btn btn-autumn btn-sm";
        updBtn.textContent = t("btnUpdateMod");
        updBtn.disabled = locked;
        updBtn.addEventListener("click", async () => {
          const res = await sendBridge("updateModFromNexus", { modId: mod.id });
          handleActionResponse(res);
        });
        controls.appendChild(updBtn);
      }

      const sw = document.createElement("input");
      sw.type = "checkbox";
      sw.setAttribute("role", "switch");
      sw.className = "arch-switch";
      sw.checked = mod.isEnabled;
      sw.disabled = locked;
      sw.setAttribute("aria-label", mod.displayName);
      sw.addEventListener("change", async () => {
        const targetState = sw.checked;
        const res = await sendBridge("toggleMod", { modId: mod.id, enable: targetState });
        handleActionResponse(res);
        if (res?.result?.success && targetState &&
            (snapshot?.modSummary?.workspaceMode === "vanilla" || snapshot?.settings?.activeProfileId === "vanilla")) {
          showToast(t("toastVanillaNotice"), "warn");
        }
      });

      const delBtn = document.createElement("button");
      delBtn.type = "button";
      delBtn.className = "icon-btn";
      delBtn.disabled = locked;
      delBtn.dataset.tooltipBody = t("deleteModTooltip");
      delBtn.setAttribute("aria-label", `${t("deleteModTooltip")}: ${mod.displayName}`);
      delBtn.innerHTML = `<svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor" aria-hidden="true"><path d="M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z"/></svg>`;
      delBtn.addEventListener("click", () => {
        pendingDeleteMod = mod;
        document.getElementById("deleteModDialogBody").textContent = t("modalDeleteBody", { name: mod.displayName });
        document.getElementById("deleteModDialog").showModal();
      });

      controls.append(sizeEl, sw, delBtn);
      row.append(info, controls);
      listEl.appendChild(row);
    }
    if (animateNextModListRender) {
      animateNextModListRender = false;
      listEl.classList.remove("is-refresh-animating");
      void listEl.offsetWidth;
      listEl.classList.add("is-refresh-animating");
      if (modListAnimTimer) clearTimeout(modListAnimTimer);
      modListAnimTimer = setTimeout(() => {
        listEl.classList.remove("is-refresh-animating");
        modListAnimTimer = null;
      }, 650);
    }
  }

  const modIoBox = document.getElementById("modIoContainer");
  const modIoList = document.getElementById("modIoList");
  const modIoEntries = snapshot?.modSummary?.modIoEntries ?? [];
  modIoList.replaceChildren();

  if (modIoEntries.length > 0) {
    modIoBox.hidden = false;
    for (const entry of modIoEntries) {
      const pill = document.createElement("div");
      pill.className = "modio-item";

      const dot = document.createElement("span");
      dot.className = `status-dot ${entry.isCurrentlyActiveOnDisk ? "" : "is-autumn"}`;

      const lbl = document.createElement("span");
      lbl.textContent = `${entry.displayName} · ${formatBytes(entry.totalSizeBytes)} · ${entry.isCurrentlyActiveOnDisk ? t("badgeActiveDisk") : t("badgeStashedVanilla")}`;

      pill.append(dot, lbl);
      modIoList.appendChild(pill);
    }
  } else {
    modIoBox.hidden = true;
  }
}

function renderSettingsTab() {
  const listEl = document.getElementById("installationsList");
  listEl.replaceChildren();

  const installs = [...(snapshot?.detectedInstallations ?? [])];
  const active = snapshot?.activeInstallation;

  if (active && !installs.some((i) => i.installPath.toLowerCase() === active.installPath.toLowerCase())) {
    installs.push(active);
  }

  for (const inst of installs) {
    const isCurrent = active && inst.installPath.toLowerCase() === active.installPath.toLowerCase();
    const item = document.createElement("div");
    item.className = `install-item ${isCurrent ? "is-active" : ""}`;

    const left = document.createElement("div");
    const head = document.createElement("strong");
    head.textContent = `${inst.displayLabel} · ${inst.isAutoDetected ? t("platformDetectedAuto") : t("platformCustomPath")}`;

    const pathEl = document.createElement("div");
    pathEl.className = "install-path";
    pathEl.textContent = inst.installPath;
    left.append(head, pathEl);

    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = isCurrent ? "btn btn-sm btn-active-badge" : "btn btn-outline btn-sm";
    btn.textContent = isCurrent ? t("btnActivePlatform") : t("btnUsePlatform");
    btn.disabled = isCurrent;
    btn.addEventListener("click", async () => {
      const res = await sendBridge("selectPlatform", { platform: inst.platform });
      handleActionResponse(res);
    });

    item.append(left, btn);
    listEl.appendChild(item);
  }

  const iniVal = document.getElementById("iniPathValue");
  if (active) {
    iniVal.textContent = active.configExists
      ? active.configIniPath
      : `${active.configIniPath} (${t("iniNotCreatedYet")})`;
  } else {
    iniVal.textContent = "—";
  }

  const btnRestoreIni = document.getElementById("btnRestoreIni");
  if (btnRestoreIni) {
    const hasBackup = Boolean(snapshot?.checksum?.hasBackup);
    const locked = Boolean(snapshot?.gameRunning) || !active;
    btnRestoreIni.hidden = !hasBackup;
    btnRestoreIni.disabled = locked || !hasBackup;
    if (snapshot?.checksum?.backupPath) {
      btnRestoreIni.setAttribute("data-tooltip", snapshot.checksum.backupPath);
    } else {
      btnRestoreIni.removeAttribute("data-tooltip");
    }
  }

  const settings = snapshot?.settings;
  if (settings) {
    document.getElementById("selectLaunchMode").value = settings.launchMode || "platformUri";
    document.getElementById("chkIncludeModIo").checked = settings.includeModIoInSwitch !== false;
    document.getElementById("chkMinimizeOnLaunch").checked = Boolean(settings.minimizeOnLaunch);
    const autoNxmToggle = document.getElementById("toggleAutoInstallNxm");
    if (autoNxmToggle) autoNxmToggle.checked = settings.autoInstallNxm !== false;
  }

  const introToggle = document.getElementById("toggleIntroSkip");
  const introMeta = document.getElementById("introSkipMeta");
  const intro = snapshot?.introSkip;
  if (introToggle) {
    const introLocked = Boolean(snapshot?.gameRunning) || !active || !intro?.isSupported;
    introToggle.checked = Boolean(intro?.isEnabled);
    introToggle.disabled = introLocked;
  }
  if (introMeta) {
    if (!active || !intro?.isSupported) {
      introMeta.textContent = t("introSkipUnavailable");
    } else if (intro.isEnabled) {
      introMeta.textContent = t("introSkipActiveMeta", {
        skipped: intro.skippedIntroCount,
        total: intro.targetedFiles?.length ?? intro.skippedIntroCount
      });
    } else {
      introMeta.textContent = t("introSkipInactiveMeta", {
        active: intro.activeIntroCount
      });
    }
  }

  const nxmGuideStrip = document.getElementById("nxmGuideStrip");
  if (nxmGuideStrip) {
    const setupDone = Boolean(snapshot?.nxmStatus?.isRegisteredToCurrentApp) && Boolean(snapshot?.nexusAccount?.isAuthenticated);
    nxmGuideStrip.hidden = setupDone;
    nxmGuideStrip.style.display = setupDone ? "none" : "grid";
  }

  const s1 = document.getElementById("nxmStep1Check");
  const s2 = document.getElementById("nxmStep2Check");
  const s3 = document.getElementById("nxmStep3Check");
  if (s1) s1.textContent = snapshot?.nxmStatus?.isRegisteredToCurrentApp ? "✓" : "1";
  if (s2) s2.textContent = snapshot?.nexusAccount?.isAuthenticated ? "✓" : "2";
  if (s3) s3.textContent = settings?.autoInstallNxm !== false ? "✓" : "3";

  const nxmStatus = snapshot?.nxmStatus;
  const nxmDot = document.getElementById("nxmStatusDot");
  const nxmText = document.getElementById("nxmStatusText");
  const nxmCmd = document.getElementById("nxmCommandValue");
  const btnRegNxm = document.getElementById("btnRegisterNxm");
  const btnUnregNxm = document.getElementById("btnUnregisterNxm");
  if (btnRegNxm) {
    btnRegNxm.hidden = Boolean(nxmStatus?.isRegisteredToCurrentApp);
  }
  if (nxmDot && nxmText && nxmCmd) {
    if (!nxmStatus || !nxmStatus.isRegistered) {
      nxmDot.className = "status-dot is-red";
      nxmText.textContent = t("nxmStatusNone");
      nxmCmd.textContent = "—";
      if (btnUnregNxm) btnUnregNxm.disabled = true;
    } else if (nxmStatus.isRegisteredToCurrentApp) {
      nxmDot.className = "status-dot";
      nxmText.textContent = t("nxmStatusOurs");
      nxmCmd.textContent = nxmStatus.registeredCommand || "—";
      if (btnUnregNxm) btnUnregNxm.disabled = false;
    } else {
      nxmDot.className = "status-dot is-autumn";
      nxmText.textContent = t("nxmStatusOther");
      nxmCmd.textContent = nxmStatus.registeredCommand || "—";
      if (btnUnregNxm) btnUnregNxm.disabled = false;
    }
  }

  const acc = snapshot?.nexusAccount;
  const accLine = document.getElementById("nexusAccountStatusLine");
  const btnOAuthLogin = document.getElementById("btnNexusOAuthLogin");
  const btnDisconnect = document.getElementById("btnNexusDisconnect");
  if (accLine) {
    if (!acc || !acc.isAuthenticated) {
      accLine.textContent = t("nexusAccountNotConnected");
      if (btnDisconnect) btnDisconnect.disabled = true;
      if (btnOAuthLogin && !btnOAuthLogin.dataset.signingIn) btnOAuthLogin.disabled = false;
    } else if (!acc.isValidated) {
      accLine.textContent = t("nexusAccountSavedUnverified");
      if (btnDisconnect) btnDisconnect.disabled = false;
      if (btnOAuthLogin && !btnOAuthLogin.dataset.signingIn) btnOAuthLogin.disabled = false;
    } else {
      accLine.textContent = t("nexusAccountConnected", {
        user: acc.userName || "Nexus User",
        tier: acc.isPremium ? "Premium" : "Free",
        daily: acc.dailyRemaining ?? "—",
        hourly: acc.hourlyRemaining ?? "—"
      });
      if (btnDisconnect) btnDisconnect.disabled = false;
      if (btnOAuthLogin && !btnOAuthLogin.dataset.signingIn) btnOAuthLogin.disabled = false;
    }
  }
}

function selectTab(tabName) {
  cancelActiveKeyCapture();
  activeTab = tabName;
  const tabs = Array.from(document.querySelectorAll('[role="tab"]'));
  const panels = Array.from(document.querySelectorAll('[role="tabpanel"]'));

  for (const tab of tabs) {
    const selected = tab.dataset.tab === tabName;
    tab.setAttribute("aria-selected", selected ? "true" : "false");
  }
  for (const panel of panels) {
    const match = panel.id === `panel-${tabName}`;
    panel.hidden = !match;
  }
}

function wireEvents() {
  const tabs = Array.from(document.querySelectorAll('[role="tab"]'));
  for (const tab of tabs) {
    tab.addEventListener("click", () => selectTab(tab.dataset.tab));
    tab.addEventListener("keydown", (e) => {
      const idx = tabs.indexOf(tab);
      let nextIdx = -1;
      if (e.key === "ArrowDown" || e.key === "ArrowRight") nextIdx = (idx + 1) % tabs.length;
      else if (e.key === "ArrowUp" || e.key === "ArrowLeft") nextIdx = (idx - 1 + tabs.length) % tabs.length;
      else if (e.key === "Home") nextIdx = 0;
      else if (e.key === "End") nextIdx = tabs.length - 1;

      if (nextIdx >= 0) {
        e.preventDefault();
        tabs[nextIdx].focus();
        selectTab(tabs[nextIdx].dataset.tab);
      }
    });
  }

  document.getElementById("langSelect")?.addEventListener("change", async (e) => {
    const selected = e.target.value || "auto";
    if (!window.chrome?.webview && snapshot) {
      snapshot.settings = { ...(snapshot.settings || {}), language: selected };
      snapshot.resolvedLanguage = selected === "auto" ? "en" : selected;
      await applySnapshot(snapshot, true);
      return;
    }
    await sendBridge("setLanguage", { language: selected });
  });

  document.getElementById("toggleAutoInstallNxm")?.addEventListener("change", async (e) => {
    const res = await sendBridge("setAutoInstallNxm", { enabled: Boolean(e.target.checked) });
    handleActionResponse(res);
  });

  document.getElementById("toggleDiscordRpc")?.addEventListener("change", async (e) => {
    const res = await sendBridge("setDiscordRpc", { enabled: Boolean(e.target.checked) });
    handleActionResponse(res);
  });

  document.getElementById("btnDismissMigration").addEventListener("click", async () => {
    await sendBridge("dismissNotice");
  });
  document.getElementById("btnPickFolderBanner").addEventListener("click", async () => {
    const res = await sendBridge("browseGameFolder");
    handleActionResponse(res);
  });

  document.getElementById("btnQuickToggleMode").addEventListener("click", async () => {
    const isCurrentlyVanilla = snapshot?.modSummary?.workspaceMode === "vanilla" ||
                               snapshot?.modSummary?.workspaceMode === "clean";
    const res = await sendBridge("toggleWorkspace", { enableModded: isCurrentlyVanilla });
    handleActionResponse(res);
  });

  document.getElementById("btnLaunchGameHero").addEventListener("click", async () => {
    if (isActionBusy || isLaunchCoolingDown()) return;
    isActionBusy = true;
    try {
      const res = await sendBridge("launchGame");
      if (res?.result?.success) triggerLaunchCooldown();
      handleActionResponse(res);
    } finally {
      isActionBusy = false;
    }
  });

  document.getElementById("btnToggleChecksum").addEventListener("click", async () => {
    const currentServerChecksum = snapshot?.checksum?.serverSideChecksum ?? true;
    const res = await sendBridge("setChecksumDisabled", { disable: currentServerChecksum });
    handleActionResponse(res);
  });

  const newProfileDialog = document.getElementById("newProfileDialog");
  const newProfileForm = document.getElementById("newProfileForm");
  document.getElementById("btnOpenNewProfile").addEventListener("click", () => {
    newProfileForm.reset();
    document.getElementById("inputProfileChecksum").checked = true;
    document.getElementById("inputProfileModIo").checked = true;
    newProfileDialog.showModal();
  });
  document.getElementById("btnCancelNewProfile").addEventListener("click", () => {
    newProfileDialog.close("cancel");
  });

  newProfileDialog.addEventListener("close", async () => {
    const choice = newProfileDialog.returnValue;
    newProfileDialog.returnValue = "";
    if (choice !== "confirm") return;

    const name = document.getElementById("inputProfileName").value.trim();
    const description = document.getElementById("inputProfileDesc").value.trim();
    const disableChecksum = document.getElementById("inputProfileChecksum").checked;
    const enableModIo = document.getElementById("inputProfileModIo").checked;

    const res = await sendBridge("createProfile", { name, description, disableChecksum, enableModIo });
    handleActionResponse(res);
  });

  const deleteModDialog = document.getElementById("deleteModDialog");
  deleteModDialog.addEventListener("close", async () => {
    const choice = deleteModDialog.returnValue;
    deleteModDialog.returnValue = "";
    const target = pendingDeleteMod;
    pendingDeleteMod = null;

    if (choice !== "delete" || !target) return;
    const res = await sendBridge("deleteMod", { modId: target.id });
    handleActionResponse(res);
  });

  const editMetaDialog = document.getElementById("editMetadataDialog");
  document.getElementById("btnCancelEditMeta")?.addEventListener("click", () => {
    editMetaDialog?.close("cancel");
  });
  editMetaDialog?.addEventListener("close", async () => {
    const choice = editMetaDialog.returnValue;
    editMetaDialog.returnValue = "";
    const target = pendingEditMetaMod;
    pendingEditMetaMod = null;
    if (choice !== "confirm" || !target) return;

    const rawIdOrUrl = (document.getElementById("inputMetaNexusId")?.value || "").trim();
    const version = (document.getElementById("inputMetaVersion")?.value || "").trim();
    let nexusModId = null;
    const urlMatch = rawIdOrUrl.match(/\/mods\/(\d+)/i);
    if (urlMatch) {
      nexusModId = parseInt(urlMatch[1], 10);
    } else if (/^\d+$/.test(rawIdOrUrl)) {
      nexusModId = parseInt(rawIdOrUrl, 10);
    }

    const res = await sendBridge("updateModMetadata", {
      modId: target.id,
      nexusModId: nexusModId && nexusModId > 0 ? nexusModId : null,
      version: version || null
    });
    handleActionResponse(res);
  });

  document.getElementById("modSearchInput").addEventListener("input", (e) => {
    searchQuery = e.target.value || "";
    renderModsTab();
  });

  for (const btn of document.querySelectorAll(".seg-btn")) {
    btn.addEventListener("click", () => {
      modFilter = btn.dataset.filter || "all";
      for (const b of document.querySelectorAll(".seg-btn")) {
        b.classList.toggle("is-active", b === btn);
      }
      renderModsTab();
    });
  }

  for (const chip of document.querySelectorAll(".cat-chip")) {
    chip.addEventListener("click", () => {
      categoryFilter = chip.dataset.cat || "all";
      for (const c of document.querySelectorAll(".cat-chip")) {
        c.classList.toggle("is-active", c === chip);
      }
      renderModsTab();
    });
  }

  document.getElementById("btnAddMods").addEventListener("click", async () => {
    const res = await sendBridge("browseAndInstallMods");
    handleActionResponse(res);
  });

  document.getElementById("btnOpenModsFolder").addEventListener("click", async () => {
    const res = await sendBridge("openModsFolder");
    handleActionResponse(res);
  });

  document.getElementById("btnRefreshMods").addEventListener("click", async () => {
    lastRenderKey = "";
    animateNextModListRender = true;
    await sendBridge("getState");
  });

  for (const apiBtn of document.querySelectorAll(".api-btn[data-launch-mode]")) {
    apiBtn.addEventListener("click", async () => {
      const launchMode = apiBtn.dataset.launchMode;
      if (!launchMode) return;
      const res = await sendBridge("setLaunchModeQuick", { launchMode });
      handleActionResponse(res);
    });
  }

  document.getElementById("btnEnableAllMods")?.addEventListener("click", async () => {
    if (lastFilteredModIds.length === 0) return;
    const res = await sendBridge("setBulkMods", { modIds: lastFilteredModIds, enable: true });
    handleActionResponse(res);
  });

  document.getElementById("btnDisableAllMods")?.addEventListener("click", async () => {
    if (lastFilteredModIds.length === 0) return;
    const res = await sendBridge("setBulkMods", { modIds: lastFilteredModIds, enable: false });
    handleActionResponse(res);
  });

  const shareDialog = document.getElementById("shareCompareDialog");
  const shareSelect = document.getElementById("shareExportSelect");
  const sharePreview = document.getElementById("shareExportPreview");
  const shareImportInput = document.getElementById("shareImportInput");
  const compareResultBox = document.getElementById("compareResultBox");
  const btnSyncCoop = document.getElementById("btnSyncCoopFromShare");
  const btnDownloadMissing = document.getElementById("btnDownloadMissingCoop");
  const shareFreeNote = document.getElementById("shareFreeNote");
  const mismatchBox = document.getElementById("shareVersionMismatchBox");
  let lastCompareResult = null;

  const setExportPreviewText = (text) => {
    if (!sharePreview) return;
    if (sharePreview.tagName === "TEXTAREA" || sharePreview.tagName === "INPUT") {
      sharePreview.value = text;
    } else {
      sharePreview.textContent = text;
    }
  };

  const renderCompareList = (headEl, listEl, i18nKey, items) => {
    const arr = Array.isArray(items) ? items : [];
    if (headEl) headEl.textContent = t(i18nKey, { count: arr.length });
    if (!listEl) return;
    listEl.replaceChildren();
    if (arr.length === 0) {
      const li = document.createElement("li");
      li.className = "is-empty";
      li.textContent = t("compareNone");
      listEl.appendChild(li);
      return;
    }
    for (const item of arr) {
      const li = document.createElement("li");
      li.textContent = item;
      listEl.appendChild(li);
    }
  };

  const fetchShareExport = async (copy = false) => {
    const profileId = shareSelect?.value;
    if (!profileId) {
      setExportPreviewText("");
      return null;
    }
    const res = await sendBridge("exportProfile", { profileId, copy });
    if (!res?.result) return null;
    if (!res.result.success) {
      handleActionResponse(res);
      return null;
    }
    const shareText =
      typeof res.result.data === "string"
        ? res.result.data
        : (res.result.data?.shareText ?? res.result.data?.exportText ?? "");
    setExportPreviewText(shareText);
    return { shareText, code: res.result.code };
  };

  document.getElementById("btnOpenShareCompare")?.addEventListener("click", async () => {
    if (!shareDialog) return;
    if (shareSelect) {
      shareSelect.replaceChildren();
      const profiles = snapshot?.profiles ?? [];
      for (const prof of profiles) {
        const opt = document.createElement("option");
        opt.value = prof.id;
        opt.textContent = resolveProfileTitle(prof);
        shareSelect.appendChild(opt);
      }
      const activeId = snapshot?.settings?.activeProfileId;
      const activeProf = profiles.find((p) => p.id.toLowerCase() === (activeId || "").toLowerCase());
      const defaultId =
        (activeProf && activeProf.isModdedMode ? activeProf.id : null) ||
        profiles.find((p) => p.id.toLowerCase() === "coop")?.id ||
        profiles[0]?.id ||
        "";
      shareSelect.value = defaultId;
    }
    if (compareResultBox) compareResultBox.hidden = true;
    if (mismatchBox) {
      mismatchBox.hidden = true;
      mismatchBox.replaceChildren();
    }
    if (shareFreeNote) shareFreeNote.hidden = true;
    if (btnDownloadMissing) {
      btnDownloadMissing.hidden = true;
      btnDownloadMissing.disabled = true;
    }
    if (btnSyncCoop) {
      btnSyncCoop.hidden = true;
      btnSyncCoop.disabled = true;
    }
    lastCompareResult = null;
    setExportPreviewText("");
    shareDialog.showModal();
    await fetchShareExport(false);
  });

  document.getElementById("btnCloseShareDialog")?.addEventListener("click", () => {
    shareDialog?.close("close");
  });

  shareDialog?.addEventListener("close", () => {
    shareDialog.returnValue = "";
  });

  shareSelect?.addEventListener("change", () => {
    fetchShareExport(false);
  });

  document.getElementById("btnCopyShareCode")?.addEventListener("click", async () => {
    const exported = await fetchShareExport(true);
    if (!exported?.shareText) return;
    if (exported.code !== "COPIED") {
      await sendBridge("copyToClipboard", { text: exported.shareText });
    }
    showToast(t("toastCopied"), "ok");
  });

  document.getElementById("btnCompareShared")?.addEventListener("click", async () => {
    const rawText = (shareImportInput?.value || "").trim();
    const res = await sendBridge("compareSharedProfile", { rawText });
    if (!res?.result) return;
    if (!res.result.success) {
      handleActionResponse(res);
      return;
    }

    const cmp = res.result.data;
    if (!cmp) return;
    lastCompareResult = cmp;

    renderCompareList(
      document.getElementById("compareMatchHead"),
      document.getElementById("compareMatchList"),
      "compareMatchLabel",
      cmp.matchingMods
    );

    const missingHead = document.getElementById("compareMissingHead");
    const missingList = document.getElementById("compareMissingList");
    const missingDetails = Array.isArray(cmp.missingModDetails) && cmp.missingModDetails.length > 0
      ? cmp.missingModDetails
      : (Array.isArray(cmp.missingLocalMods) ? cmp.missingLocalMods.map((n) => ({ displayName: n, rawName: n })) : []);

    if (missingHead) missingHead.textContent = t("compareMissingLabel", { count: missingDetails.length });
    if (missingList) {
      missingList.replaceChildren();
      if (missingDetails.length === 0) {
        const li = document.createElement("li");
        li.className = "is-empty";
        li.textContent = t("compareNone");
        missingList.appendChild(li);
      } else {
        for (const m of missingDetails) {
          const li = document.createElement("li");
          li.className = "compare-missing-row";
          const lbl = document.createElement("span");
          lbl.textContent = (m.displayName || m.rawName || "") + (m.version ? ` (v${m.version})` : "");
          const linkBtn = document.createElement("button");
          linkBtn.type = "button";
          linkBtn.className = "compare-link-btn";
          if (m.nexusPageUrl) {
            linkBtn.textContent = t("btnOpenOnNexus");
            linkBtn.addEventListener("click", () => sendBridge("openExternalUrl", { url: m.nexusPageUrl }));
          } else {
            linkBtn.textContent = t("btnSearchOnNexus");
            const q = encodeURIComponent(m.displayName || m.rawName || "");
            linkBtn.addEventListener("click", () => sendBridge("openExternalUrl", { url: `https://www.nexusmods.com/readyornot/search/?gsearch=${q}` }));
          }
          li.append(lbl, linkBtn);
          missingList.appendChild(li);
        }
      }
    }

    renderCompareList(
      document.getElementById("compareExtraHead"),
      document.getElementById("compareExtraList"),
      "compareExtraLabel",
      cmp.extraLocalEnabledMods
    );

    if (mismatchBox) {
      mismatchBox.replaceChildren();
      const mismatches = Array.isArray(cmp.versionMismatches) ? cmp.versionMismatches : [];
      if (mismatches.length === 0) {
        mismatchBox.hidden = true;
      } else {
        mismatchBox.hidden = false;
        for (const vm of mismatches) {
          const span = document.createElement("span");
          span.textContent = t("badgeVersionMismatch", {
            name: vm.displayName,
            local: vm.localVersion || "?",
            shared: vm.sharedVersion || "?"
          });
          mismatchBox.appendChild(span);
        }
      }
    }

    if (compareResultBox) compareResultBox.hidden = false;
    if (btnSyncCoop) {
      const matchedCount = Array.isArray(cmp.matchedLocalModIds) ? cmp.matchedLocalModIds.length : 0;
      btnSyncCoop.hidden = false;
      btnSyncCoop.disabled = Boolean(snapshot?.gameRunning) || matchedCount === 0;
    }

    const downloadable = missingDetails.filter((m) => m.nexusModId > 0);
    const isPremium = Boolean(snapshot?.nexusAccount?.isPremium);
    if (btnDownloadMissing && shareFreeNote) {
      if (downloadable.length === 0) {
        btnDownloadMissing.hidden = true;
        shareFreeNote.hidden = true;
      } else if (isPremium) {
        btnDownloadMissing.hidden = false;
        btnDownloadMissing.disabled = Boolean(snapshot?.gameRunning);
        btnDownloadMissing.textContent = t("btnDownloadMissingCoop", { count: downloadable.length });
        shareFreeNote.hidden = true;
      } else {
        btnDownloadMissing.hidden = true;
        shareFreeNote.hidden = false;
      }
    }
  });

  btnDownloadMissing?.addEventListener("click", async () => {
    const missingMods = lastCompareResult?.missingModDetails || [];
    const rawText = (shareImportInput?.value || "").trim();
    const res = await sendBridge("downloadMissingSharedMods", { missingMods, rawText });
    handleActionResponse(res);
    if (res?.result?.success) {
      shareDialog?.close("downloading");
      selectTab("mods");
    }
  });

  document.getElementById("btnSyncCoopFromShare")?.addEventListener("click", async () => {
    const rawText = (shareImportInput?.value || "").trim();
    if (!rawText) return;
    const res = await sendBridge("applySharedToCoop", { rawText });
    handleActionResponse(res);
    if (res?.result?.success) {
      shareDialog?.close("synced");
    }
  });

  document.getElementById("btnBrowseFolderSettings").addEventListener("click", async () => {
    const res = await sendBridge("browseGameFolder");
    handleActionResponse(res);
  });

  document.getElementById("btnOpenIniFolder").addEventListener("click", async () => {
    const res = await sendBridge("openIniFolder");
    handleActionResponse(res);
  });

  document.getElementById("btnInspectConflicts")?.addEventListener("click", () => {
    openConflictModal(null);
  });

  const conflictDialog = document.getElementById("conflictDialog");
  document.getElementById("btnCloseConflictDialog")?.addEventListener("click", () => {
    conflictDialog?.close("close");
  });
  conflictDialog?.addEventListener("close", () => {
    conflictDialog.returnValue = "";
  });

  document.getElementById("btnRestoreIni")?.addEventListener("click", async () => {
    const res = await sendBridge("restoreIniBackup");
    handleActionResponse(res);
  });

  let latestAppUpdateInfo = null;

  function applyAppUpdateState(info) {
    latestAppUpdateInfo = info;
    const badge = document.getElementById("btnAppUpdateBadge");
    const badgeText = document.getElementById("appUpdateBadgeText");
    const statusEl = document.getElementById("updateStatusText");
    const settingsDownloadBtn = document.getElementById("btnSettingsAppUpdateDownload");

    const isAvailable = info && info.checkStatus === "UpdateAvailable";
    if (badge && badgeText) {
      if (isAvailable && !info.isDismissed) {
        badgeText.textContent = t("appUpdateBadgeText", { version: info.latestVersion });
        badge.hidden = false;
      } else {
        badge.hidden = true;
      }
    }

    if (settingsDownloadBtn) {
      if (isAvailable) {
        settingsDownloadBtn.textContent = t("btnSettingsAppUpdateDownload", { version: info.latestVersion });
        settingsDownloadBtn.hidden = false;
      } else {
        settingsDownloadBtn.hidden = true;
      }
    }

    if (statusEl && info) {
      statusEl.hidden = false;
      if (info.checkStatus === "UpdateAvailable") {
        statusEl.textContent = t("appUpdateAvailableStatus", { version: info.latestVersion });
      } else if (info.checkStatus === "UpToDate") {
        statusEl.textContent = t("updateCurrentText");
      } else {
        statusEl.textContent = t("appUpdateCheckFailed");
      }
    }
  }

  function openAppUpdateModal() {
    if (!latestAppUpdateInfo || latestAppUpdateInfo.checkStatus !== "UpdateAvailable") return;
    const dialog = document.getElementById("appUpdateDialog");
    if (!dialog) return;
    const rangeEl = document.getElementById("appUpdateVersionRange");
    const dateEl = document.getElementById("appUpdateReleaseDate");
    const changelogEl = document.getElementById("appUpdateChangelog");
    if (rangeEl) rangeEl.textContent = `v${latestAppUpdateInfo.currentVersion} → v${latestAppUpdateInfo.latestVersion}`;
    if (dateEl) dateEl.textContent = latestAppUpdateInfo.releaseDate || "";
    if (changelogEl) changelogEl.textContent = latestAppUpdateInfo.changelog || t("appUpdateNoChangelog");
    dialog.showModal();
  }

  async function checkAppUpdate(manual) {
    const btn = document.getElementById("btnCheckUpdates");
    if (manual && btn) btn.disabled = true;
    try {
      const res = await sendBridge("checkAppUpdate", { manual: Boolean(manual) });
      const info = res?.data || null;
      if (info) applyAppUpdateState(info);
      if (manual) {
        if (!res || !res.success || info?.checkStatus === "Failed") {
          showToast(t("appUpdateCheckFailed"), "error");
        } else if (info?.checkStatus === "UpdateAvailable") {
          showToast(t("appUpdateAvailableStatus", { version: info.latestVersion }), "info");
        } else {
          showToast(t("updateCurrentText"), "success");
        }
      }
    } catch {
      if (manual) showToast(t("appUpdateCheckFailed"), "error");
    } finally {
      if (manual && btn) btn.disabled = false;
    }
  }

  document.getElementById("btnCheckUpdates")?.addEventListener("click", () => checkAppUpdate(true));
  document.getElementById("btnAppUpdateBadge")?.addEventListener("click", openAppUpdateModal);
  document.getElementById("btnSettingsAppUpdateDownload")?.addEventListener("click", async () => {
    if (!latestAppUpdateInfo?.downloadUrl) return;
    await sendBridge("openAppUpdateDownload", { url: latestAppUpdateInfo.downloadUrl });
  });
  document.getElementById("btnOpenAppUpdateDownload")?.addEventListener("click", async () => {
    if (!latestAppUpdateInfo?.downloadUrl) return;
    await sendBridge("openAppUpdateDownload", { url: latestAppUpdateInfo.downloadUrl });
    document.getElementById("appUpdateDialog")?.close();
  });
  document.getElementById("btnDismissAppUpdate")?.addEventListener("click", async () => {
    if (!latestAppUpdateInfo?.latestVersion) return;
    await sendBridge("dismissAppUpdate", { version: latestAppUpdateInfo.latestVersion });
    latestAppUpdateInfo.isDismissed = true;
    applyAppUpdateState(latestAppUpdateInfo);
    document.getElementById("appUpdateDialog")?.close();
  });

  setTimeout(() => checkAppUpdate(false), 2000);

  document.getElementById("btnSavePreferences").addEventListener("click", async () => {
    const launchMode = document.getElementById("selectLaunchMode").value;
    const includeModIoInSwitch = document.getElementById("chkIncludeModIo").checked;
    const minimizeOnLaunch = document.getElementById("chkMinimizeOnLaunch").checked;
    const res = await sendBridge("updatePreferences", {
      launchMode,
      includeModIoInSwitch,
      minimizeOnLaunch
    });
    handleActionResponse(res);
  });

  document.getElementById("toggleIntroSkip")?.addEventListener("change", async (e) => {
    const enabled = Boolean(e.target.checked);
    const res = await sendBridge("setIntroSkipEnabled", { enabled });
    if (!res?.result?.success) {
      e.target.checked = !enabled;
      if (!res?.result) {
        showToast(t("opCode_GENERIC_ERROR"), "err");
      }
    }
    handleActionResponse(res);
  });

  const openDiscord = () => sendBridge("openExternalUrl", { url: DISCORD_URL });
  document.getElementById("btnJoinDiscordSettings").addEventListener("click", openDiscord);
  document.getElementById("btnJoinDiscordFooter").addEventListener("click", openDiscord);

  const handleRegisterNxm = async () => {
    const res = await sendBridge("registerNxmHandler");
    handleActionResponse(res);
  };
  document.getElementById("btnRegisterNxm")?.addEventListener("click", handleRegisterNxm);
  document.getElementById("btnReregisterNxm")?.addEventListener("click", handleRegisterNxm);

  document.getElementById("btnUnregisterNxm")?.addEventListener("click", async () => {
    const force = Boolean(snapshot?.nxmStatus?.isRegistered && !snapshot?.nxmStatus?.isRegisteredToCurrentApp);
    const res = await sendBridge("unregisterNxmHandler", { force });
    handleActionResponse(res);
  });

  document.getElementById("btnTestNxmUri")?.addEventListener("click", async () => {
    const input = document.getElementById("inputTestNxmUri");
    const uri = (input?.value || "").trim();
    if (!uri) return;
    const res = await sendBridge("handleNxmUri", { uri });
    handleActionResponse(res);
    if (res?.result?.success && input) {
      input.value = "";
    }
  });

  document.getElementById("btnNexusOAuthLogin")?.addEventListener("click", async () => {
    const btn = document.getElementById("btnNexusOAuthLogin");
    if (btn) {
      btn.dataset.signingIn = "1";
      btn.disabled = true;
      btn.textContent = t("btnNexusOAuthSigningIn");
    }
    try {
      const res = await sendBridge("startNexusOAuthLogin");
      handleActionResponse(res);
    } finally {
      if (btn) {
        delete btn.dataset.signingIn;
        btn.disabled = false;
        btn.textContent = t("btnNexusOAuthLogin");
      }
    }
  });

  document.getElementById("btnNexusDisconnect")?.addEventListener("click", async () => {
    const res = await sendBridge("disconnectNexusAccount");
    handleActionResponse(res);
  });

  document.getElementById("btnCheckUpdatesMods")?.addEventListener("click", async () => {
    const btn = document.getElementById("btnCheckUpdatesMods");
    if (!snapshot?.nexusAccount?.isAuthenticated) {
      showToast(t("toastOAuthRequiredForUpdate"), "warn");
      selectTab("settings");
      return;
    }
    if (btn) {
      btn.dataset.checking = "1";
      btn.disabled = true;
      btn.textContent = t("btnCheckingUpdates");
    }
    try {
      const res = await sendBridge("smartCheckModUpdates");
      if (!res?.result?.success) {
        handleActionResponse(res);
      } else {
        const d = res.result.data || {};
        const total = Number(d.totalMods ?? 0);
        const checked = Number(d.checkedCount ?? 0);
        const unlinked = Number(d.unlinkedCount ?? Math.max(0, total - checked));
        const updates = Number(d.updatesFoundCount ?? d.updatesFound ?? 0);
        if (checked === 0) {
          showToast(t("toastNoModsLinkedNexus", { total }), "warn");
        } else if (updates > 0) {
          showToast(t("toastUpdatesFoundWithUnlinked", { checked, updates, unlinked }), "ok");
        } else if (unlinked > 0) {
          showToast(t("toastLinkedUpToDateWithUnlinked", { checked, unlinked }), "ok");
        } else {
          showToast(t("toastAllModsUpToDate", { total: checked, checked }), "ok");
        }
      }
    } finally {
      if (btn) {
        delete btn.dataset.checking;
        btn.disabled = !snapshot?.activeInstallation;
        btn.textContent = t("btnCheckModUpdates");
      }
    }
  });

  document.getElementById("btnCancelDownload")?.addEventListener("click", async () => {
    const res = await sendBridge("cancelDownload");
    handleActionResponse(res);
  });

  document.getElementById("btnOpenCrashDoctor")?.addEventListener("click", () => {
    openCrashDoctorModal();
  });
  document.getElementById("btnRescanCrash")?.addEventListener("click", () => {
    openCrashDoctorModal();
  });
  document.getElementById("btnOpenCrashFolder")?.addEventListener("click", async () => {
    const res = await sendBridge("openCrashFolder");
    handleActionResponse(res);
  });
  document.getElementById("btnSwitchDx11Crash")?.addEventListener("click", async () => {
    const res = await sendBridge("setLaunchModeQuick", { launchMode: "directDx11" });
    handleActionResponse(res);
  });
  const crashDialog = document.getElementById("crashDoctorDialog");
  document.getElementById("btnCloseCrashDialog")?.addEventListener("click", () => {
    crashDialog?.close("close");
  });
  crashDialog?.addEventListener("close", () => {
    crashDialog.returnValue = "";
  });

  let dragDepth = 0;
  const dropOverlay = document.getElementById("dropOverlay");

  window.addEventListener("dragenter", (e) => {
    if (!e.dataTransfer?.types?.includes("Files")) return;
    e.preventDefault();
    dragDepth++;
    dropOverlay.hidden = false;
  });

  window.addEventListener("dragover", (e) => {
    if (!e.dataTransfer?.types?.includes("Files")) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = "copy";
  });

  window.addEventListener("dragleave", () => {
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) {
      dropOverlay.hidden = true;
    }
  });

  window.addEventListener("drop", async (e) => {
    e.preventDefault();
    dragDepth = 0;
    dropOverlay.hidden = true;

    const files = Array.from(e.dataTransfer?.files || []);
    if (files.length === 0) return;

    const res = await sendBridge("filesDropped", {}, files);
    handleActionResponse(res);
  });
}

async function init() {
  await loadLocale("en");
  wireEvents();

  if (!window.chrome?.webview) {
    // Browser static design preview fallback (never runs inside WebView2 desktop app)
    applySnapshot({
      appVersion: "2.0.0",
      resolvedLanguage: "tr",
      gameRunning: false,
      activeInstallation: { displayLabel: "Epic Games", installPath: "C:\\Games\\Epic Games\\ReadyOrNot", configExists: true, configIniPath: "C:\\Users\\...\\GameUserSettings.ini", platform: "epic", isAutoDetected: true },
      detectedInstallations: [{ displayLabel: "Epic Games", installPath: "C:\\Games\\Epic Games\\ReadyOrNot", configExists: true, platform: "epic", isAutoDetected: true }],
      checksum: { configFound: true, serverSideChecksum: true },
      modSummary: {
        workspaceMode: "vanilla",
        activePakCount: 0,
        stashedPakCount: 23,
        singleDisabledCount: 6,
        totalActiveSizeBytes: 0,
        mods: [
          { id: "1", displayName: "No Crack AI", rawName: "pakchunk99-Mods_No_Crack_AI_P.pak", bucket: "vanillaStashed", isEnabled: true, totalSizeBytes: 4200000, pakChunkOrder: 99, hasIoStoreFiles: true },
          { id: "2", displayName: "Ricos Immersive TOC V3", rawName: "pakchunk99-RicosImmersiveTOC_V3.pak", bucket: "vanillaStashed", isEnabled: true, totalSizeBytes: 18500000, pakChunkOrder: 99 },
          { id: "3", displayName: "Restoration AIO BP", rawName: "pakchunk97-Restoration_AIO_BP_P.pak", bucket: "singleDisabled", isEnabled: false, totalSizeBytes: 64100000, pakChunkOrder: 97 }
        ],
        modIoEntries: []
      },
      profiles: [
        { id: "coop", name: "Co-Op", builtInType: "coop", isBuiltIn: true, isModdedMode: true, disableChecksum: true, enableModIo: true, enabledModIds: new Array(23).fill("x") },
        { id: "solo", name: "Solo", builtInType: "solo", isBuiltIn: true, isModdedMode: true, disableChecksum: true, enableModIo: true, trackNewModsAsEnabled: true, disabledModIds: [] },
        { id: "vanilla", name: "Vanilla", builtInType: "vanilla", isBuiltIn: true, isModdedMode: false, disableChecksum: false, enableModIo: false }
      ],
      settings: { activeProfileId: "vanilla", launchMode: "platformUri", includeModIoInSwitch: true }
    });
    return;
  }

  await sendBridge("getState");

  let lastDownloadState = "idle";
  setInterval(async () => {
    if (document.hidden || isActionBusy) return;
    try {
      const pollRes = await sendBridge("pollStatus");
      const status = pollRes?.result?.data;
      if (!status) return;

      const dl = status.downloadProgress;
      if (dl) {
        renderDownloadProgress(dl);
        const curState = dl.state || "idle";
        const wasActive = lastDownloadState === "downloading" || lastDownloadState === "installing";
        const isDoneNow = curState === "completed" || curState === "failed" || curState === "cancelled";
        lastDownloadState = curState;
        if (wasActive && isDoneNow) {
          await sendBridge("getState");
          return;
        }
      }

      const gameStateChanged = Boolean(status.gameRunning) !== Boolean(snapshot?.gameRunning);
      if (gameStateChanged || status.workspaceDirty) {
        await sendBridge("getState");
      }
    } catch {
      // Ignore transient polling errors
    }
  }, 4000);
}

function renderDownloadProgress(dl) {
  const bar = document.getElementById("downloadProgressBar");
  const fileEl = document.getElementById("downloadFileLabel");
  const pctEl = document.getElementById("downloadPercentLabel");
  const fillEl = document.getElementById("downloadFill");
  if (!bar) return;

  const active = dl && (dl.state === "downloading" || dl.state === "installing");
  bar.hidden = !active;
  if (!active) return;

  if (fileEl) fileEl.textContent = dl.fileName || "Downloading...";
  const pct = Math.max(0, Math.min(100, Number(dl.percent || 0)));
  if (pctEl) pctEl.textContent = dl.state === "installing" ? "Installing..." : `${pct.toFixed(0)}%`;
  if (fillEl) fillEl.style.width = `${pct}%`;
}

// ============================================================================
// Vosien Suite Customizer (UE4SS Mods & Hotkeys)
// ============================================================================
function escapeHtml(str) {
  return String(str ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function browserKeyToUe4ss(e) {
  const code = e.code || "";
  if (/^F([1-9]|1[0-2])$/.test(code)) return code;
  if (/^Key([A-Z])$/.test(code)) return code.slice(3);
  if (/^Digit([0-9])$/.test(code)) {
    const words = ["ZERO","ONE","TWO","THREE","FOUR","FIVE","SIX","SEVEN","EIGHT","NINE"];
    return words[parseInt(code.slice(5), 10)];
  }
  if (/^Numpad([0-9])$/.test(code)) {
    const words = ["NUM_ZERO","NUM_ONE","NUM_TWO","NUM_THREE","NUM_FOUR","NUM_FIVE","NUM_SIX","NUM_SEVEN","NUM_EIGHT","NUM_NINE"];
    return words[parseInt(code.slice(6), 10)];
  }
  const map = {
    Home: "HOME",
    End: "END",
    PageUp: "PAGE_UP",
    PageDown: "PAGE_DOWN",
    Insert: "INS",
    Delete: "DEL",
    Backspace: "BACKSPACE",
    Tab: "TAB",
    CapsLock: "CAPS_LOCK",
    Space: "SPACE",
    Enter: "RETURN",
    Pause: "PAUSE",
    ScrollLock: "SCROLL_LOCK",
    NumLock: "NUM_LOCK",
    NumpadMultiply: "MULTIPLY",
    NumpadAdd: "ADD",
    NumpadSubtract: "SUBTRACT",
    NumpadDecimal: "DECIMAL",
    NumpadDivide: "DIVIDE",
    ArrowUp: "UP_ARROW",
    ArrowDown: "DOWN_ARROW",
    ArrowLeft: "LEFT_ARROW",
    ArrowRight: "RIGHT_ARROW",
    Minus: "OEM_MINUS",
    Equal: "OEM_PLUS",
    BracketLeft: "OEM_FOUR",
    BracketRight: "OEM_SIX",
    Backslash: "OEM_FIVE",
    Semicolon: "OEM_ONE",
    Quote: "OEM_SEVEN",
    Backquote: "OEM_THREE",
    Comma: "OEM_COMMA",
    Period: "OEM_PERIOD",
    Slash: "OEM_TWO"
  };
  return map[code] || (e.key && /^[A-Za-z]$/.test(e.key) ? e.key.toUpperCase() : null);
}

function normalizeUe4ssKeyAlias(rawKey) {
  const k = String(rawKey || "").trim().toUpperCase().replace(/^KEY\./, "");
  if (!k) return "";
  const aliases = {
    INSERT: "INS",
    DELETE: "DEL",
    SPACEBAR: "SPACE",
    ENTER: "RETURN",
    PRIOR: "PAGE_UP",
    NEXT: "PAGE_DOWN",
    UP: "UP_ARROW",
    ARROW_UP: "UP_ARROW",
    DOWN: "DOWN_ARROW",
    ARROW_DOWN: "DOWN_ARROW",
    LEFT: "LEFT_ARROW",
    ARROW_LEFT: "LEFT_ARROW",
    RIGHT: "RIGHT_ARROW",
    ARROW_RIGHT: "RIGHT_ARROW",
    HYPHEN: "OEM_MINUS",
    MINUS: "OEM_MINUS",
    EQUALS: "OEM_PLUS",
    EQUAL: "OEM_PLUS",
    LEFT_BRACKET: "OEM_FOUR",
    OEM_4: "OEM_FOUR",
    RIGHT_BRACKET: "OEM_SIX",
    OEM_6: "OEM_SIX",
    BACKSLASH: "OEM_FIVE",
    OEM_5: "OEM_FIVE",
    SEMICOLON: "OEM_ONE",
    OEM_1: "OEM_ONE",
    APOSTROPHE: "OEM_SEVEN",
    QUOTE: "OEM_SEVEN",
    OEM_7: "OEM_SEVEN",
    BACKQUOTE: "OEM_THREE",
    TILDE: "OEM_THREE",
    OEM_3: "OEM_THREE",
    COMMA: "OEM_COMMA",
    PERIOD: "OEM_PERIOD",
    SLASH: "OEM_TWO",
    OEM_2: "OEM_TWO"
  };
  return aliases[k] || k;
}

const vosienExpandedMods = new Set();

function renderVosienTab() {
  cancelActiveKeyCapture();
  const mods = snapshot?.vosienMods || [];
  const locked = Boolean(snapshot?.gameRunning) || !Boolean(snapshot?.activeInstallation);
  const counterEl = document.getElementById("vosienTabCounter");
  if (counterEl) {
    counterEl.textContent = String(mods.filter(m => m.isEnabled).length);
  }

  const vanillaBanner = document.getElementById("vosienVanillaBanner");
  if (vanillaBanner) {
    vanillaBanner.hidden = snapshot?.ue4ssLoaderState !== "disabled";
  }

  const noUe4ssBanner = document.getElementById("vosienNoUe4ssBanner");
  if (noUe4ssBanner) {
    const loaderState = String(snapshot?.ue4ssLoaderState || "").toLowerCase();
    noUe4ssBanner.hidden = loaderState !== "notinstalled";
  }

  const listEl = document.getElementById("vosienModsList");
  const uninstalledSection = document.getElementById("vosienUninstalledSection");
  const uninstalledSummary = document.getElementById("vosienUninstalledSummary");
  const uninstalledList = document.getElementById("vosienUninstalledList");
  const qolConflictBanner = document.getElementById("vosienQolConflictBanner");
  const conflictBanner = document.getElementById("vosienConflictBanner");
  const conflictText = document.getElementById("vosienConflictText");
  if (!listEl) return;

  if (qolConflictBanner) {
    const standaloneIds = new Set(["ronnvgirsync", "ronsmartmagrepack", "ronsmartloadout", "ronliverankhud"]);
    const qolEnabled = mods.some((m) => String(m.id || "").toLowerCase() === "vosienqol" && m.isInstalled && m.isEnabled);
    const anyStandaloneEnabled = mods.some((m) => standaloneIds.has(String(m.id || "").toLowerCase()) && m.isInstalled && m.isEnabled);
    qolConflictBanner.hidden = !(qolEnabled && anyStandaloneEnabled);
  }

  // Detect duplicate keys across enabled Vosien mods (including live draft edits & key aliases)
  const keyOwners = new Map();
  const conflicts = [];
  for (const mod of mods) {
    if (!mod.isEnabled) continue;
    const modDraft = vosienDrafts.get(mod.id);
    for (const f of (mod.settings || [])) {
      if (f.valueType !== "key") continue;
      const rawVal = (modDraft && Object.prototype.hasOwnProperty.call(modDraft, f.key)) ? modDraft[f.key] : f.value;
      const canonical = normalizeUe4ssKeyAlias(rawVal);
      if (!canonical) continue;
      const displayKey = String(rawVal || canonical).toUpperCase();
      if (keyOwners.has(canonical)) {
        conflicts.push(`${displayKey}: ${keyOwners.get(canonical)} ↔ ${mod.displayName}`);
      } else {
        keyOwners.set(canonical, mod.displayName);
      }
    }
  }

  if (conflictBanner && conflictText) {
    if (conflicts.length > 0) {
      conflictBanner.hidden = false;
      conflictText.textContent = conflicts.join("  |  ");
    } else {
      conflictBanner.hidden = true;
      conflictText.textContent = "";
    }
  }

  if (mods.length === 0) {
    listEl.innerHTML = `<div class="arch-box"><p class="section-sub">${escapeHtml(t("vosienEmpty"))}</p></div>`;
    if (uninstalledSection) uninstalledSection.hidden = true;
    return;
  }

  const installedMods = mods.filter(m => m.isInstalled);
  const uninstalledMods = mods.filter(m => !m.isInstalled);

  listEl.innerHTML = "";
  if (uninstalledList) uninstalledList.innerHTML = "";

  const buildVosienCard = (mod) => {
    const isExpanded = vosienExpandedMods.has(mod.id);
    const hasDraft = vosienDrafts.has(mod.id) && Object.keys(vosienDrafts.get(mod.id) || {}).length > 0;

    const card = document.createElement("div");
    card.className = `arch-box vosien-card ${isExpanded ? "is-expanded" : "is-collapsed"}`;
    card.dataset.modId = mod.id;

    const header = document.createElement("div");
    header.className = "vosien-card-head";

    const descKey = `vosienDesc_${mod.id}`;
    const translatedTitle = mod.displayName;
    const translatedDesc = mod.descriptionTranslations?.[currentLang]
      || mod.descriptionTranslations?.en
      || (hasTranslation(currentLang, descKey) ? t(descKey) : mod.description);

    const titleWrap = document.createElement("div");
    titleWrap.className = "vosien-title-wrap";
    titleWrap.innerHTML = `
      <div class="vosien-title-row">
        <h3 class="section-title">${escapeHtml(translatedTitle)}</h3>
        ${hasDraft ? `<span class="badge badge-warn vosien-unsaved-badge">${escapeHtml(hasTranslation(currentLang, "vosienUnsavedChanges") ? t("vosienUnsavedChanges") : "Unsaved")}</span>` : ""}
      </div>
      <p class="section-sub vosien-desc-single" data-tooltip="${escapeHtml(translatedDesc)}">${escapeHtml(translatedDesc)}</p>
    `;

    const actionsWrap = document.createElement("div");
    actionsWrap.className = "vosien-head-actions";

    const expandBtn = document.createElement("button");
    expandBtn.type = "button";
    expandBtn.className = "btn btn-ghost btn-xs vosien-expand-btn";
    const expandLabel = isExpanded
      ? (hasTranslation(currentLang, "vosienHideBtn") ? t("vosienHideBtn") : "Hide")
      : (hasTranslation(currentLang, "vosienSettingsBtn") ? t("vosienSettingsBtn") : "Settings");
    expandBtn.textContent = `${expandLabel} ${isExpanded ? "▴" : "▾"}`;
    expandBtn.addEventListener("click", () => {
      if (vosienExpandedMods.has(mod.id)) {
        vosienExpandedMods.delete(mod.id);
      } else {
        vosienExpandedMods.add(mod.id);
      }
      renderVosienTab();
    });

    const toggleLabel = document.createElement("label");
    toggleLabel.className = "switch-wrap";
    const toggleInput = document.createElement("input");
    toggleInput.type = "checkbox";
    toggleInput.className = "arch-check";
    toggleInput.checked = !!mod.isEnabled;
    toggleInput.disabled = locked || !mod.isInstalled;
    toggleInput.addEventListener("change", async () => {
      const res = await sendBridge("setVosienModEnabled", { modId: mod.id, enabled: toggleInput.checked });
      handleActionResponse(res);
    });
    toggleLabel.appendChild(toggleInput);

    if (!mod.isInstalled && mod.nexusUrl) {
      const nexusBtn = document.createElement("button");
      nexusBtn.type = "button";
      nexusBtn.className = "btn btn-ghost btn-xs vosien-expand-btn";
      nexusBtn.textContent = hasTranslation(currentLang, "vosienNexusBtn") ? t("vosienNexusBtn") : "Nexus Mods →";
      nexusBtn.addEventListener("click", () => {
        sendBridge("openExternalUrl", { url: mod.nexusUrl });
      });
      actionsWrap.appendChild(nexusBtn);
    }

    actionsWrap.appendChild(expandBtn);
    actionsWrap.appendChild(toggleLabel);

    header.appendChild(titleWrap);
    header.appendChild(actionsWrap);
    card.appendChild(header);

    const cardBody = document.createElement("div");
    cardBody.className = "vosien-card-body";
    cardBody.hidden = !isExpanded;
    card.appendChild(cardBody);

    if (mod.ue4ssState === "DisabledByProfile" || mod.ue4ssState === "Missing") {
      const stateRow = document.createElement("div");
      stateRow.className = "vosien-ue4ss-row";
      const isMissing = mod.ue4ssState === "Missing";
      const badgeKey = isMissing ? "vosienUe4ssMissingBadge" : "vosienUe4ssDisabledBadge";
      const badgeText = hasTranslation(currentLang, badgeKey)
        ? t(badgeKey)
        : (isMissing ? "UE4SS (dwmapi.dll) not installed" : "UE4SS disabled by Vanilla profile — switch to Modded");
      stateRow.innerHTML = `<span class="badge ${isMissing ? "badge-danger" : "badge-warn"} vosien-ue4ss-badge">${escapeHtml(badgeText)}</span>`;
      cardBody.appendChild(stateRow);
    }

    if (mod.id === "VosienQoL") {
      const presetsRow = document.createElement("div");
      presetsRow.className = "vosien-presets-row";
      const presetsLabel = document.createElement("span");
      presetsLabel.className = "vosien-presets-label";
      presetsLabel.textContent = hasTranslation(currentLang, "vosienQolPresetsLabel")
        ? t("vosienQolPresetsLabel")
        : "QoL Presets:";
      presetsRow.appendChild(presetsLabel);

      const qolPresets = [
        {
          id: "vanillaplus",
          labelKey: "vosienQolPresetVanillaPlus",
          fallback: "Vanilla+ (Co-Op Safe)",
          values: {
            Enabled: "true",
            SafeCoopOnly: "true",
            "LobbyAndHQ.Enabled": "true",
            "LobbyAndHQ.EnableHqSpeedBoost": "true",
            "LobbyAndHQ.HqWalkSpeedMultiplier": "1.25",
            "VisualsAndPostProcess.Enabled": "true",
            "VisualsAndPostProcess.DisableVignette": "true",
            "VisualsAndPostProcess.DisableChromaticAberration": "true",
            "VisualsAndPostProcess.DisableFilmGrain": "true",
            "VisualsAndPostProcess.DisableMotionBlur": "true",
            "GearTactical.Enabled": "false",
            "InteractionAndGear.Enabled": "false",
            "FireModeMemory.Enabled": "true",
            "HqFastTravel.Enabled": "false",
            "SmartCallout.Enabled": "false",
            "InstantRetry.Enabled": "false"
          }
        },
        {
          id: "tactical",
          labelKey: "vosienQolPresetTactical",
          fallback: "Tactical (Co-Op Safe)",
          values: {
            Enabled: "true",
            SafeCoopOnly: "true",
            "LobbyAndHQ.Enabled": "true",
            "LobbyAndHQ.EnableHqSpeedBoost": "true",
            "LobbyAndHQ.HqWalkSpeedMultiplier": "1.35",
            "VisualsAndPostProcess.Enabled": "true",
            "VisualsAndPostProcess.DisableVignette": "true",
            "VisualsAndPostProcess.DisableChromaticAberration": "true",
            "VisualsAndPostProcess.DisableFilmGrain": "true",
            "VisualsAndPostProcess.DisableMotionBlur": "true",
            "GearTactical.Enabled": "true",
            "GearTactical.EnableFlashlightBoost": "true",
            "GearTactical.FlashlightIntensityMultiplier": "1.25",
            "GearTactical.FlashlightAttenuationMultiplier": "1.15",
            "InteractionAndGear.Enabled": "false",
            "FireModeMemory.Enabled": "true",
            "SmartCallout.Enabled": "true",
            "SmartCallout.Mode": "Hold",
            "SmartCallout.CooldownSec": "2.5",
            "HqFastTravel.Enabled": "true",
            "InstantRetry.Enabled": "false"
          }
        },
        {
          id: "comfort",
          labelKey: "vosienQolPresetComfort",
          fallback: "Comfort (Solo / Host)",
          values: {
            Enabled: "true",
            SafeCoopOnly: "false",
            "LobbyAndHQ.Enabled": "true",
            "LobbyAndHQ.EnableHqSpeedBoost": "true",
            "LobbyAndHQ.HqWalkSpeedMultiplier": "1.5",
            "VisualsAndPostProcess.Enabled": "true",
            "VisualsAndPostProcess.DisableVignette": "true",
            "VisualsAndPostProcess.DisableChromaticAberration": "true",
            "VisualsAndPostProcess.DisableFilmGrain": "true",
            "VisualsAndPostProcess.DisableMotionBlur": "true",
            "GearTactical.Enabled": "true",
            "GearTactical.EnableFlashlightBoost": "true",
            "InteractionAndGear.Enabled": "true",
            "InteractionAndGear.GlobalInteractSpeedMultiplier": "1.35",
            "FireModeMemory.Enabled": "true",
            "SmartCallout.Enabled": "true",
            "SmartCallout.Mode": "Hold",
            "HqFastTravel.Enabled": "true",
            "InstantRetry.Enabled": "true",
            "InstantRetry.DoubleTapWindowSec": "1.5",
            "InstantRetry.DisableInHq": "true"
          }
        }
      ];

      for (const preset of qolPresets) {
        const pBtn = document.createElement("button");
        pBtn.type = "button";
        pBtn.className = "btn btn-ghost btn-xs vosien-preset-btn";
        pBtn.disabled = locked;
        const pLabel = hasTranslation(currentLang, preset.labelKey) ? t(preset.labelKey) : preset.fallback;
        pBtn.textContent = pLabel;
        pBtn.addEventListener("click", () => {
          const existing = vosienDrafts.get(mod.id) || {};
          Object.assign(existing, preset.values);
          vosienDrafts.set(mod.id, existing);
          renderVosienTab();
          showToast(
            hasTranslation(currentLang, "vosienPresetAppliedToast")
              ? t("vosienPresetAppliedToast", { preset: pLabel })
              : `Preset applied to draft: ${pLabel} (click Save to write)`,
            "info"
          );
        });
        presetsRow.appendChild(pBtn);
      }
      cardBody.appendChild(presetsRow);

      const safeCoopVal = (vosienDrafts.get(mod.id)?.SafeCoopOnly)
        ?? (mod.settings.find(s => s.key === "SafeCoopOnly")?.value)
        ?? "false";
      if (String(safeCoopVal).toLowerCase() === "true") {
        const coopNotice = document.createElement("div");
        coopNotice.className = "vosien-coop-notice";
        coopNotice.textContent = hasTranslation(currentLang, "vosienQolSafeCoopNotice")
          ? t("vosienQolSafeCoopNotice")
          : "Safe Co-Op Only is active: [Host-Only] modules (Interaction Speeds & Instant Retry) will be skipped in-game.";
        cardBody.appendChild(coopNotice);
      }
    }

    const advancedKeys = new Set([
      "OffsetX", "OffsetY", "FontSize", "RefreshMs",
      "HudOpacity", "TextShadow", "HotReloadOnToggle", "DebugLog",
      "Language", "WarnOnMultiplayerClient", "ShowToastNotifications", "ToastDurationSeconds",
      "CooldownSeconds", "EvidenceBuriedZThreshold", "EvidenceMaxScanDistance",
      "EvidencePlaceForwardDistance", "EvidencePlaceHeightOffset", "EvidenceBatchLimit",
      "VisualScaleZ", "VisualOffsetZ",
      "WalkSpeedMultiplier", "LowReadyWalkSpeedMultiplier", "MagCheckDurationSec",
      "RoundDurationSec", "RequireLowReady", "CancelOnSprintOrFire", "CancelOnDamage",
      "ApplyInHQ", "ReduceFirstPersonOverlay"
    ]);
    const mainFieldsGrid = document.createElement("div");
    mainFieldsGrid.className = "vosien-fields";
    const advFieldsGrid = document.createElement("div");
    advFieldsGrid.className = "vosien-fields vosien-advanced-fields";

    const setDraftValue = (fieldKey, fieldVal) => {
      const existing = vosienDrafts.get(mod.id) || {};
      existing[fieldKey] = fieldVal;
      vosienDrafts.set(mod.id, existing);
    };

    for (const f of (mod.settings || [])) {
      const row = document.createElement("div");
      row.className = "vosien-field-row";

      const lbl = document.createElement("span");
      lbl.className = "vosien-field-label";
      const fieldKey = `vosienField_${f.key}`;
      lbl.textContent = f.labelTranslations?.[currentLang]
        || f.labelTranslations?.en
        || (hasTranslation(currentLang, fieldKey) ? t(fieldKey) : f.label);
      const fieldDesc = f.descriptionTranslations?.[currentLang]
        || f.descriptionTranslations?.en
        || f.description
        || "";
      if (fieldDesc) {
        row.setAttribute("data-tooltip", fieldDesc);
      }
      row.appendChild(lbl);

      const draftObj = vosienDrafts.get(mod.id);
      const effectiveValue = (draftObj && Object.prototype.hasOwnProperty.call(draftObj, f.key))
        ? draftObj[f.key]
        : f.value;

      if (f.valueType === "key") {
        const keyBtn = document.createElement("button");
        keyBtn.type = "button";
        keyBtn.className = "btn btn-outline btn-sm vosien-key-btn mono-code";
        keyBtn.textContent = effectiveValue || "—";
        keyBtn.disabled = locked;
        keyBtn.addEventListener("click", () => {
          cancelActiveKeyCapture();
          keyBtn.textContent = t("vosienPressKey");
          keyBtn.classList.add("is-capturing");

          const onKey = (ev) => {
            ev.preventDefault();
            ev.stopPropagation();
            if (ev.key === "Escape" || ev.code === "Escape") {
              cancelActiveKeyCapture();
              return;
            }
            const mapped = browserKeyToUe4ss(ev);
            if (mapped) {
              setDraftValue(f.key, mapped);
              cancelActiveKeyCapture();
              renderVosienTab();
              return;
            }
            cancelActiveKeyCapture();
          };

          activeKeyCaptureCleanup = () => {
            window.removeEventListener("keydown", onKey, true);
            keyBtn.classList.remove("is-capturing");
            const latestDraft = vosienDrafts.get(mod.id);
            const curVal = (latestDraft && Object.prototype.hasOwnProperty.call(latestDraft, f.key))
              ? latestDraft[f.key]
              : f.value;
            keyBtn.textContent = curVal || "—";
          };

          window.addEventListener("keydown", onKey, true);
        });
        row.appendChild(keyBtn);
      } else if (f.valueType === "bool") {
        const chk = document.createElement("input");
        chk.type = "checkbox";
        chk.className = "arch-check";
        chk.checked = String(effectiveValue).toLowerCase() === "true";
        chk.disabled = locked;
        chk.addEventListener("change", () => {
          setDraftValue(f.key, chk.checked ? "true" : "false");
        });
        row.appendChild(chk);
      } else if (f.valueType === "enum") {
        const sel = document.createElement("select");
        sel.className = "arch-select vosien-input";
        sel.disabled = locked;
        for (const optVal of (f.options || [])) {
          const opt = document.createElement("option");
          opt.value = optVal;
          const optKey = `vosienOpt_${optVal}`;
          opt.textContent = hasTranslation(currentLang, optKey) ? t(optKey) : optVal;
          if (String(effectiveValue) === optVal) opt.selected = true;
          sel.appendChild(opt);
        }
        sel.addEventListener("change", () => {
          setDraftValue(f.key, sel.value);
          if (mod.id === "RoNClearShield" && f.key === "Preset") {
            if (sel.value === "realistic") {
              setDraftValue("GlassOpacity", "0.28");
              setDraftValue("CrackIntensity", "0.25");
              setDraftValue("DirtIntensity", "0.15");
            } else if (sel.value === "ultra_clear") {
              setDraftValue("GlassOpacity", "0.15");
              setDraftValue("CrackIntensity", "0.10");
              setDraftValue("DirtIntensity", "0.05");
            }
            renderVosienTab();
          } else if (mod.id === "RoNDarkFlashbang" && f.key === "Preset") {
            if (sel.value === "dark_comfort") {
              setDraftValue("DarkOverlayOpacity", "0.88");
              setDraftValue("TinnitusVolumeMultiplier", "0.15");
              setDraftValue("TinnitusPitchMultiplier", "0.70");
            } else if (sel.value === "pitch_black") {
              setDraftValue("DarkOverlayOpacity", "0.96");
              setDraftValue("TinnitusVolumeMultiplier", "0.05");
              setDraftValue("TinnitusPitchMultiplier", "0.60");
            } else if (sel.value === "subtle_dim") {
              setDraftValue("DarkOverlayOpacity", "0.75");
              setDraftValue("TinnitusVolumeMultiplier", "0.35");
              setDraftValue("TinnitusPitchMultiplier", "0.80");
            }
            renderVosienTab();
          }
        });
        row.appendChild(sel);
      } else {
        const inp = document.createElement("input");
        inp.type = "number";
        inp.className = "arch-input vosien-input";
        const isShieldPresetLocked = mod.id === "RoNClearShield"
          && (f.key === "GlassOpacity" || f.key === "CrackIntensity" || f.key === "DirtIntensity")
          && String((draftObj?.Preset) ?? (mod.settings.find(s => s.key === "Preset")?.value) ?? "realistic") !== "custom";
        const isFlashPresetLocked = mod.id === "RoNDarkFlashbang"
          && (f.key === "DarkOverlayOpacity" || f.key === "TinnitusVolumeMultiplier" || f.key === "TinnitusPitchMultiplier")
          && String((draftObj?.Preset) ?? (mod.settings.find(s => s.key === "Preset")?.value) ?? "dark_comfort") !== "custom";
        inp.disabled = locked || isShieldPresetLocked || isFlashPresetLocked;
        if (f.min != null) inp.min = String(f.min);
        if (f.max != null) inp.max = String(f.max);
        if (f.step != null) inp.step = String(f.step);
        inp.value = String(effectiveValue ?? "").replace(",", ".");
        const commitNum = () => {
          setDraftValue(f.key, String(inp.value).replace(",", "."));
        };
        inp.addEventListener("input", commitNum);
        inp.addEventListener("change", commitNum);
        row.appendChild(inp);
      }

      if (mod.id === "VosienQoL") {
        // Defer appending to grouped VosienQoL accordions
        if (!card._qolGroupRows) card._qolGroupRows = new Map();
        const k = f.key;
        let grpId = "general";
        if (k.startsWith("Keybinds.")) grpId = "keybinds";
        else if (k.startsWith("LobbyAndHQ.") || k.startsWith("HqFastTravel.")) grpId = "hq";
        else if (k.startsWith("VisualsAndPostProcess.") || k.startsWith("HUDAndUI.") || k.startsWith("GearTactical.")) grpId = "visuals";
        else if (k.startsWith("SmartCallout.") || k.startsWith("FireModeMemory.")) grpId = "tactical_assist";
        else if (k.startsWith("InteractionAndGear.") || k.startsWith("InstantRetry.")) grpId = "host_only";
        if (!card._qolGroupRows.has(grpId)) card._qolGroupRows.set(grpId, []);
        card._qolGroupRows.get(grpId).push(row);
      } else if (f.advanced === true || advancedKeys.has(f.key)) {
        advFieldsGrid.appendChild(row);
      } else {
        mainFieldsGrid.appendChild(row);
      }
    }

    if (mod.id === "VosienQoL" && card._qolGroupRows) {
      const qolGroups = [
        { id: "general", titleKey: "vosienQolGroupGeneral", fallback: "General & Co-Op Safety", badge: null, open: true },
        { id: "keybinds", titleKey: "vosienQolGroupKeybinds", fallback: "Keybinds", badge: null, open: false },
        { id: "hq", titleKey: "vosienQolGroupHq", fallback: "Lobby, HQ & Fast Travel", badge: "Client-Safe", open: false },
        { id: "visuals", titleKey: "vosienQolGroupVisuals", fallback: "Visuals, HUD & Tactical Gear", badge: "Client-Safe", open: false },
        { id: "tactical_assist", titleKey: "vosienQolGroupAssist", fallback: "Smart Callout & Fire Mode Memory", badge: "Client-Safe", open: false },
        { id: "host_only", titleKey: "vosienQolGroupHost", fallback: "Interaction Speeds & Instant Retry", badge: "Host-Only", open: false },
      ];
      for (const g of qolGroups) {
        const rows = card._qolGroupRows.get(g.id);
        if (!rows || rows.length === 0) continue;
        const det = document.createElement("details");
        det.className = "vosien-advanced vosien-qol-group";
        if (g.open) det.open = true;
        const sum = document.createElement("summary");
        const titleTxt = hasTranslation(currentLang, g.titleKey) ? t(g.titleKey) : g.fallback;
        sum.textContent = titleTxt + " ";
        if (g.badge) {
          const b = document.createElement("span");
          const isHost = g.badge === "Host-Only";
          b.className = `badge ${isHost ? "badge-warn" : "badge-ok"} vosien-qol-badge`;
          const bKey = isHost ? "vosienQolBadgeHostOnly" : "vosienQolBadgeClientSafe";
          b.textContent = hasTranslation(currentLang, bKey) ? t(bKey) : g.badge;
          sum.appendChild(b);
        }
        const gGrid = document.createElement("div");
        gGrid.className = "vosien-fields";
        for (const r of rows) gGrid.appendChild(r);
        det.appendChild(sum);
        det.appendChild(gGrid);
        cardBody.appendChild(det);
      }
    } else {
      cardBody.appendChild(mainFieldsGrid);
    }

    if (advFieldsGrid.children.length > 0) {
      const advDetails = document.createElement("details");
      advDetails.className = "vosien-advanced";
      const advSummary = document.createElement("summary");
      advSummary.textContent = hasTranslation(currentLang, "vosienAdvancedGroup")
        ? t("vosienAdvancedGroup")
        : "Advanced / Appearance";
      advDetails.appendChild(advSummary);
      advDetails.appendChild(advFieldsGrid);
      cardBody.appendChild(advDetails);
    }

    if (mod.hasConfigFile) {
      const foot = document.createElement("div");
      foot.className = "vosien-card-foot";
      if (hasDraft) {
        const unsaved = document.createElement("span");
        unsaved.className = "badge badge-warn vosien-unsaved-badge";
        unsaved.textContent = hasTranslation(currentLang, "vosienUnsavedChanges")
          ? t("vosienUnsavedChanges")
          : "Unsaved changes";
        foot.appendChild(unsaved);
      }
      const saveBtn = document.createElement("button");
      saveBtn.type = "button";
      saveBtn.className = "btn btn-solid btn-sm";
      saveBtn.textContent = t("vosienSaveBtn");
      saveBtn.disabled = locked;
      saveBtn.addEventListener("click", async () => {
        const updates = { ...(vosienDrafts.get(mod.id) || {}) };
        const res = await sendBridge("saveVosienModConfig", { modId: mod.id, updates });
        if (res?.result?.success) {
          vosienDrafts.delete(mod.id);
        }
        handleActionResponse(res);
      });
      foot.appendChild(saveBtn);
      cardBody.appendChild(foot);
    }

    return card;
  };

  for (const mod of installedMods) {
    listEl.appendChild(buildVosienCard(mod));
  }

  if (uninstalledSection && uninstalledList && uninstalledSummary) {
    if (uninstalledMods.length > 0) {
      uninstalledSection.hidden = false;
      const hdrText = hasTranslation(currentLang, "vosienUninstalledHeader")
        ? t("vosienUninstalledHeader", { count: uninstalledMods.length })
        : `Uninstalled Vosien Mods (${uninstalledMods.length})`;
      uninstalledSummary.textContent = hdrText;
      for (const mod of uninstalledMods) {
        uninstalledList.appendChild(buildVosienCard(mod));
      }
    } else {
      uninstalledSection.hidden = true;
    }
  }
}

async function openConflictModal(focusModId = null) {
  const dialog = document.getElementById("conflictDialog");
  const listEl = document.getElementById("conflictPairsList");
  const summaryEl = document.getElementById("conflictDialogSummary");
  const unreadableBox = document.getElementById("conflictUnreadableBox");
  const unreadableTitle = document.getElementById("conflictUnreadableTitle");
  const unreadableList = document.getElementById("conflictUnreadableList");
  if (!dialog || !listEl) return;

  const res = await sendBridge("getConflictReport");
  if (!res?.result?.success) {
    handleActionResponse(res);
    return;
  }

  const report = res.result.data || { totalConflictPairs: 0, totalOverlappingAssets: 0, conflicts: [], unreadableFiles: [] };
  let items = Array.isArray(report.conflicts) ? report.conflicts : [];
  if (focusModId) {
    const focused = items.filter(
      (c) =>
        c.winner?.modId?.toLowerCase() === focusModId.toLowerCase() ||
        c.overridden?.modId?.toLowerCase() === focusModId.toLowerCase()
    );
    if (focused.length > 0) {
      items = focused;
    }
  }

  if (summaryEl) {
    summaryEl.textContent = items.length > 0
      ? `${t("conflictBarFound", { pairs: report.totalConflictPairs })}${t("conflictBarFoundSub", { assets: report.totalOverlappingAssets })}`
      : t("conflictNoItems");
  }

  listEl.replaceChildren();
  const gameRunning = Boolean(snapshot?.gameRunning);

  if (items.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty-box";
    const p = document.createElement("p");
    p.textContent = t("conflictNoItems");
    empty.appendChild(p);
    listEl.appendChild(empty);
  } else {
    const highItems = items.filter((c) => c.severity !== "low");
    const lowItems = items.filter((c) => c.severity === "low");

    const buildConflictCard = (item) => {
      const card = document.createElement("div");
      card.className = "conflict-pair-card";
      return card;
    };

    const appendConflictCard = (container, item) => {
      const card = buildConflictCard(item);

      const grid = document.createElement("div");
      grid.className = "conflict-pair-grid";

      const buildSide = (modRef, isWinner) => {
        const side = document.createElement("div");
        side.className = `conflict-side ${isWinner ? "is-winner" : "is-loser"}`;

        const badge = document.createElement("span");
        badge.className = `conflict-role-badge ${isWinner ? "is-winner" : "is-loser"}`;
        badge.textContent = t(isWinner ? "conflictWinnerBadge" : "conflictLoserBadge");

        const name = document.createElement("div");
        name.className = "conflict-side-name";
        name.textContent = modRef?.displayName || "—";

        const raw = document.createElement("div");
        raw.className = "conflict-side-raw";
        const chunkTag = modRef?.pakChunkOrder != null ? `#${modRef.pakChunkOrder} · ` : "";
        raw.textContent = `${chunkTag}${modRef?.rawName || ""}`;

        side.append(badge, name, raw);
        return side;
      };

      grid.append(buildSide(item.winner, true), buildSide(item.overridden, false));
      card.appendChild(grid);

      const foot = document.createElement("div");
      foot.className = "conflict-pair-foot";

      const details = document.createElement("details");
      details.className = "conflict-details";
      const summary = document.createElement("summary");
      summary.textContent = t("conflictFilesToggle", { count: item.totalOverlappingFiles });
      details.appendChild(summary);

      const ul = document.createElement("ul");
      ul.className = "conflict-paths-list";
      const samples = Array.isArray(item.sampleOverlappingPaths) ? item.sampleOverlappingPaths : [];
      for (const p of samples) {
        const li = document.createElement("li");
        li.textContent = p;
        ul.appendChild(li);
      }
      details.appendChild(ul);

      if (item.totalOverlappingFiles > samples.length) {
        const note = document.createElement("p");
        note.className = "conflict-truncated-note";
        note.textContent = t("conflictTruncatedNote", {
          shown: samples.length,
          total: item.totalOverlappingFiles
        });
        details.appendChild(note);
      }

      foot.appendChild(details);

      if (!gameRunning && item.overridden?.modId && item.overridden.bucket !== "modIoPaksActive") {
        const actionGroup = document.createElement("div");
        actionGroup.className = "toolbar-group";

        if (item.winner?.modId && item.winner.bucket !== "modIoPaksActive") {
          const prioBtn = document.createElement("button");
          prioBtn.type = "button";
          prioBtn.className = "btn btn-autumn btn-sm";
          prioBtn.textContent = t("btnPrioritizeMod");
          prioBtn.addEventListener("click", async () => {
            const pRes = await sendBridge("prioritizeModOver", {
              winnerModId: item.overridden.modId,
              loserModId: item.winner.modId
            });
            handleActionResponse(pRes);
            if (pRes?.result?.success) {
              await openConflictModal(null);
            }
          });
          actionGroup.appendChild(prioBtn);
        }

        const disableBtn = document.createElement("button");
        disableBtn.type = "button";
        disableBtn.className = "btn btn-outline btn-sm";
        disableBtn.textContent = t("conflictDisableLoser");
        disableBtn.addEventListener("click", async () => {
          const togRes = await sendBridge("toggleMod", { modId: item.overridden.modId, enable: false });
          handleActionResponse(togRes);
          if (togRes?.result?.success) {
            await openConflictModal(focusModId);
          }
        });
        actionGroup.appendChild(disableBtn);
        foot.appendChild(actionGroup);
      }

      card.appendChild(foot);
      container.appendChild(card);
    };

    for (const item of highItems) {
      appendConflictCard(listEl, item);
    }

    if (lowItems.length > 0) {
      const lowDetails = document.createElement("details");
      lowDetails.className = "conflict-details";
      lowDetails.style.marginTop = "10px";
      const lowSummary = document.createElement("summary");
      lowSummary.textContent = t("conflictLowGroupTitle", { count: lowItems.length });
      lowDetails.appendChild(lowSummary);
      const lowContainer = document.createElement("div");
      lowContainer.className = "conflict-list";
      lowContainer.style.marginTop = "8px";
      for (const item of lowItems) {
        appendConflictCard(lowContainer, item);
      }
      lowDetails.appendChild(lowContainer);
      listEl.appendChild(lowDetails);
    }
  }

  const unreadable = Array.isArray(report.unreadableFiles) ? report.unreadableFiles : [];
  if (unreadableBox && unreadableTitle && unreadableList) {
    if (unreadable.length > 0) {
      unreadableBox.hidden = false;
      unreadableTitle.textContent = t("conflictUnreadableTitle", { count: unreadable.length });
      unreadableList.replaceChildren();
      const statusMap = {
        encrypted: "conflictStatusEncrypted",
        unsupported: "conflictStatusUnsupported",
        corrupt: "conflictStatusCorrupt"
      };
      for (const u of unreadable) {
        const li = document.createElement("li");
        const statusLabel = t(statusMap[u.status] || "conflictStatusCorrupt");
        li.textContent = `${u.modName} (${u.fileName}) — ${statusLabel}`;
        unreadableList.appendChild(li);
      }
    } else {
      unreadableBox.hidden = true;
    }
  }

  if (!dialog.open) {
    dialog.showModal();
  }
}

async function openCrashDoctorModal() {
  const dialog = document.getElementById("crashDoctorDialog");
  const cleanBox = document.getElementById("crashCleanBox");
  const dataBox = document.getElementById("crashDataBox");
  const catBadge = document.getElementById("crashCategoryBadge");
  const timeEl = document.getElementById("crashTimeLabel");
  const errEl = document.getElementById("crashErrorSummary");
  const recEl = document.getElementById("crashRecommendationBox");
  const suspectsEl = document.getElementById("crashSuspectsList");
  const snippetEl = document.getElementById("crashLogSnippetList");
  const dx11Btn = document.getElementById("btnSwitchDx11Crash");
  if (!dialog) return;

  const res = await sendBridge("analyzeLatestCrash");
  if (!res?.result?.success) {
    handleActionResponse(res);
    return;
  }

  const report = res.result.data;
  if (!report || !report.hasCrashData) {
    if (cleanBox) cleanBox.hidden = false;
    if (dataBox) dataBox.hidden = true;
    if (dx11Btn) dx11Btn.hidden = true;
  } else {
    if (cleanBox) cleanBox.hidden = true;
    if (dataBox) dataBox.hidden = false;

    const catKeyMap = {
      modAsset: "crashCatModAsset",
      outdatedPak: "crashCatOutdatedPak",
      ue4ssLua: "crashCatUe4ssLua",
      gpuDirectX: "crashCatGpuDirectX",
      unknown: "crashCatUnknown"
    };
    if (catBadge) catBadge.textContent = t(catKeyMap[report.category] || "crashCatUnknown");
    if (timeEl) {
      timeEl.textContent = report.crashTimeUtc
        ? new Date(report.crashTimeUtc).toLocaleString()
        : "";
    }
    const plainErrKeyMap = {
      modAsset: "crashPlainModAsset",
      outdatedPak: "crashPlainOutdatedPak",
      ue4ssLua: "crashPlainUe4ssLua",
      gpuDirectX: "crashPlainGpuDirectX",
      unknown: "crashPlainUnknown"
    };
    if (errEl) {
      errEl.classList.remove("mono-code");
      errEl.textContent = t(plainErrKeyMap[report.category] || "crashPlainUnknown");
    }
    if (recEl) recEl.textContent = report.recommendation || "";
    if (dx11Btn) dx11Btn.hidden = report.category !== "gpuDirectX";

    if (suspectsEl) {
      suspectsEl.replaceChildren();
      const gameRunning = Boolean(snapshot?.gameRunning);
      for (const s of (report.suspectMods || [])) {
        const card = document.createElement("div");
        card.className = "crash-suspect-card";

        const left = document.createElement("div");
        left.style.minWidth = "0";
        const head = document.createElement("div");
        head.className = "vosien-title-row";
        const name = document.createElement("strong");
        name.textContent = s.displayName || s.modId;
        const conf = document.createElement("span");
        conf.className = `crash-conf-badge ${s.confidence === "high" ? "is-high" : "is-medium"}`;
        conf.textContent = t(s.confidence === "high" ? "crashConfHigh" : "crashConfMedium");
        head.append(name, conf);

        const reason = document.createElement("div");
        reason.className = "mod-raw";
        reason.style.marginLeft = "0";
        const matchedStr = Array.isArray(s.matchedPaths) && s.matchedPaths.length > 0
          ? ` (${s.matchedPaths.join(", ")})`
          : "";
        reason.textContent = `${s.reason || ""}${matchedStr}`;
        left.append(head, reason);

        card.appendChild(left);

        if (!gameRunning && s.modId) {
          const disBtn = document.createElement("button");
          disBtn.type = "button";
          disBtn.className = "btn btn-outline btn-sm";
          disBtn.textContent = t("crashDisableSuspect");
          disBtn.addEventListener("click", async () => {
            const action = s.isUe4ssMod ? "setVosienModEnabled" : "toggleMod";
            const payload = s.isUe4ssMod
              ? { modId: s.modId, enabled: false }
              : { modId: s.modId, enable: false };
            const tRes = await sendBridge(action, payload);
            handleActionResponse(tRes);
            if (tRes?.result?.success) {
              await openCrashDoctorModal();
            }
          });
          card.appendChild(disBtn);
        }

        suspectsEl.appendChild(card);
      }
    }

    if (snippetEl) {
      snippetEl.replaceChildren();
      for (const line of (report.logSnippet || [])) {
        const li = document.createElement("li");
        li.textContent = line;
        snippetEl.appendChild(li);
      }
    }
  }

  if (!dialog.open) {
    dialog.showModal();
  }
}

function initVosienTooltip() {
  const tip = document.getElementById("vosienTooltip");
  if (!tip || tip.dataset.bound === "1") return;
  tip.dataset.bound = "1";

  let activeTarget = null;

  const positionTooltip = (anchor) => {
    const rect = anchor.getBoundingClientRect();
    tip.style.left = "0px";
    tip.style.top = "0px";
    tip.classList.add("is-visible");
    tip.setAttribute("aria-hidden", "false");
    const tipRect = tip.getBoundingClientRect();
    const margin = 8;
    let left = rect.left + (rect.width - tipRect.width) / 2;
    left = Math.max(margin, Math.min(left, window.innerWidth - tipRect.width - margin));
    let top = rect.bottom + margin;
    if (top + tipRect.height > window.innerHeight - margin) {
      top = Math.max(margin, rect.top - tipRect.height - margin);
    }
    tip.style.left = `${Math.round(left)}px`;
    tip.style.top = `${Math.round(top)}px`;
  };

  const hide = () => {
    activeTarget = null;
    tip.classList.remove("is-visible");
    tip.setAttribute("aria-hidden", "true");
  };

  const showFor = (target) => {
    const ttTitle = target?.dataset?.tooltipTitle || "";
    const ttBody = target?.dataset?.tooltipBody || "";
    const simpleTip = (target?.getAttribute?.("data-tooltip") || "").trim();

    if (!ttTitle && !ttBody) {
      if (!simpleTip) {
        hide();
        return;
      }
      if (target.classList.contains("vosien-desc-single") && target.scrollWidth <= target.clientWidth + 1) {
        hide();
        return;
      }
      activeTarget = target;
      tip.textContent = simpleTip;
      positionTooltip(target);
      return;
    }

    activeTarget = target;
    tip.replaceChildren();
    if (ttTitle) {
      const tEl = document.createElement("div");
      tEl.className = "vosien-tooltip-title";
      tEl.textContent = ttTitle;
      tip.appendChild(tEl);
    }
    if (ttBody) {
      const bEl = document.createElement("div");
      bEl.className = "vosien-tooltip-body";
      bEl.textContent = ttBody;
      tip.appendChild(bEl);
    }
    positionTooltip(target);
  };

  const selector = "[data-tooltip], [data-tooltip-body], [data-tooltip-title]";
  document.addEventListener("mouseover", (e) => {
    const el = e.target?.closest?.(selector);
    if (el) showFor(el);
  });
  document.addEventListener("mouseout", (e) => {
    if (!activeTarget) return;
    const rel = e.relatedTarget?.closest?.(selector);
    if (rel !== activeTarget) hide();
  });
  document.addEventListener("focusin", (e) => {
    const el = e.target?.closest?.(selector);
    if (el) showFor(el);
  });
  document.addEventListener("focusout", () => hide());
  window.addEventListener("scroll", hide, { capture: true, passive: true });
}

try {
  initVosienTooltip();
} catch (err) {
  console.error("initVosienTooltip failed:", err);
}

try {
  init();
} catch (err) {
  console.error("init failed:", err);
}
