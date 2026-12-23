const NAV_TOGGLE_SELECTOR = "[data-nav-menu-toggle]";
const NAV_TOGGLE_LABEL_SELECTOR = "[data-nav-menu-toggle-label]";
const SEARCH_FORM_SELECTOR = "[data-search-form]";
const SEARCH_TOGGLE_SELECTOR = "[data-search-toggle]";
const SEARCH_INPUT_SELECTOR = "[data-search-input]";
const SEARCH_LOADER_SELECTOR = "[data-search-loader]";
const SEARCH_SUGGESTIONS_SELECTOR = "[data-search-suggestions]";
const SEARCH_SUGGESTIONS_LIST_SELECTOR = "[data-search-suggestions-list]";
const NOTIFICATION_CENTER_ROOT_SELECTOR = "[data-notification-center-root]";
const NOTIFICATION_TOGGLE_SELECTOR = "[data-notification-toggle]";
const NOTIFICATION_PANEL_SELECTOR = "[data-notification-panel]";
const NOTIFICATION_LIST_SELECTOR = "[data-notification-list]";
const NOTIFICATION_LOADING_SELECTOR = "[data-notification-loading]";
const NOTIFICATION_COUNT_SELECTOR = "[data-notification-count]";
const NOTIFICATION_PANEL_COUNT_SELECTOR = "[data-notification-panel-count]";
const NOTIFICATION_CLEAR_SELECTOR = "[data-notification-clear]";
const NOTIFICATION_ITEM_SELECTOR = "[data-notification-item]";
const NOTIFICATION_ITEM_CLEAR_SELECTOR = "[data-notification-item-clear]";
const NOTIFICATION_FOOTER_SELECTOR = "[data-notification-footer]";
const NOTIFICATION_LOAD_MORE_SELECTOR = "[data-notification-load-more]";
const ACCOUNT_MENU_ROOT_SELECTOR = "[data-account-menu-root]";
const ACCOUNT_TOGGLE_SELECTOR = "[data-account-toggle]";
const ACCOUNT_DROPDOWN_SELECTOR = "[data-account-dropdown]";
const NIGHT_MODE_TOGGLE_SELECTOR = "[data-night-mode-toggle]";
const NIGHT_MODE_TOGGLE_LABEL_SELECTOR = "[data-night-mode-toggle-label]";
const BLAZOR_ERROR_UI_SELECTOR = "#blazor-error-ui";
const BLAZOR_ERROR_TITLE_SELECTOR = "[data-blazor-error-title]";
const BLAZOR_ERROR_DETAIL_SELECTOR = "[data-blazor-error-detail]";
const BLAZOR_ERROR_DIAGNOSTICS_SELECTOR = "[data-blazor-error-diagnostics]";
const BLAZOR_ERROR_PRE_SELECTOR = "[data-blazor-error-pre]";
const PEEK_MASCOT_SELECTOR = "[data-luister-peek-mascot]";
const PEEK_VISIBLE_CLASS = "is-peeking";
const PEEK_POSITIONING_CLASS = "is-positioning";
const PEEK_POSITION_CLASSES = [
    "peek-side-left",
    "peek-side-right",
    "peek-side-top",
    "peek-side-bottom"
];
const PEEK_POSITION_ALIASES = new Map([
    ["left", "peek-side-left"],
    ["right", "peek-side-right"],
    ["top", "peek-side-top"],
    ["bottom", "peek-side-bottom"],
    ["peek-top-left", "peek-side-top"],
    ["peek-top-right", "peek-side-top"],
    ["peek-bottom-left", "peek-side-bottom"],
    ["peek-bottom-right", "peek-side-bottom"]
]);
const DEV_UI_ERROR_ENDPOINT = "/api/dev/ui-error";
const OPEN_CLASS = "is-open";
const SEARCH_ACTIVE_CLASS = "is-search-active";
const SEARCH_SUGGEST_ENDPOINT = "/api/search/suggest";
const NOTIFICATION_ENDPOINT = "/api/notifications";
const NOTIFICATION_READ_ALL_ENDPOINT = "/api/notifications/read-all";
const NOTIFICATION_CLEAR_ENDPOINT = "/api/notifications/clear";
const NOTIFICATION_REFRESH_EVENT = "schink:notifications-refresh";
const NOTIFICATION_REMOVE_ANIMATION_MS = 180;
const NOTIFICATION_PAGE_SIZE = 10;
const SEARCH_MIN_QUERY_LENGTH = 2;
const SEARCH_DEBOUNCE_MS = 160;
const SEARCH_MAX_RESULTS = 8;
const NIGHT_MODE_STORAGE_KEY = "schink:night-mode";
const NIGHT_MODE_BODY_CLASS = "schink-night-mode";
const HEADER_SEARCH_CONTROLLER_PROPERTY = "__schinkHeaderSearchController";
const OPEN_LABEL = "Maak navigasie toe";
const CLOSED_LABEL = "Maak navigasie oop";
const NIGHT_MODE_ON_LABEL = "Skakel nagmodus af";
const NIGHT_MODE_OFF_LABEL = "Skakel nagmodus aan";
const FIVE_MINUTES_MS = 5 * 60 * 1000;
const MAX_PEEKS_PER_WINDOW = 2;
const PEEK_VISIBLE_MS = 3600;
const PEEK_TRANSITION_BUFFER_MS = 850;
const PEEK_HIDE_WIGGLE_MS = 940;
const PEEK_CLICK_JUMP_MS = 560;
const PEEK_HIDE_FAILSAFE_MS = 1200;
const INITIAL_DELAY_MIN_MS = 22000;
const INITIAL_DELAY_MAX_MS = 58000;
const NEXT_DELAY_MIN_MS = 78000;
const NEXT_DELAY_MAX_MS = 178000;
const OORTJIES_CLICK_ENDPOINT = "/api/oortjies/click";
let navMenuDelegatesStarted = false;
let notificationCenterDelegatesStarted = false;
let accountMenuDelegatesStarted = false;
let nightModeDelegatesStarted = false;
let blazorErrorDiagnosticsStarted = false;
let homeHeaderResizeObserver = null;
let observedHomeHeader = null;
let latestClientErrorText = "";
let characterPreviewAudioPlayer = null;
let characterPreviewActiveTrigger = null;
let peekTimerId = 0;
let hideTimerId = 0;
let peekMascotElement = null;
let recentPeekTimes = [];
let lastSideClass = "";
let activePeekAnimation = null;
let peekCycleId = 0;
let hideFallbackTimerId = 0;
const characterProfileCelebrateTimers = new WeakMap();
const notificationCenterState = new WeakMap();
const headerSearchState = new WeakMap();
const notificationDateFormatter = typeof Intl !== "undefined"
    ? new Intl.DateTimeFormat("af-ZA", { day: "numeric", month: "short" })
    : null;

function readStoredNightModePreference() {
    try {
        return window.localStorage?.getItem(NIGHT_MODE_STORAGE_KEY) === "on";
    } catch {
        return false;
    }
}

function writeStoredNightModePreference(isEnabled) {
    try {
        window.localStorage?.setItem(NIGHT_MODE_STORAGE_KEY, isEnabled ? "on" : "off");
    } catch {
        // Ignore storage failures; the current page can still switch modes.
    }
}

function setNightModeEnabled(isEnabled, options = {}) {
    if (document.body instanceof HTMLElement) {
        document.body.classList.toggle(NIGHT_MODE_BODY_CLASS, isEnabled);
    }

    document.querySelectorAll(NIGHT_MODE_TOGGLE_SELECTOR).forEach((toggle) => {
        if (!(toggle instanceof HTMLButtonElement)) {
            return;
        }

        const label = isEnabled ? NIGHT_MODE_ON_LABEL : NIGHT_MODE_OFF_LABEL;
        toggle.setAttribute("aria-pressed", isEnabled ? "true" : "false");
        toggle.setAttribute("aria-label", label);
        toggle.setAttribute("title", label);

        const srLabel = toggle.querySelector(NIGHT_MODE_TOGGLE_LABEL_SELECTOR);
        if (srLabel instanceof HTMLElement) {
            srLabel.textContent = label;
        }
    });

    if (options.persist) {
        writeStoredNightModePreference(isEnabled);
    }
}

function initializeNightModeToggles() {
    setNightModeEnabled(readStoredNightModePreference());
}

function startNightModeDelegates() {
    if (nightModeDelegatesStarted) {
        return;
    }

    document.addEventListener("click", (event) => {
        const toggle = event.target instanceof Element
            ? event.target.closest(NIGHT_MODE_TOGGLE_SELECTOR)
            : null;
        if (!(toggle instanceof HTMLButtonElement)) {
            return;
        }

        event.preventDefault();
        const shouldEnable = !document.body?.classList.contains(NIGHT_MODE_BODY_CLASS);
        setNightModeEnabled(shouldEnable, { persist: true });

        const controlsContainer = toggle.closest(".nav-controls, .guest-controls");
        closeNavMenuInContainer(controlsContainer);
    });

    nightModeDelegatesStarted = true;
}

initializeNightModeToggles();

function initializeOortjiesPeekMascot() {
    window.schinkForceLuisterPeek = forceLuisterPeekMascot;

    const element = document.querySelector(PEEK_MASCOT_SELECTOR);
    if (!(element instanceof HTMLImageElement)) {
        disposeOortjiesPeekMascot();
        return;
    }

    if (window.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches) {
        disposeOortjiesPeekMascot();
        return;
    }

    if (peekMascotElement === element && (peekTimerId !== 0 || hideTimerId !== 0)) {
        return;
    }

    clearLuisterPeekTimers();
    peekMascotElement = element;
    peekMascotElement.removeEventListener("click", handlePeekMascotClick);
    peekMascotElement.addEventListener("click", handlePeekMascotClick);
    scheduleNextPeek(randomBetween(INITIAL_DELAY_MIN_MS, INITIAL_DELAY_MAX_MS));
}

function disposeOortjiesPeekMascot() {
    peekCycleId += 1;
    clearLuisterPeekTimers();

    if (peekMascotElement instanceof HTMLElement) {
        peekMascotElement.classList.remove(PEEK_VISIBLE_CLASS, PEEK_POSITIONING_CLASS, ...PEEK_POSITION_CLASSES);
        peekMascotElement.removeAttribute("style");
        peekMascotElement.removeEventListener("click", handlePeekMascotClick);
    }

    peekMascotElement = null;
    recentPeekTimes = [];
    lastSideClass = "";
    cancelActivePeekAnimation();
}

function forceLuisterPeekMascot(positionClass = "") {
    initializeOortjiesPeekMascot();

    if (!(peekMascotElement instanceof HTMLElement)) {
        return false;
    }

    clearLuisterPeekTimers();
    showPeekMascot({ force: true, sideClass: normalizeRequestedSideClass(positionClass) });
    return true;
}

function clearLuisterPeekTimers() {
    if (peekTimerId !== 0) {
        window.clearTimeout(peekTimerId);
        peekTimerId = 0;
    }

    if (hideTimerId !== 0) {
        window.clearTimeout(hideTimerId);
        hideTimerId = 0;
    }

    clearPeekHideFallbackTimer();
}

function clearPeekHideFallbackTimer() {
    if (hideFallbackTimerId !== 0) {
        window.clearTimeout(hideFallbackTimerId);
        hideFallbackTimerId = 0;
    }
}

