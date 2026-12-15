#!/usr/bin/env python3
"""SW-0006: verify the mobile and desktop web shells against local fixtures.

No installs, no external requests. The preview server must already run on
127.0.0.1:4174 with the production build from src/Sereinwhile.MobileWeb.
"""

import sys
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import sync_playwright

BASE_URL = "http://127.0.0.1:4174/"
SCREENSHOTS = Path(__file__).resolve().parent / "screenshots"
LOCAL_HOSTS, LOCAL_PORT = {"127.0.0.1", "localhost"}, 4174
THEMES = ("light", "dark")
VIEWS = ("home", "chat", "discovery", "more")
CHAT_STATES = ("normal", "long", "empty", "error", "loading")
HEADINGS = {"home": "Home", "chat": "Chat", "discovery": "Discovery", "more": "More"}
MIN_TOUCH, TOLERANCE = 44.0, 1.0
LONG_URL = (
    "https://example.invalid/research/runtime/2026/12/"
    "safe-area-and-keyboard-measurements"
)
IME_COMPOSITION = "nihao"
CJK_TEXT = "\u4f60\u597d"

PROFILES = (
    {"layout": "mobile", "width": 320, "height": 640},
    {"layout": "mobile", "width": 390, "height": 844},
    {"layout": "desktop", "width": 1024, "height": 768},
    {"layout": "desktop", "width": 1440, "height": 900},
)

METRICS_JS = """
() => {
  const rect = (selector) => {
    const el = document.querySelector(selector);
    if (!el) return null;
    const r = el.getBoundingClientRect();
    return {
      left: r.left, top: r.top, right: r.right, bottom: r.bottom,
      width: r.width, height: r.height, scrollWidth: el.scrollWidth,
      clientWidth: el.clientWidth, scrollHeight: el.scrollHeight,
      clientHeight: el.clientHeight,
    };
  };
  const style = getComputedStyle(document.body);
  const viewport = window.visualViewport;
  return {
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
    documentClientWidth: document.documentElement.clientWidth,
    bodyBackground: style.backgroundColor,
    bodyColor: style.color,
    bodyFamily: style.fontFamily,
    fonts: {
      body: document.fonts.check('16px "vivo Sans"'),
      heading: document.fonts.check('22px "Source Han Serif SC"'),
    },
    reduced: matchMedia('(prefers-reduced-motion: reduce)').matches,
    dark: document.documentElement.classList.contains('dark'),
    shell: rect('.app-shell'),
    header: rect('header'),
    heading: rect('h1'),
    navigation: rect('[data-navigation]'),
    form: rect('form'),
    textarea: rect('textarea'),
    inspector: rect('aside'),
    footer: rect('footer'),
    messageRegion: rect('[role="log"]'),
    alerts: document.querySelectorAll('[role="alert"]').length,
    statuses: [...document.querySelectorAll('[role="status"]')].map((el) => el.innerText),
    viewport: {
      width: innerWidth,
      height: innerHeight,
      visualHeight: viewport ? viewport.height : null,
    },
  };
}
"""


def is_local(url: str) -> bool:
    parsed = urlparse(url)
    return parsed.scheme in {"about", "blob", "data", "chrome", "chrome-extension"} or (
        parsed.scheme in {"http", "https", "ws", "wss"}
        and (parsed.hostname or "") in LOCAL_HOSTS
        and (parsed.port or (443 if parsed.scheme in {"https", "wss"} else 80))
        == LOCAL_PORT
    )


def open_case(browser, profile: dict, theme: str):
    mobile = profile["layout"] == "mobile"
    context = browser.new_context(
        viewport={"width": profile["width"], "height": profile["height"]},
        is_mobile=mobile,
        has_touch=mobile,
        color_scheme=theme,
        reduced_motion="reduce",
        locale="en-US",
    )
    page = context.new_page()
    errors: list[str] = []
    foreign: list[str] = []
    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))
    page.on(
        "console",
        lambda message: message.type == "error"
        and "favicon" not in message.text.lower()
        and errors.append(message.text),
    )

    def block(route):
        if is_local(route.request.url):
            route.continue_()
            return
        foreign.append(route.request.url)
        route.abort()

    context.route("**/*", block)
    return context, page, errors, foreign


