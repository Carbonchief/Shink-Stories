// Share the cap across eligible pages. A replacement image gets its own campaign ID.
const counterKey = "schink.promotion.views";
const visitKey = "schink.promotion.visit";

function viewsAvailable(promo) {
    if (sessionStorage.getItem(visitKey) === promo.id) return false;
    const saved = JSON.parse(localStorage.getItem(counterKey) || "null");
    const views = saved?.id === promo.id ? saved.views : 0;
    if (promo.displayLimit && views >= promo.displayLimit) return false;
    return { id: promo.id, views: views + 1 };
}

function closeAtEnd(dialog, deadline, signal) {
    let timer;
    const check = () => {
        clearTimeout(timer);
        const remaining = deadline - Date.now();
        if (remaining <= 0) dialog.close();
        else timer = setTimeout(check, Math.min(remaining, 2_147_483_647));
    };
    const stop = () => {
        clearTimeout(timer);
        document.removeEventListener("visibilitychange", check);
        signal.removeEventListener("abort", stop);
    };
    dialog.addEventListener("close", stop, { once: true });
    signal.addEventListener("abort", stop, { once: true });
    document.addEventListener("visibilitychange", check);
    check();
}

class WebsitePromotion extends HTMLElement {
    connectedCallback() {
        this.controller = new AbortController();
        const { signal } = this.controller;
        // Blazor may attach the element before adding its children.
        queueMicrotask(() => {
            if (signal.aborted) return;
            const dialog = this.querySelector("dialog");
            if (!dialog?.showModal) return;
            dialog.addEventListener("click", event => {
                if (event.target === dialog || event.target.closest("button, a")) dialog.close();
            }, { signal });
            const preview = this.querySelector("[data-preview]");
            if (preview) {
                preview.addEventListener("click", () => dialog.showModal(), { signal });
                return;
            }
            const show = () => this.showPromotion(dialog, signal).catch(() => {
                // Missing artwork, unavailable storage or a failed request must never block a page.
            });
            if (document.hidden) document.addEventListener("visibilitychange", show, { once: true, signal });
            else show();
        });
    }

    disconnectedCallback() {
        this.controller.abort();
        this.querySelector("dialog[open]")?.close();
    }

    async showPromotion(dialog, signal) {
        const page = this.dataset.page;
        const path = page === "home" ? "" : "/" + page;
        const isCurrent = () => !signal.aborted && location.pathname.toLowerCase().replace(/\/$/, "") === path;
        if (!isCurrent()) return;

        // Use the server's remaining duration so a visitor's clock cannot shift the end time.
        const requestedAt = Date.now();
        const response = await fetch("/api/website-promotion/" + page, { signal, priority: "low" });
        if (response.status !== 200 || !isCurrent()) return;
        const promo = await response.json();
        const deadline = promo.remainingMs == null ? Infinity : requestedAt + promo.remainingMs;
        if (Date.now() >= deadline || !viewsAvailable(promo) || !isCurrent()) return;

        const link = dialog.querySelector("a");
        const image = link.querySelector("img");
        link.href = promo.link;
        image.alt = promo.description;
        image.src = promo.image;
        await image.decode();
        if (!isCurrent() || document.hidden || document.querySelector('dialog[open], [aria-modal="true"], .mud-dialog') ||
            [...document.querySelectorAll("audio, video")].some(media => !media.paused && !media.ended)) return;

        // Serialize the last check across simultaneous tabs where Web Locks are supported.
        const present = () => {
            if (!isCurrent() || Date.now() >= deadline) return;
            const count = viewsAvailable(promo);
            if (!count) return;
            dialog.showModal();
            if (Number.isFinite(deadline)) closeAtEnd(dialog, deadline, signal);
            try {
                localStorage.setItem(counterKey, JSON.stringify(count));
                sessionStorage.setItem(visitKey, promo.id);
            } catch {
                dialog.close();
            }
        };
        if (navigator.locks) await navigator.locks.request(counterKey, { signal }, present);
        else present();
    }
}

customElements.define("schink-promotion", WebsitePromotion);