function scheduleNextPeek(delayMs) {
    if (!(peekMascotElement instanceof HTMLElement)) {
        return;
    }

    if (peekTimerId !== 0) {
        window.clearTimeout(peekTimerId);
    }

    peekTimerId = window.setTimeout(showPeekMascot, Math.max(1000, delayMs));
}

function showPeekMascot(options = {}) {
    peekTimerId = 0;

    if (!(peekMascotElement instanceof HTMLElement) || !document.body.contains(peekMascotElement)) {
        disposeOortjiesPeekMascot();
        return;
    }

    const element = peekMascotElement;
    peekCycleId += 1;
    cancelActivePeekAnimation();
    clearPeekHideFallbackTimer();
    const cycleId = peekCycleId;
    const isForced = options.force === true;
    const now = Date.now();
    recentPeekTimes = recentPeekTimes.filter((timestamp) => now - timestamp < FIVE_MINUTES_MS);

    if (!isForced && recentPeekTimes.length >= MAX_PEEKS_PER_WINDOW) {
        const nextAllowedAt = recentPeekTimes[0] + FIVE_MINUTES_MS;
        scheduleNextPeek(nextAllowedAt - now + randomBetween(6000, 24000));
        return;
    }

    const nextSideClass = PEEK_POSITION_CLASSES.includes(options.sideClass)
        ? options.sideClass
        : chooseNextSideClass();
    const nextEdgePosition = buildEdgePosition(nextSideClass);
    peekMascotElement.classList.add(PEEK_POSITIONING_CLASS);
    peekMascotElement.classList.remove(PEEK_VISIBLE_CLASS, ...PEEK_POSITION_CLASSES);
    peekMascotElement.classList.add(nextSideClass);
    peekMascotElement.style.setProperty("--peek-x", nextEdgePosition.x);
    peekMascotElement.style.setProperty("--peek-y", nextEdgePosition.y);
    lastSideClass = nextSideClass;

    if (!isForced) {
        recentPeekTimes.push(now);
    }

    void peekMascotElement.offsetWidth;
    peekMascotElement.classList.remove(PEEK_POSITIONING_CLASS);

    window.requestAnimationFrame(() => {
        if (cycleId === peekCycleId &&
            peekMascotElement === element &&
            document.body.contains(element)) {
            element.classList.add(PEEK_VISIBLE_CLASS);
        }
    });

    hideTimerId = window.setTimeout(() => {
        hideTimerId = 0;
        animatePeekAway({ jump: false });
    }, PEEK_VISIBLE_MS);
}

function handlePeekMascotClick(event) {
    if (!(peekMascotElement instanceof HTMLElement) ||
        !peekMascotElement.classList.contains(PEEK_VISIBLE_CLASS)) {
        return;
    }

    event.preventDefault();
    clearLuisterPeekTimers();
    trackOortjiesClick();
    animatePeekAway({ jump: true });
}

function trackOortjiesClick() {
    if (!(peekMascotElement instanceof HTMLElement)) {
        return;
    }

    const side = readCurrentPeekSide();
    const payload = JSON.stringify({
        pagePath: window.location.pathname,
        side
    });

    if (typeof navigator.sendBeacon === "function") {
        const body = new Blob([payload], { type: "application/json" });
        if (navigator.sendBeacon(OORTJIES_CLICK_ENDPOINT, body)) {
            return;
        }
    }

    void fetch(OORTJIES_CLICK_ENDPOINT, {
        method: "POST",
        headers: {
            "Content-Type": "application/json"
        },
        body: payload,
        credentials: "same-origin",
        keepalive: true
    }).catch(() => {
        // Click analytics should never interrupt the peek-away animation.
    });
}

function readCurrentPeekSide() {
    if (!(peekMascotElement instanceof HTMLElement)) {
        return "";
    }

    if (peekMascotElement.classList.contains("peek-side-top")) {
        return "top";
    }

    if (peekMascotElement.classList.contains("peek-side-right")) {
        return "right";
    }

    if (peekMascotElement.classList.contains("peek-side-bottom")) {
        return "bottom";
    }

    if (peekMascotElement.classList.contains("peek-side-left")) {
        return "left";
    }

    return "";
}

function animatePeekAway(options = {}) {
    if (!(peekMascotElement instanceof HTMLElement)) {
        return;
    }

    const element = peekMascotElement;
    const computedStyle = window.getComputedStyle(element);
    const hiddenTransform = readPeekTransform(computedStyle, "--peek-hidden-transform", "translateX(-110%)");
    const visibleTransform = readPeekTransform(computedStyle, "--peek-visible-transform", hiddenTransform);
    const wiggleTransform = readPeekTransform(computedStyle, "--peek-wiggle-transform", visibleTransform);
    const jumpTransform = readPeekTransform(computedStyle, "--peek-jump-transform", wiggleTransform);
    const isJump = options.jump === true;
    const cycleId = ++peekCycleId;

    cancelActivePeekAnimation();
    clearPeekHideFallbackTimer();

    if (typeof element.animate !== "function") {
        element.classList.remove(PEEK_VISIBLE_CLASS, PEEK_POSITIONING_CLASS);
        scheduleNextPeek(PEEK_TRANSITION_BUFFER_MS + randomBetween(NEXT_DELAY_MIN_MS, NEXT_DELAY_MAX_MS));
        return;
    }

    const animation = element.animate(
        isJump
            ? [
                { transform: visibleTransform, opacity: 1, offset: 0 },
                { transform: jumpTransform, opacity: 1, offset: 0.34 },
                { transform: hiddenTransform, opacity: 0, offset: 1 }
            ]
            : [
                { transform: visibleTransform, opacity: 1, offset: 0 },
                { transform: wiggleTransform, opacity: 1, offset: 0.2 },
                { transform: visibleTransform, opacity: 1, offset: 0.42 },
                { transform: hiddenTransform, opacity: 0, offset: 1 }
            ],
        {
            duration: isJump ? PEEK_CLICK_JUMP_MS : PEEK_HIDE_WIGGLE_MS,
            easing: isJump ? "cubic-bezier(0.22, 1, 0.36, 1)" : "cubic-bezier(0.34, 1.56, 0.64, 1)",
            fill: "forwards"
        });
    activePeekAnimation = animation;

    const finishDuration = (isJump ? PEEK_CLICK_JUMP_MS : PEEK_HIDE_WIGGLE_MS) + PEEK_HIDE_FAILSAFE_MS;
    hideFallbackTimerId = window.setTimeout(() => {
        if (activePeekAnimation === animation && cycleId === peekCycleId) {
            finishPeekAway(element, animation, cycleId);
        }
    }, finishDuration);

    animation.onfinish = () => {
        finishPeekAway(element, animation, cycleId);
    };

    animation.oncancel = () => {
        if (activePeekAnimation !== animation) {
            return;
        }

        if (element === peekMascotElement && cycleId === peekCycleId) {
            finishPeekAway(element, animation, cycleId);
            return;
        }

        activePeekAnimation = null;
        clearPeekHideFallbackTimer();
    };
}

function finishPeekAway(element, animation, cycleId) {
    if (activePeekAnimation !== animation || cycleId !== peekCycleId) {
        return;
    }

    activePeekAnimation = null;
    clearPeekHideFallbackTimer();

    if (element !== peekMascotElement || !document.body.contains(element)) {
        animation?.cancel();
        return;
    }

    element.classList.add(PEEK_POSITIONING_CLASS);
    element.classList.remove(PEEK_VISIBLE_CLASS);
    animation?.cancel();
    void element.offsetWidth;
    element.classList.remove(PEEK_POSITIONING_CLASS);
    scheduleNextPeek(PEEK_TRANSITION_BUFFER_MS + randomBetween(NEXT_DELAY_MIN_MS, NEXT_DELAY_MAX_MS));
}

function readPeekTransform(computedStyle, propertyName, fallback) {
    const transform = computedStyle.getPropertyValue(propertyName).trim();
    return transform.length > 0 ? transform : fallback;
}

function cancelActivePeekAnimation() {
    if (activePeekAnimation === null) {
        return;
    }

    activePeekAnimation.cancel();
    activePeekAnimation = null;
}

function chooseNextSideClass() {
    const candidates = PEEK_POSITION_CLASSES.filter((positionClass) => positionClass !== lastSideClass);
    return candidates[Math.floor(Math.random() * candidates.length)] ?? PEEK_POSITION_CLASSES[0];
}

function normalizeRequestedSideClass(value) {
    if (typeof value !== "string") {
        return "";
    }

    const normalizedValue = value.trim();
    if (PEEK_POSITION_CLASSES.includes(normalizedValue)) {
        return normalizedValue;
    }

    return PEEK_POSITION_ALIASES.get(normalizedValue.toLowerCase()) ?? "";
}

function buildEdgePosition(sideClass) {
    if (sideClass === "peek-side-top" || sideClass === "peek-side-bottom") {
        return {
            x: `${randomBetween(18, 82)}vw`,
            y: "50svh"
        };
    }

    return {
        x: "50vw",
        y: `${randomBetween(22, 78)}svh`
    };
}

function randomBetween(minimumInclusive, maximumInclusive) {
    return Math.floor(Math.random() * (maximumInclusive - minimumInclusive + 1)) + minimumInclusive;
}

function buildNotificationClearItemEndpoint(notificationId) {
    if (typeof notificationId !== "string" || notificationId.length === 0) {
        return null;
    }

    return `/api/notifications/${encodeURIComponent(notificationId)}/clear`;
}

function buildNotificationReadItemEndpoint(notificationId) {
    if (typeof notificationId !== "string" || notificationId.length === 0) {
        return null;
    }

    return `/api/notifications/${encodeURIComponent(notificationId)}/read`;
}

function replaceNodeChildren(parent, child) {
    while (parent.firstChild) {
        parent.removeChild(parent.firstChild);
    }

    if (child instanceof Node) {
        parent.appendChild(child);
    }
}

function delay(milliseconds) {
    return new Promise((resolve) => {
        window.setTimeout(resolve, milliseconds);
    });
}

function clearCharacterPreviewAudioTrigger() {
    if (!(characterPreviewActiveTrigger instanceof HTMLElement)) {
        characterPreviewActiveTrigger = null;
        return;
    }

    characterPreviewActiveTrigger.classList.remove("is-playing");
    characterPreviewActiveTrigger = null;
}

function ensureCharacterPreviewAudioPlayer() {
    if (characterPreviewAudioPlayer instanceof HTMLAudioElement) {
        return characterPreviewAudioPlayer;
    }

    const player = document.createElement("audio");
    player.preload = "auto";
    player.controls = false;
    player.disablePictureInPicture = true;
    player.setAttribute("playsinline", "true");
    player.setAttribute("webkit-playsinline", "true");
    player.setAttribute("controlslist", "nodownload noplaybackrate");
    player.setAttribute("aria-hidden", "true");
    player.hidden = true;
    player.oncontextmenu = () => false;
    player.addEventListener("ended", clearCharacterPreviewAudioTrigger);
    player.addEventListener("error", clearCharacterPreviewAudioTrigger);
    document.body.appendChild(player);
    characterPreviewAudioPlayer = player;
    return player;
}

