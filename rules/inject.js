(function (RULES_CONFIG, BRAND_NAME) {
  if (!RULES_CONFIG || RULES_CONFIG.enabled === false) return;
  const VER = String(RULES_CONFIG.version || "1");
  if (window.__AD_INJECTED_VER__ === VER) return;
  window.__AD_INJECTED_VER__ = VER;

  const BRAND = BRAND_NAME || "AntiDetect";

  function getMatchingRules() {
    const href = location.href.toLowerCase();
    return (RULES_CONFIG.rules || []).filter(
      (r) => r.enabled !== false && r.match && href.includes(String(r.match).toLowerCase())
    );
  }

  function injectHideCss(rules) {
    const selectors = [];
    for (const r of rules) {
      if (Array.isArray(r.hideSelectors)) selectors.push(...r.hideSelectors);
    }
    const id = "__ad_hide_rules__";
    let style = document.getElementById(id);
    if (!selectors.length) {
      if (style) style.remove();
      return;
    }
    if (!style) {
      style = document.createElement("style");
      style.id = id;
      (document.head || document.documentElement).appendChild(style);
    }
    const css = selectors
      .map((s) => `${s} { display: none !important; visibility: hidden !important; }`)
      .join("\n");
    if (style.textContent !== css) {
      style.textContent = css;
    }
  }

  // Pure DOM API (100% Trusted Types safe on YouTube, Google, ChatGPT, etc.)
  function applyLogoReplace(rule) {
    const cfg = rule.logoReplace;
    if (!cfg || !cfg.selector) return;

    const nodes = document.querySelectorAll(cfg.selector);
    nodes.forEach((el) => {
      if (el.dataset.adReplaced === "1") return;
      el.dataset.adReplaced = "1";

      const label = String(cfg.text || BRAND);
      const badgeText = String(cfg.badge || "");
      const color = String(cfg.accentColor || "#2b7fff");

      const wrap = document.createElement("span");
      wrap.style.cssText =
        "display:inline-flex;align-items:center;gap:8px;padding:4px 10px 4px 6px;" +
        "border-radius:6px;background:#1b1c20;border:1px solid #2c2f36;" +
        "font-family:'Segoe UI',sans-serif;line-height:1;text-decoration:none;";

      const icon = document.createElement("span");
      icon.style.cssText =
        `display:inline-flex;align-items:center;justify-content:center;width:22px;height:22px;` +
        `border-radius:5px;background:${color};color:#fff;font-weight:800;font-size:12px;`;
      icon.textContent = label.slice(0, 1).toUpperCase();
      wrap.appendChild(icon);

      const text = document.createElement("span");
      text.style.cssText =
        "color:#ffffff;font-weight:700;font-size:15px;letter-spacing:-0.2px;";
      text.textContent = label;
      wrap.appendChild(text);

      if (badgeText) {
        const badge = document.createElement("span");
        badge.style.cssText =
          `background:${color};color:#fff;font-size:9px;font-weight:700;` +
          `padding:2px 5px;border-radius:3px;letter-spacing:0.4px;`;
        badge.textContent = badgeText;
        wrap.appendChild(badge);
      }

      el.replaceChildren(wrap);
    });
  }

  // Pure DOM Shadow DOM overlay (100% Trusted Types safe)
  function applyOverlayBadge(rule) {
    const ov = rule.overlayBadge;
    if (!ov || !ov.text) return;
    if (document.getElementById("__ad_shadow_host__")) return;

    const host = document.createElement("div");
    host.id = "__ad_shadow_host__";
    const pos =
      ov.position === "top-right"
        ? "top:12px;right:12px;"
        : ov.position === "bottom-left"
          ? "bottom:14px;left:14px;"
          : "bottom:14px;right:14px;";
    host.style.cssText = `position:fixed;${pos}z-index:2147483647;pointer-events:none;`;

    const shadow = host.attachShadow({ mode: "closed" });
    const box = document.createElement("div");
    box.style.cssText =
      "display:flex;align-items:center;gap:6px;background:#1b1c20f0;color:#e6e8ec;" +
      "border:1px solid #2c2f36;border-radius:6px;padding:6px 10px;" +
      "font-family:'Segoe UI',sans-serif;font-size:11px;font-weight:600;" +
      "box-shadow:0 4px 14px rgba(0,0,0,0.45);";

    const dot = document.createElement("span");
    dot.style.cssText =
      "width:6px;height:6px;border-radius:50%;background:#22c55e;flex-shrink:0;";
    box.appendChild(dot);

    const lbl = document.createElement("span");
    lbl.textContent = String(ov.text);
    box.appendChild(lbl);

    shadow.appendChild(box);
    (document.body || document.documentElement).appendChild(host);
  }

  let isApplying = false;
  let scheduled = false;

  function applyAll() {
    if (isApplying) return;
    isApplying = true;
    try {
      const rules = getMatchingRules();
      if (!rules.length) return;
      injectHideCss(rules);
      for (const r of rules) {
        if (r.title && document.title !== r.title) {
          document.title = r.title;
        }
        applyLogoReplace(r);
        applyOverlayBadge(r);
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
    }, 150);
  }

  applyAll();

  const observer = new MutationObserver(scheduleApply);
  if (document.documentElement) {
    observer.observe(document.documentElement, { childList: true, subtree: true });
  }
  document.addEventListener("DOMContentLoaded", scheduleApply);
  window.addEventListener("yt-navigate-finish", scheduleApply);
  setInterval(applyAll, 2000);
})
