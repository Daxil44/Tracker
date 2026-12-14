// Browser-only functionality used by Blazor through JS interop.
// Application logic lives in C#; this file only touches APIs .NET cannot reach directly.
(function () {
    "use strict";

    const storage = {
        get(key) {
            try { return window.localStorage.getItem(key); }
            catch (e) { console.warn("Tracker: localStorage unavailable", e); return null; }
        },
        set(key, value) {
            try { window.localStorage.setItem(key, value); return true; }
            catch (e) { console.warn("Tracker: could not save to localStorage", e); return false; }
        },
        remove(key) {
            try { window.localStorage.removeItem(key); } catch { /* ignore */ }
        }
    };

    const darkQuery = window.matchMedia("(prefers-color-scheme: dark)");

    const theme = {
        apply(mode) {
            const root = document.documentElement;
            if (mode === "light" || mode === "dark") root.dataset.theme = mode;
            else delete root.dataset.theme;
            theme.syncMeta();
        },
        effective() {
            const explicit = document.documentElement.dataset.theme;
            if (explicit === "light" || explicit === "dark") return explicit;
            return darkQuery.matches ? "dark" : "light";
        },
        syncMeta() {
            const meta = document.querySelector('meta[name="theme-color"]');
            if (meta) meta.setAttribute("content", theme.effective() === "dark" ? "#060b16" : "#eef3fa");
        }
    };

    darkQuery.addEventListener("change", theme.syncMeta);

    // Notifications API. Only works while the page is open; there is no service worker,
    // so nothing can fire when the browser is closed.
    const notify = {
        permission() {
            return "Notification" in window ? Notification.permission : "unsupported";
        },
        async request() {
            if (!("Notification" in window)) return "unsupported";
            try { return await Notification.requestPermission(); }
            catch { return Notification.permission; }
        },
        // Each reminder gets its own tag. Reusing one tag made Windows/Chrome silently replace the
        // previous (still unclicked) notification, so the 2nd, 3rd... reminders never popped up.
        // The tag is built from the reminder's due time, so several open tabs firing the same
        // reminder still collapse into one notification.
        last: null,
        show(title, body, tag) {
            if (!("Notification" in window) || Notification.permission !== "granted") return false;
            try {
                if (notify.last) { notify.last.close(); }   // don't pile up old reminders
                const n = new Notification(title, { body, tag: tag || ("tracker-" + Date.now()) });
                n.onclick = () => { window.focus(); n.close(); };
                notify.last = n;
                return true;
            } catch (e) {
                // e.g. Chrome on Android only allows notifications from a service worker.
                console.warn("Tracker: could not show notification", e);
                return false;
            }
        }
    };

    // Saves text as a file (used for backups). Nothing is uploaded anywhere.
    const files = {
        download(fileName, content, mimeType) {
            const blob = new Blob([content], { type: mimeType || "application/json" });
            const url = URL.createObjectURL(blob);
            const link = document.createElement("a");
            link.href = url;
            link.download = fileName;
            document.body.appendChild(link);
            link.click();
            link.remove();
            setTimeout(() => URL.revokeObjectURL(url), 1000);
        }
    };

    // Reminder heartbeat. Chrome throttles (and can pause) setTimeout/setInterval in tabs that aren't
    // selected, which made reminders arrive only when the tab was clicked. Timers inside a Web Worker
    // are not throttled that way, so a tiny worker sends a "tick" and the page runs the reminder check.
    const ticker = {
        worker: null,
        fallback: null,
        onVisible: null,
        lockHeld: false,
        start(dotnetRef, seconds) {
            ticker.stop();
            const fire = () => { dotnetRef.invokeMethodAsync("OnTick").catch(() => { /* app shutting down */ }); };
            try {
                const source = "setInterval(function () { postMessage(0); }, " + (seconds * 1000) + ");";
                const url = URL.createObjectURL(new Blob([source], { type: "text/javascript" }));
                ticker.worker = new Worker(url);
                URL.revokeObjectURL(url);
                ticker.worker.onmessage = fire;
            } catch (e) {
                console.warn("Tracker: background worker unavailable, using a page timer", e);
                ticker.fallback = setInterval(fire, seconds * 1000);
            }

            // Catch up immediately when the tab is shown again or the computer wakes up.
            ticker.onVisible = () => { if (!document.hidden) fire(); };
            document.addEventListener("visibilitychange", ticker.onVisible);

            // Holding a Web Lock marks the tab as busy, so Chrome doesn't freeze it in the background.
            if (navigator.locks && !ticker.lockHeld) {
                ticker.lockHeld = true;
                navigator.locks.request("tracker-reminders", { mode: "shared" }, () => new Promise(() => { }))
                    .catch(() => { ticker.lockHeld = false; });
            }
            return true;
        },
        stop() {
            if (ticker.worker) { ticker.worker.terminate(); ticker.worker = null; }
            if (ticker.fallback) { clearInterval(ticker.fallback); ticker.fallback = null; }
            if (ticker.onVisible) { document.removeEventListener("visibilitychange", ticker.onVisible); ticker.onVisible = null; }
        }
    };

    // Automatic update: once a new version is known, reload when it can't interrupt anyone.
    //  - only while the tab is hidden (a pinned/background tab, or right after the user switches away)
    //  - never while a text box is focused (don't lose something being typed)
    //  - at most once per version, so a stale cache can never cause a reload loop
    const updates = {
        pending: null,
        listening: false,
        reloadedKey: "tracker.autoReloadedFor",
        tryReload() {
            const commit = updates.pending;
            if (!commit || !document.hidden) return false;
            const active = document.activeElement;
            if (active && (active.tagName === "INPUT" || active.tagName === "TEXTAREA")) return false;
            try {
                if (window.sessionStorage.getItem(updates.reloadedKey) === commit) return false;
                window.sessionStorage.setItem(updates.reloadedKey, commit);
            } catch { return false; }   // can't remember that we reloaded: leave it to the banner
            updates.reload();
            return true;
        },
        reload() { window.location.reload(); },
        autoReload(commit) {
            updates.pending = commit;
            if (!updates.listening) {
                updates.listening = true;
                document.addEventListener("visibilitychange", updates.tryReload);
            }
            return updates.tryReload();
        },

        // Version checking. Runs here (not in .NET) on a Web Worker timer, because Chrome pauses page
        // timers in background tabs, and background tabs are exactly the ones that should auto-update.
        running: null,
        dotnet: null,
        worker: null,
        checking: false,
        notified: false,
        watch(dotnetRef, runningCommit, seconds) {
            if (updates.worker || !runningCommit) return false;
            updates.dotnet = dotnetRef;
            updates.running = String(runningCommit).toLowerCase();
            try {
                const source = "setTimeout(function () { postMessage(0); }, 30000);" +
                    "setInterval(function () { postMessage(0); }, " + (seconds * 1000) + ");";
                const url = URL.createObjectURL(new Blob([source], { type: "text/javascript" }));
                updates.worker = new Worker(url);
                URL.revokeObjectURL(url);
                updates.worker.onmessage = () => updates.check();
            } catch (e) {
                console.warn("Tracker: update worker unavailable, using a page timer", e);
                setTimeout(updates.check, 30000);
                setInterval(updates.check, seconds * 1000);
            }
            // Also check the moment the user switches tabs (away: reload quietly; back: show the banner).
            document.addEventListener("visibilitychange", () => { updates.check(); });
            return true;
        },
        async check() {
            if (updates.checking || !updates.running) return;
            updates.checking = true;
            try {
                const url = new URL("version.json?t=" + Date.now(), document.baseURI);
                const response = await fetch(url, { cache: "no-store" });
                if (!response.ok) return;
                const info = await response.json();
                const commit = info && typeof info.commit === "string" ? info.commit.trim().toLowerCase() : "";
                if (!commit || commit === "unknown" || commit === updates.running) return;

                if (!updates.notified) {
                    updates.notified = true;
                    updates.dotnet?.invokeMethodAsync("OnNewVersion", commit).catch(() => { });
                }
                updates.autoReload(commit);
            } catch {
                // offline, or not deployed with a version file (local dev): try again next time
            } finally {
                updates.checking = false;
            }
        }
    };

    window.tracker = { storage, theme, notify, files, ticker, updates };
})();