function resolveCharacterAudioSourceFromButton(button) {
    if (!(button instanceof HTMLElement)) {
        return "";
    }

    const serializedSources = button.getAttribute("data-character-audio-urls") || "";
    if (serializedSources.length > 0) {
        try {
            const parsedSources = JSON.parse(serializedSources);
            const sourceUrls = Array.isArray(parsedSources)
                ? parsedSources
                    .map((source) => {
                        if (typeof source === "string") {
                            return source;
                        }

                        if (source && typeof source.Url === "string") {
                            return source.Url;
                        }

                        if (source && typeof source.url === "string") {
                            return source.url;
                        }

                        return "";
                    })
                    .filter((sourceUrl) => sourceUrl.length > 0)
                : [];

            if (sourceUrls.length > 0) {
                return sourceUrls[Math.floor(Math.random() * sourceUrls.length)];
            }
        } catch {
            // Fall back to the single signed URL below if older markup produced plain text.
        }
    }

    return button.getAttribute("data-character-audio-url") || "";
}

window.playCharacterAudioFromButton = async (button) => {
    if (!(button instanceof HTMLElement)) {
        clearCharacterPreviewAudioTrigger();
        return;
    }

    const sourceUrl = resolveCharacterAudioSourceFromButton(button);
    if (sourceUrl.length === 0) {
        clearCharacterPreviewAudioTrigger();
        return;
    }

    const player = ensureCharacterPreviewAudioPlayer();
    if (characterPreviewActiveTrigger instanceof HTMLElement && characterPreviewActiveTrigger !== button) {
        characterPreviewActiveTrigger.classList.remove("is-playing");
    }

    characterPreviewActiveTrigger = button;
    button.classList.add("is-playing");

    try {
        player.pause();
        player.src = sourceUrl;
        await player.play();
    } catch (error) {
        clearCharacterPreviewAudioTrigger();
        console.error("Character audio play failed.", error);
    }
};

function celebrateCharacterProfileButton(button, durationMs = 980) {
    if (!(button instanceof HTMLElement)) {
        return;
    }

    button.classList.remove("is-celebrating");
    void button.offsetWidth;
    button.classList.add("is-celebrating");

    const existingTimer = characterProfileCelebrateTimers.get(button);
    if (typeof existingTimer === "number") {
        window.clearTimeout(existingTimer);
    }

    const timer = window.setTimeout(() => {
        button.classList.remove("is-celebrating");
        characterProfileCelebrateTimers.delete(button);
    }, durationMs);

    characterProfileCelebrateTimers.set(button, timer);
}

window.playCharacterAudioFromButtonAndCelebrate = (button) => {
    celebrateCharacterProfileButton(button);
    void window.playCharacterAudioFromButton?.(button);
};

function closeHeaderSearchInContainer(container, options = {}) {
    if (!(container instanceof Element)) {
        return;
    }

    const searchForm = container.querySelector(SEARCH_FORM_SELECTOR);
    if (!(searchForm instanceof HTMLFormElement)) {
        container.classList.remove(SEARCH_ACTIVE_CLASS);
        return;
    }

    const controller = headerSearchState.get(searchForm) || searchForm[HEADER_SEARCH_CONTROLLER_PROPERTY];
    if (!controller || typeof controller.setSearchState !== "function") {
        container.classList.remove(SEARCH_ACTIVE_CLASS);
        return;
    }

    controller.setSearchState(false, options);
}

function findNavMenuParts(from) {
    const navToggle = from instanceof Element && from.matches(NAV_TOGGLE_SELECTOR)
        ? from
        : null;
    const controlsContainer = navToggle instanceof Element
        ? navToggle.closest(".nav-controls, .guest-controls")
        : from instanceof Element
            ? from.closest(".nav-controls, .guest-controls")
            : null;
    const resolvedNavToggle = navToggle instanceof HTMLButtonElement
        ? navToggle
        : controlsContainer instanceof Element
            ? controlsContainer.querySelector(NAV_TOGGLE_SELECTOR)
            : null;
    const navId = resolvedNavToggle instanceof HTMLElement
        ? resolvedNavToggle.getAttribute("aria-controls")
        : null;
    let navMenu = null;

    if (controlsContainer instanceof Element && typeof navId === "string" && navId.length > 0) {
        if (typeof CSS !== "undefined" && typeof CSS.escape === "function") {
            navMenu = controlsContainer.querySelector(`#${CSS.escape(navId)}`);
        } else {
            navMenu = controlsContainer.querySelector(`[id="${navId}"]`);
        }
    }

    if (!(navMenu instanceof HTMLElement) && typeof navId === "string" && navId.length > 0) {
        navMenu = document.getElementById(navId);
    }

    if (!(controlsContainer instanceof HTMLElement) ||
        !(resolvedNavToggle instanceof HTMLButtonElement) ||
        !(navMenu instanceof HTMLElement)) {
        return null;
    }

    return {
        controlsContainer,
        navToggle: resolvedNavToggle,
        navMenu,
        srLabel: resolvedNavToggle.querySelector(NAV_TOGGLE_LABEL_SELECTOR)
    };
}

function setNavMenuState(from, open) {
    const parts = findNavMenuParts(from);
    if (!parts) {
        return;
    }

    parts.navMenu.classList.toggle(OPEN_CLASS, open);
    parts.navToggle.setAttribute("aria-expanded", open ? "true" : "false");
    const label = open ? OPEN_LABEL : CLOSED_LABEL;
    parts.navToggle.setAttribute("aria-label", label);
    parts.navToggle.setAttribute("title", label);

    if (parts.srLabel instanceof HTMLElement) {
        parts.srLabel.textContent = label;
    }

    if (open) {
        closeAccountMenuInContainer(parts.controlsContainer);
        closeNotificationCenterInContainer(parts.controlsContainer);
        closeHeaderSearchInContainer(parts.controlsContainer);
    }
}

function closeAllNavMenus() {
    document.querySelectorAll(".nav-controls, .guest-controls").forEach((container) => {
        if (container instanceof HTMLElement) {
            setNavMenuState(container, false);
        }
    });
}

window.toggleSchinkNavMenu = (toggleButton) => {
    if (!(toggleButton instanceof HTMLButtonElement)) {
        return false;
    }

    const parts = findNavMenuParts(toggleButton);
    if (!parts) {
        return false;
    }

    const shouldOpen = !parts.navMenu.classList.contains(OPEN_CLASS);
    closeAllNavMenus();
    closeAllNotificationCenters();
    closeAllAccountMenus();
    setNavMenuState(parts.controlsContainer, shouldOpen);
    return false;
};

function getNotificationCenterState(centerRoot) {
    let state = notificationCenterState.get(centerRoot);
    if (!state) {
        state = {
            isLoaded: false,
            isLoading: false,
            requestVersion: 0,
            refreshQueued: false,
            isMarkingRead: false,
            isClearing: false,
            isLoadingMore: false,
            clearingNotificationIds: new Set(),
            removingNotificationIds: new Set(),
            notifications: [],
            unreadCount: 0,
            hasMore: false,
            hasHistory: false,
            nextBefore: null,
            isShowingHistory: false
        };
        notificationCenterState.set(centerRoot, state);
    }

    return state;
}

function findNotificationCenterParts(from) {
    const centerRoot = from instanceof Element
        ? from.closest(NOTIFICATION_CENTER_ROOT_SELECTOR)
        : null;
    const notificationToggle = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_TOGGLE_SELECTOR)
        : null;
    const notificationPanel = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_PANEL_SELECTOR)
        : null;
    const notificationList = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_LIST_SELECTOR)
        : null;
    const notificationLoading = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_LOADING_SELECTOR)
        : null;
    const notificationCount = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_COUNT_SELECTOR)
        : null;
    const notificationPanelCount = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_PANEL_COUNT_SELECTOR)
        : null;
    const notificationClear = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_CLEAR_SELECTOR)
        : null;
    const notificationFooter = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_FOOTER_SELECTOR)
        : null;
    const notificationLoadMore = centerRoot instanceof Element
        ? centerRoot.querySelector(NOTIFICATION_LOAD_MORE_SELECTOR)
        : null;
    const navControls = centerRoot instanceof Element
        ? centerRoot.closest(".nav-controls")
        : null;

    if (!(centerRoot instanceof HTMLElement) ||
        !(notificationToggle instanceof HTMLButtonElement) ||
        !(notificationPanel instanceof HTMLElement) ||
        !(notificationList instanceof HTMLElement) ||
        !(notificationLoading instanceof HTMLElement)) {
        return null;
    }

    return {
        centerRoot,
        notificationToggle,
        notificationPanel,
        notificationList,
        notificationLoading,
        notificationCount: notificationCount instanceof HTMLElement ? notificationCount : null,
        notificationPanelCount: notificationPanelCount instanceof HTMLElement ? notificationPanelCount : null,
        notificationClear: notificationClear instanceof HTMLButtonElement ? notificationClear : null,
        notificationFooter: notificationFooter instanceof HTMLElement ? notificationFooter : null,
        notificationLoadMore: notificationLoadMore instanceof HTMLButtonElement ? notificationLoadMore : null,
        navControls: navControls instanceof HTMLElement ? navControls : null
    };
}

function formatNotificationCount(count) {
    if (!Number.isFinite(count) || count <= 0) {
        return "";
    }

    return count > 99 ? "99+" : String(count);
}

function setNotificationCount(parts, count) {
    const formattedCount = formatNotificationCount(count);
    const hasCount = formattedCount.length > 0;

    if (parts.notificationCount instanceof HTMLElement) {
        parts.notificationCount.hidden = !hasCount;
        parts.notificationCount.textContent = formattedCount;
    }

    if (parts.notificationPanelCount instanceof HTMLElement) {
        parts.notificationPanelCount.hidden = !hasCount;
        parts.notificationPanelCount.textContent = hasCount
            ? `${count} ${count === 1 ? "ongelees" : "ongelees"}`
            : "";
    }

    const label = hasCount
        ? `Kennisgewings (${count} ongelees)`
        : "Kennisgewings";
    parts.notificationToggle.setAttribute("aria-label", label);
    parts.notificationToggle.setAttribute("title", label);
}

function syncNotificationClearButton(parts, state) {
    if (!(parts.notificationClear instanceof HTMLButtonElement)) {
        return;
    }

    const hasNotifications = Array.isArray(state.notifications) && state.notifications.length > 0;
    const hasItemClearInFlight = state.clearingNotificationIds instanceof Set && state.clearingNotificationIds.size > 0;
    const hasItemRemovalInFlight = state.removingNotificationIds instanceof Set && state.removingNotificationIds.size > 0;
    parts.notificationClear.hidden = !hasNotifications;
    parts.notificationClear.disabled = state.isClearing || state.isLoading || state.isLoadingMore || state.isMarkingRead || hasItemClearInFlight || hasItemRemovalInFlight || !hasNotifications;
    parts.notificationClear.textContent = state.isClearing ? "Maak skoon..." : "Maak skoon";
}

function syncNotificationLoadMoreButton(parts, state) {
    if (!(parts.notificationFooter instanceof HTMLElement) ||
        !(parts.notificationLoadMore instanceof HTMLButtonElement)) {
        return;
    }

    const shouldShow = state.hasMore || state.hasHistory;
    parts.notificationFooter.hidden = !shouldShow;
    parts.notificationLoadMore.hidden = !shouldShow;
    parts.notificationLoadMore.disabled = state.isLoading || state.isLoadingMore || state.isMarkingRead || state.isClearing;
    parts.notificationLoadMore.textContent = state.isLoadingMore
        ? "Laai vorige kennisgewings..."
        : "Wys vorige kennisgewings";
}

function formatNotificationDate(createdAt) {
    if (typeof createdAt !== "string" || createdAt.length === 0) {
        return "";
    }

    const parsedDate = new Date(createdAt);
    if (!Number.isFinite(parsedDate.getTime())) {
        return "";
    }

    if (notificationDateFormatter) {
        return notificationDateFormatter.format(parsedDate);
    }

    return parsedDate.toLocaleDateString();
}

