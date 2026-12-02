// Helpers for the agent bridge side panel (brain 0076): composer Enter/resize, SSE stream,
// session storage, semantic data-ui-target discovery, and spotlight highlighting.

export function attach(textarea, dotnet) {
    if (!textarea) return { resize() {}, focus() {}, dispose() {} };
    const resize = () => {
        textarea.style.height = "auto";
        textarea.style.height = Math.min(textarea.scrollHeight, 160) + "px";
    };
    const onKey = e => {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            dotnet.invokeMethodAsync("OnEnter");
        }
    };
    textarea.addEventListener("keydown", onKey);
    textarea.addEventListener("input", resize);
    resize();
    return {
        resize,
        focus() { textarea.focus(); },
        dispose() {
            textarea.removeEventListener("keydown", onKey);
            textarea.removeEventListener("input", resize);
        }
    };
}

export function scrollToEnd(el) {
    if (el) el.scrollTop = el.scrollHeight;
}

export function isMobile() {
    return window.matchMedia("(max-width: 860px)").matches;
}

export function isHidden() {
    return document.hidden === true;
}

export function connectStream(url, dotnet) {
    let closed = false;
    const es = new EventSource(url);
    es.onmessage = ev => {
        if (!closed && ev.data) {
            dotnet.invokeMethodAsync("OnBridgeEvent", ev.data).catch(() => {});
        }
    };
    es.onerror = () => {
        // EventSource retries automatically; if closed on server (401/404), readyState becomes CLOSED.
        if (!closed && es.readyState === EventSource.CLOSED) {
            dotnet.invokeMethodAsync("OnBridgeClosed").catch(() => {});
        }
    };
    return {
        dispose() {
            closed = true;
            es.close();
        }
    };
}

export function collectTargets(limit = 50) {
    const out = [];
    const seen = new Set();
    for (const el of document.querySelectorAll("[data-ui-target]")) {
        const id = el.getAttribute("data-ui-target");
        if (!id || seen.has(id)) continue;
        const rect = el.getBoundingClientRect();
        if (rect.width === 0 && rect.height === 0) continue;
        seen.add(id);
        out.push(id);
        if (out.length >= limit) break;
    }
    return out;
}

let activeSpotlightCleanup = null;

export function highlightTarget(target, label, body, durationMs = 5000) {
    if (activeSpotlightCleanup) {
        activeSpotlightCleanup();
        activeSpotlightCleanup = null;
    }
    if (!target) return false;
    const findMatch = () => {
        for (const el of document.querySelectorAll("[data-ui-target]")) {
            if (el.getAttribute("data-ui-target") === target) return el;
        }
        return null;
    };
    let match = findMatch();
    if (!match) return false;

    // Instant scroll so getBoundingClientRect() immediately reflects the final position;
    // on mobile, prefer the upper half of the viewport so the element stays above the compact chat popup.
    match.scrollIntoView({ behavior: "auto", block: isMobile() ? "start" : "center", inline: "nearest" });

    // If the highlighted target is a selectable row (bee, call, endpoint), select it so the detail pane matches the popup.
    const didSelect = match.tagName === "BUTTON" && match.hasAttribute("aria-pressed") && match.getAttribute("aria-pressed") !== "true";
    if (didSelect) {
        match.click();
    }

    match.classList.add("agent-spotlight");

    const hasBody = typeof body === "string" && body.trim().length > 0;
    const card = document.createElement("div");
    card.className = hasBody ? "agent-spotlight-pill agent-spotlight-card" : "agent-spotlight-pill";
    card.setAttribute("role", "dialog");
    card.setAttribute("aria-label", label || "Highlighted element");

    const head = document.createElement("div");
    head.className = "agent-spotlight-head";
    if (label) {
        const title = document.createElement("span");
        title.className = "agent-spotlight-title";
        title.textContent = label;
        head.appendChild(title);
    }
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "agent-spotlight-close";
    closeBtn.setAttribute("aria-label", "Dismiss highlight");
    closeBtn.title = "Dismiss highlight (Esc)";
    closeBtn.textContent = "✕";
    head.appendChild(closeBtn);
    card.appendChild(head);

    let bodyEl = null;
    let moreBtn = null;
    if (hasBody) {
        bodyEl = document.createElement("div");
        bodyEl.className = "agent-spotlight-body";
        renderSpotlightBody(bodyEl, body.replace(/\\n/g, "\n"));
        card.appendChild(bodyEl);
    }

    document.body.appendChild(card);

    let timer = null;
    const pauseAutoDismiss = () => {
        if (timer !== null) {
            clearTimeout(timer);
            timer = null;
        }
    };

    const positionCard = () => {
        const r = match.getBoundingClientRect();
        const cw = card.offsetWidth || 320;
        const ch = card.offsetHeight || 40;
        const gap = 12;
        const left = Math.max(8, Math.min(window.innerWidth - cw - 8, r.left));
        const spaceAbove = r.top - 58;
        const placedAbove = spaceAbove >= ch + gap;
        const top = placedAbove
            ? Math.max(56, r.top - ch - gap)
            : Math.min(window.innerHeight - ch - 8, Math.max(56, r.bottom + gap));
        card.style.left = left + "px";
        card.style.top = Math.max(56, top) + "px";
        card.dataset.placement = placedAbove ? "above" : "below";
        const anchorX = Math.max(18, Math.min(cw - 18, (r.left + Math.min(r.width, 80) / 2) - left));
        card.style.setProperty("--caret-x", anchorX + "px");
    };

    if (bodyEl) {
        requestAnimationFrame(() => {
            if (bodyEl.scrollHeight > bodyEl.clientHeight + 4) {
                bodyEl.classList.add("clamped");
                moreBtn = document.createElement("button");
                moreBtn.type = "button";
                moreBtn.className = "agent-spotlight-more";
                moreBtn.textContent = "Show more";
                moreBtn.addEventListener("click", () => {
                    pauseAutoDismiss();
                    const expanded = bodyEl.classList.toggle("expanded");
                    bodyEl.classList.toggle("clamped", !expanded);
                    moreBtn.textContent = expanded ? "Show less" : "Show more";
                    requestAnimationFrame(positionCard);
                });
                card.appendChild(moreBtn);
            }
            positionCard();
        });
    } else {
        positionCard();
        requestAnimationFrame(positionCard);
    }

    const reapplySpotlight = () => {
        const current = findMatch();
        if (current) {
            if (current !== match) {
                match.removeEventListener("click", cleanup);
                match.classList.remove("agent-spotlight");
                match = current;
                match.addEventListener("click", cleanup, { once: true });
            }
            match.classList.add("agent-spotlight");
            positionCard();
        }
    };
    if (didSelect) {
        setTimeout(reapplySpotlight, 60);
        setTimeout(reapplySpotlight, 220);
    }

    const onKey = e => { if (e.key === "Escape") cleanup(); };
    const cleanup = () => {
        match.classList.remove("agent-spotlight");
        if (card.parentNode) card.parentNode.removeChild(card);
        match.removeEventListener("click", cleanup);
        closeBtn.removeEventListener("click", cleanup);
        card.removeEventListener("pointerenter", pauseAutoDismiss);
        window.removeEventListener("keydown", onKey);
        window.removeEventListener("resize", positionCard);
        window.removeEventListener("scroll", positionCard, true);
        pauseAutoDismiss();
        if (activeSpotlightCleanup === cleanup) activeSpotlightCleanup = null;
    };
    timer = setTimeout(cleanup, Math.max(1000, durationMs || 5000));
    match.addEventListener("click", cleanup, { once: true });
    closeBtn.addEventListener("click", cleanup, { once: true });
    card.addEventListener("pointerenter", pauseAutoDismiss, { once: true });
    window.addEventListener("keydown", onKey);
    window.addEventListener("resize", positionCard);
    window.addEventListener("scroll", positionCard, true);
    activeSpotlightCleanup = cleanup;
    return true;
}