def goto(page, profile: dict, theme: str, view: str, state: str) -> None:
    query = urlencode(
        {
            "mode": "fixture",
            "layout": profile["layout"],
            "view": view,
            "theme": theme,
            "state": state,
        }
    )
    page.goto(f"{BASE_URL}?{query}", wait_until="load")
    page.evaluate("() => document.fonts.ready.then(() => true)")
    page.wait_for_timeout(300)


def metrics(page) -> dict:
    return page.evaluate(METRICS_JS)


def assert_common(m: dict, theme: str, label: str) -> None:
    assert m["dark"] == (theme == "dark"), f"[{label}] theme class mismatch"
    assert m["reduced"], f"[{label}] reduced motion emulation is not active"
    assert "vivo Sans" in m["bodyFamily"], f"[{label}] vivo Sans is not the body font"
    assert m["fonts"]["body"], f"[{label}] vivo Sans is unavailable"
    assert m["fonts"]["heading"], f"[{label}] Source Han Serif SC is unavailable"
    assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
        f"[{label}] document overflows horizontally"
    )
    assert m["shell"] is not None, f"[{label}] app shell is missing"
    viewport = m["viewport"]
    assert m["shell"]["height"] <= viewport["height"] + TOLERANCE, (
        f"[{label}] shell is taller than the viewport"
    )
    assert m["shell"]["width"] <= viewport["width"] + TOLERANCE, (
        f"[{label}] shell is wider than the viewport"
    )
    assert m["heading"] is not None and m["heading"]["height"] > 0, (
        f"[{label}] page heading is not visible"
    )


def assert_touch_target(page, locator, label: str) -> None:
    box = locator.bounding_box()
    assert box is not None, f"[{label}] missing touch target"
    assert box["width"] + 0.5 >= MIN_TOUCH and box["height"] + 0.5 >= MIN_TOUCH, (
        f"[{label}] touch target is {box['width']:.1f}x{box['height']:.1f}"
    )


def assert_state(page, m: dict, state: str, label: str) -> None:
    form = m["form"]
    assert form is not None, f"[{label}] composer is missing"
    assert form["left"] >= -TOLERANCE and form["right"] <= m["viewport"]["width"] + TOLERANCE
    assert form["bottom"] <= m["viewport"]["height"] + TOLERANCE
    if state == "empty":
        assert page.get_by_text("No messages yet.").is_visible(), f"[{label}] empty copy missing"
        assert m["alerts"] == 0, f"[{label}] unexpected alert"
    elif state == "error":
        assert m["alerts"] == 1, f"[{label}] error fixture is not announced"
        retry = page.get_by_role("button", name="Retry")
        assert retry.is_visible(), f"[{label}] retry is not visible"
        assert_touch_target(page, retry, f"{label} retry")
        assert not any("No messages yet." in status for status in m["statuses"])
    elif state == "loading":
        stop = page.get_by_role("button", name="Stop preview")
        assert stop.is_visible(), f"[{label}] stop button is missing"
        assert any("Preparing a local loading preview." in status for status in m["statuses"]), (
            f"[{label}] loading status is missing"
        )
    elif state == "long":
        assert page.get_by_text(LONG_URL, exact=False).first.is_visible(), (
            f"[{label}] long URL fixture is missing"
        )
        region = m["messageRegion"]
        assert region is not None, f"[{label}] message region is missing"
        assert region["scrollWidth"] <= region["clientWidth"] + TOLERANCE, (
            f"[{label}] message region overflows horizontally"
        )
    else:
        assert page.locator('[role="log"] li').count() >= 4, f"[{label}] messages missing"
        assert m["alerts"] == 0, f"[{label}] unexpected alert"