function normalizeNotificationType(notificationType) {
    return typeof notificationType === "string" && notificationType.length > 0
        ? notificationType.trim().toLowerCase()
        : "";
}

function buildNotificationTypeMeta(notificationType) {
    switch (normalizeNotificationType(notificationType)) {
    case "character_unlock":
        return {
            label: "Karakter",
            badgeClass: "is-character",
            icon: "fa-user-astronaut"
        };
    case "playlist_featured":
        return { label: "Speellys", badgeClass: "is-story", icon: "fa-list" };
    case "product_featured":
        return { label: "Winkel", badgeClass: "is-general", icon: "fa-bag-shopping" };
    case "story_published":
        return {
            label: "Nuwe storie",
            badgeClass: "is-story",
            icon: "fa-book-open"
        };
    case "blog_published":
        return {
            label: "Nuwe blog",
            badgeClass: "is-blog",
            icon: "fa-newspaper"
        };
    case "resource_document_published":
        return {
            label: "Nuwe hulpbron",
            badgeClass: "is-resource",
            icon: "fa-file-pdf"
        };
    default:
        return {
            label: "Kennisgewing",
            badgeClass: "is-general",
            icon: "fa-bell"
        };
    }
}

function normalizeNotificationHref(notification) {
    const href = notification && typeof notification.href === "string" && notification.href.length > 0
        ? notification.href.trim()
        : "";
    if (!href) {
        return null;
    }

    if (normalizeNotificationType(notification.type) !== "character_unlock") {
        return href;
    }

    let path = href;
    try {
        const parsedUrl = new URL(href, window.location.origin);
        path = `${parsedUrl.pathname}${parsedUrl.search}${parsedUrl.hash}`;
    } catch {
        path = href;
    }

    if (!path.startsWith("/")) {
        path = `/${path.replace(/^\/+/, "")}`;
    }

    if (path === "/karakters" || path.startsWith("/karakters?") || path.startsWith("/karakters#")) {
        return path;
    }

    const segments = path.split(/[?#]/)[0].split("/").filter(Boolean);
    const route = segments[0] ? segments[0].toLowerCase() : "";
    if ((route === "karakter" || route === "karakters" || route === "character" || route === "characters") && segments[1]) {
        return `/karakters?karakter=${encodeURIComponent(segments[1])}`;
    }

    return "/karakters";
}

function renderNotificationItems(parts, notifications, fallbackMessage) {
    const safeNotifications = Array.isArray(notifications) ? notifications : [];
    const state = getNotificationCenterState(parts.centerRoot);
    if (safeNotifications.length === 0) {
        const empty = document.createElement("p");
        empty.className = "notification-item-empty";
        empty.textContent = fallbackMessage || "Geen kennisgewings nog nie.";
        replaceNodeChildren(parts.notificationList, empty);
        return;
    }

    const fragment = document.createDocumentFragment();
    safeNotifications.forEach((notification) => {
        const notificationId = notification && typeof notification.id === "string"
            ? notification.id
            : "";
        const href = normalizeNotificationHref(notification);
        const shell = document.createElement("div");
        const isRemovingItem = state.removingNotificationIds instanceof Set
            ? state.removingNotificationIds.has(notificationId)
            : false;
        shell.className = `notification-item-shell${isRemovingItem ? " is-removing" : ""}`;

        const item = document.createElement(href ? "a" : "div");
        const isRead = Boolean(notification && notification.isRead);
        const typeMeta = buildNotificationTypeMeta(notification && notification.type);
        item.className = `notification-item ${typeMeta.badgeClass}${isRead ? "" : " is-unread"}`;
        item.dataset.notificationItem = "true";
        item.dataset.notificationId = notificationId;
        if (href && item instanceof HTMLAnchorElement) {
            item.href = href;
        }

        const imageWrap = document.createElement("span");
        imageWrap.className = "notification-item-image-wrap";

        const image = document.createElement("img");
        image.className = "notification-item-image";
        image.alt = notification && typeof notification.imageAlt === "string" && notification.imageAlt.length > 0
            ? notification.imageAlt
            : "";
        image.loading = "lazy";
        image.decoding = "async";
        image.src = notification && typeof notification.imagePath === "string" && notification.imagePath.length > 0
            ? notification.imagePath
            : "/branding/schink-placeholder.png";
        image.addEventListener("error", () => {
            image.src = "/branding/schink-placeholder.png";
            image.classList.add("schink-image-placeholder");
        }, { once: true });
        imageWrap.append(image);

        const imageBadge = document.createElement("span");
        imageBadge.className = `notification-item-image-badge ${typeMeta.badgeClass}`;
        imageBadge.setAttribute("aria-hidden", "true");
        imageBadge.innerHTML = `<i class="fa-solid ${typeMeta.icon}" aria-hidden="true"></i>`;
        imageWrap.append(imageBadge);
        item.append(imageWrap);

        const copy = document.createElement("span");
        copy.className = "notification-item-copy";

        const metaRow = document.createElement("span");
        metaRow.className = "notification-item-meta";

        const typeBadge = document.createElement("span");
        typeBadge.className = `notification-item-type ${typeMeta.badgeClass}`;
        typeBadge.textContent = typeMeta.label;
        metaRow.append(typeBadge);

        const dateText = formatNotificationDate(notification && notification.createdAt);
        if (dateText.length > 0) {
            const date = document.createElement("p");
            date.className = "notification-item-date";
            date.textContent = dateText;
            metaRow.append(date);
        }

        copy.append(metaRow);

        const title = document.createElement("p");
        title.className = "notification-item-title";
        title.textContent = notification && typeof notification.title === "string" && notification.title.length > 0
            ? notification.title
            : "Kennisgewing";
        copy.append(title);

        if (notification && typeof notification.body === "string" && notification.body.length > 0) {
            const body = document.createElement("p");
            body.className = "notification-item-body";
            body.textContent = notification.body;
            copy.append(body);
        }

        item.append(copy);

        const titleText = notification && typeof notification.title === "string" && notification.title.length > 0
            ? notification.title
            : "Kennisgewing";
        const clearButton = document.createElement("button");
        const isClearingItem = state.clearingNotificationIds instanceof Set
            ? state.clearingNotificationIds.has(notificationId)
            : false;
        clearButton.type = "button";
        clearButton.className = "notification-item-clear";
        clearButton.dataset.notificationItemClear = "true";
        clearButton.dataset.notificationId = notificationId;
        clearButton.disabled = state.isClearing || state.isLoading || state.isLoadingMore || state.isMarkingRead || isClearingItem || isRemovingItem || notificationId.length === 0;
        clearButton.setAttribute("aria-label", `Verwyder kennisgewing: ${titleText}`);
        clearButton.title = "Verwyder kennisgewing";
        clearButton.innerHTML = `<i class="fa-solid fa-xmark" aria-hidden="true"></i>`;

        shell.append(item);
        shell.append(clearButton);
        fragment.append(shell);
    });

    replaceNodeChildren(parts.notificationList, fragment);
}

function buildNotificationRequestUrl(options = {}) {
    const { limit = NOTIFICATION_PAGE_SIZE, before = null, history = false } = options;
    const url = new URL(NOTIFICATION_ENDPOINT, window.location.origin);
    url.searchParams.set("limit", String(limit));

    if (typeof before === "string" && before.length > 0) {
        url.searchParams.set("before", before);
    }

    if (history) {
        url.searchParams.set("history", "true");
    }

    return `${url.pathname}${url.search}`;
}

function getOldestNotificationCreatedAt(notifications) {
    if (!Array.isArray(notifications) || notifications.length === 0) {
        return null;
    }

    const oldestNotification = notifications[notifications.length - 1];
    return oldestNotification && typeof oldestNotification.createdAt === "string" && oldestNotification.createdAt.length > 0
        ? oldestNotification.createdAt
        : null;
}

// Background refreshes need only the badge. Full messages are requested when
// the panel opens; the service still evaluates new character unlocks immediately.
function refreshNotificationCenter(centerRoot) {
    if (centerRoot.classList.contains(OPEN_CLASS)) {
        return loadNotificationCenter(centerRoot, { force: true });
    }

    const state = getNotificationCenterState(centerRoot);
    state.isLoaded = false;
    return loadNotificationBadge(centerRoot);
}

async function loadNotificationBadge(centerRoot) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) return;
    const state = getNotificationCenterState(parts.centerRoot);
    const requestVersion = ++state.requestVersion;
    try {
        const response = await fetch(`${NOTIFICATION_ENDPOINT}?summary=true`, {
            method: "GET", credentials: "same-origin", headers: { Accept: "application/json" }
        });
        if (!response.ok) {
            if (response.status === 401 && requestVersion === state.requestVersion) {
                state.unreadCount = 0;
                setNotificationCount(parts, 0);
            }
            return;
        }
        const payload = await response.json();
        if (requestVersion !== state.requestVersion || parts.centerRoot.classList.contains(OPEN_CLASS) ||
            state.isMarkingRead || state.isClearing || state.clearingNotificationIds.size > 0 ||
            state.removingNotificationIds.size > 0) return;
        if (payload && Number.isFinite(payload.unreadCount)) {
            state.unreadCount = payload.unreadCount;
            setNotificationCount(parts, state.unreadCount);
        }
    } catch {
        // Keep the last known badge during a transient network failure.
    }
}

async function loadNotificationCenter(centerRoot, options = {}) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const { force = false } = options;
    const state = getNotificationCenterState(parts.centerRoot);
    if (state.isLoading) {
        state.refreshQueued ||= force;
        return;
    }
    if (state.isLoaded && !force) return;

    const requestVersion = ++state.requestVersion;
    state.isLoading = true;
    parts.notificationLoading.hidden = false;
    syncNotificationClearButton(parts, state);

    try {
        const response = await fetch(buildNotificationRequestUrl(), {
            method: "GET",
            credentials: "same-origin",
            headers: {
                Accept: "application/json"
            }
        });

        if (requestVersion !== state.requestVersion) return;
        if (!response.ok) {
            state.hasMore = false;
            state.nextBefore = null;
            setNotificationCount(parts, 0);
            renderNotificationItems(
                parts,
                [],
                response.status === 401
                    ? "Teken in om kennisgewings te sien."
                    : "Ons kon nie nou die kennisgewings laai nie.");
            state.isLoaded = false;
            syncNotificationClearButton(parts, state);
            syncNotificationLoadMoreButton(parts, state);
            return;
        }

        const payload = await response.json();
        if (requestVersion !== state.requestVersion) return;
        const notifications = payload && Array.isArray(payload.notifications)
            ? payload.notifications
            : [];
        const unreadCount = payload && Number.isFinite(payload.unreadCount)
            ? payload.unreadCount
            : notifications.filter((notification) => !notification.isRead).length;

        state.notifications = notifications;
        state.unreadCount = unreadCount;
        state.hasMore = Boolean(payload && payload.hasMore);
        state.hasHistory = Boolean(payload && payload.hasHistory);
        state.nextBefore = getOldestNotificationCreatedAt(notifications);
        state.isShowingHistory = false;
        state.clearingNotificationIds = new Set();
        state.removingNotificationIds = new Set();
        setNotificationCount(parts, unreadCount);
        renderNotificationItems(parts, notifications);
        state.isLoaded = true;
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);

        if (parts.centerRoot.classList.contains(OPEN_CLASS) && unreadCount > 0) {
            void markNotificationCenterRead(parts.centerRoot);
        }
    } catch {
        if (requestVersion !== state.requestVersion) return;
        state.notifications = [];
        state.unreadCount = 0;
        state.hasMore = false;
        state.hasHistory = false;
        state.nextBefore = null;
        state.isShowingHistory = false;
        state.clearingNotificationIds = new Set();
        state.removingNotificationIds = new Set();
        setNotificationCount(parts, 0);
        renderNotificationItems(parts, [], "Ons kon nie nou die kennisgewings laai nie.");
        state.isLoaded = false;
    } finally {
        state.isLoading = false;
        parts.notificationLoading.hidden = true;
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
        if (state.refreshQueued) {
            state.refreshQueued = false;
            void refreshNotificationCenter(parts.centerRoot);
        }
    }
}

