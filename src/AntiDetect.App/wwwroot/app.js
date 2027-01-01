(() => {
  // Prevent mouse-wheel scroll from changing a FOCUSED number input without blocking drawer scroll
  document.addEventListener("wheel", (e) => {
    const t = e.target;
    if (t && t.tagName === "INPUT" && t.type === "number" && document.activeElement === t) {
      t.blur();
    }
  }, { passive: true });

  const isWebView = !!(window.chrome && window.chrome.webview);
  const pending = new Map();
  let reqSeq = 1;

  const state = {
    brand: {},
    logoDataUri: "",
    settings: {},
    profiles: [],
    proxies: [],
    proxyTestResults: {},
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

  async function withBtnSpinner(btn, loadingText, fn) {
    if (!btn) return await fn();
    if (btn.disabled) return;
    const origHtml = btn.innerHTML;
    btn.disabled = true;
    btn.classList.add("is-loading");
    btn.innerHTML = `<span class="btn-spinner"></span><span>${escapeHtml(loadingText)}</span>`;
    try {
      return await fn();
    } finally {
      btn.disabled = false;
      btn.classList.remove("is-loading");
      btn.innerHTML = origHtml;
    }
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
      } else if (msg.type === "event" && msg.name === "syncStatus") {
        const { state: s, message } = msg.data || {};
        if (message) {
          toast(message, s === "done" ? "success" : s === "error" ? "error" : "info");
        }
      } else if (msg.type === "event" && msg.name === "updateProgress") {
        const { percent, status } = msg.data || {};
        const banner = $("progressBanner");
        if ($("engineSetupGate").style.display === "flex") {
          $("setupProgressText").textContent = status || "Working...";
          if (typeof percent === "number" && percent >= 0) {
            $("setupProgressPct").textContent = `${percent}%`;
            $("setupProgressFill").style.width = `${percent}%`;
          }
          return;
        }
        banner.style.display = "flex";
        $("progressText").textContent = status || "Working...";
        $("btnRetryDownload").style.display = "none";
        if (typeof percent === "number" && percent >= 0) {
          $("progressPct").textContent = `${percent}%`;
          $("progressFill").style.width = `${percent}%`;
        }
        if (percent >= 100) {
          setTimeout(() => { banner.style.display = "none"; }, 2200);
        }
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

  function buildProfileProxyOptionsHtml(selectedId) {
    const cur = selectedId || "";
    return `<option value=""${!cur ? " selected" : ""}>No proxy (Direct)</option>` +
      (state.proxies || []).map((px) => {
        const isWg = String(px.protocol || "").toLowerCase() === "wireguard";
        const cName = getCountryFullName(px.country);
        const baseName = px.name || cName || px.host || "Proxy";
        const needCountry = cName && !baseName.toLowerCase().includes(cName.toLowerCase());
        const label = isWg
          ? `${baseName}${needCountry ? " · " + cName : ""} (Surfshark)`
          : `${baseName}${needCountry ? " · " + cName : ""} (${String(px.protocol || "http").toUpperCase()})`;
        return `<option value="${escapeHtml(px.id)}"${px.id === cur ? " selected" : ""}>${escapeHtml(label)}</option>`;
      }).join("");
  }

  function getProxyLabel(p) {
    if (p.proxyOverride) return p.proxyOverride;
    if (!p.proxyId) return "No proxy";
    const px = state.proxies.find((x) => x.id === p.proxyId);
    if (!px) return "No proxy";
    if (String(px.protocol || "").toLowerCase() === "wireguard") {
      return `${px.name || getCountryFullName(px.country) || "WireGuard"} (Surfshark)`;
    }
    return `${px.name || px.host} (${String(px.protocol || "http").toUpperCase()})`;
  }

  function osIconSvg(platform) {
    if (platform === "macos") {
      return `<svg viewBox="0 0 24 24" fill="currentColor" width="13" height="13"><path d="M16.365 1.43c0 1.14-.493 2.27-1.177 3.08-.744.9-1.99 1.57-2.987 1.57-.12 0-.23-.02-.3-.03-.01-.06-.04-.22-.04-.39 0-1.15.572-2.27 1.206-2.98.804-.94 2.142-1.64 3.248-1.68.03.13.05.28.05.43zm4.565 15.71c-.03.07-.463 1.58-1.518 3.12-.945 1.34-1.94 2.71-3.43 2.71-1.517 0-1.9-.88-3.63-.88-1.698 0-2.302.91-3.67.91-1.377 0-2.332-1.26-3.428-2.8-1.287-1.82-2.323-4.63-2.323-7.28 0-4.28 2.797-6.55 5.552-6.55 1.448 0 2.675.95 3.6.95.865 0 2.222-1.01 3.902-1.01.613 0 2.886.06 4.374 2.19-.13.09-2.383 1.37-2.383 4.19 0 3.26 2.854 4.42 2.955 4.45z"/></svg>`;
    }
    if (platform === "linux") {
      return `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="13" height="13"><circle cx="12" cy="12" r="9"/><path d="M8 14s1.5 2 4 2 4-2 4-2"/><circle cx="9.5" cy="10" r="1" fill="currentColor"/><circle cx="14.5" cy="10" r="1" fill="currentColor"/></svg>`;
    }
    return `<svg viewBox="0 0 24 24" fill="currentColor" width="12" height="12"><path d="M3 5.5l7.4-1v7.1H3V5.5zm8.6-1.2L21 3v8.6h-9.4V4.3zM3 12.8h7.4v7.1L3 18.9v-6.1zm8.6 0H21V21l-9.4-1.3v-6.9z"/></svg>`;
  }

  function escapeHtml(str) {
    return String(str || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function detectProfilePurpose(p) {
    const explicit = String(p.purpose || "").toLowerCase().trim();
    if (explicit) return explicit;
    const text = `${p.name || ""} ${p.accountUsername || ""} ${p.startUrl || ""} ${p.profileBookmarks || ""}`.toLowerCase();
    if (text.includes("gmail.com") || text.includes("mail.google") || text.includes("myaccount.google") || text.includes("google")) return "google";
    if (text.includes("facebook.com") || text.includes("fb.com") || text.includes("adsmanager.facebook")) return "facebook";
    if (text.includes("tiktok.com")) return "tiktok";
    if (text.includes("youtube.com")) return "youtube";
    if (text.includes("instagram.com")) return "instagram";
    return "";
  }

  function purposeBadgeHtml(p) {
    const key = detectProfilePurpose(p);
    const map = {
      google: { label: "Google", cls: "purpose-google" },
      facebook: { label: "Facebook", cls: "purpose-facebook" },
      tiktok: { label: "TikTok", cls: "purpose-tiktok" },
      youtube: { label: "YouTube", cls: "purpose-youtube" },
      instagram: { label: "Instagram", cls: "purpose-instagram" }
    };
    const info = map[key];
    if (!info) return "";
    return `<span class="purpose-badge ${info.cls}">${info.label}</span>`;
  }

  // Per-user pinned profiles (stored in localStorage, scoped by user email)
  function getPinnedStorageKey() {
    const email = (state.auth && state.auth.email ? String(state.auth.email) : "default").trim().toLowerCase();
    return `pv_pinned_profiles:${email}`;
  }
  function getPinnedIds() {
    try {
      const arr = JSON.parse(localStorage.getItem(getPinnedStorageKey()) || "[]");
      return Array.isArray(arr) ? arr : [];
    } catch { return []; }
  }
  function togglePinProfile(id) {
    const key = getPinnedStorageKey();
    const list = getPinnedIds();
    const idx = list.indexOf(id);
    if (idx >= 0) {
      list.splice(idx, 1);
      localStorage.setItem(key, JSON.stringify(list));
      return false;
    }
    list.unshift(id);
    localStorage.setItem(key, JSON.stringify(list));
    return true;
  }

  function getStatusFilterKey() {
    const email = (state.auth && state.auth.email ? String(state.auth.email) : "default").trim().toLowerCase();
    return `pv_status_filter:${email}`;
  }
  function loadSavedStatusFilter() {
    const sel = $("statusFilter");
    if (!sel) return;
    try {
      const saved = localStorage.getItem(getStatusFilterKey());
      if (saved && Array.from(sel.options).some((o) => o.value === saved)) {
        sel.value = saved;
        if (typeof sel.__pvSync === "function") sel.__pvSync();
      }
    } catch {}
  }

  function renderProfiles() {
    const q = ($("searchInput").value || "").trim().toLowerCase();
    const filter = $("statusFilter").value;
    const tbody = $("profilesTbody");

    $("navProfileCount").textContent = state.profiles.length;

    const pinnedList = getPinnedIds();
    const pinnedSet = new Set(pinnedList);
    const list = state.profiles.filter((p) => {
      const running = state.runningIds.has(p.id);
      if (filter === "running" && !running) return false;
      if (filter === "ready" && running) return false;
      if (!q) return true;
      const hay = `${p.name} ${detectProfilePurpose(p)} ${p.notes} ${(p.tags || []).join(" ")} ${p.country}`.toLowerCase();
      return hay.includes(q);
    }).sort((a, b) => {
      const ar = state.runningIds.has(a.id);
      const br = state.runningIds.has(b.id);
      const ap = pinnedSet.has(a.id);
      const bp = pinnedSet.has(b.id);
      if (filter === "running-first") {
        // Priority: 0 = Running+Pinned, 1 = Running, 2 = Pinned (Ready), 3 = Ready
        const rank = (r, p) => (r ? (p ? 0 : 1) : (p ? 2 : 3));
        const diff = rank(ar, ap) - rank(br, bp);
        if (diff !== 0) return diff;
        if (ap && bp) return pinnedList.indexOf(a.id) - pinnedList.indexOf(b.id);
        return 0;
      }
      if (ap && !bp) return -1;
      if (!ap && bp) return 1;
      if (ap && bp) return pinnedList.indexOf(a.id) - pinnedList.indexOf(b.id);
      return 0;
    });

    if (list.length === 0) {
      tbody.innerHTML = "";
      $("profilesEmpty").style.display = "block";
    } else {
      $("profilesEmpty").style.display = "none";
      tbody.innerHTML = list.map((p) => {
        const running = state.runningIds.has(p.id);
        const isPinned = pinnedSet.has(p.id);
        const checked = state.selectedIds.has(p.id) ? "checked" : "";
        const allTags = (p.tags || []).filter(Boolean);
        const inlineTagsHtml = allTags.length
          ? allTags.slice(0, 2).map((t) => `<span class="inline-tag-pill">${escapeHtml(t)}</span>`).join("") +
            (allTags.length > 2 ? `<span class="inline-tag-more" data-tag-id="${escapeHtml(p.id)}">+${allTags.length - 2}</span>` : "")
          : "";
        const noteText = (p.notes || "").trim();
        const notePreview = noteText.replace(/\s+/g, " ").trim();
        return `
          <tr data-id="${escapeHtml(p.id)}" class="${isPinned ? "is-pinned" : ""}">
            <td class="col-check"><input type="checkbox" class="row-check" data-id="${escapeHtml(p.id)}" ${checked} /></td>
            <td>
              <div class="profile-name-cell">
                <span class="os-badge" title="${escapeHtml(p.platform || "windows")}">${osIconSvg(p.platform)}</span>
                <div>
                  <div class="profile-title-row">
                    <span class="profile-title">${escapeHtml(p.name)}</span>
                    ${purposeBadgeHtml(p)}
                    ${inlineTagsHtml}
                  </div>
                  <div class="profile-sub">${escapeHtml(p.browserBrand)} · #${p.seed}</div>
                </div>
              </div>
            </td>
            <td>
              <span class="status-pill ${running ? "running" : ""}">
                <span class="sdot"></span>${running ? "Running" : "Ready"}
              </span>
            </td>
            <td>
              <div class="profile-proxy-cell">
                <select class="prof-px-select" data-action="changeProxy" data-id="${escapeHtml(p.id)}" title="Select proxy for this profile (saves instantly)">
                  ${buildProfileProxyOptionsHtml(p.proxyId)}
                </select>
                ${p.proxyId ? `<button type="button" class="prof-px-test-btn" data-action="testProxy" data-id="${escapeHtml(p.id)}" data-px-id="${escapeHtml(p.proxyId)}" title="Test this profile's proxy">Test</button>` : ""}
                ${p.proxyId ? (() => {
                  const tr = state.proxyTestResults[p.id];
                  if (tr && tr.testing) return `<span class="prof-px-badge testing" data-prof-badge="${escapeHtml(p.id)}">Testing...</span>`;
                  if (tr && tr.ok) return `<span class="prof-px-badge ok" data-prof-badge="${escapeHtml(p.id)}" title="${escapeHtml(tr.message)}">✓ Connected</span>`;
                  if (tr && !tr.ok) return `<span class="prof-px-badge err" data-prof-badge="${escapeHtml(p.id)}" title="${escapeHtml(tr.message)}">✕ Failed</span>`;
                  return `<span class="prof-px-badge" data-prof-badge="${escapeHtml(p.id)}" hidden></span>`;
                })() : ""}
              </div>
              ${p.proxyId ? (() => {
                const tr = state.proxyTestResults[p.id];
                if (tr && tr.testing) return `<div class="px-live-status" id="profPxStatus-${escapeHtml(p.id)}" data-prof-status="${escapeHtml(p.id)}">Checking live IP...</div>`;
                if (tr && tr.ok) return `<div class="px-live-status ok" id="profPxStatus-${escapeHtml(p.id)}" data-prof-status="${escapeHtml(p.id)}">● ${escapeHtml(tr.message)}</div>`;
                if (tr && !tr.ok) return `<div class="px-live-status err" id="profPxStatus-${escapeHtml(p.id)}" data-prof-status="${escapeHtml(p.id)}">✕ ${escapeHtml(tr.message)}</div>`;
                return `<div class="px-live-status" id="profPxStatus-${escapeHtml(p.id)}" data-prof-status="${escapeHtml(p.id)}"></div>`;
              })() : `<div class="px-live-status" id="profPxStatus-${escapeHtml(p.id)}"></div>`}
            </td>
            <td class="notes-cell">${noteText
              ? `<div class="note-preview-chip" data-note-id="${escapeHtml(p.id)}">
                  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="13" height="13"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6M8 13h8M8 17h5"/></svg>
                  <span class="note-preview-text">${escapeHtml(notePreview)}</span>
                </div>`
              : '<span class="profile-sub">—</span>'}</td>
            <td><span class="locale-cell">${escapeHtml(p.country || "US")} · ${escapeHtml(p.language || "en-US")}</span></td>
            <td class="col-actions">
              <div class="row-actions">
                <button class="btn-launch ${running ? "is-running" : ""}" data-action="${running ? "stop" : "start"}" data-id="${escapeHtml(p.id)}">
                  ${running
                    ? '<svg viewBox="0 0 24 24" fill="currentColor" width="12" height="12"><rect x="5" y="5" width="14" height="14" rx="3"/></svg><span>Stop</span>'
                    : '<svg viewBox="0 0 24 24" fill="currentColor" width="13" height="13"><path d="M6.5 4.86a1.5 1.5 0 0 1 2.27-1.29l10.67 6.39a1.5 1.5 0 0 1 0 2.58L8.77 18.93A1.5 1.5 0 0 1 6.5 17.64V4.86z"/></svg><span>Start</span>'}
                </button>
                <div class="action-icons">
                  <button class="row-icon-btn pin-btn ${isPinned ? "is-pinned" : ""}" data-action="pin" data-id="${escapeHtml(p.id)}" title="${isPinned ? "Unpin profile" : "Pin profile to top"}">
                    <svg viewBox="0 0 24 24" fill="${isPinned ? "currentColor" : "none"}" stroke="currentColor" stroke-width="1.8" width="14" height="14"><path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/></svg>
                  </button>
                  ${p.totpSecret ? `<button class="totp-row-btn" data-action="copy2fa" data-id="${escapeHtml(p.id)}" title="Copy live 2FA code">2FA</button>` : ""}
                  <button class="row-icon-btn" data-action="edit" data-id="${escapeHtml(p.id)}" title="Edit profile">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="14" height="14"><path d="M12 20h9"/><path d="M16.5 3.5a2.12 2.12 0 1 1 3 3L7 19l-4 1 1-4L16.5 3.5z"/></svg>
                  </button>
                  <button class="row-icon-btn" data-action="duplicate" data-id="${escapeHtml(p.id)}" title="Duplicate profile">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="14" height="14"><rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
                  </button>
                  <button class="row-icon-btn" data-action="folder" data-id="${escapeHtml(p.id)}" title="Open data folder">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="14" height="14"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7z"/></svg>
                  </button>
                  <button class="row-icon-btn danger" data-action="delete" data-id="${escapeHtml(p.id)}" title="Delete profile">
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" width="14" height="14"><path d="M3 6h18M8 6V4h8v2M19 6l-1 14H6L5 6"/></svg>
                  </button>
                </div>
              </div>
            </td>
          </tr>
        `;
      }).join("");
    }

    updateBulkBar();
  }

  function getCountryFullName(code) {
    const c = String(code || "").trim().toUpperCase();
    if (!c) return "";
    if (Array.isArray(window.__PV_COUNTRIES)) {
      const hit = window.__PV_COUNTRIES.find((x) => x.value.toUpperCase() === c);
      if (hit && hit.label) {
        const m = hit.label.match(/\(([^)]+)\)/);
        return m ? m[1].trim() : hit.label.trim();
      }
    }
    return c;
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
    tbody.innerHTML = state.proxies.map((px) => {
      const isWg = String(px.protocol || "").toLowerCase() === "wireguard";
      const protoBadge = isWg
        ? '<span class="px-proto-badge px-proto-wg">WIREGUARD</span>'
        : `<span class="px-proto-badge">${escapeHtml((px.protocol || "http").toUpperCase())}</span>`;
      const endpointText = isWg
        ? '<span class="px-endpoint-wg">Local SOCKS5 Bridge</span>'
        : `${escapeHtml(px.host)}:${px.port}`;
      const cName = getCountryFullName(px.country);
      const countryText = px.country
        ? (cName && cName !== px.country ? `${escapeHtml(px.country)} · ${escapeHtml(cName)}` : escapeHtml(px.country))
        : "—";
      const authText = isWg
        ? '<span class="profile-sub">Key Pair (.conf)</span>'
        : (px.username ? escapeHtml(px.username) : '<span class="profile-sub">None</span>');
      const sharedBadge = px.isShared ? '<span class="shared-badge">SHARED</span>' : '';
      const isOwner = px.isOwner !== false;
      return `
      <tr>
        <td>
          <strong class="px-row-name">${escapeHtml(px.name || cName || px.host)}</strong>${sharedBadge}
          <div class="px-live-status" id="pxStatus-${escapeHtml(px.id)}"></div>
        </td>
        <td>${protoBadge}</td>
        <td>${endpointText}</td>
        <td>${authText}</td>
        <td><span class="px-country-pill">${countryText}</span></td>
        <td class="col-actions">
          <div class="px-row-actions">
            <button class="btn btn-sm btn-primary" data-px-test="${escapeHtml(px.id)}">Test</button>
            ${isWg ? `<button class="btn btn-sm btn-outline" data-px-qr="${escapeHtml(px.id)}" title="Mobile VPN QR Code (v2rayNG / Hiddify)">QR</button>` : ''}
            ${isOwner ? `<button class="btn btn-sm btn-outline" data-px-edit="${escapeHtml(px.id)}">Edit</button>
            <button class="btn btn-sm btn-danger" data-px-delete="${escapeHtml(px.id)}">Delete</button>` : ''}
          </div>
        </td>
      </tr>
      `;
    }).join("");
  }

  function updateBulkBar() {
    const count = state.selectedIds.size;
    $("bulkBar").style.display = count > 0 ? "flex" : "none";
    $("bulkCount").textContent = count;
  }

  function populateProxySelect(selectedId) {
    const sel = $("pProxyId");
    sel.innerHTML = `<option value="">No proxy (Direct)</option>` +
      state.proxies.map((px) => {
        const isWg = String(px.protocol || "").toLowerCase() === "wireguard";
        const label = isWg
          ? `${px.name || getCountryFullName(px.country) || "WireGuard"} (Surfshark WireGuard)`
          : `${px.name || px.host} (${px.protocol}://${px.host}:${px.port})`;
        return `<option value="${escapeHtml(px.id)}">${escapeHtml(label)}</option>`;
      }).join("");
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
    setSeedLocked(isEdit, isEdit);
    $("pStartUrl").value = profile ? (profile.startUrl || "") : (state.settings.defaultStartUrl || "https://browserleaks.com/ip");
    $("pAllowedUrls").value = profile && Array.isArray(profile.allowedUrls) ? profile.allowedUrls.join("\n") : "";
    $("pTags").value = profile ? (profile.tags || []).join(", ") : "";
    if ($("pPurpose")) $("pPurpose").value = profile ? (profile.purpose || detectProfilePurpose(profile) || "") : "";
    if ($("pBookmarks")) $("pBookmarks").value = profile ? (profile.profileBookmarks || "") : "";
    $("pNotes").value = profile ? (profile.notes || "") : "";
    if ($("pAccUser")) $("pAccUser").value = profile ? (profile.accountUsername || "") : "";
    if ($("pAccPass")) { $("pAccPass").value = profile ? (profile.accountPassword || "") : ""; $("pAccPass").type = "password"; }
    if ($("btnToggleAccPass")) $("btnToggleAccPass").textContent = "Show";
    if ($("pTotpSecret")) $("pTotpSecret").value = profile ? (profile.totpSecret || "") : "";
    if ($("pBackupCodes")) $("pBackupCodes").value = profile ? (profile.backupCodes || "") : "";
    currentSavedPasswords = profile && Array.isArray(profile.savedPasswords) ? profile.savedPasswords.map((x) => ({ ...x })) : [];
    renderSavedPasswordsList();
    if ($("pExtUrl")) $("pExtUrl").value = "";
    loadProfileExtensions(profile ? profile.id : "");
    startTotpPreviewTimer();
    $("pCookies").value = "";
    const modal = $("profileModal");
    // Sync all custom pv-select dropdown displays (without firing side-effect change handlers)
    modal.querySelectorAll("select").forEach((sel) => {
      if (typeof sel.__pvSync === "function") sel.__pvSync();
    });
    // Always close any leftover open dropdown menus & reset scroll to very top
    modal.querySelectorAll(".pv-select-wrap.open").forEach((w) => w.classList.remove("open"));
    const drawerBody = modal.querySelector(".drawer-body");
    if (drawerBody) drawerBody.scrollTop = 0;
    modal.style.display = "flex";
    requestAnimationFrame(() => {
      if (drawerBody) drawerBody.scrollTop = 0;
      modal.classList.add("is-open");
    });
  }

  function closeProfileModal() {
    stopTotpPreviewTimer();
    const modal = $("profileModal");
    if (!modal) return;
    modal.classList.remove("is-open");
    setTimeout(() => {
      if (!modal.classList.contains("is-open")) modal.style.display = "none";
    }, 240);
  }

  // ---- One-Click Profile Extensions (Chrome Web Store URL / .crx / .zip) ----
  function renderProfileExtensionsList(items) {
    const el = $("pExtList");
    if (!el) return;
    if (!items || !items.length) {
      el.innerHTML = '<div class="muted" style="font-size:12px;">No extensions installed on this profile yet.</div>';
      return;
    }
    el.innerHTML = items.map((x) => `
      <div class="pw-item" style="display:flex;align-items:center;justify-content:space-between;gap:10px;">
        <div style="min-width:0;flex:1;">
          <div style="font-weight:700;color:#fff;font-size:13px;">${escapeHtml(x.name || x.id)} ${x.version ? `<span class="muted" style="font-weight:500;">v${escapeHtml(x.version)}</span>` : ""}</div>
          <div class="muted" style="font-size:11px;font-family:Consolas,monospace;">${escapeHtml(x.id)}</div>
        </div>
        <button type="button" class="btn btn-sm btn-danger" style="height:28px!important;padding:0 10px!important;font-size:11.5px!important;" data-ext-del="${escapeHtml(x.id)}">Remove</button>
      </div>
    `).join("");
  }

  async function loadProfileExtensions(profileId) {
    if (!profileId) { renderProfileExtensionsList([]); return; }
    try {
      const r = await callHost("listProfileExtensions", { profileId });
      renderProfileExtensionsList(r.extensions || []);
    } catch { renderProfileExtensionsList([]); }
  }

  $("btnInstallExtUrl")?.addEventListener("click", async (e) => {
    const profileId = $("pId").value;
    if (!profileId) { toast("Save the profile first, then install extensions.", "info"); return; }
    const urlOrId = ($("pExtUrl")?.value || "").trim();
    if (!urlOrId) { toast("Paste a Chrome Web Store URL or 32-character Extension ID.", "error"); return; }
    await withBtnSpinner(e.currentTarget, "Installing...", async () => {
      try {
        const res = await callHost("installExtensionFromUrl", { profileId, urlOrId });
        if (res.profiles) state.profiles = res.profiles;
        $("pExtUrl").value = "";
        renderProfileExtensionsList(res.extensions || []);
        toast(res.message || "Extension installed!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnInstallExtFile")?.addEventListener("click", async (e) => {
    const profileId = $("pId").value;
    if (!profileId) { toast("Save the profile first, then install extensions.", "info"); return; }
    await withBtnSpinner(e.currentTarget, "Loading...", async () => {
      try {
        const res = await callHost("installExtensionFromFile", { profileId });
        if (res && res.cancelled) return;
        if (res.profiles) state.profiles = res.profiles;
        renderProfileExtensionsList(res.extensions || []);
        toast(res.message || "Extension installed!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("pExtList")?.addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-ext-del]");
    if (!btn) return;
    const profileId = $("pId").value;
    const extId = btn.dataset.extDel;
    try {
      const res = await callHost("removeProfileExtension", { profileId, extId });
      if (res.profiles) state.profiles = res.profiles;
      renderProfileExtensionsList(res.extensions || []);
      toast("Extension removed from profile", "info");
    } catch (err) { toast(err.message, "error"); }
  });

  // ---- Saved Browser Passwords (synced encrypted from Chromium Login Data) ----
  let currentSavedPasswords = [];
  function renderSavedPasswordsList() {
    const el = $("pSavedPwList");
    if (!el) return;
    if (!currentSavedPasswords.length) {
      el.innerHTML = '<div class="muted" style="font-size:12px;">No browser passwords captured yet. Save passwords inside Chrome and click Sync from Browser (or stop the profile).</div>';
      return;
    }
    el.innerHTML = currentSavedPasswords.map((item, idx) => `
      <div class="pw-item" data-pw-idx="${idx}">
        <div class="pw-item-top">
          <span class="pw-item-url" title="${escapeHtml(item.url)}">${escapeHtml(item.url || "Website")}</span>
          <button type="button" class="btn btn-sm btn-danger" style="height:26px!important;padding:0 10px!important;font-size:11.5px!important;" data-pw-del="${idx}">Remove</button>
        </div>
        <div class="pw-item-user">${escapeHtml(item.username || "(no username)")}</div>
        <div class="pw-item-row">
          <span class="pw-item-pass" data-pw-val="${idx}" data-shown="0">••••••••••</span>
          <button type="button" class="btn btn-sm btn-outline" style="height:28px!important;padding:0 10px!important;font-size:11.5px!important;" data-pw-toggle="${idx}">Show</button>
          <button type="button" class="btn btn-sm btn-outline" style="height:28px!important;padding:0 10px!important;font-size:11.5px!important;" data-pw-copy="${idx}">Copy</button>
        </div>
      </div>
    `).join("");
  }

  $("pSavedPwList")?.addEventListener("click", async (e) => {
    const delBtn = e.target.closest("button[data-pw-del]");
    if (delBtn) {
      const idx = Number(delBtn.dataset.pwDel);
      currentSavedPasswords.splice(idx, 1);
      renderSavedPasswordsList();
      return;
    }
    const togBtn = e.target.closest("button[data-pw-toggle]");
    if (togBtn) {
      const idx = Number(togBtn.dataset.pwToggle);
      const valEl = $("pSavedPwList").querySelector(`[data-pw-val="${idx}"]`);
      if (!valEl || !currentSavedPasswords[idx]) return;
      if (valEl.dataset.shown === "1") {
        valEl.textContent = "••••••••••";
        valEl.dataset.shown = "0";
        togBtn.textContent = "Show";
      } else {
        valEl.textContent = currentSavedPasswords[idx].password || "";
        valEl.dataset.shown = "1";
        togBtn.textContent = "Hide";
      }
      return;
    }
    const copyBtn = e.target.closest("button[data-pw-copy]");
    if (copyBtn) {
      const idx = Number(copyBtn.dataset.pwCopy);
      if (!currentSavedPasswords[idx]) return;
      await navigator.clipboard.writeText(currentSavedPasswords[idx].password || "");
      toast("Password copied!", "success");
    }
  });

  $("btnSyncBrowserPws")?.addEventListener("click", async (e) => {
    const pid = $("pId")?.value;
    if (!pid) { toast("Save the profile first, then sync browser passwords.", "info"); return; }
    await withBtnSpinner(e.currentTarget, "Syncing...", async () => {
      try {
        const res = await callHost("syncProfilePasswords", { id: pid });
        currentSavedPasswords = Array.isArray(res.savedPasswords) ? res.savedPasswords : [];
        if (Array.isArray(res.profiles)) state.profiles = res.profiles;
        renderSavedPasswordsList();
        toast(res.message || "Browser passwords synced!", "success");
      } catch (err) {
        toast(err.message, "error");
      }
    });
  });

  // ---- Pure WebCrypto RFC 6238 TOTP (Google Authenticator compatible, offline) ----
  let totpInterval = null;
  function base32ToBytes(secret) {
    const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    const cleaned = String(secret || "").toUpperCase().replace(/[^A-Z2-7]/g, "");
    if (!cleaned) return null;
    let bits = "";
    for (let i = 0; i < cleaned.length; i++) {
      const val = alphabet.indexOf(cleaned[i]);
      if (val < 0) return null;
      bits += val.toString(2).padStart(5, "0");
    }
    const bytes = [];
    for (let i = 0; i + 8 <= bits.length; i += 8) {
      bytes.push(parseInt(bits.slice(i, i + 8), 2));
    }
    return bytes.length ? new Uint8Array(bytes) : null;
  }

  async function generateTotpCode(secret) {
    const keyBytes = base32ToBytes(secret);
    if (!keyBytes) return null;
    const counter = Math.floor(Date.now() / 1000 / 30);
    const counterBuf = new ArrayBuffer(8);
    const view = new DataView(counterBuf);
    view.setUint32(4, counter, false);
    const cryptoKey = await crypto.subtle.importKey("raw", keyBytes, { name: "HMAC", hash: "SHA-1" }, false, ["sign"]);
    const sig = new Uint8Array(await crypto.subtle.sign("HMAC", cryptoKey, counterBuf));
    const offset = sig[sig.length - 1] & 0x0f;
    const bin =
      ((sig[offset] & 0x7f) << 24) |
      ((sig[offset + 1] & 0xff) << 16) |
      ((sig[offset + 2] & 0xff) << 8) |
      (sig[offset + 3] & 0xff);
    return String(bin % 1000000).padStart(6, "0");
  }

  async function refreshTotpPreview() {
    const secretEl = $("pTotpSecret");
    const box = $("pTotpLiveBox");
    const codeEl = $("pTotpLiveCode");
    const secEl = $("pTotpSeconds");
    const barEl = $("pTotpBar");
    if (!secretEl || !box || !codeEl) return;
    const secret = secretEl.value.trim();
    if (!secret) {
      box.style.display = "none";
      return;
    }
    box.style.display = "flex";
    const rem = 30 - (Math.floor(Date.now() / 1000) % 30);
    if (secEl) secEl.textContent = `${rem}s`;
    if (barEl) barEl.style.width = `${(rem / 30) * 100}%`;
    try {
      const code = await generateTotpCode(secret);
      codeEl.textContent = code ? `${code.slice(0, 3)} ${code.slice(3)}` : "INVALID";
    } catch {
      codeEl.textContent = "INVALID";
    }
  }

  function startTotpPreviewTimer() {
    stopTotpPreviewTimer();
    refreshTotpPreview();
    totpInterval = setInterval(refreshTotpPreview, 1000);
  }

  function stopTotpPreviewTimer() {
    if (totpInterval) {
      clearInterval(totpInterval);
      totpInterval = null;
    }
  }

  let suppressAppProxyAutoConnect = false;
  function fillSettingsForm() {
    const s = state.settings || {};
    $("sEnginePath").value = s.enginePath || "";
    $("sDefaultStartUrl").value = s.defaultStartUrl || "";
    $("sDefaultTimezone").value = s.defaultTimezone || "";
    $("sDefaultLanguage").value = s.defaultLanguage || "";
    $("sEnableCdp").checked = s.enableCdpPort !== false;
    $("sManifestUrl").value = s.manifestUrl || "";
    $("sAutoCheckUpdates").checked = s.autoCheckUpdates !== false;
    $("sLockDevTools").checked = !!s.lockDevTools;
    $("sBlockExtensions").checked = !!s.blockExtensions;
    $("sAllowedUrls").value = Array.isArray(s.allowedUrls) ? s.allowedUrls.join("\n") : "";
    $("sBlockedUrls").value = Array.isArray(s.blockedUrls) ? s.blockedUrls.join("\n") : "";
    $("storageRootText").textContent = state.storageRoot || "";
    if ($("sUseVpsRelay")) $("sUseVpsRelay").checked = !!s.useVpsRelay;
    if ($("sVpsRelayUrl")) $("sVpsRelayUrl").value = s.vpsRelayUrl || "";
    if ($("sVpsRelayToken")) $("sVpsRelayToken").value = s.vpsRelayToken || "";
    const apSel = $("sAppProxyId");
    if (apSel) {
      apSel.innerHTML = `<option value="">Direct (No Proxy — Normal Internet)</option>` +
        (state.proxies || []).map((px) => {
          const isWg = String(px.protocol || "").toLowerCase() === "wireguard";
          const label = isWg
            ? `${px.name || getCountryFullName(px.country) || "WireGuard"} (Surfshark WireGuard)`
            : `${px.name || px.host} (${(px.protocol || "http").toUpperCase()}://${px.host}:${px.port})`;
          return `<option value="${escapeHtml(px.id)}">${escapeHtml(label)}</option>`;
        }).join("");
      suppressAppProxyAutoConnect = true;
      apSel.value = s.appProxyId || "";
      apSel.dispatchEvent(new Event("change", { bubbles: true }));
      suppressAppProxyAutoConnect = false;
    }
    const savedMode = state.appProxyMode || (
      String(state.appProxyStatus || "").toLowerCase().startsWith("connected") ? "ok"
      : String(state.appProxyStatus || "").toLowerCase().startsWith("failed") ? "err"
      : "idle"
    );
    setAppProxyBadge(savedMode, state.appProxyStatus || "Direct (no proxy)");
    renderPolicyStatus();
  }

  function renderPolicyStatus() {
    const p = state.policyStatus || {};
    const parts = [];
    parts.push(p.devToolsLocked ? "DevTools: Locked" : "DevTools: Open");
    parts.push(p.extensionsBlocked ? "Ext: Blocked" : "Ext: Allowed");
    $("policyStatusText").textContent = parts.join(" · ");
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
    $("bAccentColor").value = b.accentColor || "#2b7fff";
    $("bAccentHover").value = b.accentHover || "#1a6ce8";
    $("bBgPrimary").value = b.bgPrimary || "#151619";
    $("bBgSecondary").value = b.bgSecondary || "#1b1c20";
    $("bBgSurface").value = b.bgSurface || "#202227";
    $("bBorderColor").value = b.borderColor || "#2c2f36";
    $("brandFilePathText").textContent = state.brandFilePath || "";
  }

  function switchView(viewName) {
    document.querySelectorAll(".nav-item").forEach((b) => b.classList.toggle("active", b.dataset.view === viewName));
    document.querySelectorAll(".view").forEach((v) => v.classList.toggle("active", v.id === `view-${viewName}`));
    if (viewName === "settings") fillSettingsForm();
    if (viewName === "branding") fillBrandForm();
    if (viewName === "dashboard") loadDashboard();
    if (viewName === "account") renderCloudAuth();
    if (viewName === "users") { loadAdminPlans().then(loadAdminUsers); }
    if (viewName === "plans") loadAdminPlans();
    if (viewName === "bookmarks") loadSharedBookmarks();
    if (viewName === "settings" && state.cloudAuth && state.cloudAuth.role === "admin") {
      loadAdminSmtp();
    }
  }

  function applyGates() {
    document.body.classList.remove("app-booting");
    const loggedIn = !!(state.cloudAuth && state.cloudAuth.authenticated);
    const isAdmin = loggedIn && state.cloudAuth.role === "admin";
    document.body.classList.toggle("role-user", !isAdmin);

    // Sync gate logos & names
    ["gateLogo1", "gateLogo2"].forEach((id) => {
      const box = $(id);
      if (!box) return;
      if (state.logoDataUri) box.innerHTML = `<img src="${state.logoDataUri}" alt="logo" />`;
      else box.textContent = (state.brand.shortName || state.brand.appName || "AD").slice(0, 2).toUpperCase();
    });
    if ($("gateTitle1")) $("gateTitle1").textContent = state.brand.appName || "AntiDetect";
    if ($("gateTitle2")) $("gateTitle2").textContent = state.brand.appName || "AntiDetect";

    // Gate 1: Engine missing -> mandatory Setup dialog (no dashboard / no Update Now bar!)
    if (!state.engineAvailable) {
      $("engineSetupGate").style.display = "flex";
      $("loginGate").style.display = "none";
      $("updateBanner").style.display = "none";
      $("engineBanner").style.display = "none";
      return;
    }
    $("engineSetupGate").style.display = "none";

    // Gate 2: Not signed in -> mandatory Login dialog (Sign In ONLY, NO Sign Up!)
    if (!loggedIn) {
      $("loginGate").style.display = "flex";
      $("updateBanner").style.display = "none";
      return;
    }
    $("loginGate").style.display = "none";

    if (!isAdmin) {
      switchView("browsers");
    }
  }

  $("btnGateDownloadEngine").addEventListener("click", async () => {
    const btn = $("btnGateDownloadEngine");
    btn.disabled = true;
    btn.textContent = "Downloading...";
    try {
      await callHost("checkUpdates");
      const engRes = await callHost("downloadEngine");
      state.engineAvailable = engRes.engineAvailable;
      state.resolvedEnginePath = engRes.resolvedEnginePath;
      renderEngineStatus();
      applyGates();
      toast("Engine installed!", "success");
    } catch (err) {
      $("setupProgressText").textContent = err.message;
      btn.textContent = "Resume Download";
      btn.disabled = false;
      toast(err.message, "error");
    }
  });

  let gate2faChallenge = null;

  $("btnGateLogin").addEventListener("click", async () => {
    const email = $("gateEmail").value.trim();
    const password = $("gatePassword").value;
    $("gateError").textContent = "";
    await withBtnSpinner($("btnGateLogin"), "Signing in...", async () => {
      try {
        const apiUrl = state.brand.apiBaseUrl || "https://antidetect.previewforge.online";
        const res = await callHost("cloudLogin", { email, password, apiUrl });
        if (res.requires2fa) {
          gate2faChallenge = { challengeToken: res.challengeToken, email, password, apiUrl: res.apiBaseUrl };
          $("gate2faBox").style.display = "block";
          $("btnGateLogin").style.display = "none";
          $("btnGateVerify2fa").style.display = "block";
          return;
        }
        state.cloudAuth = res.auth;
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        if (sync.settings) state.settings = sync.settings;
        if (sync.policyStatus) state.policyStatus = sync.policyStatus;
        renderCloudAuth();
        renderProfiles();
        renderProxies();
        applyGates();
        toast(sync.message || "Signed in!", "success");
      } catch (err) {
        $("gateError").textContent = err.message;
      }
    });
  });

  $("btnGateVerify2fa").addEventListener("click", async () => {
    if (!gate2faChallenge) return;
    $("gateError").textContent = "";
    await withBtnSpinner($("btnGateVerify2fa"), "Verifying...", async () => {
      try {
        const res = await callHost("cloudVerify2fa", {
          ...gate2faChallenge,
          code: $("gate2faCode").value.trim()
        });
        gate2faChallenge = null;
        $("gate2faBox").style.display = "none";
        $("btnGateLogin").style.display = "block";
        $("btnGateVerify2fa").style.display = "none";
        state.cloudAuth = res.auth;
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        if (sync.settings) state.settings = sync.settings;
        if (sync.policyStatus) state.policyStatus = sync.policyStatus;
        renderCloudAuth();
        renderProfiles();
        renderProxies();
        applyGates();
        toast(sync.message || "Signed in!", "success");
      } catch (err) {
        $("gateError").textContent = err.message;
      }
    });
  });

  async function loadSharedBookmarks() {
    const el = $("bookmarksList");
    if (!el) return;
    try {
      const res = await callHost("listBookmarks");
      const list = res.bookmarks || [];
      if (!list.length) {
        el.innerHTML = '<div class="muted">No shared bookmarks yet. Add one on the left!</div>';
        return;
      }
      el.innerHTML = list.map((b) => `
        <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;padding:10px 0;border-bottom:1px solid var(--border-subtle);">
          <div style="min-width:0;flex:1;">
            <div style="font-weight:600;color:#fff;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeHtml(b.title)}</div>
            <div class="muted" style="font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeHtml(b.url)}</div>
          </div>
          <button class="btn btn-sm btn-danger" data-del-bm="${b.id}">Delete</button>
        </div>
      `).join("");
    } catch (err) {
      el.innerHTML = `<div class="muted">${escapeHtml(err.message)}</div>`;
    }
  }

  $("btnAddBookmark")?.addEventListener("click", async (e) => {
    const title = $("bmTitle").value.trim();
    const url = $("bmUrl").value.trim();
    if (!url) { toast("Enter a bookmark URL", "error"); return; }
    await withBtnSpinner(e.currentTarget, "Adding...", async () => {
      try {
        await callHost("addBookmark", { title, url });
        $("bmTitle").value = "";
        $("bmUrl").value = "";
        toast("Bookmark added for all profiles!", "success");
        loadSharedBookmarks();
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("bookmarksList")?.addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-del-bm]");
    if (!btn) return;
    const id = Number(btn.dataset.delBm);
    try {
      await callHost("deleteBookmark", { id });
      toast("Bookmark removed", "success");
      loadSharedBookmarks();
    } catch (err) { toast(err.message, "error"); }
  });

  // ---- Gate Tabs: Sign In / Create Account (Email OTP) ----
  let signupState = { email: "", password: "" };
  function switchGateTab(tab) {
    const isSu = tab === "signup";
    $("tabGateSignIn")?.classList.toggle("active", !isSu);
    $("tabGateSignUp")?.classList.toggle("active", isSu);
    if ($("gateSignInForm")) $("gateSignInForm").style.display = isSu ? "none" : "block";
    if ($("gateSignUpForm")) $("gateSignUpForm").style.display = isSu ? "block" : "none";
    if ($("gateError")) $("gateError").textContent = "";
    if ($("suError")) $("suError").textContent = "";
  }
  $("tabGateSignIn")?.addEventListener("click", () => switchGateTab("signin"));
  $("tabGateSignUp")?.addEventListener("click", () => switchGateTab("signup"));

  $("btnSignupRequest")?.addEventListener("click", async () => {
    const displayName = $("suName").value.trim();
    const email = $("suEmail").value.trim();
    const password = $("suPassword").value;
    $("suError").textContent = "";
    if (!email || password.length < 6) {
      $("suError").textContent = "Enter a valid email and password (min 6 characters).";
      return;
    }
    await withBtnSpinner($("btnSignupRequest"), "Sending OTP...", async () => {
      try {
        const apiUrl = state.brand.apiBaseUrl || "https://antidetect.previewforge.online";
        const res = await callHost("cloudSignupRequest", { displayName, email, password, apiUrl });
        signupState = { email, password, apiUrl };
        $("signupStep1").style.display = "none";
        $("signupStep2").style.display = "block";
        $("signupOtpNotice").textContent = res.message || `6-digit code sent to ${email}.`;
        $("btnSignupRequest").style.display = "none";
        $("btnSignupVerify").style.display = "block";
        $("btnSignupBack").style.display = "block";
        $("suOtpCode").focus();
      } catch (err) {
        $("suError").textContent = err.message;
      }
    });
  });

  $("btnSignupBack")?.addEventListener("click", () => {
    $("signupStep1").style.display = "block";
    $("signupStep2").style.display = "none";
    $("btnSignupRequest").style.display = "block";
    $("btnSignupVerify").style.display = "none";
    $("btnSignupBack").style.display = "none";
    $("suError").textContent = "";
  });

  $("btnSignupVerify")?.addEventListener("click", async () => {
    const code = $("suOtpCode").value.trim();
    $("suError").textContent = "";
    if (!/^\d{6}$/.test(code)) {
      $("suError").textContent = "Enter the 6-digit numeric verification code.";
      return;
    }
    await withBtnSpinner($("btnSignupVerify"), "Verifying...", async () => {
      try {
        const res = await callHost("cloudSignupVerify", {
          email: signupState.email,
          password: signupState.password,
          code,
          apiUrl: signupState.apiUrl
        });
        state.cloudAuth = res.auth;
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        if (sync.settings) state.settings = sync.settings;
        if (sync.policyStatus) state.policyStatus = sync.policyStatus;
        // Reset signup UI
        $("signupStep1").style.display = "block";
        $("signupStep2").style.display = "none";
        $("btnSignupRequest").style.display = "block";
        $("btnSignupVerify").style.display = "none";
        $("btnSignupBack").style.display = "none";
        $("suOtpCode").value = "";
        switchGateTab("signin");
        renderCloudAuth();
        renderProfiles();
        renderProxies();
        applyGates();
        toast(`Welcome! Account created on ${state.cloudAuth.plan || "Free"} plan.`, "success");
      } catch (err) {
        $("suError").textContent = err.message;
      }
    });
  });

  // ---- Admin Plans Module ----
  let cachedPlans = [];
  async function loadAdminPlans() {
    const grid = $("plansGrid");
    try {
      const res = await callHost("adminListPlans");
      cachedPlans = res.plans || [];
      // Populate Plan dropdown in Create User form
      const nuPlan = $("nuPlan");
      if (nuPlan) {
        nuPlan.innerHTML = cachedPlans.map((p) =>
          `<option value="${p.id}" data-max="${p.maxProfiles}" data-shared="${p.allowSharedProxies ? 1 : 0}" data-name="${escapeHtml(p.name)}">${escapeHtml(p.name)} (${p.maxProfiles} profiles)</option>`
        ).join("");
        const def = cachedPlans.find((p) => p.isDefaultSignup) || cachedPlans[0];
        if (def) {
          nuPlan.value = String(def.id);
          if ($("nuMaxProfiles")) $("nuMaxProfiles").value = String(def.maxProfiles);
          if ($("nuAllowShared")) $("nuAllowShared").checked = !!def.allowSharedProxies;
        }
      }
      if (!grid) return;
      if (!cachedPlans.length) {
        grid.innerHTML = '<div class="muted">No plans created yet.</div>';
        return;
      }
      grid.innerHTML = cachedPlans.map((p) => `
        <div class="plan-card ${p.isDefaultSignup ? "is-default" : ""}">
          <div class="plan-card-head">
            <span class="plan-card-name">${escapeHtml(p.name)}</span>
            ${p.isDefaultSignup ? '<span class="plan-default-badge">Default Sign-Up</span>' : ''}
          </div>
          <div class="plan-card-desc">${escapeHtml(p.description || "Custom user plan")}</div>
          <div class="plan-card-features">
            <div><strong>Max Profiles:</strong> ${p.maxProfiles}</div>
            <div><strong>Shared Proxies:</strong> ${p.allowSharedProxies ? "Allowed" : "Own Proxies Only"}</div>
            <div><strong>Users on Plan:</strong> ${p.usersCount || 0}</div>
          </div>
          <div class="plan-card-actions">
            ${!p.isDefaultSignup ? `<button class="btn btn-sm btn-primary plan-default-btn" data-plan-default="${p.id}">Set Default</button>` : '<span class="muted" style="font-size:12px;margin-right:auto;">Active default</span>'}
            <button class="btn btn-sm btn-outline plan-icon-btn" data-plan-edit="${p.id}" title="Edit plan" aria-label="Edit plan">
              <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 20h9"/><path d="M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4Z"/></svg>
            </button>
            ${!p.isDefaultSignup ? `<button class="btn btn-sm btn-danger plan-icon-btn" data-plan-del="${p.id}" title="Delete plan" aria-label="Delete plan">
              <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/><path d="M10 11v6"/><path d="M14 11v6"/><path d="M9 6V4a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2"/></svg>
            </button>` : ''}
          </div>
        </div>
      `).join("");
    } catch (err) {
      if (grid) grid.innerHTML = `<div class="muted">${escapeHtml(err.message)}</div>`;
    }
  }

  $("nuPlan")?.addEventListener("change", () => {
    const opt = $("nuPlan").selectedOptions[0];
    if (!opt) return;
    if ($("nuMaxProfiles")) $("nuMaxProfiles").value = opt.dataset.max || "3";
    if ($("nuAllowShared")) $("nuAllowShared").checked = opt.dataset.shared === "1";
  });

  function resetPlanForm() {
    $("plEditId").value = "";
    $("plName").value = "";
    $("plDesc").value = "";
    $("plMaxProfiles").value = "3";
    $("plAllowShared").checked = false;
    $("plIsDefault").checked = false;
    $("planFormTitle").textContent = "Add New Plan";
    $("btnCancelPlanEdit").style.display = "none";
  }

  $("btnCancelPlanEdit")?.addEventListener("click", resetPlanForm);
  $("btnRefreshPlans")?.addEventListener("click", (e) => withBtnSpinner(e.currentTarget, "Loading...", loadAdminPlans));

  $("btnSavePlan")?.addEventListener("click", async (e) => {
    const id = $("plEditId").value ? Number($("plEditId").value) : 0;
    const payload = {
      id,
      name: $("plName").value.trim(),
      description: $("plDesc").value.trim(),
      maxProfiles: Math.max(1, Number($("plMaxProfiles").value) || 3),
      allowSharedProxies: $("plAllowShared").checked,
      isDefaultSignup: $("plIsDefault").checked
    };
    if (!payload.name) { toast("Plan name is required", "error"); return; }
    await withBtnSpinner(e.currentTarget, "Saving...", async () => {
      try {
        await callHost(id ? "adminUpdatePlan" : "adminCreatePlan", payload);
        resetPlanForm();
        await loadAdminPlans();
        toast(id ? "Plan updated!" : "Plan created!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("plansGrid")?.addEventListener("click", async (e) => {
    const defBtn = e.target.closest("button[data-plan-default]");
    if (defBtn) {
      const id = Number(defBtn.dataset.planDefault);
      await withBtnSpinner(defBtn, "Setting...", async () => {
        try {
          await callHost("adminSetDefaultPlan", { id });
          await loadAdminPlans();
          toast("Default sign-up plan updated!", "success");
        } catch (err) { toast(err.message, "error"); }
      });
      return;
    }
    const editBtn = e.target.closest("button[data-plan-edit]");
    if (editBtn) {
      const id = Number(editBtn.dataset.planEdit);
      const p = cachedPlans.find((x) => x.id === id);
      if (!p) return;
      $("plEditId").value = String(p.id);
      $("plName").value = p.name;
      $("plDesc").value = p.description || "";
      $("plMaxProfiles").value = String(p.maxProfiles);
      $("plAllowShared").checked = !!p.allowSharedProxies;
      $("plIsDefault").checked = !!p.isDefaultSignup;
      $("planFormTitle").textContent = `Edit Plan: ${p.name}`;
      $("btnCancelPlanEdit").style.display = "inline-flex";
      return;
    }
    const delBtn = e.target.closest("button[data-plan-del]");
    if (delBtn) {
      const id = Number(delBtn.dataset.planDel);
      await withBtnSpinner(delBtn, "...", async () => {
        try {
          await callHost("adminDeletePlan", { id });
          await loadAdminPlans();
          toast("Plan deleted", "info");
        } catch (err) { toast(err.message, "error"); }
      });
    }
  });

  // ---- Admin Users Module ----
  async function loadAdminUsers() {
    const tbody = $("usersTbody");
    if (!tbody) return;
    try {
      const res = await callHost("adminListUsers");
      const users = res.users || [];
      if (!users.length) {
        tbody.innerHTML = '<tr><td colspan="7" class="muted" style="text-align:center;padding:20px;">No users yet.</td></tr>';
        return;
      }
      tbody.innerHTML = users.map((u) => {
        const isAdm = (u.role || "user") === "admin";
        const planOpts = cachedPlans.map((p) =>
          `<option value="${p.id}" data-max="${p.maxProfiles}" data-shared="${p.allowSharedProxies ? 1 : 0}" data-name="${escapeHtml(p.name)}" ${u.planId === p.id ? "selected" : ""}>${escapeHtml(p.name)}</option>`
        ).join("");
        const verifiedChip = u.emailVerified
          ? '<span class="status-chip ok">Verified</span>'
          : '<span class="status-chip warn">Unverified</span>';
        const tfaChip = u.totpEnabled ? ' <span class="status-chip ok">2FA</span>' : '';
        return `
          <tr data-user-row="${u.id}">
            <td>
              <strong style="color:#fff;">${escapeHtml(u.email)}</strong>
              ${u.displayName ? `<div class="muted" style="font-size:12px;">${escapeHtml(u.displayName)}</div>` : ""}
            </td>
            <td>
              ${isAdm ? '<span class="tag-chip">ADMIN</span>' : `<select class="u-row-plan" data-uid="${u.id}">${planOpts}</select>`}
            </td>
            <td>
              ${isAdm ? `<span class="muted">${u.profilesUsed} / &infin;</span>` : `
                <div style="display:flex;align-items:center;gap:6px;">
                  <span style="font-weight:700;color:#fff;">${u.profilesUsed} /</span>
                  <input type="number" class="u-row-max" data-uid="${u.id}" min="1" value="${u.maxProfiles}" style="width:72px;" />
                </div>
              `}
            </td>
            <td>
              ${isAdm ? '<span class="status-chip ok">Full</span>' : `
                <label class="checkbox-row" style="cursor:pointer;">
                  <input type="checkbox" class="u-row-shared" data-uid="${u.id}" ${u.allowSharedProxies ? "checked" : ""} />
                  <span>Allow</span>
                </label>
              `}
            </td>
            <td>
              ${isAdm ? '<span class="status-chip ok">Active</span>' : `
                <select class="u-row-status" data-uid="${u.id}">
                  <option value="active" ${u.status === "active" ? "selected" : ""}>Active</option>
                  <option value="suspended" ${u.status === "suspended" ? "selected" : ""}>Suspended</option>
                </select>
              `}
            </td>
            <td>${verifiedChip}${tfaChip}</td>
            <td class="col-actions">
              ${isAdm ? '<span class="muted" style="font-size:12px;">Owner</span>' : `
                <div class="px-row-actions">
                  <button class="btn btn-sm btn-primary" data-u-save="${u.id}">Save</button>
                  <button class="btn btn-sm btn-danger" data-u-del="${u.id}">Delete</button>
                </div>
              `}
            </td>
          </tr>
        `;
      }).join("");
    } catch (err) {
      tbody.innerHTML = `<tr><td colspan="7" class="muted" style="padding:18px;">${escapeHtml(err.message)}</td></tr>`;
    }
  }

  $("btnRefreshUsers")?.addEventListener("click", (e) => withBtnSpinner(e.currentTarget, "Loading...", () => loadAdminPlans().then(loadAdminUsers)));

  $("usersTbody")?.addEventListener("change", (e) => {
    if (!e.target.classList.contains("u-row-plan")) return;
    const uid = e.target.dataset.uid;
    const opt = e.target.selectedOptions[0];
    if (!opt) return;
    const maxEl = document.querySelector(`.u-row-max[data-uid="${uid}"]`);
    const shEl = document.querySelector(`.u-row-shared[data-uid="${uid}"]`);
    if (maxEl && opt.dataset.max) maxEl.value = opt.dataset.max;
    if (shEl && opt.dataset.shared !== undefined) shEl.checked = opt.dataset.shared === "1";
  });

  $("usersTbody")?.addEventListener("click", async (e) => {
    const saveBtn = e.target.closest("button[data-u-save]");
    if (saveBtn) {
      const uid = Number(saveBtn.dataset.uSave);
      const planSel = document.querySelector(`.u-row-plan[data-uid="${uid}"]`);
      const planOpt = planSel?.selectedOptions[0];
      const planId = planSel && planSel.value ? Number(planSel.value) : null;
      const plan = planOpt?.dataset.name || "Free";
      const maxProfiles = Math.max(1, Number(document.querySelector(`.u-row-max[data-uid="${uid}"]`)?.value) || 3);
      const allowSharedProxies = !!document.querySelector(`.u-row-shared[data-uid="${uid}"]`)?.checked;
      const status = document.querySelector(`.u-row-status[data-uid="${uid}"]`)?.value || "active";
      await withBtnSpinner(saveBtn, "Saving...", async () => {
        try {
          await callHost("adminUpdateUser", { userId: uid, planId, plan, maxProfiles, allowSharedProxies, status });
          toast("User updated!", "success");
          await loadAdminUsers();
        } catch (err) { toast(err.message, "error"); }
      });
      return;
    }
    const delBtn = e.target.closest("button[data-u-del]");
    if (delBtn) {
      const uid = Number(delBtn.dataset.uDel);
      await withBtnSpinner(delBtn, "...", async () => {
        try {
          await callHost("adminDeleteUser", { userId: uid });
          toast("User deleted", "info");
          await loadAdminUsers();
        } catch (err) { toast(err.message, "error"); }
      });
    }
  });

  $("btnCreateUser")?.addEventListener("click", async (e) => {
    const planSel = $("nuPlan");
    const planOpt = planSel?.selectedOptions[0];
    const planId = planSel && planSel.value ? Number(planSel.value) : null;
    const plan = planOpt?.dataset.name || "Free";
    const email = $("nuEmail").value.trim();
    const password = $("nuPass").value;
    if (!email || password.length < 6) {
      toast("Valid email and password (min 6 chars) required", "error");
      return;
    }
    await withBtnSpinner(e.currentTarget, "Creating...", async () => {
      try {
        await callHost("adminCreateUser", {
          displayName: $("nuName").value.trim(),
          email,
          password,
          role: "user",
          planId,
          plan,
          maxProfiles: Math.max(1, Number($("nuMaxProfiles").value) || 3),
          allowSharedProxies: $("nuAllowShared").checked
        });
        $("nuName").value = "";
        $("nuEmail").value = "";
        $("nuPass").value = "";
        toast("User created!", "success");
        await loadAdminPlans();
        await loadAdminUsers();
      } catch (err) { toast(err.message, "error"); }
    });
  });

  // ---- Admin SMTP Settings ----
  async function loadAdminSmtp() {
    if (!$("smtpHost")) return;
    try {
      const res = await callHost("adminGetSmtp");
      const s = res.smtp || {};
      $("smtpHost").value = s.host || "";
      $("smtpPort").value = String(s.port || 465);
      $("smtpEnc").value = s.encryption || "ssl";
      $("smtpUser").value = s.username || "";
      $("smtpPass").value = "";
      $("smtpPass").placeholder = s.hasPassword ? "Saved (leave blank to keep)" : "SMTP password / app password";
      $("smtpFromEmail").value = s.fromEmail || "";
      $("smtpFromName").value = s.fromName || "ProfileVault";
      $("smtpSignupEnabled").checked = s.signupEnabled !== false;
      $("smtpStatusText").textContent = s.host ? `Configured: ${s.host}:${s.port}` : "Not configured yet.";
    } catch (err) {
      $("smtpStatusText").textContent = err.message;
    }
  }

  $("smtpEnc")?.addEventListener("change", () => {
    const enc = $("smtpEnc").value;
    if (enc === "ssl" && $("smtpPort").value === "587") $("smtpPort").value = "465";
    else if (enc === "tls" && $("smtpPort").value === "465") $("smtpPort").value = "587";
  });

  $("btnSaveSmtp")?.addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Saving...", async () => {
      try {
        const res = await callHost("adminSaveSmtp", {
          host: $("smtpHost").value.trim(),
          port: Number($("smtpPort").value) || 465,
          encryption: $("smtpEnc").value,
          username: $("smtpUser").value.trim(),
          password: $("smtpPass").value,
          fromEmail: $("smtpFromEmail").value.trim(),
          fromName: $("smtpFromName").value.trim() || "ProfileVault",
          signupEnabled: $("smtpSignupEnabled").checked
        });
        $("smtpPass").value = "";
        $("smtpStatusText").textContent = res.message || "SMTP settings saved!";
        toast("SMTP settings saved!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnTestSmtp")?.addEventListener("click", async (e) => {
    const toEmail = $("smtpTestEmail").value.trim() || (state.cloudAuth && state.cloudAuth.email) || "";
    if (!toEmail) { toast("Enter a test email address", "error"); return; }
    await withBtnSpinner(e.currentTarget, "Sending...", async () => {
      try {
        const res = await callHost("adminTestSmtp", { toEmail });
        $("smtpStatusText").textContent = res.message || "Test email sent!";
        toast(res.message || "Test email sent!", "success");
      } catch (err) {
        $("smtpStatusText").textContent = err.message;
        toast(err.message, "error");
      }
    });
  });

  let pending2fa = null;

  function renderCloudAuth() {
    const a = state.cloudAuth || {};
    const loggedIn = !!a.authenticated;
    $("cloudAuthCard").style.display = loggedIn ? "none" : "grid";
    $("cloudSignedInCard").style.display = loggedIn ? "grid" : "none";
    $("cloudTopActions").style.display = loggedIn ? "flex" : "none";
    $("navAccountLabel").textContent = loggedIn ? (a.email || "Account").split("@")[0] : "Cloud Sync";
    $("cApiUrl").value = a.apiBaseUrl || state.brand.apiBaseUrl || "https://antidetect.previewforge.online";
    if (loggedIn) {
      $("cUserEmail").textContent = a.email || "";
      $("cUserServer").textContent = a.apiBaseUrl || "";
      $("cUser2faStatus").textContent = a.totpEnabled ? "Enabled" : "Disabled";
      $("btnEnable2fa").style.display = a.totpEnabled ? "none" : "inline-flex";
      $("btnDisable2fa").style.display = a.totpEnabled ? "inline-flex" : "none";
    }
    refreshWgDefaultKeyInput();
  }

  $("btnCloudLogin").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Signing in...", async () => {
      try {
        const email = $("cEmail").value.trim();
        const password = $("cPassword").value;
        const apiUrl = $("cApiUrl").value.trim();
        const res = await callHost("cloudLogin", { email, password, apiUrl });
        if (res.requires2fa) {
          pending2fa = { challengeToken: res.challengeToken, email, password, apiUrl: res.apiBaseUrl };
          $("c2faBox").style.display = "block";
          $("btnCloudVerify2fa").style.display = "inline-flex";
          $("btnCloudLogin").style.display = "none";
          $("btnCloudRegister").style.display = "none";
          toast("Enter your 6-digit 2FA authenticator code", "info");
          return;
        }
        state.cloudAuth = res.auth;
        renderCloudAuth();
        toast("Signed in! Pulling cloud profiles...", "success");
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        renderProfiles();
        renderProxies();
        toast(sync.message || "Synced!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnCloudVerify2fa").addEventListener("click", async (e) => {
    if (!pending2fa) return;
    await withBtnSpinner(e.currentTarget, "Verifying...", async () => {
      try {
        const res = await callHost("cloudVerify2fa", {
          ...pending2fa,
          code: $("c2faCode").value.trim()
        });
        pending2fa = null;
        $("c2faBox").style.display = "none";
        $("btnCloudVerify2fa").style.display = "none";
        $("btnCloudLogin").style.display = "inline-flex";
        $("btnCloudRegister").style.display = "inline-flex";
        state.cloudAuth = res.auth;
        renderCloudAuth();
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        renderProfiles();
        renderProxies();
        toast(sync.message || "2FA verified & synced!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnCloudRegister").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Creating...", async () => {
      try {
        const res = await callHost("cloudRegister", {
          email: $("cEmail").value.trim(),
          password: $("cPassword").value,
          displayName: $("cDisplayName").value.trim(),
          apiUrl: $("cApiUrl").value.trim()
        });
        state.cloudAuth = res.auth;
        renderCloudAuth();
        toast("Account created & signed in!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  async function loadDashboard() {
    const auth = state.cloudAuth || {};
    const uEl = $("dashUserDetails");
    if (uEl) {
      const isAdm = (auth.role || "user") === "admin";
      const quotaText = isAdm
        ? `${state.profiles.length} / Unlimited`
        : `${state.profiles.length} / ${auth.maxProfiles || 3}`;
      uEl.innerHTML =
        `<div><strong style="color:#fff;">Account:</strong> ${escapeHtml(auth.email || "Not signed in")}</div>` +
        `<div><strong style="color:#fff;">Plan:</strong> ${escapeHtml(auth.plan || (isAdm ? "Admin" : "Free"))} (${quotaText} profiles)</div>` +
        `<div><strong style="color:#fff;">Shared Proxies:</strong> ${(isAdm || auth.allowSharedProxies) ? "Allowed" : "Own Proxies Only"}</div>` +
        `<div><strong style="color:#fff;">2FA:</strong> ${auth.totpEnabled ? "Enabled" : "Not enabled"}</div>`;
    }
    const cEl = $("dashProfilesCount");
    if (cEl) cEl.textContent = String(state.profiles.length);
    const pxCountEl = $("dashProxiesCount");
    if (pxCountEl) pxCountEl.textContent = String(state.proxies.length);
    const pxMetaEl = $("dashProxiesMeta");
    if (pxMetaEl) {
      const wgCount = state.proxies.filter((x) => String(x.protocol || "").toLowerCase() === "wireguard").length;
      pxMetaEl.textContent = wgCount > 0 ? `${wgCount} Surfshark / WireGuard · ${state.proxies.length - wgCount} HTTP/SOCKS5` : "Add HTTP, SOCKS5, or Surfshark .conf";
    }
    const listEl = $("dashAccountsList");
    if (listEl) {
      if (!state.profiles.length) {
        listEl.innerHTML = '<div class="muted">No profiles saved yet. Click + Add Profile in All Profiles!</div>';
      } else {
        listEl.innerHTML = state.profiles.map((p) => {
          const isRun = state.runningIds.has(p.id);
          const pxLabel = getProxyLabel(p);
          return `<div class="dash-profile-row">
            <div style="min-width:0;flex:1;">
              <div class="profile-title-row">
                <span style="font-weight:700;color:#fff;font-size:15px;">${escapeHtml(p.name)}</span>
                ${purposeBadgeHtml(p)}
              </div>
              <div class="dash-profile-meta">
                <span class="status-pill ${isRun ? "running" : ""}"><span class="sdot"></span>${isRun ? "Running" : "Ready"}</span>
                <span class="px-country-pill">${escapeHtml(p.country || "US")} · ${escapeHtml(p.timezone || "UTC")}</span>
                <span class="muted" style="font-size:12.5px;">Proxy: ${escapeHtml(pxLabel)}</span>
              </div>
            </div>
            <button class="btn btn-sm ${isRun ? "btn-danger" : "btn-primary"}" data-dash-act="${isRun ? "stop" : "start"}" data-id="${escapeHtml(p.id)}">${isRun ? "Stop" : "Start"}</button>
          </div>`;
        }).join("");
      }
    }
  }

  $("dashAccountsList")?.addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-dash-act]");
    if (!btn) return;
    const id = btn.dataset.id;
    const act = btn.dataset.dashAct;
    await withBtnSpinner(btn, act === "start" ? "Starting..." : "Stopping...", async () => {
      try {
        if (act === "start") {
          const res = await launchProfileSafe(id);
          if (!res) return;
          state.runningIds.add(id);
          toast("Profile started", "success");
        } else {
          await callHost("stopProfile", { id });
          state.runningIds.delete(id);
          toast("Profile stopped", "info");
        }
        renderProfiles();
        loadDashboard();
      } catch (err) {
        toast(err.message, "error");
      }
    });
  });

  $("btnTestConnection")?.addEventListener("click", async (e) => {
    const el = $("dashConnStatus");
    if (el) { el.textContent = "Testing connection to server..."; el.style.color = ""; }
    await withBtnSpinner(e.currentTarget, "Testing...", async () => {
      try {
        const r = await callHost("testConnection");
        if (el) {
          el.textContent = r.message;
          el.style.color = r.ok ? "#4ade80" : "#f87171";
        }
        toast(r.message, r.ok ? "success" : "error");
      } catch (err) {
        if (el) { el.textContent = err.message; el.style.color = "#f87171"; }
        toast(err.message, "error");
      }
    });
  });

  async function doGlobalSyncPull(e) {
    const triggerBtn = e && e.currentTarget ? e.currentTarget : $("btnGlobalSync");
    await withBtnSpinner(triggerBtn, "Syncing...", async () => {
      try {
        const sync = await callHost("cloudSyncPull");
        state.profiles = sync.profiles || [];
        state.proxies = sync.proxies || [];
        renderProfiles();
        renderProxies();
        loadDashboard();
        toast(sync.message || "Synced from server", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  }

  $("btnGlobalSync")?.addEventListener("click", doGlobalSyncPull);

  async function doCloudLogout(e) {
    const triggerBtn = e && e.currentTarget ? e.currentTarget : $("btnGlobalLogout");
    await withBtnSpinner(triggerBtn, "Signing out...", async () => {
      const res = await callHost("cloudLogout");
      state.runningIds.clear();
      state.cloudAuth = res.auth;
      renderProfiles();
      renderCloudAuth();
      applyGates();
      runAppProxyLiveTest(null);
      toast("Signed out & closed all running browsers", "info");
    });
  }

  $("btnGlobalLogout")?.addEventListener("click", doCloudLogout);
  $("btnCloudLogout")?.addEventListener("click", doCloudLogout);
  $("btnSidebarLogout")?.addEventListener("click", doCloudLogout);

  $("btnCloudSyncPull")?.addEventListener("click", doGlobalSyncPull);

  $("btnCloudPushAll")?.addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Uploading...", async () => {
      try {
        const res = await callHost("cloudPushAll");
        toast(res.message || "Uploaded!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnSetup2fa").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Loading...", async () => {
      try {
        const res = await callHost("cloudSetup2fa");
        $("c2faSetupArea").style.display = "block";
        $("c2faSecret").textContent = res.secret || "";
        if (res.qrDataUri) {
          $("c2faQrImg").src = res.qrDataUri;
          $("c2faQrImg").style.display = "block";
        }
        toast("Scan the QR code with Google Authenticator!", "info");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnEnable2fa").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Enabling...", async () => {
      try {
        const res = await callHost("cloudEnable2fa", { code: $("cManage2faCode").value.trim() });
        state.cloudAuth = res.auth;
        $("c2faSetupArea").style.display = "none";
        renderCloudAuth();
        toast("2FA enabled!", "success");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  $("btnDisable2fa").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Disabling...", async () => {
      try {
        const res = await callHost("cloudDisable2fa", { code: $("cManage2faCode").value.trim() });
        state.cloudAuth = res.auth;
        renderCloudAuth();
        toast("2FA disabled.", "info");
      } catch (err) { toast(err.message, "error"); }
    });
  });

  // Event Wiring
  document.querySelectorAll(".nav-item").forEach((btn) => {
    btn.addEventListener("click", () => switchView(btn.dataset.view));
  });

  $("searchInput").addEventListener("input", renderProfiles);
  $("statusFilter").addEventListener("change", () => {
    try { localStorage.setItem(getStatusFilterKey(), $("statusFilter").value); } catch {}
    renderProfiles();
  });
  loadSavedStatusFilter();
  $("btnCreateProfile").addEventListener("click", () => openProfileModal());
  $("btnEmptyCreate").addEventListener("click", () => openProfileModal());
  $("btnCloseProfileModal").addEventListener("click", closeProfileModal);
  $("btnCancelProfile").addEventListener("click", closeProfileModal);

  // Close drawer/modal when clicking outside the form on the backdrop (or pressing Escape)
  $("profileModal")?.addEventListener("mousedown", (e) => {
    if (e.target === $("profileModal")) closeProfileModal();
  });
  function closeProxyModal() {
    const pm = $("proxyModal");
    if (!pm) return;
    pm.classList.remove("is-open");
    setTimeout(() => {
      if (!pm.classList.contains("is-open")) pm.style.display = "none";
    }, 220);
  }

  $("proxyModal")?.addEventListener("mousedown", (e) => {
    if (e.target === $("proxyModal")) closeProxyModal();
  });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") {
      if ($("profileModal")?.style.display === "flex") closeProfileModal();
      if ($("proxyModal")?.style.display === "flex") closeProxyModal();
    }
  });
  const SEED_EDIT_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" width="15" height="15"><path d="M12 20h9"/><path d="M16.5 3.5a2.12 2.12 0 1 1 3 3L7 19l-4 1 1-4Z"/></svg>';
  const SEED_LOCK_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" width="15" height="15"><rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>';
  let seedIsEditMode = false;
  function setSeedLocked(locked, isEdit) {
    seedIsEditMode = !!isEdit;
    const inp = $("pSeed");
    const rand = $("btnRandomSeed");
    const toggle = $("btnToggleSeedLock");
    const confirmBar = $("seedUnlockConfirm");
    const note = $("seedUnlockNote");
    if (confirmBar) confirmBar.hidden = true;
    if (!isEdit) {
      if (inp) inp.disabled = false;
      if (rand) { rand.disabled = false; rand.style.display = ""; }
      if (toggle) toggle.style.display = "none";
      if (note) note.hidden = true;
      return;
    }
    if (inp) inp.disabled = !!locked;
    if (rand) {
      rand.disabled = !!locked;
      rand.style.display = locked ? "none" : "";
    }
    if (toggle) {
      toggle.style.display = "inline-flex";
      toggle.innerHTML = locked ? SEED_EDIT_SVG : SEED_LOCK_SVG;
      toggle.title = locked ? "Edit Fingerprint Seed" : "Lock Fingerprint Seed";
      toggle.setAttribute("aria-label", toggle.title);
    }
    if (note) note.hidden = !!locked;
  }
  $("btnToggleSeedLock")?.addEventListener("click", () => {
    const inp = $("pSeed");
    const confirmBar = $("seedUnlockConfirm");
    if (!inp) return;
    if (inp.disabled) {
      if (confirmBar) confirmBar.hidden = !confirmBar.hidden;
    } else {
      setSeedLocked(true, true);
    }
  });
  $("btnSeedCancelUnlock")?.addEventListener("click", () => {
    if ($("seedUnlockConfirm")) $("seedUnlockConfirm").hidden = true;
  });
  $("btnSeedConfirmUnlock")?.addEventListener("click", () => {
    setSeedLocked(false, true);
    $("pSeed")?.focus();
  });
  $("btnRandomSeed").addEventListener("click", () => {
    if ($("pSeed").disabled) return;
    $("pSeed").value = Math.floor(10000 + Math.random() * 900000000);
  });

  // Dolphin Anty-style Purpose / Platform preset auto-bookmarks
  const PURPOSE_PRESETS = {
    google: {
      startUrl: "https://mail.google.com",
      bookmarks: [
        "Gmail | https://mail.google.com",
        "Google Account | https://myaccount.google.com",
        "Family Group | https://myaccount.google.com/family/details",
        "Google Drive | https://drive.google.com",
        "YouTube | https://www.youtube.com",
        "Google Search | https://www.google.com"
      ]
    },
    facebook: {
      startUrl: "https://www.facebook.com",
      bookmarks: [
        "Facebook | https://www.facebook.com",
        "Ads Manager | https://adsmanager.facebook.com",
        "Business Suite | https://business.facebook.com",
        "Business Settings | https://business.facebook.com/settings",
        "Profile | https://www.facebook.com/me"
      ]
    },
    tiktok: {
      startUrl: "https://www.tiktok.com",
      bookmarks: [
        "TikTok | https://www.tiktok.com",
        "TikTok Studio | https://www.tiktok.com/tiktokstudio",
        "TikTok Ads | https://ads.tiktok.com",
        "TikTok Seller | https://seller.tiktok.com"
      ]
    },
    youtube: {
      startUrl: "https://www.youtube.com",
      bookmarks: [
        "YouTube | https://www.youtube.com",
        "YouTube Studio | https://studio.youtube.com",
        "Google Account | https://myaccount.google.com"
      ]
    },
    instagram: {
      startUrl: "https://www.instagram.com",
      bookmarks: [
        "Instagram | https://www.instagram.com",
        "Meta Business | https://business.facebook.com",
        "Ads Manager | https://adsmanager.facebook.com"
      ]
    }
  };

  const proxyTestTimers = {};
  function clearInlineProxyStatus(profileId) {
    if (!profileId) return;
    if (proxyTestTimers[profileId]) {
      clearTimeout(proxyTestTimers[profileId]);
      delete proxyTestTimers[profileId];
    }
    delete state.proxyTestResults[profileId];
    const esc = (window.CSS && CSS.escape) ? CSS.escape(profileId) : profileId.replace(/"/g, '\\"');
    const b = document.querySelector(`[data-prof-badge="${esc}"]`);
    if (b) {
      b.hidden = true;
      b.className = "prof-px-badge";
      b.textContent = "";
      b.title = "";
    }
    const s = document.querySelector(`[data-prof-status="${esc}"]`);
    if (s) {
      s.textContent = "";
      s.className = "px-live-status";
    }
  }

  function setInlineProxyStatus(profileId, tr) {
    if (!profileId) return;
    if (proxyTestTimers[profileId]) {
      clearTimeout(proxyTestTimers[profileId]);
      delete proxyTestTimers[profileId];
    }
    state.proxyTestResults[profileId] = tr;
    const esc = (window.CSS && CSS.escape) ? CSS.escape(profileId) : profileId.replace(/"/g, '\\"');
    const b = document.querySelector(`[data-prof-badge="${esc}"]`);
    if (b) {
      if (tr.testing) {
        b.hidden = false;
        b.className = "prof-px-badge testing";
        b.textContent = "Testing...";
        b.title = "";
      } else if (tr.ok) {
        b.hidden = false;
        b.className = "prof-px-badge ok";
        b.textContent = "✓ Connected";
        b.title = tr.message || "";
      } else {
        b.hidden = false;
        b.className = "prof-px-badge err";
        b.textContent = "✕ Failed";
        b.title = tr.message || "";
      }
    }
    const s = document.querySelector(`[data-prof-status="${esc}"]`);
    if (s) {
      if (tr.testing) {
        s.textContent = "Checking live IP...";
        s.className = "px-live-status";
      } else if (tr.ok) {
        s.textContent = `● ${tr.message}`;
        s.className = "px-live-status ok";
      } else {
        s.textContent = `✕ ${tr.message}`;
        s.className = "px-live-status err";
      }
    }
    if (!tr.testing) {
      proxyTestTimers[profileId] = setTimeout(() => clearInlineProxyStatus(profileId), 15000);
    }
  }

  async function runInlineProxyTest(profileId, pxId, btn = null) {
    if (!profileId || !pxId) return;
    setInlineProxyStatus(profileId, { testing: true, ok: false, message: "" });
    const exec = async () => {
      try {
        const r = await callHost("testProxy", { id: pxId });
        if (r && r.ok) {
          setInlineProxyStatus(profileId, { testing: false, ok: true, message: r.message || "Connected" });
        } else {
          const msg = (r && r.message) ? r.message : "Proxy test failed";
          setInlineProxyStatus(profileId, { testing: false, ok: false, message: msg });
        }
      } catch (err) {
        setInlineProxyStatus(profileId, { testing: false, ok: false, message: err.message || "Proxy test failed" });
      }
    };
    if (btn) await withBtnSpinner(btn, "...", exec);
    else await exec();
  }

  // Animated floating Note Preview Card on hover over NOTES column
  (() => {
    const card = document.createElement("div");
    card.id = "noteTooltipCard";
    card.className = "note-tooltip-card";
    card.innerHTML = `
      <div class="ntc-head">
        <span class="ntc-title">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" width="13" height="13"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6M8 13h8M8 17h5"/></svg>
          <span class="ntc-name"></span>
        </span>
        <span class="ntc-pill">NOTE</span>
      </div>
      <div class="ntc-body"></div>
    `;
    document.body.appendChild(card);
    const nameEl = card.querySelector(".ntc-name");
    const bodyEl = card.querySelector(".ntc-body");
    let hideTimer = null;

    const pillEl = card.querySelector(".ntc-pill");
    const showFor = (el, kind) => {
      const id = kind === "tag" ? el.dataset.tagId : el.dataset.noteId;
      const p = state.profiles.find((x) => x.id === id);
      if (!p) return;
      const content = kind === "tag"
        ? (p.tags || []).filter(Boolean).join("\n")
        : (p.notes || "").trim();
      if (!content) return;
      clearTimeout(hideTimer);
      nameEl.textContent = p.name || "Profile";
      if (pillEl) pillEl.textContent = kind === "tag" ? "TAGS" : "NOTE";
      bodyEl.textContent = content;

      card.classList.add("measuring");
      const r = el.getBoundingClientRect();
      const cw = Math.min(340, Math.max(240, card.offsetWidth || 280));
      const ch = Math.min(280, card.offsetHeight || 120);
      card.classList.remove("measuring");

      let left = r.left + r.width / 2 - cw / 2;
      left = Math.max(12, Math.min(left, window.innerWidth - cw - 12));
      const spaceBelow = window.innerHeight - r.bottom - 14;
      const openUp = spaceBelow < ch && r.top > spaceBelow;
      const top = openUp ? Math.max(12, r.top - ch - 10) : Math.min(window.innerHeight - ch - 12, r.bottom + 10);

      card.style.left = `${left}px`;
      card.style.top = `${top}px`;
      card.style.width = `${cw}px`;
      card.classList.toggle("open-up", openUp);
      requestAnimationFrame(() => card.classList.add("visible"));
    };

    const scheduleHide = () => {
      clearTimeout(hideTimer);
      hideTimer = setTimeout(() => card.classList.remove("visible"), 110);
    };

    $("profilesTbody")?.addEventListener("mouseover", (e) => {
      const chip = e.target.closest(".note-preview-chip");
      if (chip) { showFor(chip, "note"); return; }
      const tagWrap = e.target.closest(".tags-wrap, .inline-tag-more");
      if (tagWrap) showFor(tagWrap, "tag");
    });
    $("profilesTbody")?.addEventListener("mouseout", (e) => {
      const el = e.target.closest(".note-preview-chip, .tags-wrap, .inline-tag-more");
      if (!el) return;
      const rel = e.relatedTarget;
      if (rel && (el.contains(rel) || card.contains(rel))) return;
      scheduleHide();
    });
    card.addEventListener("mouseenter", () => clearTimeout(hideTimer));
    card.addEventListener("mouseleave", scheduleHide);
    document.addEventListener("scroll", () => card.classList.remove("visible"), true);
    window.addEventListener("resize", () => card.classList.remove("visible"));
  })();

  // Inline quick proxy switcher directly inside All Profiles table
  $("profilesTbody")?.addEventListener("change", async (e) => {
    const sel = e.target.closest("select.prof-px-select");
    if (!sel) return;
    const id = sel.dataset.id;
    const p = state.profiles.find((x) => x.id === id);
    if (!p) return;
    const newProxyId = sel.value || null;
    if ((p.proxyId || null) === newProxyId) return;

    const updated = { ...p, proxyId: newProxyId, proxyOverride: "" };
    if (!newProxyId) {
      const localTz = Intl.DateTimeFormat().resolvedOptions().timeZone || state.settings.defaultTimezone || "Asia/Karachi";
      updated.timezone = localTz;
      if (localTz.toLowerCase().includes("karachi")) updated.country = "PK";
      else if (localTz.toLowerCase().includes("london")) updated.country = "GB";
    } else {
      const px = state.proxies.find((x) => x.id === newProxyId);
      if (px && px.country) {
        const code = String(px.country).trim().toUpperCase();
        updated.country = code;
        const tzMap = window.__pvCountryTzMap;
        if (tzMap && tzMap[code]) updated.timezone = tzMap[code];
      }
    }

    const wrap = sel.closest(".pv-select-wrap");
    if (wrap) wrap.classList.add("is-saving");
    try {
      const res = await callHost("saveProfile", updated);
      state.profiles = res.profiles || state.profiles;
      delete state.proxyTestResults[id];
      renderProfiles();
      if (newProxyId) {
        runInlineProxyTest(id, newProxyId);
      }
    } catch (err) {
      toast(err.message || "Failed to update profile proxy", "error");
      renderProfiles();
    }
  });

  $("pProxyId")?.addEventListener("change", () => {
    const pxId = $("pProxyId").value;
    if (!pxId) {
      const localTz = Intl.DateTimeFormat().resolvedOptions().timeZone || state.settings.defaultTimezone || "Asia/Karachi";
      const tzEl = $("pTimezone");
      if (tzEl) {
        tzEl.value = localTz;
        tzEl.dispatchEvent(new Event("change", { bubbles: true }));
      }
      const pCountryEl = $("pCountry");
      if (pCountryEl && localTz.toLowerCase().includes("karachi")) {
        pCountryEl.value = "PK";
        pCountryEl.dispatchEvent(new Event("change", { bubbles: true }));
      } else if (pCountryEl && localTz.toLowerCase().includes("london")) {
        pCountryEl.value = "GB";
        pCountryEl.dispatchEvent(new Event("change", { bubbles: true }));
      }
      toast(`Reset to local timezone (${localTz})${pCountryEl ? " & Country (" + pCountryEl.value + ")" : ""}`, "info");
      return;
    }
    const px = state.proxies.find((x) => x.id === pxId);
    if (!px || !px.country) return;
    const code = String(px.country).trim().toUpperCase();
    const pCountryEl = $("pCountry");
    if (pCountryEl) {
      pCountryEl.value = code;
      pCountryEl.dispatchEvent(new Event("change", { bubbles: true }));
      const cWrap = pCountryEl.closest(".pv-select-wrap");
      if (cWrap) cWrap.classList.remove("open");
    }
    const tzEl = $("pTimezone");
    toast(`Matched Country (${getCountryFullName(code)})${tzEl && tzEl.value ? " & Timezone (" + tzEl.value + ")" : ""}!`, "success");
  });

  $("pPurpose")?.addEventListener("change", () => {
    const key = $("pPurpose").value;
    const preset = PURPOSE_PRESETS[key];
    const bmEl = $("pBookmarks");
    if (!preset) {
      if (bmEl) bmEl.value = "";
      return;
    }
    if (bmEl) {
      // Replace with ONLY the selected preset's bookmarks (BrowserLeaks is always kept on launch)
      bmEl.value = preset.bookmarks.join("\n");
    }
    if ($("pStartUrl")) {
      $("pStartUrl").value = preset.startUrl;
    }
    toast(`Set ${preset.bookmarks.length} ${key.charAt(0).toUpperCase() + key.slice(1)} bookmarks & updated Start URL!`, "success");
  });

  $("pTotpSecret")?.addEventListener("input", refreshTotpPreview);
  $("btnToggleAccPass")?.addEventListener("click", () => {
    const inp = $("pAccPass");
    const btn = $("btnToggleAccPass");
    if (!inp || !btn) return;
    if (inp.type === "password") { inp.type = "text"; btn.textContent = "Hide"; }
    else { inp.type = "password"; btn.textContent = "Show"; }
  });
  $("btnCopyAccPass")?.addEventListener("click", async () => {
    const val = $("pAccPass")?.value || "";
    if (!val) { toast("Password is empty", "info"); return; }
    await navigator.clipboard.writeText(val);
    toast("Password copied!", "success");
  });
  $("btnCopyTotp")?.addEventListener("click", async () => {
    const secret = $("pTotpSecret")?.value.trim() || "";
    const code = await generateTotpCode(secret);
    if (!code) { toast("Enter a valid Base32 2FA key first", "error"); return; }
    await navigator.clipboard.writeText(code);
    const rem = 30 - (Math.floor(Date.now() / 1000) % 30);
    toast(`2FA code copied: ${code.slice(0, 3)} ${code.slice(3)} (${rem}s left)`, "success");
  });

  $("btnSaveProfile").addEventListener("click", async () => {
    const existingProfile = $("pId").value ? state.profiles.find((x) => x.id === $("pId").value) : null;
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
      seed: (existingProfile && $("pSeed").disabled) ? existingProfile.seed : (Number($("pSeed").value) || Math.floor(10000 + Math.random() * 900000000)),
      startUrl: $("pStartUrl").value.trim(),
      allowedUrls: $("pAllowedUrls").value.split(/\r?\n/).map((u) => u.trim()).filter(Boolean),
      tags: $("pTags").value.split(",").map((t) => t.trim()).filter(Boolean),
      notes: $("pNotes").value.trim(),
      accountUsername: $("pAccUser") ? $("pAccUser").value.trim() : "",
      accountPassword: $("pAccPass") ? $("pAccPass").value : "",
      totpSecret: $("pTotpSecret") ? $("pTotpSecret").value.trim() : "",
      backupCodes: $("pBackupCodes") ? $("pBackupCodes").value.trim() : "",
      profileBookmarks: $("pBookmarks") ? $("pBookmarks").value.trim() : "",
      purpose: $("pPurpose") ? $("pPurpose").value : "",
      savedPasswords: currentSavedPasswords,
      installedExtensionIds: (existingProfile && Array.isArray(existingProfile.installedExtensionIds)) ? existingProfile.installedExtensionIds : []
    };
    await withBtnSpinner($("btnSaveProfile"), "Saving...", async () => {
      try {
        const res = await callHost("saveProfile", profile);
        state.profiles = res.profiles || state.profiles;

        const rawCookies = ($("pCookies").value || "").trim();
        const savedProfileId = (res.profile && res.profile.id) || profile.id;
        if (rawCookies && savedProfileId) {
          const cRes = await callHost("importCookies", { profileId: savedProfileId, raw: rawCookies });
          toast(cRes.message || "Cookies saved", "success");
        } else if (res.syncedToCloud) {
          toast("Profile saved & synced to cloud!", "success");
        } else {
          toast("Profile saved locally (will sync when online)", "info");
        }

        closeProfileModal();
        renderProfiles();
      } catch (err) {
        toast(err.message, "error");
      }
    });
  });

  $("btnLoadCookiesFile").addEventListener("click", async () => {
    try {
      const res = await callHost("browseCookiesFile");
      if (res && res.content) {
        $("pCookies").value = res.content;
        toast(`Loaded ${res.fileName}`, "info");
      }
    } catch (err) { toast(err.message, "error"); }
  });

  $("btnImportCookiesLive").addEventListener("click", async () => {
    const id = $("pId").value;
    const raw = ($("pCookies").value || "").trim();
    if (!id) return toast("Save the profile first, then import cookies.", "info");
    if (!raw) return toast("Paste cookies first.", "error");
    try {
      const res = await callHost("importCookies", { profileId: id, raw });
      toast(res.message || "Cookies imported", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  $("btnExportCookies").addEventListener("click", async () => {
    const id = $("pId").value;
    if (!id) return toast("Save and start the profile first to export cookies.", "info");
    try {
      const res = await callHost("exportCookies", { profileId: id });
      $("pCookies").value = res.json || "[]";
      if (navigator.clipboard && res.json) {
        try { await navigator.clipboard.writeText(res.json); } catch {}
      }
      toast("Cookies exported & copied to clipboard!", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  function askProxyFailConsent(reason) {
    return new Promise((resolve) => {
      const modal = $("proxyFailModal");
      const reasonEl = $("proxyFailReason");
      if (!modal) { resolve(false); return; }
      if (reasonEl) reasonEl.textContent = reason || "Proxy could not connect.";
      modal.style.display = "flex";
      const cleanup = (val) => {
        modal.style.display = "none";
        $("btnProxyFailCancel")?.removeEventListener("click", onCancel);
        $("btnCloseProxyFail")?.removeEventListener("click", onCancel);
        $("btnProxyFailProceed")?.removeEventListener("click", onProceed);
        resolve(val);
      };
      const onCancel = () => cleanup(false);
      const onProceed = () => cleanup(true);
      $("btnProxyFailCancel")?.addEventListener("click", onCancel);
      $("btnCloseProxyFail")?.addEventListener("click", onCancel);
      $("btnProxyFailProceed")?.addEventListener("click", onProceed);
    });
  }

  async function launchProfileSafe(id) {
    let res = await callHost("launchProfile", { id });
    if (res && res.proxyFailed) {
      const proceed = await askProxyFailConsent(res.message);
      if (!proceed) {
        toast("Launch cancelled — proxy required to protect your IP", "info");
        return null;
      }
      res = await callHost("launchProfile", { id, allowDirectOnProxyFail: true });
    }
    return res;
  }

  $("profilesTbody").addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-action]");
    if (!btn) return;
    const id = btn.dataset.id;
    const action = btn.dataset.action;
    try {
      if (action === "start") {
        if (btn.disabled) return;
        const origHtml = btn.innerHTML;
        btn.disabled = true;
        btn.classList.add("is-loading");
        btn.innerHTML = '<span class="btn-spinner"></span><span>Starting...</span>';
        try {
          const res = await launchProfileSafe(id);
          if (!res) {
            btn.disabled = false;
            btn.classList.remove("is-loading");
            btn.innerHTML = origHtml;
            return;
          }
          state.runningIds.add(id);
          renderProfiles();
          toast(`Profile launched (CDP: ${res.debugPort || "off"})`, "success");
        } catch (startErr) {
          btn.disabled = false;
          btn.classList.remove("is-loading");
          btn.innerHTML = origHtml;
          throw startErr;
        }
      } else if (action === "stop") {
        if (btn.disabled) return;
        const origHtml = btn.innerHTML;
        btn.disabled = true;
        btn.classList.add("is-loading");
        btn.innerHTML = '<span class="btn-spinner"></span><span>Stopping...</span>';
        try {
          const res = await callHost("stopProfile", { id });
          state.runningIds.delete(id);
          renderProfiles();
          if (!res.syncedCookies) {
            toast("Profile stopped", "info");
          }
        } catch (stopErr) {
          btn.disabled = false;
          btn.classList.remove("is-loading");
          btn.innerHTML = origHtml;
          throw stopErr;
        }
      } else if (action === "testProxy") {
        const p = state.profiles.find((x) => x.id === id);
        const pxId = (p && p.proxyId) || btn.dataset.pxId;
        if (!pxId) return;
        await runInlineProxyTest(id, pxId, btn);
      } else if (action === "copy2fa") {
        const p = state.profiles.find((x) => x.id === id);
        if (!p || !p.totpSecret) { toast("No 2FA key saved for this profile", "error"); return; }
        const code = await generateTotpCode(p.totpSecret);
        if (!code) { toast("Invalid 2FA Base32 secret key", "error"); return; }
        await navigator.clipboard.writeText(code);
        const rem = 30 - (Math.floor(Date.now() / 1000) % 30);
        toast(`2FA code copied: ${code.slice(0, 3)} ${code.slice(3)} (${rem}s left)`, "success");
      } else if (action === "pin") {
        const nowPinned = togglePinProfile(id);
        renderProfiles();
        const p = state.profiles.find((x) => x.id === id);
        toast(`${p ? p.name : "Profile"} ${nowPinned ? "pinned to top" : "unpinned"}`, "success");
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

  function syncProxyModalFields() {
    const isWg = ($("pxProtocol")?.value || "").toLowerCase() === "wireguard";
    if ($("pxStdFields")) $("pxStdFields").style.display = isWg ? "none" : "grid";
    if ($("pxWgFields")) $("pxWgFields").style.display = isWg ? "block" : "none";
  }

  $("pxProtocol")?.addEventListener("change", syncProxyModalFields);
  function detectCountryFromWgConf(content, fileName) {
    // 1. Try Endpoint hostname inside .conf (e.g. "Endpoint = bd-dac.prod.surfshark.com:51820")
    const epMatch = String(content || "").match(/^\s*Endpoint\s*=\s*([a-z0-9.-]+)/im);
    const candidates = [];
    if (epMatch && epMatch[1]) {
      const host = epMatch[1].toLowerCase();
      const m = host.match(/^([a-z]{2})[-.]/);
      if (m) candidates.push(m[1]);
    }
    // 2. Fallback to filename prefix (e.g. "uk-lon.conf" or "bd-dac.prod.surfshark.com.conf")
    if (fileName) {
      const fn = String(fileName).toLowerCase().replace(/\.conf$/i, "");
      const m = fn.match(/^([a-z]{2})[-_.\s]/);
      if (m) candidates.push(m[1]);
      else if (/^[a-z]{2}$/.test(fn)) candidates.push(fn);
    }
    for (let code of candidates) {
      code = code.toUpperCase();
      if (code === "UK") code = "GB";
      if (Array.isArray(window.__PV_COUNTRIES)) {
        if (window.__PV_COUNTRIES.some((c) => c.value.toUpperCase() === code)) {
          return code;
        }
      } else {
        return code;
      }
    }
    return "";
  }

  function getWgDefaultKeyStorageKey() {
    const email = (state.cloudAuth && state.cloudAuth.email) ? state.cloudAuth.email.trim().toLowerCase() : "";
    return email ? `pv_default_wg_pk:${email}` : "";
  }
  function refreshWgDefaultKeyInput() {
    const k = getWgDefaultKeyStorageKey();
    const inp = $("wgDefaultPrivateKey");
    if (inp) {
      inp.value = k ? (localStorage.getItem(k) || "") : "";
      inp.type = "password";
    }
    if ($("btnToggleWgDefaultKey")) $("btnToggleWgDefaultKey").textContent = "Show";
  }
  function getDefaultWgPrivateKey() {
    const k = getWgDefaultKeyStorageKey();
    const saved = k ? (localStorage.getItem(k) || "").trim() : "";
    if (saved && !saved.includes("insert_your_private_key_here")) return saved;
    for (const px of (state.proxies || [])) {
      if (px.isOwner === false) continue; // NEVER read another user's or admin's shared proxy key!
      const m = String(px.wireGuardConfig || "").match(/^\s*PrivateKey\s*=\s*(\S+)/im);
      if (m && m[1] && !m[1].includes("insert_your_private_key_here") && m[1].length >= 40) {
        return m[1];
      }
    }
    return "";
  }

  function applyWgPrivateKeyIfNeeded(confText) {
    const pk = getDefaultWgPrivateKey();
    if (!pk) return { text: confText, replaced: false };
    let replaced = false;
    let out = String(confText || "");
    if (out.includes("<insert_your_private_key_here>")) {
      out = out.replace(/<insert_your_private_key_here>/g, pk);
      replaced = true;
    } else if (/^\s*PrivateKey\s*=\s*$/im.test(out)) {
      out = out.replace(/^\s*PrivateKey\s*=\s*$/im, `PrivateKey = ${pk}`);
      replaced = true;
    }
    return { text: out, replaced };
  }

  // Scoped per user inside refreshWgDefaultKeyInput() (called by renderCloudAuth)
  refreshWgDefaultKeyInput();
  $("btnToggleWgDefaultKey")?.addEventListener("click", () => {
    const inp = $("wgDefaultPrivateKey");
    const btn = $("btnToggleWgDefaultKey");
    if (!inp || !btn) return;
    if (inp.type === "password") { inp.type = "text"; btn.textContent = "Hide"; }
    else { inp.type = "password"; btn.textContent = "Show"; }
  });
  $("btnSaveWgDefaultKey")?.addEventListener("click", () => {
    const k = getWgDefaultKeyStorageKey();
    if (!k) return;
    const val = ($("wgDefaultPrivateKey")?.value || "").trim();
    if (!val) {
      localStorage.removeItem(k);
      toast("Default Private Key cleared", "info");
      return;
    }
    if (val.includes("insert_your_private_key_here") || val.length < 32) {
      toast("Enter a valid Base64 WireGuard PrivateKey", "error");
      return;
    }
    localStorage.setItem(k, val);
    toast("Default Private Key saved! New .conf imports will auto-fill it.", "success");
  });

  $("btnLoadWgFile")?.addEventListener("click", async () => {
    try {
      const res = await callHost("browseWireGuardConf");
      if (res && res.content) {
        const applied = applyWgPrivateKeyIfNeeded(res.content);
        $("pxWgConfig").value = applied.text;
        const detected = detectCountryFromWgConf(applied.text, res.fileName);
        if (detected) {
          $("pxCountry").value = detected;
          $("pxName").value = getAutoProxyName(detected);
          $("pxName").dataset.autoNamed = "1";
          toast(`Loaded ${res.fileName || ".conf"} — detected ${getCountryFullName(detected)}${applied.replaced ? " (PrivateKey auto-filled)" : ""}!`, "success");
        } else {
          toast(`Loaded ${res.fileName || "WireGuard config"}${applied.replaced ? " (PrivateKey auto-filled)" : ""}`, "success");
        }
      }
    } catch (err) { toast(err.message, "error"); }
  });

  $("btnBulkImportWg")?.addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Importing...", async () => {
      try {
        const res = await callHost("browseWireGuardConfsBulk");
        const files = (res && Array.isArray(res.files)) ? res.files : [];
        if (files.length === 0) return;

        let imported = 0;
        let autoKeyFilled = 0;
        for (const f of files) {
          if (!f.content || !f.content.trim()) continue;
          const applied = applyWgPrivateKeyIfNeeded(f.content.trim());
          const confText = applied.text;
          if (applied.replaced) autoKeyFilled++;
          const country = detectCountryFromWgConf(confText, f.fileName) || "US";
          const name = getAutoProxyName(country);
          const proxy = {
            name,
            protocol: "wireguard",
            country,
            host: "WireGuard Tunnel",
            port: 0,
            username: "",
            password: "",
            wireGuardConfig: confText
          };
          const saveRes = await callHost("saveProxy", proxy);
          state.proxies = saveRes.proxies || state.proxies;
          imported++;
        }
        renderProxies();
        renderProfiles();
        toast(
          `Imported ${imported} tunnel${imported === 1 ? "" : "s"}${autoKeyFilled ? ` (auto-filled PrivateKey in ${autoKeyFilled})` : ""}!`,
          "success"
        );
      } catch (err) {
        toast(err.message, "error");
      }
    });
  });

  // Proxies
  const openProxyModal = (existing = null) => {
    const isEdit = !!existing;
    $("pxId").value = isEdit ? existing.id : "";
    $("pxName").value = isEdit ? (existing.name || "") : "";
    $("pxName").dataset.autoNamed = isEdit ? "0" : "1";
    $("pxProtocol").value = isEdit ? (existing.protocol || "http") : "http";
    $("pxProtocol").dispatchEvent(new Event("change", { bubbles: true }));
    $("pxCountry").value = isEdit ? (existing.country || "US") : "US";
    $("pxHost").value = isEdit && existing.protocol !== "wireguard" ? (existing.host || "") : "";
    $("pxPort").value = isEdit && existing.port ? String(existing.port) : "8080";
    $("pxUser").value = isEdit ? (existing.username || "") : "";
    $("pxPass").value = isEdit ? (existing.password || "") : "";
    if ($("pxWgConfig")) $("pxWgConfig").value = isEdit ? (existing.wireGuardConfig || "") : "";
    if ($("pxIsShared")) $("pxIsShared").checked = isEdit ? !!existing.isShared : false;
    const titleEl = $("proxyModal")?.querySelector(".drawer-header h2");
    if (titleEl) titleEl.textContent = isEdit ? "Edit Proxy" : "Add Proxy";
    syncProxyModalFields();
    const pm = $("proxyModal");
    pm.style.display = "flex";
    requestAnimationFrame(() => pm.classList.add("is-open"));
  };
  $("btnAddProxy").addEventListener("click", () => openProxyModal(null));
  $("btnEmptyAddProxy").addEventListener("click", () => openProxyModal(null));
  $("btnCloseProxyModal").addEventListener("click", closeProxyModal);
  $("btnCancelProxy").addEventListener("click", closeProxyModal);

  function getAutoProxyName(countryCode) {
    const code = String(countryCode || "").trim().toUpperCase();
    const baseName = getCountryFullName(code) || code || "Proxy";
    const existingNames = new Set((state.proxies || []).map((px) => String(px.name || "").trim().toLowerCase()));
    if (!existingNames.has(baseName.toLowerCase())) return baseName;
    let n = 2;
    while (existingNames.has(`${baseName} ${n}`.toLowerCase())) n++;
    return `${baseName} ${n}`;
  }

  $("btnSaveProxy").addEventListener("click", async () => {
    const protocol = $("pxProtocol").value;
    const isWg = protocol === "wireguard";
    const country = $("pxCountry").value.trim().toUpperCase();
    let name = $("pxName").value.trim();
    if (!name) {
      name = getAutoProxyName(country);
    }
    const proxy = {
      id: $("pxId").value || undefined,
      name,
      protocol,
      country,
      host: isWg ? "WireGuard Tunnel" : $("pxHost").value.trim(),
      port: isWg ? 0 : (Number($("pxPort").value) || 8080),
      username: isWg ? "" : $("pxUser").value.trim(),
      password: isWg ? "" : $("pxPass").value,
      wireGuardConfig: isWg && $("pxWgConfig") ? $("pxWgConfig").value.trim() : "",
      isShared: !!($("pxIsShared") && $("pxIsShared").checked)
    };
    if (isWg) {
      if (!proxy.wireGuardConfig) return toast("Load or paste a Surfshark / WireGuard .conf file", "error");
    } else if (!proxy.host) {
      return toast("Proxy host is required", "error");
    }
    try {
      const res = await callHost("saveProxy", proxy);
      state.proxies = res.proxies;
      closeProxyModal();
      renderProxies();
      renderProfiles();
      toast(isWg ? "Surfshark / WireGuard tunnel saved!" : "Proxy saved", "success");
    } catch (err) { toast(err.message, "error"); }
  });

  $("proxiesTbody").addEventListener("click", async (e) => {
    const qrBtn = e.target.closest("button[data-px-qr]");
    if (qrBtn) {
      const qrId = qrBtn.dataset.pxQr;
      await withBtnSpinner(qrBtn, "...", async () => {
        try {
          const r = await callHost("getProxyQr", { id: qrId });
          if (r && r.ok) {
            if ($("proxyQrTitle")) $("proxyQrTitle").textContent = `Mobile VPN QR — ${r.name || r.country || "Tunnel"}`;
            if ($("proxyQrImg")) $("proxyQrImg").src = r.qrDataUri;
            if ($("proxyQrUri")) $("proxyQrUri").value = r.vlessUri || "";
            const m = $("proxyQrModal");
            if (m) { m.style.display = "flex"; requestAnimationFrame(() => m.classList.add("is-open")); }
          }
        } catch (err) {
          toast(err.message, "error");
        }
      });
      return;
    }
    const testBtn = e.target.closest("button[data-px-test]");
    if (testBtn) {
      const testId = testBtn.dataset.pxTest;
      const statusEl = $("pxStatus-" + testId);
      if (statusEl) { statusEl.textContent = "Testing live IP & country..."; statusEl.className = "px-live-status"; }
      await withBtnSpinner(testBtn, "Testing...", async () => {
        try {
          const r = await callHost("testProxy", { id: testId });
          if (r && r.ok) {
            if (statusEl) {
              statusEl.textContent = `● ${r.message}`;
              statusEl.className = "px-live-status ok";
            }
            toast(`Proxy working: ${r.message}`, "success");
          } else {
            const msg = (r && r.message) ? r.message : "Proxy test failed";
            if (statusEl) {
              statusEl.textContent = `✕ ${msg}`;
              statusEl.className = "px-live-status err";
            }
            toast(msg, "error");
          }
        } catch (err) {
          if (statusEl) {
            statusEl.textContent = `✕ ${err.message}`;
            statusEl.className = "px-live-status err";
          }
          toast(err.message, "error");
        }
      });
      return;
    }
    const editId = e.target.dataset.pxEdit;
    if (editId) {
      const px = state.proxies.find((x) => x.id === editId);
      if (px) openProxyModal(px);
      return;
    }
    const id = e.target.dataset.pxDelete;
    if (!id) return;
    const res = await callHost("deleteProxy", { id });
    state.proxies = res.proxies;
    renderProxies();
    renderProfiles();
  });

  function closeProxyQrModal() {
    const m = $("proxyQrModal");
    if (!m) return;
    m.classList.remove("is-open");
    setTimeout(() => { if (!m.classList.contains("is-open")) m.style.display = "none"; }, 220);
  }
  $("btnCloseProxyQr")?.addEventListener("click", closeProxyQrModal);
  $("btnDoneProxyQr")?.addEventListener("click", closeProxyQrModal);
  $("proxyQrModal")?.addEventListener("click", (e) => { if (e.target === $("proxyQrModal")) closeProxyQrModal(); });
  $("btnAllCountriesQr")?.addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Generating...", async () => {
      try {
        const r = await callHost("getAllProxiesSubQr");
        if (r && r.ok) {
          if ($("proxyQrTitle")) $("proxyQrTitle").textContent = `All Countries Subscription (${r.count} locations)`;
          if ($("proxyQrImg")) $("proxyQrImg").src = r.qrDataUri;
          if ($("proxyQrUri")) $("proxyQrUri").value = r.vlessUri || "";
          const m = $("proxyQrModal");
          if (m) { m.style.display = "flex"; requestAnimationFrame(() => m.classList.add("is-open")); }
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });
  });

  $("btnCopyProxyVless")?.addEventListener("click", async () => {
    const val = $("proxyQrUri")?.value || "";
    if (!val) return;
    await navigator.clipboard.writeText(val);
    toast("vless:// link copied!", "success");
  });

  // Settings
  $("btnBrowseEngine").addEventListener("click", async () => {
    const res = await callHost("browseEngine");
    if (res && res.path) $("sEnginePath").value = res.path;
  });
  function setAppProxyBadge(mode, text) {
    state.appProxyMode = mode;
    const el = $("appProxyStatusText");
    if (el) {
      el.className = "info-box settings-root-box app-proxy-pill " + mode;
      const dot = mode === "ok" ? "● " : mode === "connecting" ? "◌ " : mode === "err" ? "✕ " : "";
      el.textContent = dot + (text || "Direct (no proxy)");
    }
    const pill = $("headerNetPill");
    const hText = $("headerNetText");
    if (pill && hText) {
      pill.className = "header-net-pill " + mode;
      hText.textContent = text || "Direct (no proxy)";
    }
  }

  $("headerNetPill")?.addEventListener("click", () => runAppProxyLiveTest(null));

  async function runAppProxyLiveTest(btn) {
    setAppProxyBadge("connecting", "Connecting & checking live IP...");
    const run = async () => {
      try {
        const r = await callHost("testAppProxy");
        if (r && r.ok) {
          state.appProxyStatus = r.message;
          setAppProxyBadge("ok", r.message);
          if (btn) toast(r.message, "success");
        } else {
          const msg = (r && r.message) ? r.message : "Proxy connection failed";
          state.appProxyStatus = msg;
          setAppProxyBadge("err", msg);
          if (btn) toast(msg, "error");
        }
      } catch (err) {
        setAppProxyBadge("err", err.message);
        toast(err.message, "error");
      }
    };
    if (btn) await withBtnSpinner(btn, "Testing...", run);
    else await run();
  }

  $("btnTestAppProxy")?.addEventListener("click", (e) => runAppProxyLiveTest(e.currentTarget));

  $("sAppProxyId")?.addEventListener("change", async () => {
    if (suppressAppProxyAutoConnect) return;
    const selectedId = $("sAppProxyId").value || null;
    if ((state.settings?.appProxyId || null) === selectedId) return;
    const selectedLabel = $("sAppProxyId").selectedOptions[0]?.textContent || "Direct";
    setAppProxyBadge("connecting", selectedId ? `Connecting to ${selectedLabel}...` : "Switching to Direct...");
    try {
      const s = {
        ...state.settings,
        appProxyId: selectedId
      };
      const res = await callHost("saveSettings", s);
      state.settings = res.settings;
      state.appProxyStatus = res.appProxyStatus || "Direct (no proxy)";
      if (res.appProxyStatus && res.appProxyStatus.toLowerCase().includes("failed")) {
        setAppProxyBadge("err", res.appProxyStatus);
        toast(res.appProxyStatus, "error");
        return;
      }
      await runAppProxyLiveTest(null);
      if (state.appProxyStatus && state.appProxyStatus.toLowerCase().startsWith("connected")) {
        toast(state.appProxyStatus, "success");
      }
    } catch (err) {
      setAppProxyBadge("err", err.message);
      toast(err.message, "error");
    }
  });

  $("btnSaveSettings").addEventListener("click", async (e) => {
    const newAppProxyId = $("sAppProxyId") ? ($("sAppProxyId").value || null) : null;
    const proxyWillChange = (state.settings?.appProxyId || null) !== newAppProxyId;
    const s = {
      ...state.settings,
      enginePath: $("sEnginePath").value.trim(),
      defaultStartUrl: $("sDefaultStartUrl").value.trim(),
      defaultTimezone: $("sDefaultTimezone").value.trim(),
      defaultLanguage: $("sDefaultLanguage").value.trim(),
      enableCdpPort: $("sEnableCdp").checked,
      manifestUrl: $("sManifestUrl").value.trim(),
      autoCheckUpdates: $("sAutoCheckUpdates").checked,
      appProxyId: newAppProxyId,
      useVpsRelay: $("sUseVpsRelay") ? $("sUseVpsRelay").checked : !!state.settings.useVpsRelay,
      vpsRelayUrl: $("sVpsRelayUrl") ? $("sVpsRelayUrl").value.trim() : (state.settings.vpsRelayUrl || ""),
      vpsRelayToken: $("sVpsRelayToken") ? $("sVpsRelayToken").value.trim() : (state.settings.vpsRelayToken || "")
    };
    if (proxyWillChange) {
      setAppProxyBadge("connecting", newAppProxyId ? "Connecting to selected proxy..." : "Switching to Direct...");
    }
    await withBtnSpinner(e.currentTarget, "Saving...", async () => {
      try {
        const res = await callHost("saveSettings", s);
        state.settings = res.settings;
        state.engineAvailable = res.engineAvailable;
        state.resolvedEnginePath = res.resolvedEnginePath;
        renderEngineStatus();
        if (res.proxyChanged) {
          state.appProxyStatus = res.appProxyStatus || "Direct (no proxy)";
          if (res.appProxyStatus && res.appProxyStatus.toLowerCase().includes("failed")) {
            setAppProxyBadge("err", res.appProxyStatus);
            toast(res.appProxyStatus, "error");
          } else {
            await runAppProxyLiveTest(null);
          }
        } else {
          toast("Settings saved (proxy connection kept intact)", "success");
        }
      } catch (err) {
        if (proxyWillChange) setAppProxyBadge("err", err.message);
        toast(err.message, "error");
      }
    });
  });
  $("btnSaveFlowCost")?.addEventListener("click", async () => {
    const cost = Math.max(0, Number($("sFlowVideoCost").value || 0));
    try {
      const r = await callHost("adminSaveSettings", { flowVideoCost: cost });
      $("sFlowVideoCost").value = r.flowVideoCost;
      $("flowCostStatusText").textContent = `Saved: ${r.flowVideoCost} credits / video`;
      toast("Global Flow credit cost saved!", "success");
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
  $("btnOpenRulesFolder").addEventListener("click", () => callHost("openFolder", { kind: "rules" }));
  $("btnFixEngine").addEventListener("click", () => switchView("settings"));

  $("btnApplyPolicies").addEventListener("click", async () => {
    const allowedUrls = $("sAllowedUrls").value
      .split(/\r?\n/)
      .map((u) => u.trim())
      .filter(Boolean);
    const blockedUrls = $("sBlockedUrls").value
      .split(/\r?\n/)
      .map((u) => u.trim())
      .filter(Boolean);
    try {
      const res = await callHost("applyPolicies", {
        lockDevTools: $("sLockDevTools").checked,
        blockExtensions: $("sBlockExtensions").checked,
        allowedUrls,
        blockedUrls,
        defaultStartUrl: $("sDefaultStartUrl").value.trim()
      });
      state.settings = res.settings || state.settings;
      state.policyStatus = res.policyStatus || state.policyStatus;
      renderPolicyStatus();
      toast(res.message || "Policies applied!", "success");
    } catch (err) {
      toast(err.message, "error");
    }
  });

  let pendingUpdate = null;

  async function runUpdateCheck(silent = false) {
    try {
      const res = await callHost("checkUpdates");
      pendingUpdate = res;
      if (res.hasAppUpdate || res.hasEngineUpdate) {
        $("updateBanner").style.display = "flex";
        const parts = [];
        if (res.hasAppUpdate) parts.push(`App v${res.latestAppVersion}`);
        if (res.hasEngineUpdate) parts.push(`Engine v${res.latestEngineVersion}`);
        $("updateBannerTitle").textContent = "Update Available:";
        $("updateBannerText").textContent = ` ${parts.join(" · ")}${res.releaseNotes ? " — " + res.releaseNotes : ""}`;
      } else {
        $("updateBanner").style.display = "none";
      }
      if (!silent || res.rulesUpdated) {
        toast(res.message || "Up to date", res.rulesUpdated ? "success" : "info");
      }
    } catch (err) {
      if (!silent) toast("Update check failed: " + err.message, "error");
    }
  }

  $("btnCheckUpdates").addEventListener("click", async (e) => {
    await withBtnSpinner(e.currentTarget, "Checking...", () => runUpdateCheck(false));
  });

  async function triggerUpdateNow(e) {
    if (!pendingUpdate) return;
    $("btnRetryDownload").style.display = "none";
    const triggerBtn = (e && e.currentTarget) ? e.currentTarget : $("btnUpdateNow");
    await withBtnSpinner(triggerBtn, "Updating...", async () => {
      try {
        if (pendingUpdate.hasEngineUpdate) {
          const engRes = await callHost("downloadEngine");
          state.engineAvailable = engRes.engineAvailable;
          state.resolvedEnginePath = engRes.resolvedEnginePath;
          renderEngineStatus();
          toast(engRes.message || "Engine updated!", "success");
        }
        if (pendingUpdate.hasAppUpdate) {
          const appRes = await callHost("applyAppUpdate");
          toast(appRes.message || "Restarting...", "info");
        } else {
          $("updateBanner").style.display = "none";
        }
      } catch (err) {
        $("progressBanner").style.display = "flex";
        $("progressText").textContent = err.message;
        $("btnRetryDownload").style.display = "inline-flex";
        toast(err.message, "error");
      }
    });
  }

  $("btnUpdateNow").addEventListener("click", triggerUpdateNow);
  $("btnRetryDownload").addEventListener("click", triggerUpdateNow);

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
      state.policyStatus = data.policyStatus || {};
      state.appProxyStatus = data.appProxyStatus || "Direct (no proxy)";
      state.cloudAuth = data.cloudAuth || { authenticated: false };

      applyBrandTheme();
      renderEngineStatus();
      renderProfiles();
      renderProxies();
      renderCloudAuth();
      applyGates();
      runAppProxyLiveTest(null);

      if (state.cloudAuth && state.cloudAuth.authenticated) {
        callHost("cloudSyncPull").then((sync) => {
          if (sync) {
            state.profiles = sync.profiles || state.profiles;
            state.proxies = sync.proxies || state.proxies;
            if (sync.settings) state.settings = sync.settings;
            if (sync.policyStatus) state.policyStatus = sync.policyStatus;
            renderProfiles();
            renderProxies();
          }
        }).catch(() => {});
      }

      if (state.engineAvailable && state.settings.autoCheckUpdates !== false && (state.settings.manifestUrl || state.brand.manifestUrl)) {
        runUpdateCheck(true);
      }
    } catch (err) {
      toast("Failed to load app state: " + err.message, "error");
    }
  }

  init();
})();


// ---- Custom DigiVault-Style Dropdown Enhancer (runs automatically across ProfileVault) ----
(function () {
  function buildDropdown(sel) {
    if (!sel || sel.dataset.pvEnhanced === "1" || sel.multiple || sel.size > 1) return;
    sel.dataset.pvEnhanced = "1";

    const wrap = document.createElement("div");
    wrap.className = "pv-select-wrap";
    if (sel.id === "statusFilter") wrap.style.width = "168px";

    sel.parentNode.insertBefore(wrap, sel);
    wrap.appendChild(sel);
    sel.classList.add("pv-select-native");

    const trigger = document.createElement("button");
    trigger.type = "button";
    trigger.className = "pv-select-trigger";
    const label = document.createElement("span");
    label.style.cssText = "overflow:hidden;text-overflow:ellipsis;white-space:nowrap;";
    const arrow = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    arrow.setAttribute("viewBox", "0 0 24 24");
    arrow.setAttribute("fill", "none");
    arrow.setAttribute("stroke", "currentColor");
    arrow.setAttribute("stroke-width", "2.2");
    arrow.setAttribute("stroke-linecap", "round");
    arrow.setAttribute("stroke-linejoin", "round");
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    path.setAttribute("d", "M6 9l6 6 6-6");
    arrow.appendChild(path);
    trigger.appendChild(label);
    trigger.appendChild(arrow);

    const menu = document.createElement("div");
    menu.className = "pv-select-menu";

    function sync() {
      const opts = Array.from(sel.options);
      const cur = sel.options[sel.selectedIndex];
      label.textContent = cur ? cur.textContent : "Select...";
      menu.replaceChildren();
      let searchInput = null;
      if ((sel.id === "pProxyId" || sel.classList.contains("prof-px-select")) && opts.length > 5) {
        searchInput = document.createElement("input");
        searchInput.type = "text";
        searchInput.className = "pv-select-search";
        searchInput.placeholder = "Search proxy or country...";
        searchInput.setAttribute("spellcheck", "false");
        searchInput.addEventListener("click", (e) => e.stopPropagation());
        searchInput.addEventListener("mousedown", (e) => e.stopPropagation());
        searchInput.addEventListener("input", () => {
          const q = searchInput.value.trim().toLowerCase();
          menu.querySelectorAll(".pv-select-option").forEach((el) => {
            el.style.display = (!q || el.textContent.toLowerCase().includes(q)) ? "" : "none";
          });
        });
        menu.appendChild(searchInput);
      }
      opts.forEach((opt, i) => {
        const item = document.createElement("div");
        item.className = "pv-select-option" + (i === sel.selectedIndex ? " selected" : "");
        item.textContent = opt.textContent;
        item.addEventListener("click", (e) => {
          e.stopPropagation();
          sel.selectedIndex = i;
          sel.dispatchEvent(new Event("change", { bubbles: true }));
          wrap.classList.remove("open");
          sync();
        });
        menu.appendChild(item);
      });
    }

    trigger.addEventListener("click", (e) => {
      e.stopPropagation();
      const wasOpen = wrap.classList.contains("open");
      document.querySelectorAll(".pv-select-wrap.open").forEach((el) => el.classList.remove("open"));
      if (!wasOpen) {
        sync();
        wrap.classList.add("open");
        if (sel.classList.contains("prof-px-select")) {
          menu.classList.add("prof-px-menu");
          const rect = trigger.getBoundingClientRect();
          const menuH = Math.min(260, menu.scrollHeight || 220);
          const spaceBelow = window.innerHeight - rect.bottom - 12;
          const openUp = spaceBelow < menuH && rect.top > spaceBelow;
          const w = Math.max(rect.width, 240);
          const left = Math.max(8, Math.min(rect.left, window.innerWidth - w - 8));
          menu.style.setProperty("left", `${left}px`, "important");
          menu.style.setProperty("width", `${w}px`, "important");
          menu.style.setProperty("right", "auto", "important");
          if (openUp) {
            menu.style.setProperty("top", "auto", "important");
            menu.style.setProperty("bottom", `${window.innerHeight - rect.top + 6}px`, "important");
          } else {
            menu.style.setProperty("top", `${rect.bottom + 6}px`, "important");
            menu.style.setProperty("bottom", "auto", "important");
          }
          const si = menu.querySelector(".pv-select-search");
          if (si) setTimeout(() => si.focus(), 10);
        }
      }
    });

    sel.__pvSync = sync;
    sel.addEventListener("change", sync);
    const mo = new MutationObserver(sync);
    mo.observe(sel, { childList: true, subtree: true, attributes: true });

    wrap.appendChild(trigger);
    wrap.appendChild(menu);
    sync();
  }

  function enhanceAll() {
    document.querySelectorAll("select").forEach(buildDropdown);
  }

  // Close floating inline proxy menus when table scrolls or window resizes
  window.addEventListener("resize", () => {
    document.querySelectorAll(".prof-px-menu").forEach((m) => m.closest(".pv-select-wrap")?.classList.remove("open"));
  });
  document.addEventListener("scroll", (e) => {
    if (e.target && e.target.closest && e.target.closest(".prof-px-menu")) return;
    document.querySelectorAll(".pv-select-wrap.open .prof-px-menu").forEach((m) => m.closest(".pv-select-wrap")?.classList.remove("open"));
  }, true);

  document.addEventListener("click", () => {
    document.querySelectorAll(".pv-select-wrap.open").forEach((el) => el.classList.remove("open"));
  });

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", enhanceAll);
  } else {
    enhanceAll();
  }
  const pageMo = new MutationObserver(() => enhanceAll());
  pageMo.observe(document.documentElement, { childList: true, subtree: true });
})();


// ---- Searchable Timezone Custom Dropdown (matches DigiVault dropdown style) ----
(function () {
  const FALLBACK_TZS = [
    "UTC", "Asia/Karachi", "Asia/Dubai", "Asia/Riyadh", "Asia/Kolkata", "Asia/Dhaka",
    "Asia/Singapore", "Asia/Tokyo", "Asia/Seoul", "Asia/Shanghai", "Asia/Hong_Kong",
    "Asia/Bangkok", "Asia/Jakarta", "Asia/Manila", "Asia/Tehran", "Asia/Istanbul",
    "Europe/London", "Europe/Paris", "Europe/Berlin", "Europe/Amsterdam", "Europe/Madrid",
    "Europe/Rome", "Europe/Zurich", "Europe/Stockholm", "Europe/Warsaw", "Europe/Moscow",
    "America/New_York", "America/Chicago", "America/Denver", "America/Los_Angeles",
    "America/Toronto", "America/Vancouver", "America/Mexico_City", "America/Sao_Paulo",
    "America/Argentina/Buenos_Aires", "Africa/Cairo", "Africa/Lagos", "Africa/Johannesburg",
    "Australia/Sydney", "Australia/Melbourne", "Pacific/Auckland"
  ];

  function getTimezones() {
    try {
      if (typeof Intl.supportedValuesOf === "function") {
        const list = Intl.supportedValuesOf("timeZone");
        if (Array.isArray(list) && list.length > 10) return list;
      }
    } catch (_) {}
    return FALLBACK_TZS;
  }

  function enhanceTimezoneInput(input) {
    if (!input || input.dataset.pvTzEnhanced === "1") return;
    input.dataset.pvTzEnhanced = "1";
    const tzs = getTimezones();

    const wrap = document.createElement("div");
    wrap.className = "pv-select-wrap";
    input.parentNode.insertBefore(wrap, input);
    wrap.appendChild(input);
    input.setAttribute("autocomplete", "off");
    input.placeholder = "Search timezone (e.g. Karachi, New_York, London)";

    const menu = document.createElement("div");
    menu.className = "pv-select-menu";
    wrap.appendChild(menu);

    function render(filterText) {
      const q = String(filterText || "").trim().toLowerCase();
      const matches = q
        ? tzs.filter((tz) => tz.toLowerCase().includes(q)).slice(0, 60)
        : tzs.slice(0, 80);
      menu.replaceChildren();
      if (!matches.length) {
        const empty = document.createElement("div");
        empty.className = "pv-select-option";
        empty.style.opacity = "0.6";
        empty.textContent = "No matching timezone";
        menu.appendChild(empty);
        return;
      }
      matches.forEach((tz) => {
        const item = document.createElement("div");
        item.className = "pv-select-option" + (tz === input.value ? " selected" : "");
        item.textContent = tz;
        item.addEventListener("mousedown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          input.value = tz;
          input.dispatchEvent(new Event("input", { bubbles: true }));
          input.dispatchEvent(new Event("change", { bubbles: true }));
          wrap.classList.remove("open");
        });
        menu.appendChild(item);
      });
    }

    input.setAttribute("spellcheck", "false");
    // Only open when clicking directly on the input (never from clicking the label text or programmatic focus)
    // Stop click from bubbling to document (which closes all open dropdowns)
    // Select full existing text on click so typing immediately replaces it
    input.addEventListener("click", (e) => {
      e.stopPropagation();
      if (input.selectionStart === input.selectionEnd) {
        input.select();
      }
    });

    input.addEventListener("focus", () => {
      setTimeout(() => {
        if (document.activeElement === input && input.selectionStart === input.selectionEnd) {
          input.select();
        }
      }, 0);
    });

    input.addEventListener("input", () => {
      render(input.value);
      wrap.classList.add("open");
    });

    input.addEventListener("mousedown", (e) => {
      if (e.target !== input) return;
      e.stopPropagation();
      document.querySelectorAll(".pv-select-wrap.open").forEach((el) => {
        if (el !== wrap) el.classList.remove("open");
      });
      render("");
      wrap.classList.add("open");
    });
  }

  function enhanceAllTz() {
    ["pTimezone", "sDefaultTimezone"].forEach((id) => {
      const el = document.getElementById(id);
      if (el) enhanceTimezoneInput(el);
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", enhanceAllTz);
  } else {
    enhanceAllTz();
  }
  const tzMo = new MutationObserver(enhanceAllTz);
  tzMo.observe(document.documentElement, { childList: true, subtree: true });
})();


// ---- Searchable Language & Country Custom Dropdowns (matches DigiVault style) ----
(function () {
  const LANGUAGES = [
    { value: "en-US", label: "en-US  (English - United States)" },
    { value: "en-GB", label: "en-GB  (English - United Kingdom)" },
    { value: "en-CA", label: "en-CA  (English - Canada)" },
    { value: "en-AU", label: "en-AU  (English - Australia)" },
    { value: "ur-PK", label: "ur-PK  (Urdu - Pakistan)" },
    { value: "hi-IN", label: "hi-IN  (Hindi - India)" },
    { value: "ar-AE", label: "ar-AE  (Arabic - UAE)" },
    { value: "ar-SA", label: "ar-SA  (Arabic - Saudi Arabia)" },
    { value: "ar-EG", label: "ar-EG  (Arabic - Egypt)" },
    { value: "fr-FR", label: "fr-FR  (French - France)" },
    { value: "fr-CA", label: "fr-CA  (French - Canada)" },
    { value: "de-DE", label: "de-DE  (German - Germany)" },
    { value: "es-ES", label: "es-ES  (Spanish - Spain)" },
    { value: "es-MX", label: "es-MX  (Spanish - Mexico)" },
    { value: "pt-BR", label: "pt-BR  (Portuguese - Brazil)" },
    { value: "pt-PT", label: "pt-PT  (Portuguese - Portugal)" },
    { value: "it-IT", label: "it-IT  (Italian - Italy)" },
    { value: "nl-NL", label: "nl-NL  (Dutch - Netherlands)" },
    { value: "tr-TR", label: "tr-TR  (Turkish - Turkey)" },
    { value: "ru-RU", label: "ru-RU  (Russian - Russia)" },
    { value: "pl-PL", label: "pl-PL  (Polish - Poland)" },
    { value: "sv-SE", label: "sv-SE  (Swedish - Sweden)" },
    { value: "zh-CN", label: "zh-CN  (Chinese - Simplified)" },
    { value: "zh-TW", label: "zh-TW  (Chinese - Traditional)" },
    { value: "ja-JP", label: "ja-JP  (Japanese - Japan)" },
    { value: "ko-KR", label: "ko-KR  (Korean - South Korea)" },
    { value: "id-ID", label: "id-ID  (Indonesian - Indonesia)" },
    { value: "ms-MY", label: "ms-MY  (Malay - Malaysia)" },
    { value: "th-TH", label: "th-TH  (Thai - Thailand)" },
    { value: "vi-VN", label: "vi-VN  (Vietnamese - Vietnam)" },
    { value: "bn-BD", label: "bn-BD  (Bengali - Bangladesh)" }
  ];

  const COUNTRIES = [
    { value: "US", label: "US  (United States)" },
    { value: "GB", label: "GB  (United Kingdom)" },
    { value: "PK", label: "PK  (Pakistan)" },
    { value: "AE", label: "AE  (United Arab Emirates)" },
    { value: "SA", label: "SA  (Saudi Arabia)" },
    { value: "IN", label: "IN  (India)" },
    { value: "CA", label: "CA  (Canada)" },
    { value: "AU", label: "AU  (Australia)" },
    { value: "DE", label: "DE  (Germany)" },
    { value: "FR", label: "FR  (France)" },
    { value: "NL", label: "NL  (Netherlands)" },
    { value: "ES", label: "ES  (Spain)" },
    { value: "IT", label: "IT  (Italy)" },
    { value: "CH", label: "CH  (Switzerland)" },
    { value: "SE", label: "SE  (Sweden)" },
    { value: "NO", label: "NO  (Norway)" },
    { value: "PL", label: "PL  (Poland)" },
    { value: "TR", label: "TR  (Turkey)" },
    { value: "EG", label: "EG  (Egypt)" },
    { value: "QA", label: "QA  (Qatar)" },
    { value: "KW", label: "KW  (Kuwait)" },
    { value: "OM", label: "OM  (Oman)" },
    { value: "SG", label: "SG  (Singapore)" },
    { value: "MY", label: "MY  (Malaysia)" },
    { value: "ID", label: "ID  (Indonesia)" },
    { value: "PH", label: "PH  (Philippines)" },
    { value: "TH", label: "TH  (Thailand)" },
    { value: "VN", label: "VN  (Vietnam)" },
    { value: "JP", label: "JP  (Japan)" },
    { value: "KR", label: "KR  (South Korea)" },
    { value: "CN", label: "CN  (China)" },
    { value: "HK", label: "HK  (Hong Kong)" },
    { value: "BR", label: "BR  (Brazil)" },
    { value: "MX", label: "MX  (Mexico)" },
    { value: "AR", label: "AR  (Argentina)" },
    { value: "ZA", label: "ZA  (South Africa)" },
    { value: "NG", label: "NG  (Nigeria)" },
    { value: "BD", label: "BD  (Bangladesh)" },
    { value: "NZ", label: "NZ  (New Zealand)" },
    { value: "IE", label: "IE  (Ireland)" },
    { value: "RU", label: "RU  (Russia)" }
  ];

  function attachSearchableDropdown(input, items, placeholder) {
    if (!input || input.dataset.pvSearchEnhanced === "1") return;
    input.dataset.pvSearchEnhanced = "1";

    const wrap = document.createElement("div");
    wrap.className = "pv-select-wrap";
    input.parentNode.insertBefore(wrap, input);
    wrap.appendChild(input);
    input.setAttribute("autocomplete", "off");
    input.placeholder = placeholder;

    const menu = document.createElement("div");
    menu.className = "pv-select-menu";
    wrap.appendChild(menu);

    function render(filterText) {
      const q = String(filterText || "").trim().toLowerCase();
      const matches = q
        ? items.filter((it) => it.label.toLowerCase().includes(q) || it.value.toLowerCase().includes(q))
        : items;
      menu.replaceChildren();
      if (!matches.length) {
        const empty = document.createElement("div");
        empty.className = "pv-select-option";
        empty.style.opacity = "0.6";
        empty.textContent = "No match found";
        menu.appendChild(empty);
        return;
      }
      matches.forEach((it) => {
        const row = document.createElement("div");
        row.className = "pv-select-option" + (it.value.toLowerCase() === String(input.value || "").toLowerCase() ? " selected" : "");
        row.textContent = it.label;
        row.addEventListener("mousedown", (e) => {
          e.preventDefault();
          e.stopPropagation();
          input.value = it.value;
          input.dispatchEvent(new Event("input", { bubbles: true }));
          input.dispatchEvent(new Event("change", { bubbles: true }));
          wrap.classList.remove("open");
        });
        menu.appendChild(row);
      });
    }

    input.setAttribute("spellcheck", "false");
    // Only open when clicking directly on the input (never from clicking the label text or programmatic focus)
    // Stop click from bubbling to document (which closes all open dropdowns)
    // Select full existing text on click so typing immediately replaces it
    input.addEventListener("click", (e) => {
      e.stopPropagation();
      if (input.selectionStart === input.selectionEnd) {
        input.select();
      }
    });

    input.addEventListener("focus", () => {
      setTimeout(() => {
        if (document.activeElement === input && input.selectionStart === input.selectionEnd) {
          input.select();
        }
      }, 0);
    });

    input.addEventListener("input", () => {
      render(input.value);
      wrap.classList.add("open");
    });

    input.addEventListener("mousedown", (e) => {
      if (e.target !== input) return;
      e.stopPropagation();
      document.querySelectorAll(".pv-select-wrap.open").forEach((el) => {
        if (el !== wrap) el.classList.remove("open");
      });
      render("");
      wrap.classList.add("open");
    });
  }

  const COUNTRY_TIMEZONE_MAP = {
    US: "America/New_York",
    GB: "Europe/London",
    UK: "Europe/London",
    PK: "Asia/Karachi",
    BD: "Asia/Dhaka",
    IN: "Asia/Kolkata",
    DE: "Europe/Berlin",
    NL: "Europe/Amsterdam",
    FR: "Europe/Paris",
    IT: "Europe/Rome",
    ES: "Europe/Madrid",
    CA: "America/Toronto",
    AU: "Australia/Sydney",
    NZ: "Pacific/Auckland",
    AE: "Asia/Dubai",
    SA: "Asia/Riyadh",
    TR: "Europe/Istanbul",
    SG: "Asia/Singapore",
    MY: "Asia/Kuala_Lumpur",
    ID: "Asia/Jakarta",
    PH: "Asia/Manila",
    TH: "Asia/Bangkok",
    VN: "Asia/Ho_Chi_Minh",
    JP: "Asia/Tokyo",
    KR: "Asia/Seoul",
    CN: "Asia/Shanghai",
    HK: "Asia/Hong_Kong",
    TW: "Asia/Taipei",
    BR: "America/Sao_Paulo",
    MX: "America/Mexico_City",
    AR: "America/Argentina/Buenos_Aires",
    RU: "Europe/Moscow",
    UA: "Europe/Kyiv",
    PL: "Europe/Warsaw",
    SE: "Europe/Stockholm",
    NO: "Europe/Oslo",
    DK: "Europe/Copenhagen",
    FI: "Europe/Helsinki",
    CH: "Europe/Zurich",
    AT: "Europe/Vienna",
    BE: "Europe/Brussels",
    IE: "Europe/Dublin",
    PT: "Europe/Lisbon",
    GR: "Europe/Athens",
    CZ: "Europe/Prague",
    RO: "Europe/Bucharest",
    HU: "Europe/Budapest",
    ZA: "Africa/Johannesburg",
    EG: "Africa/Cairo",
    NG: "Africa/Lagos",
    KE: "Africa/Nairobi",
    IL: "Asia/Jerusalem",
    QA: "Asia/Qatar",
    KW: "Asia/Kuwait",
    BH: "Asia/Bahrain",
    OM: "Asia/Muscat"
  };

  function enhanceAll() {
    window.__PV_COUNTRIES = COUNTRIES;
    ["pLanguage", "sDefaultLanguage"].forEach((id) => attachSearchableDropdown(document.getElementById(id), LANGUAGES, "Search language (e.g. en-US, English, Urdu)"));
    ["pCountry", "pxCountry"].forEach((id) => attachSearchableDropdown(document.getElementById(id), COUNTRIES, "Search country (e.g. US, Pakistan, UK)"));

    const pxCountryEl = document.getElementById("pxCountry");
    const pxNameEl = document.getElementById("pxName");
    if (pxCountryEl && pxNameEl) {
      pxCountryEl.addEventListener("change", () => {
        if (!pxNameEl.value.trim() || pxNameEl.dataset.autoNamed === "1") {
          pxNameEl.value = getAutoProxyName(pxCountryEl.value);
          pxNameEl.dataset.autoNamed = "1";
        }
      });
      pxNameEl.addEventListener("input", () => {
        pxNameEl.dataset.autoNamed = "0";
      });
    }

    window.__pvCountryTzMap = COUNTRY_TIMEZONE_MAP;
    const pCountryEl = document.getElementById("pCountry");
    const pTzEl = document.getElementById("pTimezone");
    if (pCountryEl && pTzEl) {
      pCountryEl.addEventListener("change", () => {
        const code = String(pCountryEl.value || "").trim().toUpperCase();
        const mappedTz = COUNTRY_TIMEZONE_MAP[code];
        if (mappedTz) {
          pTzEl.value = mappedTz;
          pTzEl.dispatchEvent(new Event("input", { bubbles: true }));
          // Keep dropdown closed after auto-fill
          const tzWrap = pTzEl.closest(".pv-select-wrap");
          if (tzWrap) tzWrap.classList.remove("open");
        }
      });
    }
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", enhanceAll);
  } else {
    enhanceAll();
  }
  const mo = new MutationObserver(enhanceAll);
  mo.observe(document.documentElement, { childList: true, subtree: true });
})();


// ---- Allow All Websites (No Restriction) Toggle ----
(function () {
  function wireAllowAll() {
    const cb = document.getElementById("pAllowAllSites");
    const ta = document.getElementById("pAllowedUrls");
    const wrap = document.getElementById("pAllowedUrlsWrap");
    if (!cb || !ta || cb.dataset.pvWired === "1") return;
    cb.dataset.pvWired = "1";

    function sync() {
      if (cb.checked) {
        ta.value = "";
        if (wrap) wrap.style.display = "none";
      } else {
        if (wrap) wrap.style.display = "flex";
      }
    }

    cb.addEventListener("change", sync);
    // When editing an existing profile, reflect whether it has any allowed URLs
    const modal = document.getElementById("profileModal");
    if (modal) {
      const mo = new MutationObserver(() => {
        if (modal.style.display !== "none") {
          const hasUrls = String(ta.value || "").trim().length > 0;
          cb.checked = !hasUrls;
          sync();
        }
      });
      mo.observe(modal, { attributes: true, attributeFilter: ["style"] });
    }
    sync();
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", wireAllowAll);
  } else {
    wireAllowAll();
  }
  setTimeout(wireAllowAll, 300);
})();