def check_mobile(page, m: dict, profile: dict, view: str, state: str, label: str) -> None:
    assert page.locator('[data-shell="mobile"]').count() == 1, f"[{label}] wrong shell"
    if view == "chat":
        assert m["navigation"] is None, f"[{label}] bottom navigation should be hidden in chat"
        assert page.get_by_role("button", name="Back to Home").is_visible(), (
            f"[{label}] back button is missing"
        )
        assert_touch_target(page, page.get_by_role("button", name="Back to Home"), f"{label} back")
        assert m["textarea"] is not None, f"[{label}] textarea is missing"
        assert m["textarea"]["height"] >= 40, f"[{label}] textarea is too short"
        assert_state(page, m, state, label)
    else:
        navigation = page.locator('[data-navigation="mobile"]')
        assert navigation.is_visible(), f"[{label}] bottom navigation is missing"
        buttons = navigation.get_by_role("button")
        assert buttons.count() == 4, f"[{label}] expected four navigation buttons"
        for index in range(buttons.count()):
            assert_touch_target(page, buttons.nth(index), f"{label} nav {index}")
        assert m["form"] is None, f"[{label}] composer should only appear in chat"
        assert m["navigation"]["bottom"] <= m["viewport"]["height"] + TOLERANCE


def check_desktop(page, m: dict, view: str, state: str, label: str) -> None:
    assert page.locator('[data-shell="desktop"]').count() == 1, f"[{label}] wrong shell"
    assert page.locator('[data-navigation="mobile"]').count() == 0, (
        f"[{label}] mobile navigation leaked into desktop"
    )
    navigation = page.locator('[data-navigation="desktop"]')
    assert navigation.is_visible(), f"[{label}] desktop navigation is missing"
    assert m["inspector"] is not None, f"[{label}] inspector is missing"
    assert m["footer"] is not None, f"[{label}] status bar is missing"
    buttons = navigation.get_by_role("button")
    assert buttons.count() == 4, f"[{label}] expected four navigation buttons"
    if view == "chat":
        assert_state(page, m, state, label)
    else:
        assert m["form"] is None, f"[{label}] composer should only appear in chat"