async function loadMoreNotifications(centerRoot) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const state = getNotificationCenterState(parts.centerRoot);
    const openHistoryFromEmpty = (!Array.isArray(state.notifications) || state.notifications.length === 0) && state.hasHistory;
    if (state.isLoading || state.isLoadingMore || state.isClearing || !state.isLoaded || (!state.hasMore && !state.hasHistory)) {
        return;
    }

    const shouldLoadHistory = state.isShowingHistory || (!state.hasMore && state.hasHistory);
    const before = typeof state.nextBefore === "string" && state.nextBefore.length > 0
        ? state.nextBefore
        : getOldestNotificationCreatedAt(state.notifications);
    if (!shouldLoadHistory && (typeof before !== "string" || before.length === 0)) {
        state.hasMore = false;
        syncNotificationLoadMoreButton(parts, state);
        return;
    }

    const requestVersion = state.requestVersion;
    state.isLoadingMore = true;
    syncNotificationClearButton(parts, state);
    syncNotificationLoadMoreButton(parts, state);

    try {
        const response = await fetch(buildNotificationRequestUrl({
            before,
            history: shouldLoadHistory
        }), {
            method: "GET",
            credentials: "same-origin",
            headers: {
                Accept: "application/json"
            }
        });

        if (!response.ok) {
            return;
        }

        const payload = await response.json();
        if (requestVersion !== state.requestVersion) return;
        const notifications = payload && Array.isArray(payload.notifications)
            ? payload.notifications
            : [];

        if (notifications.length === 0) {
            state.hasMore = false;
            state.hasHistory = false;
            return;
        }

        state.notifications = openHistoryFromEmpty
            ? notifications
            : [...state.notifications, ...notifications];
        state.hasMore = Boolean(payload && payload.hasMore);
        state.hasHistory = Boolean(payload && payload.hasHistory);
        state.nextBefore = getOldestNotificationCreatedAt(notifications) || state.nextBefore;
        state.isShowingHistory = shouldLoadHistory;
        renderNotificationItems(parts, state.notifications);
    } catch {
        // Ignore pagination failures to keep the current list usable.
    } finally {
        state.isLoadingMore = false;
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    }
}

async function markNotificationCenterRead(centerRoot) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const state = getNotificationCenterState(parts.centerRoot);
    state.requestVersion += 1;
    if (state.isMarkingRead || state.isClearing || state.unreadCount <= 0) {
        return;
    }

    const previousNotifications = Array.isArray(state.notifications)
        ? state.notifications.map((notification) => ({ ...notification }))
        : [];
    const previousUnreadCount = state.unreadCount;

    state.isMarkingRead = true;
    state.notifications = Array.isArray(state.notifications)
        ? state.notifications.map((notification) => ({
            ...notification,
            isRead: true
        }))
        : [];
    state.unreadCount = 0;
    setNotificationCount(parts, 0);
    renderNotificationItems(parts, state.notifications);
    syncNotificationClearButton(parts, state);
    syncNotificationLoadMoreButton(parts, state);

    try {
        const response = await fetch(NOTIFICATION_READ_ALL_ENDPOINT, {
            method: "POST",
            credentials: "same-origin",
            keepalive: true,
            headers: {
                Accept: "application/json"
            }
        });

        if (!response.ok) {
            state.notifications = previousNotifications;
            state.unreadCount = previousUnreadCount;
            setNotificationCount(parts, previousUnreadCount);
            renderNotificationItems(parts, previousNotifications);
            syncNotificationClearButton(parts, state);
            syncNotificationLoadMoreButton(parts, state);
            return;
        }
    } catch {
        state.notifications = previousNotifications;
        state.unreadCount = previousUnreadCount;
        setNotificationCount(parts, previousUnreadCount);
        renderNotificationItems(parts, previousNotifications);
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    } finally {
        state.isMarkingRead = false;
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    }
}

async function markSingleNotificationRead(centerRoot, notificationId) {
    if (typeof notificationId !== "string" || notificationId.length === 0) {
        return false;
    }

    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return false;
    }

    const state = getNotificationCenterState(parts.centerRoot);
    state.requestVersion += 1;
    const endpoint = buildNotificationReadItemEndpoint(notificationId);
    if (!endpoint) {
        return false;
    }

    const notification = Array.isArray(state.notifications)
        ? state.notifications.find((candidate) => candidate && candidate.id === notificationId)
        : null;
    if (notification && notification.isCleared) {
        return false;
    }

    if (state.isMarkingRead || state.isClearing || !notification || notification.isRead) {
        try {
            const response = await fetch(endpoint, {
                method: "POST",
                credentials: "same-origin",
                keepalive: true,
                headers: {
                    Accept: "application/json"
                }
            });

            return response.ok;
        } catch {
            return false;
        }
    }

    const previousNotifications = state.notifications.map((candidate) => ({ ...candidate }));
    const previousUnreadCount = state.unreadCount;

    state.notifications = state.notifications.map((candidate) => candidate && candidate.id === notificationId
        ? {
            ...candidate,
            isRead: true
        }
        : candidate);
    state.unreadCount = Math.max(0, state.unreadCount - 1);
    setNotificationCount(parts, state.unreadCount);
    renderNotificationItems(parts, state.notifications);
    syncNotificationClearButton(parts, state);
    syncNotificationLoadMoreButton(parts, state);

    try {
        const response = await fetch(endpoint, {
            method: "POST",
            credentials: "same-origin",
            keepalive: true,
            headers: {
                Accept: "application/json"
            }
        });

        if (!response.ok) {
            state.notifications = previousNotifications;
            state.unreadCount = previousUnreadCount;
            setNotificationCount(parts, previousUnreadCount);
            renderNotificationItems(parts, previousNotifications);
            syncNotificationClearButton(parts, state);
            syncNotificationLoadMoreButton(parts, state);
            return false;
        }

        return true;
    } catch {
        state.notifications = previousNotifications;
        state.unreadCount = previousUnreadCount;
        setNotificationCount(parts, previousUnreadCount);
        renderNotificationItems(parts, previousNotifications);
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
        return false;
    }
}

async function clearNotificationCenter(centerRoot) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const state = getNotificationCenterState(parts.centerRoot);
    state.requestVersion += 1;
    if (state.isMarkingRead ||
        state.isClearing ||
        (state.clearingNotificationIds instanceof Set && state.clearingNotificationIds.size > 0) ||
        (state.removingNotificationIds instanceof Set && state.removingNotificationIds.size > 0) ||
        !Array.isArray(state.notifications) ||
        state.notifications.length === 0) {
        return;
    }

    state.isClearing = true;
    renderNotificationItems(parts, state.notifications);
    syncNotificationClearButton(parts, state);

    try {
        const response = await fetch(NOTIFICATION_CLEAR_ENDPOINT, {
            method: "POST",
            credentials: "same-origin",
            headers: {
                "Content-Type": "application/json",
                Accept: "application/json"
            },
            body: JSON.stringify({})
        });

        if (!response.ok) {
            return;
        }

        state.removingNotificationIds = new Set(
            state.notifications
                .map((notification) => notification && typeof notification.id === "string" ? notification.id : "")
                .filter((notificationId) => notificationId.length > 0));
        state.unreadCount = 0;
        setNotificationCount(parts, 0);
        renderNotificationItems(parts, state.notifications);
        syncNotificationClearButton(parts, state);
        await delay(NOTIFICATION_REMOVE_ANIMATION_MS);

        state.notifications = [];
        state.hasMore = false;
        state.hasHistory = false;
        state.nextBefore = null;
        state.isShowingHistory = false;
        state.clearingNotificationIds = new Set();
        state.removingNotificationIds = new Set();
        renderNotificationItems(parts, [], "Geen kennisgewings nog nie.");
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    } catch {
        // Ignore clear failures to keep the panel usable.
    } finally {
        state.isClearing = false;
        state.clearingNotificationIds = new Set();
        state.removingNotificationIds = new Set();
        renderNotificationItems(
            parts,
            state.notifications,
            state.notifications.length === 0 ? "Geen kennisgewings nog nie." : undefined);
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    }
}

async function clearSingleNotification(centerRoot, notificationId) {
    if (typeof notificationId !== "string" || notificationId.length === 0) {
        return;
    }

    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const state = getNotificationCenterState(parts.centerRoot);
    state.requestVersion += 1;
    if (state.isMarkingRead ||
        state.isClearing ||
        !(state.clearingNotificationIds instanceof Set) ||
        state.clearingNotificationIds.has(notificationId) ||
        (state.removingNotificationIds instanceof Set && state.removingNotificationIds.has(notificationId)) ||
        !Array.isArray(state.notifications) ||
        !state.notifications.some((notification) => notification && notification.id === notificationId)) {
        return;
    }

    const endpoint = buildNotificationClearItemEndpoint(notificationId);
    if (!endpoint) {
        return;
    }

    const notificationToClear = state.notifications.find((notification) => notification && notification.id === notificationId);
    const isAlreadyCleared = Boolean(notificationToClear && notificationToClear.isCleared);

    state.clearingNotificationIds.add(notificationId);
    renderNotificationItems(parts, state.notifications);
    syncNotificationClearButton(parts, state);

    try {
        if (!isAlreadyCleared) {
            const response = await fetch(endpoint, {
                method: "POST",
                credentials: "same-origin",
                headers: {
                    "Content-Type": "application/json",
                    Accept: "application/json"
                },
                body: JSON.stringify({})
            });

            if (!response.ok) {
                return;
            }
        }

        state.removingNotificationIds.add(notificationId);
        renderNotificationItems(parts, state.notifications);
        syncNotificationClearButton(parts, state);
        await delay(NOTIFICATION_REMOVE_ANIMATION_MS);

        state.notifications = state.notifications.filter((notification) => notification && notification.id !== notificationId);
        state.unreadCount = state.notifications.filter((notification) => notification && !notification.isRead).length;
        setNotificationCount(parts, state.unreadCount);
        renderNotificationItems(
            parts,
            state.notifications,
            state.notifications.length === 0 ? "Geen kennisgewings nog nie." : undefined);
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    } catch {
        // Ignore single-clear failures to keep the panel usable.
    } finally {
        state.clearingNotificationIds.delete(notificationId);
        state.removingNotificationIds.delete(notificationId);
        renderNotificationItems(
            parts,
            state.notifications,
            state.notifications.length === 0 ? "Geen kennisgewings nog nie." : undefined);
        syncNotificationClearButton(parts, state);
        syncNotificationLoadMoreButton(parts, state);
    }
}

