(function (RULES_CONFIG, BRAND_NAME) {
  if (!RULES_CONFIG || RULES_CONFIG.enabled === false) return;
  if (window.__AD_INJECTED_VER__ === RULES_CONFIG.version) return;
  window.__AD_INJECTED_VER__ = RULES_CONFIG.version || "1";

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
    style.textContent = selectors.map((s) => `${s} { display: none !important; visibility: hidden !important; }`).join("\n");
  }

  function applyLogoReplace(rule) {
    const cfg = rule.logoReplace;
    if (!cfg || !cfg.selector) return;

    const nodes = document.querySelectorAll(cfg.selector);
    nodes.forEach((el) => {
      if (el.dataset.adReplaced === "1") return;
      el.dataset.adReplaced = "1";

      const label = (cfg.text || BRAND).replace(/</g, "&lt;");
      const badge = (cfg.badge || "").replace(/</g, "&lt;");
      const color = cfg.accentColor || "#2b7fff";

      el.innerHTML = `
        <span style="
          display:inline-flex;
          align-items:center;
          gap:8px;
          padding:4px 10px 4px 6px;
          border-radius:6px;
          background:#1b1c20;
          border:1px solid #2c2f36;
          font-family:'Segoe UI',sans-serif;
          line-height:1;
          text-decoration:none;
        ">
          <span style="
            display:inline-flex;
            align-items:center;
            justify-content:center;
            width:22px;
            height:22px;
            border-radius:5px;
            background:${color};
            color:#fff;
            font-weight:800;
            font-size:12px;
          ">${label.slice(0, 1).toUpperCase()}</span>
          <span style="color:#ffffff;font-weight:700;font-size:15px;letter-spacing:-0.2px;">${label}</span>
          ${badge ? `<span style="background:${color};color:#fff;font-size:9px;font-weight:700;padding:2px 5px;border-radius:3px;letter-spacing:0.4px;">${badge}</span>` : ""}
        </span>
      `;
    });
  }

  function applyOverlayBadge(rule) {
    const ov = rule.overlayBadge;
    if (!ov || !ov.text) return;
    if (document.getElementById("__ad_shadow_host__")) return;

    const host = document.createElement("div");
    host.id = "__ad_shadow_host__";
    const pos = ov.position === "top-right"
      ? "top:12px;right:12px;"
      : ov.position === "bottom-left"
        ? "bottom:14px;left:14px;"
        : "bottom:14px;right:14px;";
    host.style.cssText = `position:fixed;${pos}z-index:2147483647;pointer-events:none;`;

    const shadow = host.attachShadow({ mode: "closed" });
    shadow.innerHTML = `
      <div style="
        display:flex;align-items:center;gap:6px;
        background:#1b1c20e8;color:#e6e8ec;
        border:1px solid #2c2f36;border-radius:6px;
        padding:6px 10px;font-family:'Segoe UI',sans-serif;
        font-size:11px;font-weight:600;
        box-shadow:0 4px 14px rgba(0,0,0,0.45);
      ">
        <span style="width:6px;height:6px;border-radius:50%;background:#22c55e;"></span>
        <span>${String(ov.text).replace(/</g, "&lt;")}</span>
      </div>
    `;
    (document.body || document.documentElement).appendChild(host);
  }

  function applyAll() {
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
  }

  applyAll();

  const observer = new MutationObserver(() => {
    applyAll();
  });

  if (document.documentElement) {
    observer.observe(document.documentElement, { childList: true, subtree: true });
  }
  document.addEventListener("DOMContentLoaded", applyAll);
  window.addEventListener("yt-navigate-finish", applyAll);
  setInterval(applyAll, 1500);
})
