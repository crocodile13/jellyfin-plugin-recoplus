// The page: elements, focus, the other scripts it carries.

export function api() { return window.ApiClient; }
export function je() { return window.JellyfinEnhanced; }

export function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) { e.className = cls; }
    if (text !== undefined) { e.textContent = text; }
    return e;
}

// still in the page (Node.isConnected is missing from the oldest TV browsers jellyfin-web supports)
export function live(n) { return document.documentElement.contains(n); }

// Keyboard or remote control: when `from` leaves the page with the focus, the card that takes its place gets it
// (otherwise it falls back to the page, and the next arrow starts from the top)
export function handFocus(from, change, to) {
    var had = from.contains(document.activeElement);
    change();
    if (!had || !to) { return; }
    var FOCUSABLE = 'button:not([disabled]),a[href],[tabindex]:not([tabindex="-1"])';
    var target = to.matches(FOCUSABLE) ? to : to.querySelector(FOCUSABLE);
    if (target) { target.focus(); }
}
