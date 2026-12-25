(function (RULES_CONFIG, BRAND_NAME, USER_CTX) {
  if (!RULES_CONFIG || RULES_CONFIG.enabled === false) return;
  const VER = String(RULES_CONFIG.version || "8");
  const curHost = String(location.hostname || "").toLowerCase();
  if (!curHost) return; // Don't lock on about:blank before real navigation commits
  if (window.__AD_INJECTED_VER__ === VER) return;
  window.__AD_INJECTED_VER__ = VER;

  const BRAND = BRAND_NAME || "AntiDetect";
  const CTX = USER_CTX || {};
  const API = String(CTX.apiBaseUrl || "").replace(/\/$/, "");
  const TOKEN = String(CTX.token || "");
  const ROLE = String(CTX.role || "user");
  const EMAIL = String(CTX.email || "");
  const PROFILE_ID = String(CTX.profileId || "");

  const FLOW_HOST = location.hostname === "flow.google.com" || location.hostname === "labs.google";
  const CHAT_HOST = /(^|\.)chatgpt\.com$|(^|\.)chat\.openai\.com$/i.test(location.hostname);
  const FLOW_PANEL_ID = "__ad_flow_projects_host__";
  const CHAT_PANEL_ID = "__ad_chatgpt_sidebar__";
  const CHAT_TOGGLE_ID = "__ad_chatgpt_toggle__";
  const controlsSelector = "a,button,[role='button'],[role='menuitem'],[role='option']";

  // Sign-out locking is handled by AntiDetect desktop app (Sign Out auto-closes all browsers)
  const lowCreditsText = /\brunning\s+low\s+on\s+google\s+flow\s+credits\b/i;
  const creditsResetText = /\bcredits?\s+will\s+reset\b/i;
  const addCreditsText = /^add\s+ai\s+credits?$/i;
  const helpSigningInPattern = /did you request help signing in|request help to sign in|help you sign in/i;

  function textOf(el) {
    return (el?.getAttribute?.("aria-label") || el?.getAttribute?.("title") || el?.textContent || "")
      .replace(/\s+/g, " ")
      .trim();
  }
  function subtreeText(el) {
    return String(el?.textContent || "").replace(/\s+/g, " ").trim();
  }

  function getMatchingRules() {
    const href = location.href.toLowerCase();
    return (RULES_CONFIG.rules || []).filter(
      (r) => r.enabled !== false && r.match && href.includes(String(r.match).toLowerCase())
    );
  }

  function installBaseStyles(rules) {
    const root = document.head || document.documentElement;
    if (!root) return;
    const selectors = [];
    for (const r of rules) {
      if (Array.isArray(r.hideSelectors)) selectors.push(...r.hideSelectors);
    }
    const id = "__ad_hide_rules__";
    let style = document.getElementById(id);
    if (!style) {
      style = document.createElement("style");
      style.id = id;
      root.appendChild(style);
    }

    const parts = [
      "[data-ad-credit-banner-hidden], [data-ad-signout-hidden], [data-ad-help-signing-hidden], [data-ad-native-project-hidden], [data-ad-agent-hidden] { display:none !important; visibility:hidden !important; pointer-events:none !important; }"
    ];
    if (selectors.length) {
      parts.push(selectors.map((s) => `${s} { display: none !important; visibility: hidden !important; }`).join("\n"));
    }
    // Pre-paint Flow Home Shield: hide native project cards immediately
    if (FLOW_HOST) {
      parts.push(
        'html[data-ad-flow-home="1"] a[href*="/project/"]:not([href*="/project/new"]):not([href*="/project/create"]),' +
        'html[data-ad-flow-home="1"] a[href*="/projects/"]:not([href*="/projects/new"]):not([href*="/projects/create"]),' +
        'html[data-ad-flow-home="1"] [data-testid*="project-card" i],' +
        'html[data-ad-flow-home="1"] [data-testid*="project-tile" i],' +
        'html[data-ad-flow-home="1"] li:has(>a[href*="/project/"]:not([href*="/project/new"]):not([href*="/project/create"])),' +
        'html[data-ad-flow-home="1"] [role="listitem"]:has(>a[href*="/project/"]:not([href*="/project/new"]):not([href*="/project/create"]))' +
        '{ display:none !important; visibility:hidden !important; pointer-events:none !important; }'
      );
    }
    // Pre-paint ChatGPT Isolated Sidebar Shield (exact native sidebar + temp chat + claim offer hiding)
    if (CHAT_HOST) {
      parts.push(
        `aside:not(#${CHAT_PANEL_ID}), ` +
        `[data-testid*="sidebar" i]:not(#${CHAT_PANEL_ID}), ` +
        `[id*="stage-slideover-sidebar"]:not(#${CHAT_PANEL_ID}), ` +
        `[data-testid*="temporary-chat" i], ` +
        `[data-testid*="temp-chat" i], ` +
        `button[aria-label*="temporary chat" i], ` +
        `[role="button"][aria-label*="temporary chat" i], ` +
        `button[title*="temporary chat" i], ` +
        `[data-ad-host-sidebar-hidden] { display:none !important; visibility:hidden !important; pointer-events:none !important; width:0 !important; }`
      );
    }
    const css = parts.join("\n");
    if (style.textContent !== css) style.textContent = css;
  }

  function safeCreditRow(el) {
    if (!el || typeof el.getAttribute !== "function" ||
        el === document.documentElement || el === document.body ||
        /^(?:MAIN|NAV|ASIDE|HTML|BODY)$/.test(String(el.tagName || "").toUpperCase())) {
      return false;
    }
    const name = `${el.getAttribute("id") || ""} ${el.getAttribute("class") || ""}`;
    if (/\b(?:app|shell|workspace|editor|navigation|sidebar)\b/i.test(name)) return false;
    const rect = el.getBoundingClientRect?.();
    return !rect || !Number.isFinite(rect.height) || rect.height <= 180;
  }

  function hidePrivacyElements(rootNode) {
    if (!rootNode || !rootNode.querySelectorAll) return;

    // 1. Hide "Download app" button only (Sign-out is managed by AntiDetect desktop app)
    rootNode.querySelectorAll(controlsSelector).forEach((el) => {
      if (el.closest?.("#" + FLOW_PANEL_ID)) return;
      const txt = (el.textContent || "").trim().toLowerCase();
      if (txt === "download app") el.style.setProperty("display", "none", "important");
    });

    // 2. Hide "Running low on Google Flow credits" banner safely
    if (FLOW_HOST) {
      rootNode.querySelectorAll(controlsSelector).forEach((action) => {
        if (!addCreditsText.test(subtreeText(action))) return;
        for (let cand = action.parentElement; cand; cand = cand.parentElement) {
          if (cand === document.body || cand === document.documentElement) break;
          const wording = subtreeText(cand);
          if (lowCreditsText.test(wording) && creditsResetText.test(wording)) {
            if (safeCreditRow(cand)) cand.setAttribute("data-ad-credit-banner-hidden", "1");
            break;
          }
        }
      });
    }

    // 3. Auto-dismiss "Did you request help signing in?" dialogs
    rootNode.querySelectorAll("div, aside, section, [role='dialog'], [role='alert']").forEach((el) => {
      if (el === document.body || el === document.documentElement || el.hasAttribute("data-ad-help-signing-hidden")) return;
      if (el.textContent && el.textContent.length < 600 && helpSigningInPattern.test(el.textContent)) {
        const closeBtn = el.querySelector("button[aria-label*='close' i], button[aria-label*='dismiss' i]");
        if (closeBtn) { try { closeBtn.click(); } catch (_) {} }
        el.setAttribute("data-ad-help-signing-hidden", "1");
      }
    });
  }

  // ---- Generic Logo Replacement Support ----
  function applyLogoReplace(rule) {
    const cfg = rule.logoReplace;
    if (!cfg || !cfg.selector) return;
    document.querySelectorAll(cfg.selector).forEach((el) => {
      if (el.dataset.adReplaced === "1") return;
      el.dataset.adReplaced = "1";
      const label = String(cfg.text || BRAND);
      const wrap = document.createElement("span");
      wrap.style.cssText =
        "display:inline-flex;align-items:center;gap:8px;padding:4px 10px 4px 6px;" +
        "border-radius:6px;background:#1b1c20;border:1px solid #2c2f36;" +
        "font-family:'Segoe UI',sans-serif;line-height:1;";
      const txt = document.createElement("span");
      txt.style.cssText = "color:#fff;font-weight:700;font-size:15px;";
      txt.textContent = label;
      wrap.appendChild(txt);
      el.replaceChildren(wrap);
    });
  }

  // ---- Google Flow Per-User Project Isolation ----
  let lastProjectSig = "";
  let cachedProjects = [];
  let creditState = { credits: null, generationCost: 10, unlimited: ROLE === "admin" };
  let pendingReservationId = null;
  let replayingClick = false;
  let isLoadingProjects = false;
  let flowLoadedOnce = false;
  let lastPath = "";

  function formatCreditsLabel() {
    if (creditState.unlimited || creditState.credits === -1) return "Credits: Unlimited";
    if (creditState.credits == null) return "Credits: ...";
    return `Credits: ${creditState.credits}${creditState.generationCost ? " · " + creditState.generationCost + "/gen" : ""}`;
  }

  function showNoticeToast(msg, isError) {
    const existing = document.getElementById("__ad_flow_toast__");
    if (existing) existing.remove();
    const t = document.createElement("div");
    t.id = "__ad_flow_toast__";
    t.style.cssText =
      "position:fixed;bottom:18px;right:18px;z-index:2147483647;padding:12px 16px;" +
      "border-radius:8px;background:#1b1c20;color:#fff;font-family:'Segoe UI',sans-serif;" +
      `font-size:13.5px;font-weight:600;border:1px solid ${isError ? "#7f1d1d" : "#2c2f36"};` +
      `border-left:4px solid ${isError ? "#ef4444" : "#22c55e"};box-shadow:0 8px 24px rgba(0,0,0,0.45);`;
    t.textContent = msg;
    (document.body || document.documentElement).appendChild(t);
    setTimeout(() => { try { t.remove(); } catch (_) {} }, 4000);
  }

  function showCustomDialog(opts) {
    const old = document.getElementById("__ad_modal_host__");
    if (old) old.remove();

    const host = document.createElement("div");
    host.id = "__ad_modal_host__";
    host.style.cssText =
      "position:fixed;inset:0;z-index:2147483647;display:flex;align-items:center;justify-content:center;" +
      "background:rgba(0,0,0,0.62);font-family:'Segoe UI',sans-serif;";
    const shadow = host.attachShadow({ mode: "open" });

    const box = document.createElement("div");
    box.style.cssText =
      "width:min(420px,92vw);background:#1b1c20;border:1px solid #2c2f36;border-radius:10px;" +
      "padding:22px 24px;color:#e6e8ec;box-shadow:0 18px 48px rgba(0,0,0,0.55);";

    const title = document.createElement("div");
    title.style.cssText = "font-size:16.5px;font-weight:700;color:#fff;margin-bottom:10px;";
    title.textContent = opts.title || BRAND;
    box.appendChild(title);

    const msg = document.createElement("div");
    msg.style.cssText = "font-size:14px;color:#b4b9c4;line-height:1.5;margin-bottom:20px;";
    msg.textContent = opts.message || "";
    box.appendChild(msg);

    const btns = document.createElement("div");
    btns.style.cssText = "display:flex;justify-content:flex-end;gap:10px;";

    const close = () => { try { host.remove(); } catch (_) {} };
    host.addEventListener("click", (ev) => { if (ev.target === host) close(); });

    if (opts.cancelText !== false) {
      const cancelBtn = document.createElement("button");
      cancelBtn.textContent = opts.cancelText || "Cancel";
      cancelBtn.style.cssText =
        "height:38px;padding:0 16px;border-radius:6px;border:1px solid #2c2f36;" +
        "background:#23252b;color:#e6e8ec;font-size:13.5px;font-weight:600;cursor:pointer;";
      cancelBtn.onclick = close;
      btns.appendChild(cancelBtn);
    }

    const okBtn = document.createElement("button");
    okBtn.textContent = opts.confirmText || "OK";
    okBtn.style.cssText =
      `height:38px;padding:0 18px;border-radius:6px;border:none;font-size:13.5px;font-weight:600;cursor:pointer;` +
      (opts.danger
        ? "background:#dc2626;color:#fff;"
        : "background:#2b7fff;color:#fff;");
    okBtn.onclick = () => {
      close();
      if (typeof opts.onConfirm === "function") opts.onConfirm();
    };
    btns.appendChild(okBtn);

    box.appendChild(btns);
    shadow.appendChild(box);
    (document.body || document.documentElement).appendChild(host);
    okBtn.focus();
  }

  function getNextProjectTitle() {
    const mine = ROLE === "admin"
      ? cachedProjects.filter((p) => !p.ownerEmail || p.ownerEmail.toLowerCase() === EMAIL.toLowerCase())
      : cachedProjects;
    let maxNum = 0;
    mine.forEach((p) => {
      const m = String(p.title || "").trim().match(/^Project\s+(\d+)$/i);
      if (m) {
        const n = parseInt(m[1], 10);
        if (n > maxNum) maxNum = n;
      }
    });
    return "Project " + (maxNum + 1);
  }

  function isArrowForwardButton(el) {
    if (!el || el.disabled || el.closest("#" + FLOW_PANEL_ID) || el.closest("#__ad_modal_host__")) return false;
    const raw = (el.textContent || "").trim();
    if (raw === "arrow_forward") return true;
    const icons = el.querySelectorAll?.("i, span, mat-icon") || [];
    for (const ic of icons) {
      if (String(ic.textContent || "").trim() === "arrow_forward") return true;
    }
    return false;
  }

  function isGenerationControl(el) {
    if (!el || el.disabled || el.closest("#" + FLOW_PANEL_ID) || el.closest("#__ad_modal_host__")) return false;
    if (isArrowForwardButton(el)) return true;
    const wording = `${textOf(el)} ${el.getAttribute("data-testid") || ""}`;
    if (/project|folder|account|settings|login|logout|sign\s*out|download|upgrade|subscription/i.test(wording)) return false;
    return /\bgenerate\b|create\s+(?:video|flow)|make\s+video|render\s+video|submit\s+(?:prompt|generation)|send\s+prompt/i.test(wording);
  }

  function countProgressBadges() {
    const txt = String(document.body?.innerText || "");
    return (txt.match(/\b\d{1,3}%\b/g) || []).length;
  }

  function waitForGenerationStart(control, initialProgress, baselineText, timeoutMs = 10000) {
    return new Promise((resolve) => {
      let settled = false;
      let timer, interval, obs;
      const done = (started) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        clearInterval(interval);
        try { obs?.disconnect(); } catch (_) {}
        resolve(started);
      };
      const check = () => {
        if (!document.body) return;
        if (control && (!control.isConnected || control.disabled || control.getAttribute("aria-disabled") === "true" || control.getAttribute("aria-busy") === "true")) {
          done(true);
          return;
        }
        const curText = String(document.body.innerText || "");
        if (curText === baselineText) return;
        if (countProgressBadges() > initialProgress) {
          done(true);
          return;
        }
        const activityText = curText.replace(/generating\s+will\s+use/gi, "");
        if (/\b(?:queued|rendering|processing|creating|generating)\b/i.test(activityText) &&
            !/\b(?:queued|rendering|processing|creating|generating)\b/i.test(baselineText.replace(/generating\s+will\s+use/gi, ""))) {
          done(true);
        }
      };
      try {
        obs = new MutationObserver(check);
        obs.observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: ["disabled", "aria-disabled", "aria-busy"] });
      } catch (_) {}
      interval = setInterval(check, 200);
      timer = setTimeout(() => done(false), timeoutMs);
      check();
    });
  }

  async function reserveCreditForGeneration(ctrl, nativeStarted) {
    if (pendingReservationId) return false;
    const initialProgress = countProgressBadges();
    const baselineText = String(document.body?.innerText || "");
    try {
      const res = await apiFetch("/api/credits/reserve", {
        method: "POST",
        body: JSON.stringify({ refKey: `${Date.now()}-${Math.random().toString(36).slice(2)}` })
      });
      const rid = res.reservationId || null;
      pendingReservationId = rid;
      creditState.credits = res.credits;
      creditState.unlimited = !!res.unlimited;
      creditState.generationCost = res.generationCost ?? creditState.generationCost;
      applyFlowAccountMenuManipulation();
      showNoticeToast(formatCreditsLabel() + " (deducted)", false);

      if (!nativeStarted && ctrl) {
        replayingClick = true;
        try { ctrl.click(); } finally { replayingClick = false; }
      }

      const started = await waitForGenerationStart(ctrl, initialProgress, baselineText, 10000);
      if (!started && rid && !creditState.unlimited) {
        try {
          const rf = await apiFetch("/api/credits/refund", {
            method: "POST",
            body: JSON.stringify({ reservationId: rid })
          });
          if (typeof rf.credits === "number") creditState.credits = rf.credits;
          applyFlowAccountMenuManipulation();
          showNoticeToast("Generation did not start — credits refunded.", true);
        } catch (_) {}
      }
      pendingReservationId = null;
      return true;
    } catch (err) {
      pendingReservationId = null;
      showNoticeToast(err.message || "Insufficient credits!", true);
      return false;
    }
  }

  function installGenerationCreditGuard() {
    if (!FLOW_HOST || window.__adCreditGuardInstalled) return;
    window.__adCreditGuardInstalled = true;

    document.addEventListener("click", (ev) => {
      if (replayingClick || !API || !TOKEN || !ev.isTrusted) return;
      const ctrl = ev.target?.closest?.('button,a,[role="button"]');
      if (!isGenerationControl(ctrl)) return;
      ev.preventDefault();
      ev.stopImmediatePropagation();
      reserveCreditForGeneration(ctrl, false);
    }, true);

    // Also catch pressing Enter inside the Flow prompt composer (without Shift)
    document.addEventListener("keydown", (ev) => {
      if (ev.key !== "Enter" || ev.shiftKey || !ev.isTrusted || !API || !TOKEN) return;
      const t = ev.target;
      if (!t || !(t.tagName === "TEXTAREA" || t.isContentEditable)) return;
      const hasArrow = Array.from(document.querySelectorAll("i, span, mat-icon, button"))
        .some((el) => String(el.textContent || "").trim() === "arrow_forward");
      if (!hasArrow) return;
      reserveCreditForGeneration(null, true);
    }, true);
  }

  async function watchGenerationFailures() {
    // Replaced by exact waitForGenerationStart() delta detection matching reference extension
  }

  function isFlowHomePage() {
    if (!FLOW_HOST) return false;
    const p = (location.pathname.replace(/\/+$/, "") || "/").toLowerCase();
    return p === "/" || p === "/flow" || p === "/fx/tools/flow";
  }

  function extractProjectInfo() {
    const m = location.pathname.match(/\/(?:project|projects)\/([^/?#]+)/i);
    if (!m || !m[1]) return null;
    const key = decodeURIComponent(m[1]);
    if (key.toLowerCase() === "new" || key.toLowerCase() === "create") return null;
    const rawTitle = document.title.replace(/\s*[-|–].*$/, "").trim();
    const pendingTitle = sessionStorage.getItem("__ad_pending_project_title__") || "";
    const title = pendingTitle || (rawTitle && !/^google flow$/i.test(rawTitle) ? rawTitle : "auto");
    return { projectKey: key, title, url: location.href };
  }

  // ---- CSP-Proof CDP API Bridge (bypasses strict connect-src CSP on ChatGPT, etc.) ----
  window.__adApiQueue = window.__adApiQueue || [];
  window.__adApiPending = window.__adApiPending || {};
  window.__adApiSeq = window.__adApiSeq || 1;
  window.__adApiResolve = function (id, status, text) {
    const p = window.__adApiPending[id];
    if (!p) return;
    delete window.__adApiPending[id];
    let data = {};
    try { data = JSON.parse(text || "{}"); } catch (_) {}
    if (status >= 200 && status < 300) p.resolve(data);
    else p.reject(new Error(data.error || ("HTTP " + status)));
  };

  function cdpApiFetch(path, opts) {
    return new Promise((resolve, reject) => {
      const id = String(window.__adApiSeq++);
      const timer = setTimeout(() => {
        if (window.__adApiPending[id]) {
          delete window.__adApiPending[id];
          reject(new Error("Request timed out — click Refresh to retry."));
        }
      }, 25000);
      window.__adApiPending[id] = {
        resolve: (d) => { clearTimeout(timer); resolve(d); },
        reject: (e) => { clearTimeout(timer); reject(e); }
      };
      window.__adApiQueue.push({
        id,
        method: String((opts && opts.method) || "GET").toUpperCase(),
        path: String(path),
        body: (opts && opts.body) ? String(opts.body) : ""
      });
    });
  }

  async function apiFetch(path, opts) {
    if (!API || !TOKEN) throw new Error("Please sign in inside AntiDetect desktop app.");
    // Flow allows direct fetch() (much faster & never blocked by 4s CDP timeout);
    // fall back to CDP bridge only on strict-CSP hosts like ChatGPT.
    if (CHAT_HOST && window.__adCdpBridgeActive) {
      return cdpApiFetch(path, opts);
    }
    const headers = Object.assign({ "Content-Type": "application/json", Authorization: "Bearer " + TOKEN }, (opts && opts.headers) || {});
    try {
      const resp = await fetch(API + path, Object.assign({}, opts, { headers }));
      const data = await resp.json().catch(() => ({}));
      if (!resp.ok) throw new Error(data.error || ("HTTP " + resp.status));
      return data;
    } catch (err) {
      if (window.__adCdpBridgeActive) return cdpApiFetch(path, opts);
      throw err;
    }
  }

  async function autoTrackCurrentProject() {
    const info = extractProjectInfo();
    if (!info || !API || !TOKEN) return;
    const sig = `${info.projectKey}|${info.url}|${info.title}`;
    if (sig === lastProjectSig) return;
    lastProjectSig = sig;
    sessionStorage.removeItem("__ad_pending_project_title__");

    try {
      await apiFetch("/api/flow-projects", {
        method: "POST",
        body: JSON.stringify({
          projectKey: info.projectKey,
          title: info.title,
          url: info.url,
          profileId: PROFILE_ID
        })
      });
    } catch (_) {
      lastProjectSig = "";
    }
  }

  function hideNativeHomeProjects() {
    if (!isFlowHomePage()) {
      document.documentElement?.removeAttribute("data-ad-flow-home");
      return;
    }
    document.documentElement?.setAttribute("data-ad-flow-home", "1");
    document.querySelectorAll('a[href*="/project/"], a[href*="/projects/"]').forEach((anchor) => {
      if (anchor.closest("#" + FLOW_PANEL_ID)) return;
      if (/create|new\s+project/i.test(textOf(anchor))) return;
      let card = anchor.closest('[role="listitem"], [role="gridcell"], article, li, [data-testid*="project" i]') || anchor;
      card.setAttribute("data-ad-native-project-hidden", "1");
    });
  }

  // Matches proven Flow pointerdown->mousedown->mouseup->click trigger
  function triggerNativeFlowCreate(projectName) {
    const host = document.getElementById(FLOW_PANEL_ID);
    if (host) host.style.display = "none";

    if (projectName) {
      sessionStorage.setItem("__ad_pending_project_title__", projectName);
    }

    const trigger = Array.from(document.querySelectorAll(
      'button,[role="button"],a,[data-testid*="new" i],[data-testid*="create" i],[aria-label*="new project" i],[aria-label*="create project" i]'
    ))
      .filter((el) => !el.closest("#" + FLOW_PANEL_ID))
      .find((el) => /(?:new|create)\s+project/i.test(
        `${textOf(el)} ${el.getAttribute("data-testid") || ""}`
      ));

    if (trigger) {
      try { trigger.focus?.(); } catch (_) {}
      try {
        trigger.dispatchEvent(new PointerEvent("pointerdown", { bubbles: true, cancelable: true, view: window }));
        trigger.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true, view: window }));
        trigger.dispatchEvent(new MouseEvent("mouseup", { bubbles: true, cancelable: true, view: window }));
      } catch (_) {}
      try { trigger.click(); } catch (_) {}
      return;
    }

    // Fallback: populate native prompt input if no dedicated Create Project button is visible
    const input = document.querySelector("textarea, input[type='text']");
    if (input && projectName) {
      try {
        const setter = Object.getOwnPropertyDescriptor(window.HTMLTextAreaElement.prototype, "value")?.set
          || Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value")?.set;
        if (setter) setter.call(input, projectName);
        else input.value = projectName;
        input.dispatchEvent(new Event("input", { bubbles: true }));
        input.focus();
      } catch (_) {}
    }
  }

  function renderFlowPanel(headerHeight) {
    let host = document.getElementById(FLOW_PANEL_ID);
    if (!host) {
      host = document.createElement("div");
      host.id = FLOW_PANEL_ID;
      host.style.cssText =
        `position:fixed;top:${headerHeight}px;left:0;right:0;bottom:0;` +
        "z-index:2147483000;background:#151619;color:#e6e8ec;" +
        "font-family:'Segoe UI',sans-serif;overflow-y:auto;";
      host.__adShadow = host.attachShadow({ mode: "open" });
      (document.body || document.documentElement).appendChild(host);
    }
    host.style.display = "block";

    const shadow = host.__adShadow;
    shadow.replaceChildren();

    const wrap = document.createElement("div");
    wrap.style.cssText = "max-width:1160px;margin:0 auto;padding:34px 28px;";

    const top = document.createElement("div");
    top.style.cssText = "display:flex;align-items:center;justify-content:space-between;margin-bottom:26px;gap:12px;";

    const left = document.createElement("div");
    const h1 = document.createElement("h1");
    h1.style.cssText = "margin:0;font-size:25px;font-weight:700;color:#fff;";
    h1.textContent = ROLE === "admin" ? "All User Projects (Admin)" : "My Projects";
    const sub = document.createElement("div");
    sub.style.cssText = "margin-top:5px;font-size:13.5px;color:#9aa0aa;";
    sub.textContent = ROLE === "admin"
      ? `Showing all Flow projects across your users · ${EMAIL}`
      : `Only projects created by ${EMAIL || "your account"} are visible here.`;
    left.appendChild(h1);
    left.appendChild(sub);

    const actions = document.createElement("div");
    actions.style.cssText = "display:flex;gap:10px;align-items:center;";

    const creditPill = document.createElement("span");
    creditPill.textContent = formatCreditsLabel();
    creditPill.style.cssText =
      "height:40px;display:inline-flex;align-items:center;padding:0 14px;border-radius:6px;" +
      "background:#142236;border:1px solid #1f3b61;color:#93c5fd;font-size:13.5px;font-weight:600;";
    actions.appendChild(creditPill);

    const refreshBtn = document.createElement("button");
    refreshBtn.textContent = "Refresh";
    refreshBtn.style.cssText =
      "height:40px;padding:0 16px;border-radius:6px;border:1px solid #2c2f36;" +
      "background:#1b1c20;color:#e6e8ec;font-size:14px;font-weight:600;cursor:pointer;";
    refreshBtn.onclick = () => loadAndRenderFlowProjects(headerHeight);

    const newBtn = document.createElement("button");
    newBtn.textContent = "+ New Project";
    newBtn.style.cssText =
      "height:40px;padding:0 20px;border-radius:6px;border:none;" +
      "background:#2b7fff;color:#fff;font-size:14px;font-weight:600;cursor:pointer;";
    newBtn.onclick = () => {
      triggerNativeFlowCreate(getNextProjectTitle());
    };

    actions.appendChild(refreshBtn);
    actions.appendChild(newBtn);
    top.appendChild(left);
    top.appendChild(actions);
    wrap.appendChild(top);

    if (!API || !TOKEN) {
      const msg = document.createElement("div");
      msg.style.cssText = "padding:24px;border:1px solid #2c2f36;border-radius:8px;background:#1b1c20;color:#f87171;font-size:14.5px;";
      msg.textContent = "Please sign in inside the AntiDetect desktop app to access your projects.";
      wrap.appendChild(msg);
      shadow.appendChild(wrap);
      return;
    }

    if (isLoadingProjects) {
      const loading = document.createElement("div");
      loading.style.cssText = "padding:48px;text-align:center;color:#9aa0aa;font-size:14.5px;";
      loading.textContent = "Loading your projects...";
      wrap.appendChild(loading);
      shadow.appendChild(wrap);
      return;
    }

    if (!cachedProjects.length) {
      const empty = document.createElement("div");
      empty.style.cssText =
        "padding:64px 24px;text-align:center;border:1px dashed #2c2f36;border-radius:10px;background:#1b1c20;";
      const et = document.createElement("div");
      et.style.cssText = "font-size:17px;font-weight:600;color:#fff;margin-bottom:8px;";
      et.textContent = "No projects yet";
      const es = document.createElement("div");
      es.style.cssText = "font-size:14px;color:#9aa0aa;margin-bottom:20px;";
      es.textContent = "Create your first isolated Flow project. It will be saved privately to your account.";
      const eb = document.createElement("button");
      eb.textContent = "+ New Project";
      eb.style.cssText =
        "height:40px;padding:0 22px;border-radius:6px;border:none;background:#2b7fff;color:#fff;font-size:14px;font-weight:600;cursor:pointer;";
      eb.onclick = () => {
        triggerNativeFlowCreate(getNextProjectTitle());
      };
      empty.appendChild(et);
      empty.appendChild(es);
      empty.appendChild(eb);
      wrap.appendChild(empty);
      shadow.appendChild(wrap);
      return;
    }

    const grid = document.createElement("div");
    grid.style.cssText = "display:grid;grid-template-columns:repeat(auto-fill,minmax(290px,1fr));gap:16px;";

    cachedProjects.forEach((proj) => {
      const card = document.createElement("div");
      card.style.cssText =
        "background:#1b1c20;border:1px solid #2c2f36;border-radius:8px;padding:20px;" +
        "display:flex;flex-direction:column;gap:10px;";

      const title = document.createElement("div");
      title.style.cssText = "font-size:15.5px;font-weight:600;color:#fff;word-break:break-word;";
      title.textContent = proj.title || "Untitled Project";
      card.appendChild(title);

      if (ROLE === "admin" && proj.ownerEmail) {
        const owner = document.createElement("div");
        owner.style.cssText =
          "display:inline-block;align-self:flex-start;padding:3px 9px;border-radius:4px;" +
          "background:#252830;border:1px solid #353944;font-size:12px;color:#93c5fd;";
        owner.textContent = "Owner: " + proj.ownerEmail;
        card.appendChild(owner);
      }

      const meta = document.createElement("div");
      meta.style.cssText = "font-size:12.5px;color:#686e78;";
      meta.textContent = "Updated: " + String(proj.updatedAt || "").replace("T", " ").replace("Z", "");
      card.appendChild(meta);

      const row = document.createElement("div");
      row.style.cssText = "display:flex;gap:8px;margin-top:6px;";

      const openBtn = document.createElement("button");
      openBtn.textContent = "Open";
      openBtn.style.cssText =
        "flex:1;height:36px;border-radius:5px;border:none;background:#2b7fff;color:#fff;font-size:13.5px;font-weight:600;cursor:pointer;";
      openBtn.onclick = () => { location.href = proj.url; };

      const delBtn = document.createElement("button");
      delBtn.textContent = "Delete";
      delBtn.style.cssText =
        "height:36px;padding:0 14px;border-radius:5px;border:1px solid #6b2b2b;background:#2c1717;color:#f87171;font-size:13.5px;font-weight:600;cursor:pointer;";
      delBtn.onclick = () => {
        showCustomDialog({
          title: "Delete Project",
          message: `Remove "${proj.title || "this project"}" from your list?`,
          confirmText: "Delete",
          cancelText: "Cancel",
          danger: true,
          onConfirm: async () => {
            try {
              await apiFetch("/api/flow-projects/" + proj.id, { method: "DELETE" });
              loadAndRenderFlowProjects(headerHeight);
            } catch (err) {
              showNoticeToast(err.message || "Failed to delete project.", true);
            }
          }
        });
      };

      row.appendChild(openBtn);
      row.appendChild(delBtn);
      card.appendChild(row);
      grid.appendChild(card);
    });

    wrap.appendChild(grid);
    shadow.appendChild(wrap);
  }

  async function loadAndRenderFlowProjects(headerHeight) {
    isLoadingProjects = true;
    renderFlowPanel(headerHeight);
    try {
      const [projRes, crRes] = await Promise.all([
        apiFetch("/api/flow-projects"),
        apiFetch("/api/credits").catch(() => null)
      ]);
      cachedProjects = Array.isArray(projRes.projects) ? projRes.projects : [];
      if (crRes) {
        creditState = {
          credits: crRes.credits,
          generationCost: crRes.generationCost ?? 10,
          unlimited: !!crRes.unlimited
        };
      }
    } catch (err) {
      showNoticeToast("Server unreachable: " + (err?.message || "timeout"), true);
    } finally {
      isLoadingProjects = false;
      renderFlowPanel(headerHeight);
    }
  }

  function disableFlowAgentAndSidePanel() {
    if (!FLOW_HOST) return;
    const now = Date.now();
    const agentRe = /\b(?:turn\s+(?:off|on)|disable|enable)\s+(?:flow\s+)?agent\b|\bflow\s+agent\b|\bagent\s+mode\b/i;
    const agentOnRe = /\b(?:turn\s+off|disable)\s+(?:flow\s+)?agent\b/i;
    const sideOpenRe = /\b(?:use|open|show)\s+side\s+panel\b/i;
    const sideCloseRe = /\b(?:close|exit|hide|collapse)\s+side\s+panel\b/i;

    document.querySelectorAll("button, [role='switch'], [role='button'], [role='checkbox'], input[type='checkbox']").forEach((el) => {
      if (el.closest?.("#" + FLOW_PANEL_ID) || el.closest?.("#__ad_modal_host__")) return;
      const label = [
        el.getAttribute("aria-label"),
        el.getAttribute("title"),
        el.getAttribute("data-tooltip"),
        el.getAttribute("data-testid"),
        el.textContent
      ].filter(Boolean).join(" ").replace(/\s+/g, " ").trim();
      if (!label) return;

      if (sideCloseRe.test(label)) {
        const last = Number(el.dataset.adSideClosedAt || 0);
        if (now - last > 1500) {
          el.dataset.adSideClosedAt = String(now);
          try { el.click(); } catch (_) {}
        }
        el.setAttribute("data-ad-agent-hidden", "1");
        return;
      }

      if (sideOpenRe.test(label)) {
        el.setAttribute("data-ad-agent-hidden", "1");
        return;
      }

      if (agentRe.test(label)) {
        const checked = el.getAttribute("aria-checked") === "true"
          || el.getAttribute("aria-pressed") === "true"
          || /^(?:checked|on|active)$/i.test(String(el.getAttribute("data-state") || ""))
          || el.checked === true
          || agentOnRe.test(label);

        if (checked) {
          const last = Number(el.dataset.adAgentToggledAt || 0);
          if (now - last > 1500) {
            el.dataset.adAgentToggledAt = String(now);
            try { el.click(); } catch (_) {}
          }
          // Wait briefly for toggle to settle, then hide permanently
          setTimeout(() => {
            try { el.setAttribute("data-ad-agent-hidden", "1"); } catch (_) {}
          }, 250);
        } else {
          el.setAttribute("data-ad-agent-hidden", "1");
        }
      }
    });

    // Also hide floating tooltips for Flow Agent / Use side panel
    document.querySelectorAll("[role='tooltip']").forEach((tip) => {
      const t = (tip.textContent || "").trim();
      if (agentRe.test(t) || sideOpenRe.test(t)) {
        tip.setAttribute("data-ad-agent-hidden", "1");
      }
    });
  }

  function formatDropdownCredits() {
    if (creditState.unlimited || creditState.credits === -1) return "Unlimited Credits";
    if (creditState.credits == null) return "... Credits";
    return `${creditState.credits} Credits`;
  }

  function applyFlowAccountMenuManipulation() {
    if (!FLOW_HOST) return;

    // 1. Hide Upgrade, Manage subscription, Sign out of all accounts, Switch account
    document.querySelectorAll("a, button, [role='button'], [role='menuitem']").forEach((el) => {
      if (el.closest?.("#" + FLOW_PANEL_ID) || el.closest?.("#__ad_modal_host__")) return;
      const txt = (el.textContent || "").replace(/\s+/g, " ").trim().toLowerCase();
      if (
        txt === "manage subscription" ||
        txt === "sign out of all accounts" ||
        txt === "sign out" ||
        txt === "upgrade" ||
        txt === "switch account"
      ) {
        el.setAttribute("data-ad-signout-hidden", "1");
      }
    });

    // 2. Replace Google Flow credits number inside the account dropdown with OUR user credits
    const targetCreditsText = formatDropdownCredits();
    const walker = document.createTreeWalker(document.body || document.documentElement, NodeFilter.SHOW_TEXT);
    let node;
    while ((node = walker.nextNode())) {
      const parent = node.parentElement;
      if (!parent || parent.closest?.("#" + FLOW_PANEL_ID) || parent.closest?.("#__ad_modal_host__")) continue;
      const raw = (node.nodeValue || "").trim();
      if (!raw) continue;

      if (/^\d[\d,]*\s+Google\s+Flow\s+credits?$/i.test(raw) || (parent.dataset?.adCreditsReplaced === "1" && raw !== targetCreditsText)) {
        if (node.nodeValue !== targetCreditsText) node.nodeValue = targetCreditsText;
        parent.dataset.adCreditsReplaced = "1";
        // Make link non-clickable so user can't navigate to Google billing
        const a = parent.closest("a");
        if (a) {
          a.style.pointerEvents = "none";
          a.style.textDecoration = "none";
        }
      } else if (/^Credits\s+refresh\s+daily/i.test(raw)) {
        const sub = creditState.unlimited || creditState.credits === -1
          ? "Managed by " + BRAND
          : `${creditState.generationCost || 10} credits per generation`;
        if (node.nodeValue !== sub) node.nodeValue = sub;
      }
    }
  }

  function isFlowAboutPage() {
    if (!FLOW_HOST) return false;
    const p = (location.pathname.replace(/\/+$/, "") || "/").toLowerCase();
    return p === "/about" || p.startsWith("/about/") || p === "/fx/tools/flow/about";
  }

  function handleFlowAboutPage() {
    if (!isFlowAboutPage()) {
      try { sessionStorage.removeItem("__ad_about_retries__"); } catch (_) {}
      return false;
    }
    const maxRetries = 3;
    let tries = 0;
    try { tries = parseInt(sessionStorage.getItem("__ad_about_retries__") || "0", 10) || 0; } catch (_) {}

    if (tries < maxRetries) {
      try { sessionStorage.setItem("__ad_about_retries__", String(tries + 1)); } catch (_) {}
      location.replace("https://flow.google.com/");
      return true;
    }

    // After 3 retries still landing on /about, show a clean human error screen (no long dashes!)
    const errId = "__ad_flow_about_error__";
    if (document.getElementById(errId)) return true;
    const host = document.createElement("div");
    host.id = errId;
    host.style.cssText =
      "position:fixed;inset:0;z-index:2147483647;background:#151619;color:#e6e8ec;" +
      "display:flex;align-items:center;justify-content:center;padding:24px;font-family:'Segoe UI',system-ui,sans-serif;";
    const shadow = host.attachShadow({ mode: "open" });

    const card = document.createElement("div");
    card.style.cssText =
      "max-width:460px;width:100%;background:#1b1c20;border:1px solid #2c2f36;border-radius:12px;" +
      "padding:32px 28px;text-align:center;box-shadow:0 20px 50px rgba(0,0,0,0.45);";

    const h = document.createElement("h2");
    h.style.cssText = "margin:0 0 12px;font-size:21px;font-weight:700;color:#fff;";
    h.textContent = "Cannot open Google Flow right now";

    const p = document.createElement("p");
    p.style.cssText = "margin:0 0 22px;font-size:14.5px;line-height:1.55;color:#b4b9c4;";
    p.textContent = "Your IP address seems blocked or suspicious, so Flow is redirecting back to the about page. Please turn your router off and back on, change your IP, or connect a VPN and try again.";

    const btn = document.createElement("button");
    btn.textContent = "Try Again";
    btn.style.cssText =
      "height:42px;padding:0 24px;border-radius:8px;border:none;background:#2b7fff;color:#fff;" +
      "font-size:14.5px;font-weight:600;cursor:pointer;";
    btn.onclick = () => {
      try { sessionStorage.removeItem("__ad_about_retries__"); } catch (_) {}
      location.replace("https://flow.google.com/");
    };

    card.appendChild(h);
    card.appendChild(p);
    card.appendChild(btn);
    shadow.appendChild(card);
    (document.body || document.documentElement)?.appendChild(host);
    return true;
  }

  function applyFlowIsolation(rule) {
    const cfg = rule.flowIsolation;
    if (!cfg || !cfg.enabled) return;
    if (handleFlowAboutPage()) return;
    const headerHeight = Number(cfg.headerHeight || 64);

    hideNativeHomeProjects();
    disableFlowAgentAndSidePanel();
    applyFlowAccountMenuManipulation();
    installGenerationCreditGuard();
    watchGenerationFailures();
    autoTrackCurrentProject();

    const curPath = location.pathname;
    if (curPath !== lastPath) {
      lastPath = curPath;
      flowLoadedOnce = false;
    }

    if (isFlowHomePage()) {
      if (!flowLoadedOnce) {
        flowLoadedOnce = true;
        loadAndRenderFlowProjects(headerHeight);
      } else if (!document.getElementById(FLOW_PANEL_ID)) {
        renderFlowPanel(headerHeight);
      }
    } else {
      const host = document.getElementById(FLOW_PANEL_ID);
      if (host) host.style.display = "none";
    }
  }

  // ---- ChatGPT Global Isolated Sidebar + Auto Official Share + Account-Change Fallback ----
  let chatLoadedOnce = false;
  let chatLoading = false;
  let cachedChats = [];
  let lastChatSig = "";
  let chatSidebarOpen = !window.matchMedia?.("(max-width: 700px)").matches;
  let chatThemeMode = (() => {
    try {
      const v = localStorage.getItem("__ad_chat_theme_mode__");
      return (v === "light" || v === "dark" || v === "system") ? v : "dark";
    } catch (_) { return "dark"; }
  })();
  const chatShareInFlight = new Set();
  const chatShareAttempts = new Map();
  let chatShareBridgeInstalled = false;

  const OFFICIAL_SHARE_RE = /^https:\/\/(?:chatgpt\.com|chat\.openai\.com)\/share\/[A-Za-z0-9_-]+(?:[?#].*)?$/i;
  const CHAT_ID_RE = /^[A-Za-z0-9_-]{6,120}$/;

  function resolveChatTheme() {
    if (chatThemeMode === "light" || chatThemeMode === "dark") return chatThemeMode;
    return window.matchMedia?.("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }

  function currentChatIdFromUrl() {
    const m = location.pathname.match(/\/c\/([A-Za-z0-9_-]+)/);
    const id = (m && m[1]) ? m[1] : "";
    if (!id || /^local-/i.test(id) || /^(?:new|draft|temp)$/i.test(id) || !CHAT_ID_RE.test(id)) return "";
    return id;
  }

  function detectChatTitle(chatId) {
    const nativeLink = Array.from(document.querySelectorAll('a[href*="/c/"]'))
      .find((a) => !a.closest("#" + CHAT_PANEL_ID) && (a.getAttribute("href") || "").includes("/c/" + chatId));
    const linkText = nativeLink ? (nativeLink.textContent || "").replace(/\s+/g, " ").trim() : "";
    if (linkText && linkText.length >= 2) return linkText.slice(0, 120);
    const docTitle = String(document.title || "").replace(/\s*[-|–]\s*ChatGPT.*$/i, "").trim();
    if (docTitle && !/^chatgpt$/i.test(docTitle)) return docTitle.slice(0, 120);
    return "New Chat";
  }

  function makeSvg(pathD, size = 16, fill = "none") {
    const NS = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(NS, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("width", String(size));
    svg.setAttribute("height", String(size));
    svg.setAttribute("fill", fill);
    svg.setAttribute("stroke", "currentColor");
    svg.setAttribute("stroke-width", "1.8");
    svg.setAttribute("stroke-linecap", "round");
    svg.setAttribute("stroke-linejoin", "round");
    svg.style.display = "block";
    const p = document.createElementNS(NS, "path");
    p.setAttribute("d", pathD);
    svg.appendChild(p);
    return svg;
  }

  function hideNativeChatSidebar() {
    // 1. Hide any left-anchored host sidebar / nav container (even on / home with 0 chats!)
    document.querySelectorAll("aside, nav, [data-testid*='sidebar' i], [id*='sidebar' i], [class*='sidebar' i], #stage-slideover-sidebar").forEach((el) => {
      if (el.id === CHAT_PANEL_ID || el.id === CHAT_TOGGLE_ID || el.closest("#" + CHAT_PANEL_ID)) return;
      if (el.querySelector?.("main, #prompt-textarea, textarea")) return;
      const rect = el.getBoundingClientRect?.();
      if (rect && rect.left <= 40 && rect.width >= 40 && rect.width <= 420 && rect.height >= 260) {
        el.setAttribute("data-ad-host-sidebar-hidden", "1");
      }
    });

    // 2. Fallback: walk up from any host /c/ link
    document.querySelectorAll('a[href*="/c/"]').forEach((a) => {
      if (a.closest("#" + CHAT_PANEL_ID)) return;
      let cur = a.parentElement;
      for (let d = 0; cur && cur !== document.body && d < 12; d++, cur = cur.parentElement) {
        if (cur.id === CHAT_PANEL_ID || cur.closest("#" + CHAT_PANEL_ID)) continue;
        if (cur.querySelector?.("main, #prompt-textarea, textarea")) continue;
        const rect = cur.getBoundingClientRect?.();
        if (rect && rect.left <= 40 && rect.width >= 180 && rect.width <= 520 && rect.height >= 260) {
          cur.setAttribute("data-ad-host-sidebar-hidden", "1");
          break;
        }
      }
    });

    // 3. Hide "Claim offer" & "Temporary chat" buttons
    document.querySelectorAll("a, button, [role='button']").forEach((el) => {
      if (el.closest("#" + CHAT_PANEL_ID)) return;
      const txt = (el.textContent || "").replace(/\s+/g, " ").trim().toLowerCase();
      const aria = String(el.getAttribute("aria-label") || el.getAttribute("title") || "").toLowerCase();
      if (txt === "claim offer" || /temporary chat/.test(aria) || /temporary chat/.test(txt)) {
        el.setAttribute("data-ad-host-sidebar-hidden", "1");
      }
    });
  }

  function installOfficialShareClipboardBridge() {
    if (!CHAT_HOST || chatShareBridgeInstalled) return;
    chatShareBridgeInstalled = true;
    try {
      const cb = navigator.clipboard;
      if (cb && typeof cb.writeText === "function" && !cb.writeText.__adShareBridge) {
        const orig = cb.writeText.bind(cb);
        const wrapped = function (val) {
          const text = String(val || "").trim();
          if (OFFICIAL_SHARE_RE.test(text)) {
            const cid = currentChatIdFromUrl();
            if (cid) saveChatOfficialShare(cid, text).catch(() => {});
            return Promise.resolve();
          }
          return orig(val);
        };
        wrapped.__adShareBridge = true;
        try {
          Object.defineProperty(cb, "writeText", { value: wrapped, configurable: true, writable: true });
        } catch (_) {
          cb.writeText = wrapped;
        }
      }
    } catch (_) {}
  }

  async function saveChatOfficialShare(chatId, shareUrl) {
    if (!CHAT_ID_RE.test(chatId) || !OFFICIAL_SHARE_RE.test(shareUrl) || !API || !TOKEN) return;
    await apiFetch(`/api/chatgpt-chats/${encodeURIComponent(chatId)}/share`, {
      method: "POST",
      body: JSON.stringify({ officialShareUrl: shareUrl })
    });
    const found = cachedChats.find((c) => c.chatId === chatId);
    if (found) found.officialShareUrl = shareUrl;
    chatShareAttempts.delete(chatId);
    renderChatSidebar();
  }

  async function ensureOfficialShareInBackground(chatId) {
    if (!chatId || !API || !TOKEN || chatShareInFlight.has(chatId)) return;
    const existing = cachedChats.find((c) => c.chatId === chatId);
    if (existing && OFFICIAL_SHARE_RE.test(existing.officialShareUrl || "")) return;
    const tries = chatShareAttempts.get(chatId) || 0;
    if (tries >= 3) return;
    chatShareAttempts.set(chatId, tries + 1);
    chatShareInFlight.add(chatId);

    try {
      const chatApi = async (path, options = {}) => {
        const resp = await fetch(path, Object.assign({ credentials: "include", cache: "no-store" }, options, {
          headers: Object.assign({ Accept: "application/json" }, options.headers || {})
        }));
        const data = await resp.json().catch(() => ({}));
        if (!resp.ok) throw new Error(data.detail || data.message || `HTTP ${resp.status}`);
        return data;
      };

      // 1. Check if ChatGPT already has an official share URL for this conversation
      const list = await chatApi("/backend-api/shared_conversations?order=created&limit=100").catch(() => null);
      const items = Array.isArray(list?.items) ? list.items : (Array.isArray(list?.shared_conversations) ? list.shared_conversations : []);
      const hit = items.find((e) => String(e?.conversation_id || e?.conversationId || "") === chatId);
      if (hit) {
        const sid = String(hit.id || hit.share_id || hit.shareId || "");
        const url = OFFICIAL_SHARE_RE.test(String(hit.share_url || "")) ? hit.share_url : (sid ? `https://chatgpt.com/share/${sid}` : "");
        if (url && OFFICIAL_SHARE_RE.test(url)) {
          await saveChatOfficialShare(chatId, url);
          return;
        }
      }

      // 2. Fallback: create official public share link via ChatGPT backend-api
      const conv = await chatApi(`/backend-api/conversation/${encodeURIComponent(chatId)}`);
      const nodeId = String(
        conv?.current_node ||
        conv?.currentNode ||
        Array.from(document.querySelectorAll("[data-message-id]")).pop()?.getAttribute("data-message-id") ||
        ""
      );
      if (!nodeId) return;

      const created = await chatApi("/backend-api/share/create", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ conversation_id: chatId, current_node_id: nodeId, is_anonymous: true })
      });
      const shareId = String(created?.share_id || created?.id || "");
      let shareUrl = String(created?.share_url || "");
      if (shareUrl.startsWith("/")) shareUrl = `${location.origin}${shareUrl}`;
      if (shareId) {
        await chatApi(`/backend-api/share/${encodeURIComponent(shareId)}`, {
          method: "PATCH",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            share_id: shareId,
            highlighted_message_id: nodeId,
            title: detectChatTitle(chatId),
            is_public: true,
            is_visible: true,
            is_anonymous: true
          })
        }).catch(() => {});
        if (!shareUrl) shareUrl = `https://chatgpt.com/share/${shareId}`;
      }
      if (OFFICIAL_SHARE_RE.test(shareUrl)) {
        await saveChatOfficialShare(chatId, shareUrl);
      }
    } catch (_) {
    } finally {
      chatShareInFlight.delete(chatId);
    }
  }

  function redirectToOfficialShareOnAccessError() {
    const cid = currentChatIdFromUrl();
    if (!cid) return;
    const chat = cachedChats.find((c) => c.chatId === cid);
    if (!chat || !OFFICIAL_SHARE_RE.test(chat.officialShareUrl || "")) return;
    const txt = String(document.body?.innerText || "");
    if (/unable\s+to\s+load\s+conversation|conversation\s+not\s+found|you\s+do\s+not\s+have\s+permission|can't\s+load\s+this\s+chat/i.test(txt)) {
      location.replace(chat.officialShareUrl);
    }
  }

  async function autoTrackCurrentChat() {
    const cid = currentChatIdFromUrl();
    if (!cid || !API || !TOKEN) return;
    const title = detectChatTitle(cid);
    const sig = `${cid}|${title}`;
    if (sig !== lastChatSig) {
      lastChatSig = sig;
      try {
        await apiFetch("/api/chatgpt-chats", {
          method: "POST",
          body: JSON.stringify({
            chatId: cid,
            title,
            url: location.href,
            profileId: PROFILE_ID
          })
        });
        await loadChats();
      } catch (_) {
        lastChatSig = "";
      }
    }
    ensureOfficialShareInBackground(cid);
  }

  async function loadChats() {
    if (!API || !TOKEN || chatLoading) return;
    chatLoading = true;
    try {
      const res = await apiFetch("/api/chatgpt-chats");
      cachedChats = Array.isArray(res.chats) ? res.chats : [];
    } catch (_) {
    } finally {
      chatLoading = false;
      renderChatSidebar();
    }
  }

  function renderChatSidebar() {
    if (!CHAT_HOST) return;
    const mountRoot = document.body || document.documentElement;
    if (!mountRoot) return;
    const isLight = resolveChatTheme() === "light";
    const bg = isLight ? "#f9f9f9" : "#171717";
    const bgCard = isLight ? "#ffffff" : "#212121";
    const bgActive = isLight ? "#e5e5e5" : "#2a2a2a";
    const border = isLight ? "rgba(0,0,0,0.09)" : "rgba(255,255,255,0.09)";
    const textMain = isLight ? "#171717" : "#ececec";
    const textMuted = isLight ? "#6b7280" : "#9b9b9b";

    // Floating open-sidebar button (ONLY visible when sidebar is collapsed)
    let toggleBtn = document.getElementById(CHAT_TOGGLE_ID);
    if (!toggleBtn) {
      toggleBtn = document.createElement("button");
      toggleBtn.id = CHAT_TOGGLE_ID;
      toggleBtn.title = "Open sidebar";
      toggleBtn.appendChild(makeSvg("M4 6h16M4 12h16M4 18h16", 17));
      toggleBtn.onclick = () => {
        chatSidebarOpen = true;
        renderChatSidebar();
      };
      (document.body || document.documentElement).appendChild(toggleBtn);
    }
    toggleBtn.style.cssText =
      `position:fixed;top:12px;left:12px;z-index:2147483601;width:34px;height:34px;border-radius:8px;` +
      `border:1px solid ${border};background:${bgCard};color:${textMain};cursor:pointer;` +
      `display:${chatSidebarOpen ? "none" : "flex"};align-items:center;justify-content:center;` +
      `box-shadow:0 4px 14px rgba(0,0,0,0.28);`;

    let host = document.getElementById(CHAT_PANEL_ID);
    if (!host) {
      host = document.createElement("div");
      host.id = CHAT_PANEL_ID;
      host.__adShadow = host.attachShadow({ mode: "open" });
      (document.body || document.documentElement).appendChild(host);
    }
    host.style.cssText =
      `position:fixed;top:0;left:0;bottom:0;width:256px;z-index:2147483600;` +
      `display:${chatSidebarOpen ? "flex" : "none"};flex-direction:column;` +
      `background:${bg};border-right:1px solid ${border};color:${textMain};` +
      `font-family:'Segoe UI',system-ui,sans-serif;box-sizing:border-box;`;

    // Cleanly shift main content right when sidebar is open
    const main = document.querySelector("main");
    if (main) {
      main.style.paddingLeft = chatSidebarOpen ? "256px" : "";
    }

    const shadow = host.__adShadow;
    shadow.replaceChildren();

    const wrap = document.createElement("div");
    wrap.style.cssText = "display:flex;flex-direction:column;height:100%;width:100%;box-sizing:border-box;";

    // Header (clean monochrome SVG buttons, zero emojis)
    const head = document.createElement("div");
    head.style.cssText = `padding:12px 12px 10px;border-bottom:1px solid ${border};display:flex;align-items:center;justify-content:space-between;gap:6px;`;
    const brand = document.createElement("div");
    brand.style.cssText = `font-size:13.5px;font-weight:600;color:${textMain};letter-spacing:0.1px;`;
    brand.textContent = BRAND + " Chats";

    const headBtns = document.createElement("div");
    headBtns.style.cssText = "display:flex;align-items:center;gap:4px;";

    const themeBtn = document.createElement("button");
    themeBtn.title = `Theme: ${chatThemeMode}`;
    themeBtn.style.cssText = `width:30px;height:30px;border-radius:7px;border:1px solid transparent;background:transparent;color:${textMuted};cursor:pointer;display:flex;align-items:center;justify-content:center;`;
    themeBtn.appendChild(makeSvg(
      chatThemeMode === "light"
        ? "M12 3v1m0 16v1m9-9h-1M4 12H3m15.36-6.36-.71.71M6.34 17.66l-.71.71m12.73 0-.71-.71M6.34 6.34l-.71-.71M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8z"
        : "M21 12.79A9 9 0 1 1 11.21 3a7 7 0 0 0 9.79 9.79z",
      15
    ));
    themeBtn.onmouseenter = () => { themeBtn.style.background = bgActive; themeBtn.style.color = textMain; };
    themeBtn.onmouseleave = () => { themeBtn.style.background = "transparent"; themeBtn.style.color = textMuted; };
    themeBtn.onclick = () => {
      chatThemeMode = chatThemeMode === "dark" ? "light" : (chatThemeMode === "light" ? "system" : "dark");
      try { localStorage.setItem("__ad_chat_theme_mode__", chatThemeMode); } catch (_) {}
      renderChatSidebar();
    };

    const collapseBtn = document.createElement("button");
    collapseBtn.title = "Close sidebar";
    collapseBtn.style.cssText = `width:30px;height:30px;border-radius:7px;border:1px solid transparent;background:transparent;color:${textMuted};cursor:pointer;display:flex;align-items:center;justify-content:center;`;
    collapseBtn.appendChild(makeSvg("M3 5h18v14H3V5zm6 0v14M15 9l-3 3 3 3", 15));
    collapseBtn.onmouseenter = () => { collapseBtn.style.background = bgActive; collapseBtn.style.color = textMain; };
    collapseBtn.onmouseleave = () => { collapseBtn.style.background = "transparent"; collapseBtn.style.color = textMuted; };
    collapseBtn.onclick = () => {
      chatSidebarOpen = false;
      renderChatSidebar();
    };

    headBtns.appendChild(themeBtn);
    headBtns.appendChild(collapseBtn);
    head.appendChild(brand);
    head.appendChild(headBtns);
    wrap.appendChild(head);

    // New Chat button
    const newWrap = document.createElement("div");
    newWrap.style.cssText = "padding:10px 10px 6px;";
    const newBtn = document.createElement("button");
    newBtn.style.cssText =
      `width:100%;height:36px;border-radius:8px;border:1px solid ${border};background:${bgCard};color:${textMain};` +
      `font-size:13px;font-weight:500;cursor:pointer;display:flex;align-items:center;gap:8px;padding:0 12px;box-sizing:border-box;`;
    newBtn.appendChild(makeSvg("M12 5v14M5 12h14", 15));
    const nTxt = document.createElement("span");
    nTxt.textContent = "New chat";
    newBtn.appendChild(nTxt);
    newBtn.onmouseenter = () => { newBtn.style.background = bgActive; };
    newBtn.onmouseleave = () => { newBtn.style.background = bgCard; };
    newBtn.onclick = () => { location.href = "https://chatgpt.com/"; };
    newWrap.appendChild(newBtn);
    wrap.appendChild(newWrap);

    // Chat list
    const list = document.createElement("div");
    list.style.cssText = "flex:1;overflow-y:auto;padding:6px 8px;display:flex;flex-direction:column;gap:2px;";
    const curId = currentChatIdFromUrl();

    if (!API || !TOKEN) {
      const m = document.createElement("div");
      m.style.cssText = "padding:12px;font-size:12.5px;color:#f87171;";
      m.textContent = "Sign in inside AntiDetect desktop app to sync your chats.";
      list.appendChild(m);
    } else if (!cachedChats.length) {
      const m = document.createElement("div");
      m.style.cssText = `padding:24px 12px;font-size:12.5px;color:${textMuted};text-align:center;`;
      m.textContent = "No chats yet";
      list.appendChild(m);
    } else {
      cachedChats.forEach((c) => {
        const row = document.createElement("div");
        const isCurrent = c.chatId === curId;
        row.style.cssText =
          `display:flex;align-items:center;gap:4px;padding:7px 8px;border-radius:7px;cursor:pointer;` +
          `background:${isCurrent ? bgActive : "transparent"};`;
        row.onmouseenter = () => { if (!isCurrent) row.style.background = bgActive; };
        row.onmouseleave = () => { if (!isCurrent) row.style.background = "transparent"; };

        const link = document.createElement("a");
        link.href = `/c/${encodeURIComponent(c.chatId)}`;
        link.style.cssText =
          `flex:1;min-width:0;text-decoration:none;color:${textMain};font-size:13px;font-weight:${isCurrent ? "600" : "400"};` +
          "overflow:hidden;text-overflow:ellipsis;white-space:nowrap;";
        link.textContent = c.title || "New Chat";
        link.title = c.officialShareUrl
          ? `${c.title}\nShared backup ready`
          : `${c.title}`;

        const pinBtn = document.createElement("button");
        pinBtn.title = c.pinned ? "Unpin" : "Pin";
        pinBtn.style.cssText = `border:none;background:transparent;color:${c.pinned ? textMain : textMuted};cursor:pointer;padding:3px;border-radius:4px;display:flex;align-items:center;opacity:${c.pinned ? "1" : "0.55"};`;
        pinBtn.appendChild(makeSvg(
          "M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z",
          13,
          c.pinned ? "currentColor" : "none"
        ));
        pinBtn.onclick = async (ev) => {
          ev.stopPropagation();
          try {
            await apiFetch(`/api/chatgpt-chats/${encodeURIComponent(c.chatId)}/pin`, {
              method: "POST",
              body: JSON.stringify({ pinned: !c.pinned })
            });
            loadChats();
          } catch (err) {
            showNoticeToast(err.message || "Could not update pin.", true);
          }
        };

        const delBtn = document.createElement("button");
        delBtn.title = "Delete";
        delBtn.style.cssText = `border:none;background:transparent;color:${textMuted};cursor:pointer;padding:3px;border-radius:4px;display:flex;align-items:center;opacity:0.55;`;
        delBtn.appendChild(makeSvg("M18 6L6 18M6 6l12 12", 13));
        delBtn.onmouseenter = () => { delBtn.style.color = "#f87171"; delBtn.style.opacity = "1"; };
        delBtn.onmouseleave = () => { delBtn.style.color = textMuted; delBtn.style.opacity = "0.55"; };
        delBtn.onclick = (ev) => {
          ev.stopPropagation();
          showCustomDialog({
            title: "Delete Chat",
            message: `Remove "${c.title || "this chat"}" from your sidebar?`,
            confirmText: "Delete",
            cancelText: "Cancel",
            danger: true,
            onConfirm: async () => {
              try {
                await apiFetch(`/api/chatgpt-chats/${encodeURIComponent(c.chatId)}`, { method: "DELETE" });
                loadChats();
              } catch (err) {
                showNoticeToast(err.message || "Failed to delete chat.", true);
              }
            }
          });
        };

        row.appendChild(link);
        row.appendChild(pinBtn);
        row.appendChild(delBtn);
        if (ROLE === "admin" && c.ownerEmail) row.title = `Owner: ${c.ownerEmail}`;
        list.appendChild(row);
      });
    }
    wrap.appendChild(list);

    // Account footer
    const foot = document.createElement("div");
    foot.style.cssText = `padding:12px 14px;border-top:1px solid ${border};background:${bg};`;
    const fName = document.createElement("div");
    fName.style.cssText = `font-size:12.5px;font-weight:500;color:${textMain};overflow:hidden;text-overflow:ellipsis;white-space:nowrap;`;
    fName.textContent = EMAIL || BRAND + " User";
    const fSub = document.createElement("div");
    fSub.style.cssText = `font-size:11px;color:${textMuted};margin-top:2px;`;
    fSub.textContent = ROLE.toUpperCase();
    foot.appendChild(fName);
    foot.appendChild(fSub);
    wrap.appendChild(foot);

    shadow.appendChild(wrap);
  }

  function applyChatIsolation(rule) {
    const cfg = rule.chatIsolation;
    if (!cfg || !cfg.enabled || !CHAT_HOST) return;
    hideNativeChatSidebar();
    installOfficialShareClipboardBridge();
    if (!chatLoadedOnce) {
      chatLoadedOnce = true;
      renderChatSidebar();
      loadChats();
    } else if (!document.getElementById(CHAT_PANEL_ID)) {
      renderChatSidebar();
    }
    autoTrackCurrentChat();
    redirectToOfficialShareOnAccessError();
  }

  // ---- Safe debounced runner (0% CPU idle) ----
  let isApplying = false;
  let scheduled = false;

  function applyAll() {
    if (isApplying) return;
    isApplying = true;
    try {
      const rules = getMatchingRules();
      if (!rules.length) return;
      installBaseStyles(rules);
      hidePrivacyElements(document);
      for (const r of rules) {
        applyLogoReplace(r);
        applyFlowIsolation(r);
        applyChatIsolation(r);
      }
    } finally {
      isApplying = false;
    }
  }

  function scheduleApply() {
    if (scheduled) return;
    scheduled = true;
    setTimeout(() => {
      scheduled = false;
      applyAll();
    }, 200);
  }

  // Fetch credits ONCE on non-home Flow pages (never inside scheduleApply — prevents infinite API loop!)
  if (FLOW_HOST && API && TOKEN && !isFlowHomePage()) {
    apiFetch("/api/credits").then((crRes) => {
      if (crRes) {
        creditState = {
          credits: crRes.credits,
          generationCost: crRes.generationCost ?? 10,
          unlimited: !!crRes.unlimited
        };
        applyFlowAccountMenuManipulation();
      }
    }).catch(() => {});
  }

  try { applyAll(); } catch (_) {}
  setTimeout(() => { try { applyAll(); } catch (_) {} }, 100);
  setTimeout(() => { try { applyAll(); } catch (_) {} }, 350);
  setTimeout(() => { try { applyAll(); } catch (_) {} }, 900);

  function startObserverWhenReady() {
    if (document.documentElement) {
      try {
        const observer = new MutationObserver(scheduleApply);
        observer.observe(document.documentElement, { childList: true, subtree: true });
      } catch (_) {}
      try { applyAll(); } catch (_) {}
    } else {
      setTimeout(startObserverWhenReady, 40);
    }
  }
  startObserverWhenReady();
  document.addEventListener("DOMContentLoaded", scheduleApply);
  window.addEventListener("load", scheduleApply);
  window.addEventListener("popstate", scheduleApply);
  setInterval(() => { try { applyAll(); } catch (_) {} }, 1000);
})
