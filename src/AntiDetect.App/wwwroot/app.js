(() => {
  const isWebView = !!(window.chrome && window.chrome.webview);
  const pending = new Map();
  let reqSeq = 1;

  const state = {
    brand: {},
    logoDataUri: "",
    settings: {},
    profiles: [],
    proxies: [],
    runningIds: new Set(),
    selectedIds: new Set(),
    engineAvailable: false,
    resolvedEnginePath: "",
    storageRoot: "",
    brandFilePath: ""
  };

  function callHost(action, payload = {}) {
    if (!isWebView) {
      return Promise.resolve(mockHost(action, payload));
    }
    return new Promise((resolve, reject) => {
      const id = String(reqSeq++);
      pending.set(id, { resolve, reject });
      window.chrome.webview.postMessage({ id, action, payload });
    });
  }

  function mockHost(action, payload) {
    if (action === "getInitState") {
      return {
        brand: {
          appName: "AntiDetect", shortName: "AD", tagline: "Isolated Browser Manager",
          appVersion: "1.0.0", dataFolderName: "AntiDetect",
          accentColor: "#8b5cf6", accentHover: "#7c3aed",
          bgPrimary: "#111318", bgSecondary: "#171a21", bgSurface: "#1e222b", borderColor: "#2a2f3a",
          planBadge: "PRO", supportUrl: "", websiteUrl: "", manifestUrl: ""
        },
        logoDataUri: "",
        settings: { enginePath: "G:\\FingerprintChromium\\chrome.exe", defaultStartUrl: "https://browserleaks.com/ip", defaultTimezone: "America/New_York", defaultLanguage: "en-US", enableCdpPort: true, autoCheckUpdates: true },
        profiles: [],
        proxies: [],
        runningIds: [],
        engineAvailable: false,
        resolvedEnginePath: "G:\\FingerprintChromium\\chrome.exe",
        storageRoot: "%LOCALAPPDATA%\\AntiDetect",
        brandFilePath: "brand/brand.json"
      };
    }
    return payload;
  }

  if (isWebView) {
    window.chrome.webview.addEventListener("message", (event) => {
      const msg = event.data;
      if (!msg) return;
      if (msg.type === "response" && msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.ok) resolve(msg.data);
        else reject(new Error(msg.error || "Unknown error"));
      } else if (msg.type === "event" && msg.name === "profileState") {
        const { profileId, running } = msg.data || {};
        if (running) state.runningIds.add(profileId);
        else state.runningIds.delete(profileId);
        renderProfiles();
      }
    });
  }

  const $ = (id) => document.getElementById(id);

  function toast(message, kind = "info") {
    const el = document.createElement("div");
    el.className = `toast ${kind}`;
    el.textContent = message;
    $("toastContainer").appendChild(el);
    setTimeout(() => el.remove(), 3500);
  }

  function applyBrandTheme() {
    const b = state.brand || {};
    const r = document.documentElement.style;
    if (b.accentColor) r.setProperty("--accent", b.accentColor);
    if (b.accentHover) r.setProperty("--accent-hover", b.accentHover);
    if (b.bgPrimary) r.setProperty("--bg-primary", b.bgPrimary);
    if (b.bgSecondary) r.setProperty("--bg-secondary", b.bgSecondary);
    if (b.bgSurface) r.setProperty("--bg-surface", b.bgSurface);
    if (b.borderColor) r.setProperty("--border", b.borderColor);

    document.title = b.appName || "AntiDetect";
    $("brandName").textContent = b.appName || "AntiDetect";
    $("planBadge").textContent = b.planBadge || "";
    $("planBadge").style.display = b.planBadge ? "inline-block" : "none";
    $("brandVersion").textContent = `v${b.appVersion || "1.0.0"}`;

    const logoBox = $("brandLogo");
    if (state.logoDataUri) {
      logoBox.innerHTML = `<img src="${state.logoDataUri}" alt="logo" />`;
    } else {
      logoBox.textContent = (b.shortName || b.appName || "AD").slice(0, 2).toUpperCase();
    }

    const powered = $("poweredByText");
    if (b.showPoweredBy && b.poweredByText) {
      powered.textContent = b.poweredByText;
      powered.style.display = "block";
    } else {
      powered.style.display = "none";
    }
  }

  function renderEngineStatus() {
    const pill = $("engineStatusPill");
    const txt = $("engineStatusText");
    const banner = $("engineBanner");
    if (state.engineAvailable) {
      pill.className = "engine-pill ok";
      txt.textContent = "Engine ready";
      banner.style.display = "none";
    } else {
      pill.className = "engine-pill err";
      txt.textContent = "Engine missing";
      banner.style.display = "flex";
      $("engineBannerPath").textContent = ` ${state.resolvedEnginePath}`;
    }
  }

  function getProxyLabel(p) {
    if (p.proxyOverride) return p.proxyOverride;
    if (!p.proxyId) return "No proxy";
    const px = state.proxies.find((x) => x.id === p.proxyId);
    return px ? `${px.protocol.toUpperCase()} · ${px.host}:${px.port}` : "No proxy";
  }

  function osBadgeLabel(platform) {
    if (platform === "macos") return "MAC";
    if (platform === "linux") return "LNX";
    return "WIN";
  }

  function escapeHtml(str) {
    return String(str || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function renderProfiles() {
    const q = ($("searchInput").value || "").trim().toLowerCase();
    const filter = $("statusFilter").value;
    const tbody = $("profilesTbody");

    $("navProfileCount").textContent = state.profiles.length;

    const list = state.profiles.filter((p) => {
      const running = state.runningIds.has(p.id);
      if (filter === "running" && !running) return false;
      if (filter === "ready" && running) return false;
      if (!q) return true;
      const hay = `${p.name} ${p.notes} ${(p.tags || []).join(" ")} ${p.country}`.toLowerCase();
      return hay.includes(q);
    });

    if (list.length === 0) {
      tbody.innerHTML = "";
      $("profilesEmpty").style.display = "block";
    } else {
      $("profilesEmpty").style.display = "none";
      tbody.innerHTML = list.map((p) => {
        const running = state.runningIds.has(p.id);
        const checked = state.selectedIds.has(p.id) ? "checked" : "";
        const tagsHtml = (p.tags || []).filter(Boolean).slice(0, 3)
          .map((t) => `<span class="tag-chip">${escapeHtml(t)}</span>`).join("");
        return `
          <tr data-id="${escapeHtml(p.id)}">
            <td class="col-check"><input type="checkbox" class="row-check" data-id="${escapeHtml(p.id)}" ${checked} /></td>
            <td>
              <div class="profile-name-cell">
                <span class="os-badge">${osBadgeLabel(p.platform)}</span>
                <div>
                  <div class="profile-title">${escapeHtml(p.name)}</div>
                  <div class="profile-sub">${escapeHtml(p.browserBrand)} · seed ${p.seed}</div>
                </div>
              </div>
            </td>
            <td>
              <span class="status-pill ${running ? "running" : ""}">
                <span class="sdot"></span>${running ? "Running" : "Ready"}
              </span>
            </td>
            <td>${escapeHtml(getProxyLabel(p))}</td>
            <td>${tagsHtml || '<span class="profile-sub">—</span>'}</td>
            <td class="notes-cell" title="${escapeHtml(p.notes)}">${escapeHtml(p.notes) || "—"}</td>
            <td>${escapeHtml(p.country || "US")} · ${escapeHtml(p.language || "en-US")}</td>
            <td class="col-actions">
              <div class="row-actions">
                <button class="btn btn-sm ${running ? "btn-stop" : "btn-success"}" data-action="${running ? "stop" : "start"}" data-id="${escapeHtml(p.id)}">
                  ${running ? "Stop" : "Start"}
                </button>
                <button class="btn btn-sm btn-ghost" data-action="edit" data-id="${escapeHtml(p.id)}" title="Edit">Edit</button>
                <button class="btn btn-sm btn-ghost" data-action="duplicate" data-id="${escapeHtml(p.id)}" title="Duplicate">Copy</button>
                <button class="btn btn-sm btn-ghost" data-action="folder" data-id="${escapeHtml(p.id)}" title="Open data folder">Dir</button>
                <button class="btn btn-sm btn-ghost" data-action="delete" data-id="${escapeHtml(p.id)}" title="Delete">Del</button>
              </div>
            </td>
          </tr>
        `;
      }).join("");
    }

    updateBulkBar();
  }

  function renderProxies() {
    const tbody = $("proxiesTbody");
    $("navProxyCount").textContent = state.proxies.length;
    if (state.proxies.length === 0) {
      tbody.innerHTML = "";
      $("proxiesEmpty").style.display = "block";
      return;
    }
    $("proxiesEmpty").style.display = "none";
    tbody.innerHTML = state.proxies.map((px) => `
      <tr>
        <td><strong>${escapeHtml(px.name || px.host)}</strong></td>
        <td>${escapeHtml((px.protocol || "http").toUpperCase())}</td>
        <td>${escapeHtml(px.host)}:${px.port}</td>
        <td>${px.username ? escapeHtml(px.username) : '<span class="profile-sub">None</span>'}</td>
        <td>${escapeHtml(px.country || "—")}</td>
        <td class="col-actions">
          <button class="btn btn-sm btn-ghost" data-px-delete="${escapeHtml(px.id)}">Delete</button>
        </td>
      </tr>
    `).join("");
  }

  function updateBulkBar() {
    const count = state.selectedIds.size;
    $("bulkBar").style.display = count > 0 ? "flex" : "none";
    $("bulkCount").textContent = count;
  }

  function populateProxySelect(selectedId) {
    const sel = $("pProxyId");
    sel.innerHTML = `<option value="">No proxy (Direct)</option>` +
      state.proxies.map((px) =>
        `<option value="${escapeHtml(px.id)}">${escapeHtml(px.name || px.host)} (${escapeHtml(px.protocol)}://${escapeHtml(px.host)}:${px.port})</option>`
      ).join("");
    sel.value = selectedId || "";
  }

  function openProfileModal(profile = null) {
    const isEdit = !!profile;
    $("profileModalTitle").textContent = isEdit ? "Edit Profile" : "Create Profile";
    $("pId").value = profile ? profile.id : "";
    $("pName").value = profile ? profile.name : `Profile #${state.profiles.length + 1}`;
    $("pPlatform").value = profile ? profile.platform : "windows";
    $("pBrand").value = profile ? profile.browserBrand : "Chrome";
    populateProxySelect(profile ? profile.proxyId : "");
    $("pProxyOverride").value = profile ? (profile.proxyOverride || "") : "";
    $("pTimezone").value = profile ? profile.timezone : (state.settings.defaultTimezone || "America/New_York");
    $("pLanguage").value = profile ? profile.language : (state.settings.defaultLanguage || "en-US");
    $("pCountry").value = profile ? profile.country : "US";
    $("pCpuCores").value = profile ? (profile.cpuCores || 8) : 8;
    $("pSeed").value = profile ? profile.seed : Math.floor(10000 + Math.random() * 900000000);
    $("pStartUrl").value = profile ? (profile.startUrl || "") : (state.settings.defaultStartUrl || "https://browserleaks.com/ip");
    $("pTags").value = profile ? (profile.tags || []).join(", ") : "";
    $("pNotes").value = profile ? (profile.notes || "") : "";
    $("profileModal").style.display = "flex";
  }

  function closeProfileModal() {
    $("profileModal").style.display = "none";
  }

  function fillSettingsForm() {
    const s = state.settings || {};
    $("sEnginePath").value = s.enginePath || "";
    $("sDefaultStartUrl").value = s.defaultStartUrl || "";
    $("sDefaultTimezone").value = s.defaultTimezone || "";
    $("sDefaultLanguage").value = s.defaultLanguage || "";
    $("sEnableCdp").checked = s.enableCdpPort !== false;
    $("sManifestUrl").value = s.manifestUrl || "";
    $("sAutoCheckUpdates").checked = s.autoCheckUpdates !== false;
    $("storageRootText").textContent = state.storageRoot || "";
  }

  function fillBrandForm() {
    const b = state.brand || {};
    $("bAppName").value = b.appName || "";
    $("bShortName").value = b.shortName || "";
    $("bTagline").value = b.tagline || "";
    $("bPlanBadge").value = b.planBadge || "";
    $("bVersion").value = b.appVersion || "1.0.0";
    $("bDataFolder").value = b.dataFolderName || "AntiDetect";
    $("bManifestUrl").value = b.manifestUrl || "";
    $("bSupportUrl").value = b.supportUrl || "";
    $("bWebsiteUrl").value = b.websiteUrl || "";
    $("bAccentColor").value = b.accentColor || "#8b5cf6";
    $("bAccentHover").value = b.accentHover || "#7c3aed";
    $("bBgPrimary").value = b.bgPrimary || "#111318";
    $("bBgSecondary").value = b.bgSecondary || "#171a21";
    $("bBgSurface").value = b.bgSurface || "#1e222b";
    $("bBorderColor").value = b.borderColor || "#2a2f3a";
    $("brandFilePathText").textContent = state.brandFilePath || "";
  }

  function switchView(viewName) {
    document.querySelectorAll(".nav-item").forEach((b) => b.classList.toggle("active", b.dataset.view === viewName));
    document.querySelectorAll(".view").forEach((v) => v.classList.toggle("active", v.id === `view-${viewName}`));
    if (viewName === "settings") fillSettingsForm();
    if (viewName === "branding") fillBrandForm();
  }

  // Event Wiring
  document.querySelectorAll(".nav-item").forEach((btn) => {
    btn.addEventListener("click", () => switchView(btn.dataset.view));
  });

  $("searchInput").addEventListener("input", renderProfiles);
  $("statusFilter").addEventListener("change", renderProfiles);
  $("btnCreateProfile").addEventListener("click", () => openProfileModal());
  $("btnEmptyCreate").addEventListener("click", () => openProfileModal());
  $("btnCloseProfileModal").addEventListener("click", closeProfileModal);
  $("btnCancelProfile").addEventListener("click", closeProfileModal);
  $("btnRandomSeed").addEventListener("click", () => {
    $("pSeed").value = Math.floor(10000 + Math.random() * 900000000);
  });

  $("btnSaveProfile").addEventListener("click", async () => {
    const profile = {
      id: $("pId").value || undefined,
      name: $("pName").value.trim() || "New Profile",
      platform: $("pPlatform").value,
      browserBrand: $("pBrand").value,
      proxyId: $("pProxyId").value || null,
      proxyOverride: $("pProxyOverride").value.trim(),
      timezone: $("pTimezone").value.trim() || "America/New_York",
      language: $("pLanguage").value.trim() || "en-US",
      country: $("pCountry").value.trim().toUpperCase() || "US",
      cpuCores: Number($("pCpuCores").value) || 8,
      seed: Number($("pSeed").value) || Math.floor(10000 + Math.random() * 900000000),
      startUrl: $("pStartUrl").value.trim(),
      tags: $("pTags").value.split(",").map((t) => t.trim()).filter(Boolean),
      notes: $("pNotes").value.trim()
    };
    try {
      const res = await callHost("saveProfile", profile);
      state.profiles = res.profiles || state.profiles;
      closeProfileModal();
      renderProfiles();
      toast("Profile saved", "success");
    } catch (err) {
      toast(err.message, "error");
    }
  });

  $("profilesTbody").addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-action]");
    if (!btn) return;
    const id = btn.dataset.id;
    const action = btn.dataset.action;
    try {
      if (action === "start") {
        const res = await callHost("launchProfile", { id });
        state.runningIds.add(id);
        renderProfiles();
        toast(`Profile launched (CDP: ${res.debugPort || "off"})`, "success");
      } else if (action === "stop") {
        await callHost("stopProfile", { id });
        state.runningIds.delete(id);
        renderProfiles();
        toast("Profile stopped", "info");
      } else if (action === "edit") {
        const p = state.profiles.find((x) => x.id === id);
        if (p) openProfileModal(p);
      } else if (action === "duplicate") {
        const res = await callHost("duplicateProfile", { id });
        state.profiles = res.profiles;
        renderProfiles();
        toast("Profile duplicated", "success");
      } else if (action === "folder") {
        await callHost("openFolder", { kind: "profile", profileId: id });
      } else if (action === "delete") {
        const res = await callHost("deleteProfile", { id });
        state.profiles = res.profiles;
        state.selectedIds.delete(id);
        renderProfiles();
        toast("Profile deleted", "info");
      }
    } catch (err) {
      toast(err.message, "error");
    }
  });

  $("profilesTbody").addEventListener("change", (e) => {
    if (!e.target.classList.contains("row-check")) return;
    const id = e.target.dataset.id;
    if (e.target.checked) state.selectedIds.add(id);
    else state.selectedIds.delete(id);
    updateBulkBar();
  });

  $("checkAll").addEventListener("change", (e) => {
    if (e.target.checked) state.profiles.forEach((p) => state.selectedIds.add(p.id));
    else state.selectedIds.clear();
    renderProfiles();
  });

  $("btnBulkStart").addEventListener("click", async () => {
    for (const id of state.selectedIds) {
      try {
        await callHost("launchProfile", { id });
        state.runningIds.add(id);
      } catch (err) { toast(err.message, "error"); }
    }
    renderProfiles();
  });

  $("btnBulkStop").addEventListener("click", async () => {
    for (const id of state.selectedIds) {
      await callHost("stopProfile", { id });
      state.runningIds.delete(id);
    }
    renderProfiles();
  });

  $("btnBulkDelete").addEventListener("click", async () => {
    const ids = Array.from(state.selectedIds);
    const res = await callHost("bulkDeleteProfiles", { ids });
    state.profiles = res.profiles;
    state.selectedIds.clear();
    renderProfiles();
    toast(`${ids.length} profiles deleted`, "info");
  });

  // Proxies
  const openProxyModal = () => {
    $("pxId").value = "";
    $("pxName").value = "";
    $("pxProtocol").value = "http";
    $("pxCountry").value = "US";
    $("pxHost").value = "";
    $("pxPort").value = "8080";
    $("pxUser").value = "";
    $("pxPass").value = "";
    $("proxyModal").style.display = "flex";
  };
  $("btnAddProxy").addEventListener("click", openProxyModal);
  $("btnEmptyAddProxy").addEventListener("click", openProxyModal);
  $("btnCloseProxyModal").addEventListener("click", () => ($("proxyModal").style.display = "none"));
  $("btnCancelProxy").addEventListener("click", () => ($("proxyModal").style.display = "none"));

  $("btnSaveProxy").addEventListener("click", async () => {
    const proxy = {
      id: $("pxId").value || undefined,
      name: $("pxName").value.trim(),
      protocol: $("pxProtocol").value,
      country: $("pxCountry").value.trim().toUpperCase(),
      host: $("pxHost").value.trim(),
      port: Number($("pxPort").value) || 8080,
      username: $("pxUser").value.trim(),
      password: $("pxPass").value
    };
    if (!proxy.host) return toast("Proxy host is required", "error");
    try {
      const res = await callHost("saveProxy", proxy);
      state.proxies = res.proxies;
      $("proxyModal").style.display = "none";
      renderProxies();
      renderProfiles();
      toast("Proxy saved", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  $("proxiesTbody").addEventListener("click", async (e) => {
    const id = e.target.dataset.pxDelete;
    if (!id) return;
    const res = await callHost("deleteProxy", { id });
    state.proxies = res.proxies;
    renderProxies();
    renderProfiles();
  });

  // Settings
  $("btnBrowseEngine").addEventListener("click", async () => {
    const res = await callHost("browseEngine");
    if (res && res.path) $("sEnginePath").value = res.path;
  });
  $("btnSaveSettings").addEventListener("click", async () => {
    const s = {
      enginePath: $("sEnginePath").value.trim(),
      defaultStartUrl: $("sDefaultStartUrl").value.trim(),
      defaultTimezone: $("sDefaultTimezone").value.trim(),
      defaultLanguage: $("sDefaultLanguage").value.trim(),
      enableCdpPort: $("sEnableCdp").checked,
      manifestUrl: $("sManifestUrl").value.trim(),
      autoCheckUpdates: $("sAutoCheckUpdates").checked
    };
    try {
      const res = await callHost("saveSettings", s);
      state.settings = res.settings;
      state.engineAvailable = res.engineAvailable;
      state.resolvedEnginePath = res.resolvedEnginePath;
      renderEngineStatus();
      toast("Settings saved", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  // White-label branding
  $("btnSaveBrand").addEventListener("click", async () => {
    const updated = {
      ...state.brand,
      appName: $("bAppName").value.trim() || "AntiDetect",
      shortName: $("bShortName").value.trim() || "AD",
      tagline: $("bTagline").value.trim(),
      planBadge: $("bPlanBadge").value.trim(),
      appVersion: $("bVersion").value.trim() || "1.0.0",
      dataFolderName: $("bDataFolder").value.trim() || "AntiDetect",
      manifestUrl: $("bManifestUrl").value.trim(),
      supportUrl: $("bSupportUrl").value.trim(),
      websiteUrl: $("bWebsiteUrl").value.trim(),
      accentColor: $("bAccentColor").value,
      accentHover: $("bAccentHover").value,
      bgPrimary: $("bBgPrimary").value,
      bgSecondary: $("bBgSecondary").value,
      bgSurface: $("bBgSurface").value,
      borderColor: $("bBorderColor").value
    };
    try {
      const res = await callHost("saveBrand", updated);
      state.brand = res.brand;
      state.logoDataUri = res.logoDataUri;
      applyBrandTheme();
      toast("Brand updated & applied!", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  $("btnOpenBrandFolder").addEventListener("click", () => callHost("openFolder", { kind: "brand" }));
  $("btnOpenProfilesFolder").addEventListener("click", () => callHost("openFolder", { kind: "profiles" }));
  $("btnOpenRootFolder").addEventListener("click", () => callHost("openFolder", { kind: "root" }));
  $("btnOpenEngineFolder").addEventListener("click", () => callHost("openFolder", { kind: "engine" }));
  $("btnFixEngine").addEventListener("click", () => switchView("settings"));
  $("btnCheckUpdates").addEventListener("click", async () => {
    const res = await callHost("checkUpdates");
    toast(res.message || `Up to date (v${res.currentVersion})`, "info");
  });

  async function init() {
    try {
      const data = await callHost("getInitState");
      state.brand = data.brand || {};
      state.logoDataUri = data.logoDataUri || "";
      state.settings = data.settings || {};
      state.profiles = data.profiles || [];
      state.proxies = data.proxies || [];
      state.runningIds = new Set(data.runningIds || []);
      state.engineAvailable = !!data.engineAvailable;
      state.resolvedEnginePath = data.resolvedEnginePath || "";
      state.storageRoot = data.storageRoot || "";
      state.brandFilePath = data.brandFilePath || "";

      applyBrandTheme();
      renderEngineStatus();
      renderProfiles();
      renderProxies();
    } catch (err) {
      toast("Failed to load app state: " + err.message, "error");
    }
  }

  init();
})();
