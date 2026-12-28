import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';

const source = readFileSync(new URL('../../Shink/wwwroot/js/website-promotion.js', import.meta.url), 'utf8');
function storage() {
    const values = new Map();
    return { getItem: key => values.get(key), setItem: (key, value) => values.set(key, value) };
}

function browser() {
    let Popup;
    let shown;
    const promo = { id: 'first', description: 'Aanbod', link: '/winkel', image: '/offer.webp', displayLimit: 2 };
    const context = {
        HTMLElement: class {}, customElements: { define: (_, type) => { Popup = type; } },
        location: {}, navigator: {}, localStorage: storage(), sessionStorage: storage(),
        document: { querySelector: () => null, querySelectorAll: () => [] },
        fetch: async () => ({ status: 200, json: async () => promo })
    };
    vm.runInNewContext(source, context);
    async function visit(page, { decode = async () => {}, playing = false } = {}) {
        const element = new Popup();
        element.dataset = { page };
        context.location.pathname = page === 'home' ? '/' : '/' + page;
        context.document.querySelectorAll = () => playing ? [{ paused: false, ended: false }] : [];
        const image = { decode };
        const link = { querySelector: () => image };
        shown = false;
        const dialog = {
            addEventListener() {},
            querySelector: () => link,
            showModal() { shown = true; },
            close() { shown = false; }
        };
        await element.showPromotion(dialog, new AbortController().signal);
        if (shown) {
            assert.equal(link.href, promo.link);
            assert.equal(image.src, promo.image);
            assert.equal(image.alt, promo.description);
        }
        return shown;
    }
    return { promo, visit, context, visible: () => shown, newSession() { context.sessionStorage = storage(); } };
}

test('counts across pages and sessions, editing a link keeps the cap and replacing artwork resets it', async () => {
    const { visit, promo, newSession } = browser();
    assert.equal(await visit('home'), true);
    assert.equal(await visit('luister'), false);
    newSession();
    assert.equal(await visit('winkel'), true);
    newSession();
    promo.link = '/luister';
    assert.equal(await visit('home'), false);
    promo.id = 'replacement';
    assert.equal(await visit('home'), true);
});

test('unlimited allows every visit but never twice in the same tab session', async () => {
    const { visit, promo, newSession } = browser();
    promo.displayLimit = 0;
    for (let i = 0; i < 5; i++) {
        newSession();
        assert.equal(await visit('luister'), true);
        assert.equal(await visit('winkel'), false);
    }
});

test('playback, failed images and navigation during decode do not consume a display', async () => {
    const { context, visit } = browser();
    assert.equal(await visit('luister', { playing: true }), false);
    await assert.rejects(visit('home', { decode: async () => { throw new Error('Missing image'); } }));
    assert.equal(await visit('winkel', { decode: async () => { context.location.pathname = '/winkel/afreken'; } }), false);
    assert.equal(await visit('home'), true);
});

test('a tab losing the last available view during download does not open the dialog', async () => {
    const { context, promo, visit } = browser();
    promo.displayLimit = 1;
    const decode = async () => { context.localStorage.setItem('schink.promotion.views', JSON.stringify({id:promo.id, views:1})); };
    assert.equal(await visit('home', { decode }), false);
});

test('an image finishing at the deadline does not show or consume a view', async () => {
    const { visit, promo, context } = browser();
    let now = 1000;
    context.Date = { now: () => now };
    promo.remainingMs = 200;
    assert.equal(await visit('home', { decode: async () => { now += 200; } }), false);
    delete promo.remainingMs;
    assert.equal(await visit('home'), true);
});

test('open dialog closes at the end of a long campaign without overflowing browser timers', async () => {
    const { visit, promo, context, visible } = browser();
    let now = 0;
    let callback, delay;
    context.Date = { now: () => now };
    context.document.addEventListener = () => {};
    context.clearTimeout = () => {};
    context.setTimeout = (fn, ms) => { callback = fn; delay = ms; };
    promo.remainingMs = 2_147_483_647 + 5000;
    assert.equal(await visit('home'), true);
    assert.equal(delay, 2_147_483_647);
    now += delay;
    callback();
    assert.equal(visible(), true);
    assert.equal(delay, 5000);
    now += delay;
    callback();
    assert.equal(visible(), false);
});