function syncNotificationPanelViewportPosition(centerRoot) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const toggleRect = parts.notificationToggle.getBoundingClientRect();
    const viewportHeight = window.visualViewport?.height ?? window.innerHeight ?? document.documentElement.clientHeight;
    const topOffset = Math.max(12, Math.round(toggleRect.bottom + 8));
    const maxHeight = Math.max(220, Math.floor(viewportHeight - topOffset - 8));

    parts.notificationPanel.style.setProperty("--notification-panel-top", `${topOffset}px`);
    parts.notificationPanel.style.setProperty("--notification-panel-max-height", `${maxHeight}px`);
}

function setNotificationCenterState(centerRoot, open, options = {}) {
    const parts = findNotificationCenterParts(centerRoot);
    if (!parts) {
        return;
    }

    const { focusToggle = false } = options;
    parts.centerRoot.classList.toggle(OPEN_CLASS, open);
    parts.notificationToggle.setAttribute("aria-expanded", open ? "true" : "false");
    parts.notificationPanel.hidden = !open;

    if (open) {
        syncNotificationPanelViewportPosition(parts.centerRoot);

        if (parts.navControls instanceof HTMLElement) {
            closeNavMenuInContainer(parts.navControls);
            closeHeaderSearchInContainer(parts.navControls);
            closeAccountMenuInContainer(parts.navControls);
        }

        const state = getNotificationCenterState(parts.centerRoot);
        if (state.isLoaded) {
            renderNotificationItems(parts, state.notifications);
            setNotificationCount(parts, state.unreadCount);
            syncNotificationClearButton(parts, state);
            syncNotificationLoadMoreButton(parts, state);
            if (state.unreadCount > 0) {
                void markNotificationCenterRead(parts.centerRoot);
            }

            // Always refresh when opening so newly-created notifications
            // (for example unlocks created after initial page load) are visible.
            void loadNotificationCenter(parts.centerRoot, { force: true });
        } else {
            void loadNotificationCenter(parts.centerRoot);
        }
    } else {
        parts.notificationPanel.style.removeProperty("--notification-panel-top");
        parts.notificationPanel.style.removeProperty("--notification-panel-max-height");
    }

    if (!open && focusToggle) {
        window.requestAnimationFrame(() => {
            parts.notificationToggle.focus();
        });
    }
}

function closeAllNotificationCenters(options = {}) {
    document.querySelectorAll(NOTIFICATION_CENTER_ROOT_SELECTOR).forEach((centerRoot) => {
        if (centerRoot instanceof HTMLElement && centerRoot.classList.contains(OPEN_CLASS)) {
            setNotificationCenterState(centerRoot, false, options);
        }
    });
}

function closeNotificationCenterInContainer(container) {
    if (!(container instanceof Element)) {
        return;
    }

    const centerRoot = container.querySelector(NOTIFICATION_CENTER_ROOT_SELECTOR);
    if (!(centerRoot instanceof HTMLElement)) {
        return;
    }

    setNotificationCenterState(centerRoot, false);
}

let notificationPanelSyncFrameHandle = null;

function syncOpenNotificationCenterPositions() {
    document.querySelectorAll(`${NOTIFICATION_CENTER_ROOT_SELECTOR}.${OPEN_CLASS}`).forEach((centerRoot) => {
        if (centerRoot instanceof HTMLElement) {
            syncNotificationPanelViewportPosition(centerRoot);
        }
    });
}

function scheduleNotificationPanelPositionSync() {
    if (notificationPanelSyncFrameHandle !== null) {
        return;
    }

    notificationPanelSyncFrameHandle = window.requestAnimationFrame(() => {
        notificationPanelSyncFrameHandle = null;
        syncOpenNotificationCenterPositions();
    });
}

function findAccountMenuParts(from) {
    const accountRoot = from instanceof Element
        ? from.closest(ACCOUNT_MENU_ROOT_SELECTOR)
        : null;
    const accountToggle = accountRoot instanceof Element
        ? accountRoot.querySelector(ACCOUNT_TOGGLE_SELECTOR)
        : null;
    const accountDropdown = accountRoot instanceof Element
        ? accountRoot.querySelector(ACCOUNT_DROPDOWN_SELECTOR)
        : null;
    const navControls = accountRoot instanceof Element
        ? accountRoot.closest(".nav-controls")
        : null;

    if (!(accountRoot instanceof HTMLElement) ||
        !(accountToggle instanceof HTMLButtonElement) ||
        !(accountDropdown instanceof HTMLElement)) {
        return null;
    }

    return {
        accountRoot,
        accountToggle,
        accountDropdown,
        navControls: navControls instanceof HTMLElement ? navControls : null
    };
}

function setAccountMenuState(accountRoot, open, options = {}) {
    const parts = findAccountMenuParts(accountRoot);
    if (!parts) {
        return;
    }

    const { focusToggle = false } = options;
    parts.accountRoot.classList.toggle(OPEN_CLASS, open);
    parts.accountToggle.setAttribute("aria-expanded", open ? "true" : "false");

    if (open && parts.navControls instanceof HTMLElement) {
        closeNavMenuInContainer(parts.navControls);
        closeHeaderSearchInContainer(parts.navControls);
        closeNotificationCenterInContainer(parts.navControls);
    }

    if (!open && focusToggle) {
        window.requestAnimationFrame(() => {
            parts.accountToggle.focus();
        });
    }
}

function closeAllAccountMenus(options = {}) {
    document.querySelectorAll(ACCOUNT_MENU_ROOT_SELECTOR).forEach((accountRoot) => {
        if (accountRoot instanceof HTMLElement && accountRoot.classList.contains(OPEN_CLASS)) {
            setAccountMenuState(accountRoot, false, options);
        }
    });
}

function closeNavMenuInContainer(container) {
    setNavMenuState(container, false);
}

function closeAccountMenuInContainer(container) {
    if (!(container instanceof Element)) {
        return;
    }

    const accountRoot = container.querySelector(ACCOUNT_MENU_ROOT_SELECTOR);
    const accountToggle = accountRoot instanceof Element
        ? accountRoot.querySelector(ACCOUNT_TOGGLE_SELECTOR)
        : null;
    if (!(accountRoot instanceof HTMLElement) || !(accountToggle instanceof HTMLElement)) {
        return;
    }

    accountRoot.classList.remove(OPEN_CLASS);
    accountToggle.setAttribute("aria-expanded", "false");
}

function initializeNavMenu(toggleButton) {
    if (!(toggleButton instanceof HTMLButtonElement)) {
        return;
    }

    if (toggleButton.dataset.navMenuWired === "true") {
        return;
    }

    const parts = findNavMenuParts(toggleButton);
    if (!parts) {
        return;
    }

    setNavMenuState(parts.controlsContainer, false);

    toggleButton.dataset.navMenuWired = "true";
}

function startNavMenuDelegates() {
    if (navMenuDelegatesStarted) {
        return;
    }

    document.addEventListener("click", (event) => {
        const target = event.target;
        if (!(target instanceof Element)) {
            return;
        }

        const clickedToggle = target.closest(NAV_TOGGLE_SELECTOR);
        if (clickedToggle instanceof HTMLButtonElement) {
            return;
        }

        const navLink = target.closest(".site-nav a");
        if (navLink instanceof HTMLAnchorElement) {
            const parts = findNavMenuParts(navLink);
            if (parts) {
                setNavMenuState(parts.controlsContainer, false);
            }
            return;
        }

        const clickedInsideControls = target.closest(".nav-controls, .guest-controls");
        if (clickedInsideControls instanceof HTMLElement) {
            return;
        }

        closeAllNavMenus();
    });

    document.addEventListener("keydown", (event) => {
        if (event.key !== "Escape") {
            return;
        }

        closeAllNavMenus();
    });

    document.addEventListener("enhancedload", () => {
        closeAllNavMenus();
    });

    navMenuDelegatesStarted = true;
}

