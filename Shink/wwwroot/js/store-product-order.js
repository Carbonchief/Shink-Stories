// Keep the DOM order under Blazor's control. A drop uses the same change
// event as picking a position, so both controls trigger the same automatic save.
export function enableDragging(list) {
    let active = false;
    list.addEventListener("pointerdown", event => {
        const handle = event.target.closest(".drag-handle");
        if (!handle || active || !event.isPrimary || event.button !== 0) return;
        const row = handle.closest("li");
        const select = row.querySelector("select, input[type=hidden]");
        if (select.disabled) return;

        const id = event.pointerId;
        const controller = new AbortController();
        const options = { signal: controller.signal };
        let target, frame, x = event.clientX, y = event.clientY;
        active = true;
        event.preventDefault();
        handle.setPointerCapture(id);
        row.classList.add("dragging");

        function update() {
            const hit = document.elementFromPoint(x, y)?.closest("li");
            const next = hit?.parentElement === list && hit !== row ? hit : null;
            if (next === target) return;
            target?.classList.remove("drop-before", "drop-after");
            target = next;
            if (target) {
                const below = row.compareDocumentPosition(target) & Node.DOCUMENT_POSITION_FOLLOWING;
                target.classList.add(below ? "drop-after" : "drop-before");
            }
        }

        function scroll() {
            if (!list.isConnected || select.disabled) return finish();
            const box = list.getBoundingClientRect();
            if (x >= box.left && x <= box.right && y >= box.top && y <= box.bottom) {
                const distance = Math.min(y - box.top, box.bottom - y);
                if (distance < 32) {
                    list.scrollTop += (y < box.top + 32 ? -1 : 1) * Math.ceil((32 - distance) / 4);
                    update();
                }
            }
            frame = requestAnimationFrame(scroll);
        }

        function finish() {
            controller.abort();
            cancelAnimationFrame(frame);
            if (handle.hasPointerCapture(id)) handle.releasePointerCapture(id);
            row.classList.remove("dragging");
            target?.classList.remove("drop-before", "drop-after");
            active = false;
        }

        handle.addEventListener("pointermove", e => {
            if (e.pointerId !== id) return;
            x = e.clientX;
            y = e.clientY;
            update();
            frame ??= requestAnimationFrame(scroll);
        }, options);
        handle.addEventListener("pointerup", e => {
            if (e.pointerId !== id) return;
            x = e.clientX;
            y = e.clientY;
            update();
            finish();
            if (!target || select.disabled) return;
            if (select instanceof HTMLSelectElement) {
                select.selectedIndex = Array.prototype.indexOf.call(list.children, target);
            } else {
                select.value = target.dataset.productId;
            }
            select.dispatchEvent(new Event("change", { bubbles: true }));
        }, options);
        handle.addEventListener("lostpointercapture", finish, options);
        handle.addEventListener("pointercancel", finish, options);
        document.addEventListener("keydown", e => {
            if (e.key === "Escape") finish();
        }, options);
    });
}