// Safe DOM-only mini-markdown renderer for highlight bodies: fenced code/log blocks, headings, inline `code`, and **bold**.
function renderSpotlightBody(container, text) {
    const lines = text.split("\n");
    let i = 0;
    while (i < lines.length) {
        const line = lines[i];
        if (line.trimStart().startsWith("```")) {
            const lang = line.trimStart().slice(3).trim();
            const codeLines = [];
            i++;
            while (i < lines.length && !lines[i].trimStart().startsWith("```")) {
                codeLines.push(lines[i]);
                i++;
            }
            if (i < lines.length) i++;
            const pre = document.createElement("pre");
            pre.className = "agent-hl-pre";
            if (lang) {
                const tag = document.createElement("span");
                tag.className = "agent-hl-lang";
                tag.textContent = lang;
                pre.appendChild(tag);
            }
            const code = document.createElement("code");
            code.textContent = codeLines.join("\n");
            pre.appendChild(code);
            container.appendChild(pre);
            continue;
        }
        if (line.trim().length === 0) {
            i++;
            continue;
        }
        const trimmed = line.trimStart();
        if (trimmed.startsWith("### ") || trimmed.startsWith("## ")) {
            const h = document.createElement("div");
            h.className = "agent-hl-heading";
            h.textContent = trimmed.replace(/^#+\s+/, "");
            container.appendChild(h);
            i++;
            continue;
        }
        if (trimmed.startsWith("- ") || trimmed.startsWith("* ")) {
            const ul = document.createElement("ul");
            ul.className = "agent-hl-list";
            while (i < lines.length && (lines[i].trimStart().startsWith("- ") || lines[i].trimStart().startsWith("* "))) {
                const li = document.createElement("li");
                appendInlineFormatted(li, lines[i].trimStart().slice(2));
                ul.appendChild(li);
                i++;
            }
            container.appendChild(ul);
            continue;
        }
        const p = document.createElement("p");
        p.className = "agent-hl-p";
        appendInlineFormatted(p, line);
        container.appendChild(p);
        i++;
    }
}

function appendInlineFormatted(parent, text) {
    const re = /(`[^`]+`|\*\*[^*]+\*\*)/g;
    let last = 0;
    let m;
    while ((m = re.exec(text)) !== null) {
        if (m.index > last) parent.appendChild(document.createTextNode(text.slice(last, m.index)));
        const tok = m[0];
        if (tok.startsWith("`")) {
            const c = document.createElement("code");
            c.className = "agent-hl-code";
            c.textContent = tok.slice(1, -1);
            parent.appendChild(c);
        } else {
            const b = document.createElement("strong");
            b.textContent = tok.slice(2, -2);
            parent.appendChild(b);
        }
        last = m.index + tok.length;
    }
    if (last < text.length) parent.appendChild(document.createTextNode(text.slice(last)));
}

const STORAGE_KEY = "beesharp.agent.session.v1";

export function saveSession(sessionId, token) {
    try { localStorage.setItem(STORAGE_KEY, JSON.stringify({ sessionId, token })); } catch {}
}

export function loadSession() {
    try {
        const raw = localStorage.getItem(STORAGE_KEY);
        return raw ? JSON.parse(raw) : null;
    } catch { return null; }
}

export function clearSession() {
    try { localStorage.removeItem(STORAGE_KEY); } catch {}
}