function wireHeaderSearch(searchForm) {
    if (!(searchForm instanceof HTMLFormElement)) {
        return;
    }

    const searchToggle = searchForm.querySelector(SEARCH_TOGGLE_SELECTOR);
    const searchInput = searchForm.querySelector(SEARCH_INPUT_SELECTOR);
    const searchLoader = searchForm.querySelector(SEARCH_LOADER_SELECTOR);
    const suggestionsPanel = searchForm.querySelector(SEARCH_SUGGESTIONS_SELECTOR);
    const suggestionsList = searchForm.querySelector(SEARCH_SUGGESTIONS_LIST_SELECTOR);
    const controlsContainer = searchForm.closest(".nav-controls, .guest-controls");
    if (!(searchToggle instanceof HTMLButtonElement) ||
        !(searchInput instanceof HTMLInputElement) ||
        !(searchLoader instanceof HTMLElement) ||
        !(suggestionsPanel instanceof HTMLElement) ||
        !(suggestionsList instanceof HTMLElement) ||
        !(controlsContainer instanceof HTMLElement)) {
        return;
    }

    const existingController = searchForm[HEADER_SEARCH_CONTROLLER_PROPERTY];
    if (existingController &&
        typeof existingController.setSearchState === "function" &&
        existingController.searchToggle === searchToggle &&
        existingController.searchInput === searchInput) {
        headerSearchState.set(searchForm, existingController);
        searchForm.dataset.searchWired = "true";
        return;
    }

    let searchDebounceHandle = null;
    let searchRequestVersion = 0;
    let activeAbortController = null;

    const isSearchActive = () => controlsContainer.classList.contains(SEARCH_ACTIVE_CLASS);

    const setLoadingState = (isLoading) => {
        searchForm.classList.toggle("is-search-loading", isLoading);
        searchForm.setAttribute("aria-busy", isLoading ? "true" : "false");
        searchLoader.hidden = !isLoading;
    };

    const replaceChildrenCompat = (parent, child) => {
        while (parent.firstChild) {
            parent.removeChild(parent.firstChild);
        }

        if (child instanceof Node) {
            parent.appendChild(child);
        }
    };

    const hideSuggestions = () => {
        replaceChildrenCompat(suggestionsList);
        suggestionsPanel.hidden = true;
    };

    const showEmptyState = (message) => {
        const empty = document.createElement("p");
        empty.className = "site-search-suggestion-empty";
        empty.textContent = message;
        replaceChildrenCompat(suggestionsList, empty);
        suggestionsPanel.hidden = false;
    };

    const renderSuggestions = (results) => {
        if (!Array.isArray(results) || results.length === 0) {
            showEmptyState("Geen voorstelle gevind nie.");
            return;
        }

        const fragment = document.createDocumentFragment();
        results.forEach((result) => {
            if (!result || typeof result.url !== "string" || typeof result.title !== "string") {
                return;
            }

            const link = document.createElement("a");
            link.className = "site-search-suggestion";
            link.href = result.url;

            const thumbnail = document.createElement("img");
            thumbnail.className = "site-search-suggestion-thumb";
            thumbnail.alt = "";
            thumbnail.loading = "lazy";
            thumbnail.decoding = "async";
            thumbnail.src = typeof result.thumbnailPath === "string" && result.thumbnailPath.length > 0
                ? result.thumbnailPath
                : "/branding/schink-placeholder.png";
            thumbnail.addEventListener("error", () => {
                thumbnail.src = "/branding/schink-placeholder.png";
                thumbnail.classList.add("schink-image-placeholder");
            }, { once: true });
            link.append(thumbnail);

            const copy = document.createElement("span");
            copy.className = "site-search-suggestion-copy";

            const title = document.createElement("p");
            title.className = "site-search-suggestion-title";
            title.textContent = result.title;
            copy.append(title);

            if (typeof result.kind === "string" && result.kind.length > 0) {
                const kind = document.createElement("p");
                kind.className = "site-search-suggestion-kind";
                kind.textContent = result.kind;
                copy.append(kind);
            }

            link.append(copy);
            fragment.append(link);
        });

        if (!fragment.hasChildNodes()) {
            showEmptyState("Geen voorstelle gevind nie.");
            return;
        }

        replaceChildrenCompat(suggestionsList, fragment);
        suggestionsPanel.hidden = false;
    };

    const clearPendingSearch = () => {
        if (searchDebounceHandle !== null) {
            window.clearTimeout(searchDebounceHandle);
            searchDebounceHandle = null;
        }

        if (activeAbortController instanceof AbortController) {
            activeAbortController.abort();
            activeAbortController = null;
        }

        setLoadingState(false);
    };

    const fetchSuggestions = async (query) => {
        if (!isSearchActive()) {
            hideSuggestions();
            return;
        }

        const trimmedQuery = query.trim();
        if (trimmedQuery.length < SEARCH_MIN_QUERY_LENGTH) {
            hideSuggestions();
            return;
        }

        const requestVersion = ++searchRequestVersion;
        if (activeAbortController instanceof AbortController) {
            activeAbortController.abort();
        }

        activeAbortController = new AbortController();
        const endpointUrl = `${SEARCH_SUGGEST_ENDPOINT}?q=${encodeURIComponent(trimmedQuery)}&limit=${SEARCH_MAX_RESULTS}`;

        try {
            const response = await fetch(endpointUrl, {
                method: "GET",
                credentials: "same-origin",
                headers: {
                    Accept: "application/json"
                },
                signal: activeAbortController.signal
            });

            if (!response.ok) {
                if (requestVersion === searchRequestVersion) {
                    hideSuggestions();
                }
                return;
            }

            const payload = await response.json();
            if (requestVersion !== searchRequestVersion || !isSearchActive()) {
                return;
            }

            const results = payload && Array.isArray(payload.results) ? payload.results : [];
            renderSuggestions(results);
        } catch (error) {
            if (error instanceof DOMException && error.name === "AbortError") {
                return;
            }

            if (requestVersion === searchRequestVersion) {
                hideSuggestions();
            }
        } finally {
            if (requestVersion === searchRequestVersion) {
                setLoadingState(false);
            }
        }
    };

    const scheduleSuggestionsFetch = (query) => {
        clearPendingSearch();

        const trimmedQuery = query.trim();
        if (trimmedQuery.length < SEARCH_MIN_QUERY_LENGTH) {
            hideSuggestions();
            return;
        }

        setLoadingState(true);
        searchDebounceHandle = window.setTimeout(() => {
            searchDebounceHandle = null;
            fetchSuggestions(trimmedQuery);
        }, SEARCH_DEBOUNCE_MS);
    };

    const setSearchState = (isActive, options = {}) => {
        const { focusInput = false, focusToggle = false } = options;
        controlsContainer.classList.toggle(SEARCH_ACTIVE_CLASS, isActive);
        searchToggle.setAttribute("aria-expanded", isActive ? "true" : "false");

        if (isActive) {
            closeNavMenuInContainer(controlsContainer);
            closeAccountMenuInContainer(controlsContainer);
            closeNotificationCenterInContainer(controlsContainer);
            if (focusInput) {
                window.requestAnimationFrame(() => {
                    searchInput.focus();
                    searchInput.select();
                });
            }

            if (searchInput.value.trim().length >= SEARCH_MIN_QUERY_LENGTH) {
                scheduleSuggestionsFetch(searchInput.value);
            }
            return;
        }

        clearPendingSearch();
        hideSuggestions();

        if (focusToggle) {
            window.requestAnimationFrame(() => {
                searchToggle.focus();
            });
        }
    };

    const controller = { setSearchState, searchToggle, searchInput };
    headerSearchState.set(searchForm, controller);
    searchForm[HEADER_SEARCH_CONTROLLER_PROPERTY] = controller;

    setSearchState(false);

    searchToggle.addEventListener("click", (event) => {
        event.preventDefault();
        if (isSearchActive()) {
            setSearchState(false, { focusToggle: true });
            return;
        }

        setSearchState(true, { focusInput: true });
    });

    searchInput.addEventListener("input", () => {
        if (!isSearchActive()) {
            return;
        }

        scheduleSuggestionsFetch(searchInput.value);
    });

    searchInput.addEventListener("focus", () => {
        if (!isSearchActive()) {
            return;
        }

        if (searchInput.value.trim().length >= SEARCH_MIN_QUERY_LENGTH) {
            scheduleSuggestionsFetch(searchInput.value);
        }
    });

    suggestionsList.addEventListener("click", (event) => {
        const target = event.target;
        if (!(target instanceof Element)) {
            return;
        }

        if (target.closest(".site-search-suggestion")) {
            setSearchState(false);
        }
    });

    searchForm.addEventListener("focusout", () => {
        window.setTimeout(() => {
            const activeElement = document.activeElement;
            if (activeElement instanceof Node && searchForm.contains(activeElement)) {
                return;
            }

            setSearchState(false);
        }, 0);
    });

    document.addEventListener("click", (event) => {
        if (!isSearchActive()) {
            return;
        }

        const target = event.target;
        if (target instanceof Node && controlsContainer.contains(target)) {
            return;
        }

        setSearchState(false);
    });

    document.addEventListener("keydown", (event) => {
        if (event.key !== "Escape" || !isSearchActive()) {
            return;
        }

        event.preventDefault();
        setSearchState(false, { focusToggle: true });
    });

    document.addEventListener("enhancedload", () => {
        setSearchState(false);
    });

    searchForm.dataset.searchWired = "true";
}

function wireAccountMenu(accountToggle) {
    if (!(accountToggle instanceof HTMLButtonElement) || accountToggle.dataset.accountMenuWired === "true") {
        return;
    }

    const parts = findAccountMenuParts(accountToggle);
    if (!parts) {
        return;
    }

    setAccountMenuState(parts.accountRoot, false);
    accountToggle.dataset.accountMenuWired = "true";
}

function wireNotificationCenter(notificationToggle) {
    if (!(notificationToggle instanceof HTMLButtonElement) ||
        notificationToggle.dataset.notificationCenterWired === "true") {
        return;
    }

    const parts = findNotificationCenterParts(notificationToggle);
    if (!parts) {
        return;
    }

    setNotificationCenterState(parts.centerRoot, false);

    if (parts.notificationPanel.dataset.notificationWheelLockWired !== "true") {
        parts.notificationPanel.addEventListener("wheel", (event) => {
            if (!(event.currentTarget instanceof HTMLElement) ||
                !(event.target instanceof Node) ||
                !event.currentTarget.contains(event.target)) {
                return;
            }

            if (event.deltaY === 0) {
                return;
            }

            event.preventDefault();

            if (!(parts.notificationList instanceof HTMLElement)) {
                return;
            }

            parts.notificationList.scrollTop += event.deltaY;
        }, { passive: false });

        parts.notificationPanel.dataset.notificationWheelLockWired = "true";
    }

    notificationToggle.dataset.notificationCenterWired = "true";
    void refreshNotificationCenter(parts.centerRoot);
}

function startAccountMenuDelegates() {
    if (accountMenuDelegatesStarted) {
        return;
    }

    document.addEventListener("click", (event) => {
        const target = event.target;
        if (!(target instanceof Element)) {
            return;
        }

        const toggle = target.closest(ACCOUNT_TOGGLE_SELECTOR);
        if (toggle instanceof HTMLButtonElement) {
            event.preventDefault();
            const parts = findAccountMenuParts(toggle);
            if (!parts) {
                return;
            }

            const shouldOpen = !parts.accountRoot.classList.contains(OPEN_CLASS);
            closeAllAccountMenus();
            setAccountMenuState(parts.accountRoot, shouldOpen);
            return;
        }

        const clickedInsideMenu = target.closest(ACCOUNT_MENU_ROOT_SELECTOR);
        if (clickedInsideMenu instanceof HTMLElement) {
            const clickedLink = target.closest(`${ACCOUNT_DROPDOWN_SELECTOR} a`);
            if (clickedLink instanceof HTMLAnchorElement) {
                setAccountMenuState(clickedInsideMenu, false);
            }
            return;
        }

        closeAllAccountMenus();
    });

    document.addEventListener("keydown", (event) => {
        if (event.key !== "Escape") {
            return;
        }

        const openRoot = document.querySelector(`${ACCOUNT_MENU_ROOT_SELECTOR}.${OPEN_CLASS}`);
        if (!(openRoot instanceof HTMLElement)) {
            return;
        }

        event.preventDefault();
        setAccountMenuState(openRoot, false, { focusToggle: true });
    });

    document.addEventListener("enhancedload", () => {
        closeAllAccountMenus();
    });

    accountMenuDelegatesStarted = true;
}

function startNotificationCenterDelegates() {
    if (notificationCenterDelegatesStarted) {
        return;
    }

    document.addEventListener("click", (event) => {
        const target = event.target;
        if (!(target instanceof Element)) {
            return;
        }

        const toggle = target.closest(NOTIFICATION_TOGGLE_SELECTOR);
        if (toggle instanceof HTMLButtonElement) {
            event.preventDefault();
            const parts = findNotificationCenterParts(toggle);
            if (!parts) {
                return;
            }

            const shouldOpen = !parts.centerRoot.classList.contains(OPEN_CLASS);
            closeAllNavMenus();
            closeAllAccountMenus();
            closeAllNotificationCenters();
            setNotificationCenterState(parts.centerRoot, shouldOpen);
            return;
        }

        const clickedInsideCenter = target.closest(NOTIFICATION_CENTER_ROOT_SELECTOR);
        if (clickedInsideCenter instanceof HTMLElement) {
            const clearItemButton = target.closest(NOTIFICATION_ITEM_CLEAR_SELECTOR);
            if (clearItemButton instanceof HTMLButtonElement) {
                event.preventDefault();
                event.stopPropagation();
                const notificationId = clearItemButton.dataset.notificationId;
                void clearSingleNotification(clickedInsideCenter, notificationId);
                return;
            }

            const clearButton = target.closest(NOTIFICATION_CLEAR_SELECTOR);
            if (clearButton instanceof HTMLButtonElement) {
                event.preventDefault();
                void clearNotificationCenter(clickedInsideCenter);
                return;
            }

            const loadMoreButton = target.closest(NOTIFICATION_LOAD_MORE_SELECTOR);
            if (loadMoreButton instanceof HTMLButtonElement) {
                event.preventDefault();
                void loadMoreNotifications(clickedInsideCenter);
                return;
            }

            const clickedLink = target.closest(`${NOTIFICATION_PANEL_SELECTOR} a`);
            if (clickedLink instanceof HTMLAnchorElement) {
                const notificationItem = clickedLink.closest(NOTIFICATION_ITEM_SELECTOR);
                const notificationId = notificationItem instanceof HTMLElement
                    ? notificationItem.dataset.notificationId
                    : "";
                void markSingleNotificationRead(clickedInsideCenter, notificationId);
                setNotificationCenterState(clickedInsideCenter, false);
            }
            return;
        }

        closeAllNotificationCenters();
    });

    document.addEventListener("keydown", (event) => {
        if (event.key !== "Escape") {
            return;
        }

        const openRoot = document.querySelector(`${NOTIFICATION_CENTER_ROOT_SELECTOR}.${OPEN_CLASS}`);
        if (!(openRoot instanceof HTMLElement)) {
            return;
        }

        event.preventDefault();
        setNotificationCenterState(openRoot, false, { focusToggle: true });
    });

    document.addEventListener("enhancedload", () => {
        closeAllNotificationCenters();
        document.querySelectorAll(NOTIFICATION_CENTER_ROOT_SELECTOR).forEach((centerRoot) => {
            if (centerRoot instanceof HTMLElement) {
                const state = getNotificationCenterState(centerRoot);
                state.isLoaded = false;
                state.notifications = [];
                state.unreadCount = 0;
                state.isMarkingRead = false;
                state.isClearing = false;
                state.isLoadingMore = false;
                state.hasMore = false;
                state.hasHistory = false;
                state.nextBefore = null;
                state.isShowingHistory = false;
                state.clearingNotificationIds = new Set();
                state.removingNotificationIds = new Set();
                void refreshNotificationCenter(centerRoot);
            }
        });
    });

    window.addEventListener(NOTIFICATION_REFRESH_EVENT, () => {
        document.querySelectorAll(NOTIFICATION_CENTER_ROOT_SELECTOR).forEach((centerRoot) => {
            if (centerRoot instanceof HTMLElement) {
                const state = getNotificationCenterState(centerRoot);
                state.isLoaded = false;
                state.notifications = [];
                state.unreadCount = 0;
                state.isMarkingRead = false;
                state.isClearing = false;
                state.isLoadingMore = false;
                state.hasMore = false;
                state.hasHistory = false;
                state.nextBefore = null;
                state.isShowingHistory = false;
                state.clearingNotificationIds = new Set();
                state.removingNotificationIds = new Set();
                void refreshNotificationCenter(centerRoot);
            }
        });
    });

    notificationCenterDelegatesStarted = true;
}

