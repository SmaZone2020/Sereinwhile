#!/usr/bin/env python3
"""SW-0003: verify the local beUI button fixture matrix; no installs or writes."""

import re
import sys
from itertools import product
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import expect, sync_playwright

BASE_URL = "http://127.0.0.1:4173/"
SCREENSHOTS = Path(__file__).resolve().parent / "screenshots"
LOCAL_HOSTS, LOCAL_PORT = {"127.0.0.1", "localhost"}, 4173
THEMES, STATES = ("light", "dark"), ("normal", "long", "empty", "error", "loading")
TEXT_STATES = {"empty", "loading", "long"}
BUTTON_NAME = re.compile(r"^(?!\s*[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$).*add", re.I)
MIN_TOUCH, TOLERANCE = 44.0, 1.0
PROFILES = (("desktop", 1440, 900, False), ("desktop", 1024, 768, False),
            ("mobile", 320, 640, True), ("mobile", 390, 844, True))

PAGE_JS = """
async (el) => {
  await document.fonts.ready;
  const r = el.getBoundingClientRect(), range = document.createRange(), s = getComputedStyle(document.body);
  range.selectNodeContents(el);
  const rects = [...range.getClientRects()].filter((b) => b.width && b.height);
  return {width: r.width, height: r.height, left: r.left, right: r.right, scrollWidth: el.scrollWidth, clientWidth: el.clientWidth,
    scrollHeight: el.scrollHeight, clientHeight: el.clientHeight, viewportWidth: innerWidth, hasText: !!el.innerText.trim(),
    textFits: rects.every((b) => b.left >= r.left - 1 && b.right <= r.right + 1 && b.top >= r.top - 1 && b.bottom <= r.bottom + 1),
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth), documentClientWidth: document.documentElement.clientWidth,
    family: s.fontFamily, background: s.backgroundColor, loaded: document.fonts.check('16px "vivo Sans"'), reduced: matchMedia('(prefers-reduced-motion: reduce)').matches};
}
"""

def is_local(url: str) -> bool:
    p = urlparse(url)
    return p.scheme in {"about", "blob", "data", "chrome", "chrome-extension"} or (p.scheme in {"http", "https", "ws", "wss"} and (p.hostname or "") in LOCAL_HOSTS and (p.port or (443 if p.scheme in {"https", "wss"} else 80)) == LOCAL_PORT)

def verify_case(browser, profile, theme: str, state: str, label: str, backgrounds) -> None:
    name, width, height, touch = profile
    with browser.new_context(viewport={"width": width, "height": height}, is_mobile=touch,
                             has_touch=touch, color_scheme=theme, reduced_motion="reduce") as context:
        page = context.new_page()
        errors, foreign = [], []
        page.on("pageerror", lambda e: errors.append(f"pageerror: {e}"))
        page.on("console", lambda m: m.type == "error" and "favicon" not in m.text.lower() and errors.append(m.text))
        def block(route):
            if is_local(route.request.url):
                return route.continue_()
            foreign.append(route.request.url)
            return route.abort()

        context.route("**/*", block)
        query = {"theme": theme, "state": state, **({"mobile": "1"} if touch else {})}
        page.goto(f"{BASE_URL}?{urlencode(query)}", wait_until="load")
        button = page.get_by_role("button", name=BUTTON_NAME)
        expect(button).to_be_visible()
        m = button.evaluate(PAGE_JS)
        page.screenshot(path=str(SCREENSHOTS / f"{label}.png"), animations="disabled", caret="hide")
        assert "vivo Sans" in m["family"] and m["loaded"], f"vivo Sans unavailable: {m['family']!r}"
        assert m["reduced"], "reduced motion emulation is not active"
        backgrounds[theme].add(m["background"])
        expect(button.locator("svg[viewBox='0 0 16 16']")).to_be_visible()
        expect(button.locator("[class*='lucide']")).to_have_count(0)
        assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, "document overflows horizontally"
        assert m["scrollWidth"] <= m["clientWidth"] + TOLERANCE and m["scrollHeight"] <= m["clientHeight"] + TOLERANCE, "button content overflows"
        assert m["left"] >= -TOLERANCE and m["right"] <= m["viewportWidth"] + TOLERANCE, "button overflows the viewport"
        if touch:
            assert m["width"] + 0.5 >= MIN_TOUCH and m["height"] + 0.5 >= MIN_TOUCH, "touch target is smaller than 44x44"
        if state in TEXT_STATES:
            assert (not m["hasText"]) if state == "empty" else (m["hasText"] and m["textFits"]), f"{state} visible text must fit"
        if not touch and state == "normal":
            page.keyboard.press("Tab")
            expect(button).to_be_focused()
            for expected in ("true", "false"):
                page.keyboard.press("Enter")
                expect(button).to_have_attribute("aria-pressed", expected)
        if state == "loading":
            expect(button).to_be_disabled()
            expect(button).to_have_attribute("aria-busy", "true")
            button.evaluate("(el) => el.click()")
            assert button.get_attribute("aria-pressed") is None, "loading state exposes aria-pressed"
        else:
            expect(button).to_be_enabled()
            expect(button).to_have_attribute("aria-pressed", "false")
            activate = button.tap if touch else button.click
            for expected in ("true", "false"):
                activate()
                expect(button).to_have_attribute("aria-pressed", expected)
                if state == "long":
                    activated = button.evaluate(PAGE_JS)
                    assert activated["documentWidth"] <= activated["documentClientWidth"] + TOLERANCE, "activated long document overflows horizontally"
                    assert activated["left"] >= -TOLERANCE and activated["right"] <= activated["viewportWidth"] + TOLERANCE, "activated long button overflows the viewport"
                    assert activated["hasText"] and activated["textFits"], "activated long visible text must fit"
        assert not errors and not foreign, f"browser errors: {errors}; external requests: {foreign}"

def main() -> int:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    backgrounds, failures = {theme: set() for theme in THEMES}, []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                for profile, theme, state in product(PROFILES, THEMES, STATES):
                    label = f"{profile[0]}-{profile[1]}x{profile[2]}-{theme}-{state}"
                    try:
                        verify_case(browser, profile, theme, state, label, backgrounds)
                    except Exception as exc:  # keep the matrix running
                        failures.append(f"[{label}] {exc}")
            finally:
                browser.close()
    except PlaywrightError as exc:
        print(f"FAIL could not run headless Chrome: {exc}", file=sys.stderr)
        return 2

    if not backgrounds["light"] or not backgrounds["dark"] or backgrounds["light"] & backgrounds["dark"]:
        failures.append(f"theme backgrounds do not differ: {backgrounds}")
    print(f"{len(PROFILES) * len(THEMES) * len(STATES)} cases, {len(failures)} failures; screenshots in {SCREENSHOTS}")
    print("\n".join(failures) if failures else "PASS")
    return 1 if failures else 0

if __name__ == "__main__":
    raise SystemExit(main())