def capture(browser, profile: dict, theme: str, view: str, state: str, backgrounds: dict, failures: list[str]) -> None:
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-{view}-{state}"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme, view, state)
        if profile["layout"] == "mobile":
            assert page.get_by_role("heading", level=1).inner_text() == HEADINGS[view], (
                f"[{label}] wrong heading"
            )
        else:
            assert page.get_by_role("heading", level=1).inner_text() == "Sereinwhile", (
                f"[{label}] wrong product heading"
            )
            assert page.get_by_role("heading", level=2, name=HEADINGS[view]).is_visible(), (
                f"[{label}] wrong view heading"
            )
        m = metrics(page)
        assert_common(m, theme, label)
        if profile["layout"] == "mobile":
            check_mobile(page, m, profile, view, state, label)
        else:
            check_desktop(page, m, view, state, label)
        backgrounds[theme].add(m["bodyBackground"])
        page.screenshot(
            path=str(SCREENSHOTS / f"{label}.png"),
            animations="disabled",
            caret="hide",
        )
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:  # keep the matrix running
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_navigation(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-navigation"
    try:
        goto(page, profile, "light", "home", "normal")
        page.get_by_role("button", name="Chat").click()
        assert page.get_by_role("heading", level=1).inner_text() == "Chat"
        assert page.get_by_role("textbox", name="Message").is_visible()
        assert page.locator('[data-navigation="mobile"]').count() == 0
        page.get_by_role("button", name="Back to Home").click()
        assert page.get_by_role("heading", level=1).inner_text() == "Home"
        assert page.locator('[data-navigation="mobile"]').is_visible()
        for name in ("Discovery", "More", "Home"):
            page.get_by_role("button", name=name).click()
            assert page.get_by_role("heading", level=1).inner_text() == name
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_composer(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-composer"
    try:
        goto(page, profile, "light", "chat", "normal")
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        textarea.fill("Hello fixture")
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        assert textarea.input_value() == "", f"[{label}] draft was not cleared"
        status = page.get_by_role("status").all_inner_texts()
        assert any("13-character" in text and "not sent" in text for text in status), (
            f"[{label}] local submission status missing: {status}"
        )
        assert page.evaluate(
            "document.activeElement === document.querySelector('textarea')"
        ), f"[{label}] focus did not return to the textarea"
        textarea.fill("line one")
        page.keyboard.press("Shift+Enter")
        page.keyboard.type("line two")
        assert "\n" in textarea.input_value(), f"[{label}] Shift+Enter did not add a newline"
        assert len(page.get_by_role("status").all_inner_texts()) == len(status), (
            f"[{label}] Shift+Enter submitted the prompt"
        )
        textarea.fill("")
        page.keyboard.insert_text(CJK_TEXT)
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        status = page.get_by_role("status").all_inner_texts()
        assert any("2-character" in text for text in status), (
            f"[{label}] CJK input was not submitted: {status}"
        )
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_ime(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-ime"
    try:
        goto(page, profile, "light", "chat", "normal")
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        client = context.new_cdp_session(page)
        client.send(
            "Input.imeSetComposition",
            {"text": IME_COMPOSITION, "selectionStart": len(IME_COMPOSITION), "selectionEnd": len(IME_COMPOSITION)},
        )
        page.wait_for_timeout(100)
        assert IME_COMPOSITION in textarea.input_value(), f"[{label}] composition text missing"
        assert len(page.get_by_role("status").all_inner_texts()) == 0, (
            f"[{label}] composition started with an unexpected status"
        )
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        assert len(page.get_by_role("status").all_inner_texts()) == 0, (
            f"[{label}] Enter submitted during IME composition"
        )
        assert page.evaluate(
            "document.activeElement === document.querySelector('textarea')"
        ), f"[{label}] focus left the textarea during composition"
        page.screenshot(
            path=str(SCREENSHOTS / "mobile-390x844-light-chat-ime-composition.png"),
            animations="disabled",
            caret="hide",
        )
        client.send(
            "Input.imeSetComposition",
            {"text": "", "selectionStart": 0, "selectionEnd": 0},
        )
        page.wait_for_timeout(100)
        textarea.fill(CJK_TEXT)
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        status = page.get_by_role("status").all_inner_texts()
        assert any(f"{len(CJK_TEXT)}-character" in text for text in status), (
            f"[{label}] committed CJK input did not submit: {status}"
        )
        assert textarea.input_value() == "", f"[{label}] composer did not clear after send"
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_safe_area(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-safe-area"
    try:
        goto(page, profile, "light", "chat", "normal")
        page.add_style_tag(
            content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
        )
        page.wait_for_timeout(150)
        m = metrics(page)
        assert m["heading"]["top"] >= 24 - TOLERANCE, f"[{label}] top inset ignored"
        assert m["form"]["bottom"] <= m["viewport"]["height"] - 34 + TOLERANCE, (
            f"[{label}] composer ignores the bottom inset"
        )
        assert m["form"]["left"] >= 10 - TOLERANCE, f"[{label}] left inset ignored"
        assert m["form"]["right"] <= m["viewport"]["width"] - 10 + TOLERANCE, (
            f"[{label}] right inset ignored"
        )
        page.screenshot(
            path=str(SCREENSHOTS / "mobile-390x844-light-chat-safe-area.png"),
            animations="disabled",
            caret="hide",
        )
        goto(page, profile, "light", "home", "normal")
        page.add_style_tag(
            content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
        )
        page.wait_for_timeout(150)
        m = metrics(page)
        buttons = page.locator('[data-navigation="mobile"]').get_by_role("button")
        last = buttons.nth(buttons.count() - 1).bounding_box()
        assert last is not None and last["y"] + last["height"] <= m["viewport"]["height"] - 34 + TOLERANCE, (
            f"[{label}] navigation ignores the bottom inset"
        )
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_keyboard(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-keyboard"
    try:
        goto(page, profile, "light", "chat", "normal")
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        page.set_viewport_size({"width": 390, "height": 430})
        page.wait_for_timeout(250)
        m = metrics(page)
        assert m["viewport"]["height"] == 430, f"[{label}] viewport resize failed"
        assert m["form"] is not None and m["form"]["bottom"] <= 430 + TOLERANCE, (
            f"[{label}] composer is below the reduced viewport"
        )
        assert textarea.is_visible(), f"[{label}] composer is not visible after resize"
        assert m["shell"]["height"] <= 430 + TOLERANCE, f"[{label}] shell did not shrink"
        page.screenshot(
            path=str(SCREENSHOTS / "mobile-390x430-light-chat-keyboard.png"),
            animations="disabled",
            caret="hide",
        )
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_states(browser, failures: list[str]) -> None:
    profile = {"layout": "mobile", "width": 320, "height": 640}
    context, page, errors, foreign = open_case(browser, profile, "dark")
    label = "mobile-state-actions"
    try:
        goto(page, profile, "dark", "chat", "error")
        page.get_by_role("button", name="Retry").click()
        page.wait_for_timeout(100)
        assert page.get_by_role("alert").count() == 0, f"[{label}] retry did not clear the alert"
        assert any(
            "Retry simulated locally" in text
            for text in page.get_by_role("status").all_inner_texts()
        ), f"[{label}] retry status missing"
        goto(page, profile, "dark", "chat", "loading")
        page.get_by_role("button", name="Stop preview").click()
        page.wait_for_timeout(100)
        assert any(
            "Local loading preview stopped." in text
            for text in page.get_by_role("status").all_inner_texts()
        ), f"[{label}] stop status missing"
        assert page.get_by_role("button", name="Send message").is_visible(), (
            f"[{label}] send control did not return"
        )
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_desktop_interaction(browser, failures: list[str]) -> None:
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "desktop-interaction"
    try:
        goto(page, profile, "light", "chat", "normal")
        home = page.get_by_role("button", name="Home")
        home.focus()
        page.keyboard.press("Enter")
        assert page.get_by_role("heading", level=2, name="Home").is_visible()
        page.get_by_role("button", name="Chat").click()
        assert page.get_by_role("textbox", name="Message").is_visible()
        assert page.locator("aside").is_visible()
        assert page.locator("footer").is_visible()
        assert page.locator('[data-navigation="mobile"]').count() == 0
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        textarea.fill("Desktop fixture")
        page.keyboard.press("Enter")
        page.wait_for_timeout(100)
        assert any(
            "15-character" in text
            for text in page.get_by_role("status").all_inner_texts()
        ), f"[{label}] desktop submission status missing"
        assert not errors and not foreign, f"[{label}] browser errors: {errors}; external: {foreign}"
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def main() -> int:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    backgrounds = {theme: set() for theme in THEMES}
    failures: list[str] = []
    cases = 0
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                for profile in PROFILES:
                    for theme in THEMES:
                        for view in ("home", "discovery", "more"):
                            capture(browser, profile, theme, view, "normal", backgrounds, failures)
                            cases += 1
                        for state in CHAT_STATES:
                            capture(browser, profile, theme, "chat", state, backgrounds, failures)
                            cases += 1
                for check in (
                    check_navigation,
                    check_composer,
                    check_ime,
                    check_safe_area,
                    check_keyboard,
                    check_states,
                    check_desktop_interaction,
                ):
                    check(browser, failures)
            finally:
                browser.close()
    except PlaywrightError as exc:
        print(f"FAIL could not run headless Chrome: {exc}", file=sys.stderr)
        return 2

    if not backgrounds["light"] or not backgrounds["dark"]:
        failures.append(f"theme backgrounds missing: {backgrounds}")
    elif backgrounds["light"] & backgrounds["dark"]:
        failures.append(f"theme backgrounds do not differ: {backgrounds}")

    print(f"{cases} matrix cases, {len(failures)} failures; screenshots in {SCREENSHOTS}")
    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