function initializeNavMenus() {
    document.querySelectorAll(NAV_TOGGLE_SELECTOR).forEach((toggleButton) => {
        initializeNavMenu(toggleButton);
    });
}

function initializeHeaderSearch() {
    document.querySelectorAll(SEARCH_FORM_SELECTOR).forEach((searchForm) => {
        wireHeaderSearch(searchForm);
    });
}

function initializeAccountMenus() {
    document.querySelectorAll(ACCOUNT_TOGGLE_SELECTOR).forEach((accountToggle) => {
        wireAccountMenu(accountToggle);
    });
}

function initializeNotificationCenters() {
    document.querySelectorAll(NOTIFICATION_TOGGLE_SELECTOR).forEach((notificationToggle) => {
        wireNotificationCenter(notificationToggle);
    });
}

function initializeHeaderInteractions() {
    initializeNightModeToggles();
    initializeNavMenus();
    initializeHeaderSearch();
    initializeNotificationCenters();
    initializeAccountMenus();
    syncHomeHeroNavbarOffset();
    startNightModeDelegates();
    startNavMenuDelegates();
    startNotificationCenterDelegates();
    startAccountMenuDelegates();
}

let headerInitFrameHandle = null;
let headerObserverStarted = false;

function scheduleHeaderInteractionsInitialization() {
    if (headerInitFrameHandle !== null) {
        return;
    }

    headerInitFrameHandle = window.requestAnimationFrame(() => {
        headerInitFrameHandle = null;
        initializeHeaderInteractions();
    });
}

function syncHomeHeroNavbarOffset() {
    const homeShell = document.querySelector(".site-shell.home-route");
    const header = homeShell instanceof HTMLElement
        ? homeShell.querySelector(".site-header")
        : null;

    if (!(header instanceof HTMLElement)) {
        document.documentElement.style.removeProperty("--home-navbar-offset");
        if (typeof ResizeObserver !== "undefined" && homeHeaderResizeObserver instanceof ResizeObserver) {
            homeHeaderResizeObserver.disconnect();
        }
        homeHeaderResizeObserver = null;
        observedHomeHeader = null;
        return;
    }

    const updateOffset = () => {
        const headerHeight = Math.ceil(header.getBoundingClientRect().height);
        document.documentElement.style.setProperty("--home-navbar-offset", `${headerHeight + 5}px`);
    };

    updateOffset();

    if (typeof ResizeObserver === "undefined" || observedHomeHeader === header) {
        return;
    }

    if (homeHeaderResizeObserver instanceof ResizeObserver) {
        homeHeaderResizeObserver.disconnect();
    }

    homeHeaderResizeObserver = new ResizeObserver(updateOffset);
    homeHeaderResizeObserver.observe(header);
    observedHomeHeader = header;
}

function startHeaderObserver() {
    if (headerObserverStarted || !(document.body instanceof HTMLElement) || typeof MutationObserver === "undefined") {
        return;
    }

    const observer = new MutationObserver(() => {
        scheduleHeaderInteractionsInitialization();
    });

    observer.observe(document.body, {
        childList: true,
        subtree: true
    });

    headerObserverStarted = true;
}

function stringifyClientError(value) {
    if (value instanceof Error) {
        return value.stack || value.message || String(value);
    }

    if (typeof value === "string") {
        return value;
    }

    try {
        return JSON.stringify(value);
    } catch {
        return String(value);
    }
}

function setLatestClientError(prefix, value) {
    const text = stringifyClientError(value).trim();
    if (text.length === 0) {
        return;
    }

    latestClientErrorText = `${prefix}: ${text}`;
}

function isKaraktersRoute() {
    return window.location.pathname === "/karakters";
}

function getBlazorErrorDiagnosticEndpoints() {
    if (isKaraktersRoute()) {
        return [
            `${DEV_UI_ERROR_ENDPOINT}?contains=${encodeURIComponent("Karakters")}`,
            DEV_UI_ERROR_ENDPOINT
        ];
    }

    return [DEV_UI_ERROR_ENDPOINT];
}

function isBlazorErrorUiVisible(errorUi) {
    if (!(errorUi instanceof HTMLElement)) {
        return false;
    }

    if (errorUi.hidden) {
        return false;
    }

    const computedStyle = window.getComputedStyle(errorUi);
    return computedStyle.display !== "none" && computedStyle.visibility !== "hidden";
}

async function populateBlazorErrorUi(errorUi) {
    if (!(errorUi instanceof HTMLElement)) {
        return;
    }

    const title = errorUi.querySelector(BLAZOR_ERROR_TITLE_SELECTOR);
    const detail = errorUi.querySelector(BLAZOR_ERROR_DETAIL_SELECTOR);
    const diagnostics = errorUi.querySelector(BLAZOR_ERROR_DIAGNOSTICS_SELECTOR);
    const diagnosticsPre = errorUi.querySelector(BLAZOR_ERROR_PRE_SELECTOR);

    let detailText = latestClientErrorText;
    let diagnosticsText = latestClientErrorText;
    let diagnosticsFetchSummary = "";

    try {
        for (const endpoint of getBlazorErrorDiagnosticEndpoints()) {
            const response = await fetch(endpoint, {
                method: "GET",
                credentials: "same-origin",
                headers: {
                    Accept: "application/json"
                }
            });

            diagnosticsFetchSummary = `Diagnostics endpoint: ${endpoint} (${response.status})`;
            if (!response.ok) {
                continue;
            }

            const payload = await response.json();
            if (payload && payload.found) {
                const message = typeof payload.message === "string" ? payload.message.trim() : "";
                const category = typeof payload.category === "string" ? payload.category.trim() : "";
                const exceptionText = typeof payload.exception === "string" ? payload.exception.trim() : "";
                detailText = [category, message].filter((part) => part && part.length > 0).join(": ");
                diagnosticsText = exceptionText || detailText;
                break;
            }
        }
    } catch {
        // Ignore diagnostics fetch failures and fall back to any client-side error text.
    }

    if (isKaraktersRoute() && (!detailText || detailText.length === 0)) {
        detailText = "Geen presiese foutdetail is nog vasgevang nie. Maak die Diagnostics oop hieronder.";
    }

    if (isKaraktersRoute() && (!diagnosticsText || diagnosticsText.length === 0)) {
        diagnosticsText = latestClientErrorText
            || diagnosticsFetchSummary
            || "Geen bedienerfout is vasgevang nie. Die fout gebeur moontlik in die Blazor-koppelvlak of die iPad se blaaierlooptyd.";
    }

    if (title instanceof HTMLElement && isKaraktersRoute()) {
        title.textContent = "Die Karakters-blad het misluk.";
    }

    if (detail instanceof HTMLElement) {
        if (detailText && detailText.length > 0) {
            detail.hidden = false;
            detail.textContent = detailText;
        } else {
            detail.hidden = true;
            detail.textContent = "";
        }
    }

    if (diagnostics instanceof HTMLElement && diagnosticsPre instanceof HTMLElement) {
        if (diagnosticsText && diagnosticsText.length > 0) {
            diagnostics.hidden = false;
            diagnosticsPre.textContent = diagnosticsText;
        } else {
            diagnostics.hidden = true;
            diagnosticsPre.textContent = "";
        }
    }
}

function startBlazorErrorDiagnostics() {
    if (blazorErrorDiagnosticsStarted) {
        return;
    }

    if (typeof console !== "undefined" && typeof console.error === "function") {
        const originalConsoleError = console.error.bind(console);
        console.error = (...args) => {
            setLatestClientError("Console error", args.map(stringifyClientError).join("\n"));
            originalConsoleError(...args);
        };
    }

    window.addEventListener("error", (event) => {
        setLatestClientError("Browser error", event.error || event.message || "Unknown browser error");
    });

    window.addEventListener("unhandledrejection", (event) => {
        setLatestClientError("Unhandled promise rejection", event.reason || "Unknown rejection");
    });

    const errorUi = document.querySelector(BLAZOR_ERROR_UI_SELECTOR);
    if (!(errorUi instanceof HTMLElement)) {
        return;
    }

    const refreshDiagnostics = () => {
        if (isBlazorErrorUiVisible(errorUi)) {
            void populateBlazorErrorUi(errorUi);
        }
    };

    if (typeof MutationObserver !== "undefined") {
        const observer = new MutationObserver(() => {
            refreshDiagnostics();
        });

        observer.observe(errorUi, {
            attributes: true,
            attributeFilter: ["style", "class", "hidden"]
        });
    }

    refreshDiagnostics();
    blazorErrorDiagnosticsStarted = true;
}

if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", () => {
        initializeHeaderInteractions();
        initializeOortjiesPeekMascot();
        startHeaderObserver();
        startBlazorErrorDiagnostics();
    }, { once: true });
} else {
    initializeHeaderInteractions();
    initializeOortjiesPeekMascot();
    startHeaderObserver();
    startBlazorErrorDiagnostics();
}

document.addEventListener("enhancedload", initializeHeaderInteractions);
document.addEventListener("enhancedload", initializeOortjiesPeekMascot);
document.addEventListener("enhancedload", startBlazorErrorDiagnostics);
window.addEventListener("pageshow", scheduleHeaderInteractionsInitialization);
window.addEventListener("pageshow", initializeOortjiesPeekMascot);
window.addEventListener("popstate", scheduleHeaderInteractionsInitialization);
window.addEventListener("popstate", initializeOortjiesPeekMascot);
window.addEventListener("resize", scheduleNotificationPanelPositionSync);

if (window.visualViewport) {
    window.visualViewport.addEventListener("resize", scheduleNotificationPanelPositionSync);
    window.visualViewport.addEventListener("scroll", scheduleNotificationPanelPositionSync);
}
