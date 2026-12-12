#!/usr/bin/env python3
"""SW-0017 real chat browser matrix.

The Host and the deterministic synthetic provider must already run. This script
uses only loopback URLs, blocks every non-local request, and captures desktop and
mobile light/dark screenshots for normal, empty, error, long and streaming states.
No external provider, account or paid endpoint is contacted.
"""

import argparse
import json
import os
import sys
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0017_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0017_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
RESUME_FILE = Path(
    os.environ.get(
        "SW0017_RESUME_FILE",
        str(Path(__file__).resolve().parent / "resume.json"),
    )
)
THEMES = ("light", "dark")
PROFILES = (
    {"layout": "mobile", "width": 390, "height": 844},
    {"layout": "mobile", "width": 320, "height": 640},
    {"layout": "desktop", "width": 1440, "height": 900},
    {"layout": "desktop", "width": 1024, "height": 768},
)
TOLERANCE = 1.0
CJK_TEXT = "\u4f60\u597d"
IME_COMPOSITION = "nihao"
LONG_URL = "https://example.invalid/runtime/synthetic-long-response"
SOURCE_URL = "https://example.invalid/reference/runtime"

METRICS_JS = """
() => {
  const rect = (selector) => {
    const el = document.querySelector(selector);
    if (!el) return null;
    const r = el.getBoundingClientRect();
    return { left: r.left, top: r.top, right: r.right, bottom: r.bottom,
      width: r.width, height: r.height, scrollWidth: el.scrollWidth,
      clientWidth: el.clientWidth, scrollHeight: el.scrollHeight,
      clientHeight: el.clientHeight };
  };
  const style = getComputedStyle(document.body);
  return {
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
    documentClientWidth: document.documentElement.clientWidth,
    bodyBackground: style.backgroundColor,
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
    form: rect('form'),
    textarea: rect('textarea'),
    inspector: rect('aside[data-inspector="session"]'),
    footer: rect('footer'),
    messageRegion: rect('[data-chat="messages"]'),
    navigation: rect('[data-navigation]'),
    alerts: document.querySelectorAll('[role="alert"]').length,
    statuses: [...document.querySelectorAll('[role="status"]')].map((el) => el.innerText),
    viewport: { width: innerWidth, height: innerHeight },
  };
}
"""


def is_local(url: str) -> bool:
    parsed = urlparse(url)
    if parsed.scheme in {"about", "blob", "data", "chrome", "chrome-extension"}:
        return True
    return (
        parsed.scheme in {"http", "https", "ws", "wss"}
        and (parsed.hostname or "") in {"127.0.0.1", "localhost"}
        and (parsed.port or (443 if parsed.scheme in {"https", "wss"} else 80))
        == (BASE_PARSED.port or 80)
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
    page.on(
        "response",
        lambda response: response.status >= 400
        and errors.append(f"http {response.status}: {response.url}"),
    )

    def block(route):
        if is_local(route.request.url):
            route.continue_()
            return
        foreign.append(route.request.url)
        route.abort()

    context.route("**/*", block)
    return context, page, errors, foreign


def goto(page, profile: dict, theme: str) -> None:
    query = urlencode({"layout": profile["layout"], "theme": theme})
    page.goto(f"{BASE_URL}?{query}", wait_until="load")
    page.evaluate("() => document.fonts.ready.then(() => true)")
    page.wait_for_selector('[data-roster="list"], [data-roster="empty"], [role="alert"]', timeout=15000)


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
    assert m["shell"]["height"] <= m["viewport"]["height"] + TOLERANCE, (
        f"[{label}] shell is taller than the viewport"
    )
    assert m["shell"]["width"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] shell is wider than the viewport"
    )
    assert m["heading"] is not None and m["heading"]["height"] > 0, (
        f"[{label}] page heading is not visible"
    )


def select_agent(page, name: str, mobile: bool) -> None:
    button = page.locator('[data-roster="list"] button').filter(has_text=name).first
    expect(button).to_be_visible()
    button.click()
    page.wait_for_selector('[data-conversations="panel"]', timeout=10000)
    if mobile:
        page.wait_for_timeout(150)


def new_conversation(page, mobile: bool) -> None:
    button = page.get_by_role("button", name="New conversation", exact=True)
    expect(button).to_be_visible()
    button.click()
    page.wait_for_selector('[data-chat="conversation"]', timeout=15000)
    if mobile:
        page.wait_for_timeout(150)


def send_message(page, text: str) -> None:
    textarea = page.get_by_role("textbox", name="Message")
    textarea.click()
    textarea.fill(text)
    page.keyboard.press("Enter")


def wait_phase(page, phase: str, timeout: int = 20000) -> None:
    page.wait_for_function(
        "(phase) => document.querySelector('[data-chat=\"activity\"]')?.getAttribute('data-phase') === phase",
        arg=phase,
        timeout=timeout,
    )


def wait_completed(page) -> None:
    wait_phase(page, "completed")
    page.wait_for_selector('[data-message-role="assistant"]', timeout=10000)


def wait_failure(page) -> None:
    page.wait_for_selector('[data-chat="failure"]', timeout=20000)


def current_conversation_id(page) -> str | None:
    return page.locator('[data-chat="conversation"]').get_attribute("data-conversation-id")


def screenshot(page, name: str) -> None:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(SCREENSHOTS / name), animations="disabled", caret="hide")


def diagnose(page, label: str) -> None:
    try:
        SCREENSHOTS.mkdir(parents=True, exist_ok=True)
        page.screenshot(
            path=str(SCREENSHOTS / f"DEBUG-{label}.png"),
            animations="disabled",
            caret="hide",
        )
        body = page.locator("body").inner_text()[:2000]
        print(f"DEBUG [{label}] body: {body}", file=sys.stderr)
    except Exception:
        pass


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def capture_normal(browser, profile, theme, backgrounds, failures, resume):
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-chat-normal"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        mobile = profile["layout"] == "mobile"
        select_agent(page, "Analyst", mobile)
        new_conversation(page, mobile)
        send_message(page, "Hello")
        wait_completed(page)
        if profile["layout"] == "desktop":
            expect(
                page.locator(
                    '[data-conversations="list"] button[aria-current="true"]'
                )
            ).to_contain_text("2 messages")
        assistant = page.locator('[data-message-role="assistant"]').last
        expect(assistant).to_contain_text("Synthetic answer.")
        expect(assistant.locator('[data-source-count]')).to_have_count(1)
        expect(assistant).to_contain_text(SOURCE_URL)
        expect(page.locator('[data-chat="usage"]')).to_contain_text("10 input + 20 output tokens")
        m = metrics(page)
        assert_common(m, theme, label)
        if mobile:
            assert page.locator('[data-navigation="mobile"]').count() == 0, (
                f"[{label}] bottom navigation should be hidden in chat"
            )
            assert page.get_by_role("button", name="Back to conversations").is_visible()
        else:
            assert m["inspector"] is not None, f"[{label}] inspector is missing"
            assert m["footer"] is not None, f"[{label}] status bar is missing"
        backgrounds[theme].add(m["bodyBackground"])
        screenshot(page, f"{label}.png")
        conversation_id = current_conversation_id(page)
        if (
            conversation_id is not None
            and profile["layout"] == "desktop"
            and profile["width"] == 1440
            and theme == "light"
            and resume is not None
        ):
            resume["conversationId"] = conversation_id
            resume["assistantText"] = "Synthetic answer."
            resume["sourceUrl"] = SOURCE_URL
            resume["usageText"] = "10 input + 20 output tokens"
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def capture_empty(browser, profile, theme, backgrounds, failures):
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-chat-empty"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        select_agent(page, "Empty workspace", profile["layout"] == "mobile")
        page.wait_for_selector('[data-conversations="empty"]', timeout=10000)
        page.get_by_text("No conversations yet.").first.wait_for()
        m = metrics(page)
        assert_common(m, theme, label)
        backgrounds[theme].add(m["bodyBackground"])
        screenshot(page, f"{label}.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def capture_error(browser, profile, theme, backgrounds, failures):
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-chat-error"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        mobile = profile["layout"] == "mobile"
        select_agent(page, "Paused agent", mobile)
        new_conversation(page, mobile)
        send_message(page, "Hello paused")
        wait_failure(page)
        failure = page.locator('[data-chat="failure"]')
        expect(failure).to_contain_text("paused")
        expect(page.locator('[data-message-role="assistant"]')).to_have_count(0)
        expect(page.locator('[data-message-role="user"]')).to_have_count(1)
        m = metrics(page)
        assert_common(m, theme, label)
        backgrounds[theme].add(m["bodyBackground"])
        screenshot(page, f"{label}.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def capture_long(browser, profile, theme, backgrounds, failures):
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-chat-long"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        mobile = profile["layout"] == "mobile"
        select_agent(page, "Long context", mobile)
        new_conversation(page, mobile)
        send_message(page, "LONG")
        wait_completed(page)
        assistant = page.locator('[data-message-role="assistant"]').last
        expect(assistant).to_contain_text(LONG_URL)
        m = metrics(page)
        assert_common(m, theme, label)
        region = m["messageRegion"]
        assert region is not None, f"[{label}] message region is missing"
        assert region["scrollWidth"] <= region["clientWidth"] + TOLERANCE, (
            f"[{label}] message region overflows horizontally"
        )
        backgrounds[theme].add(m["bodyBackground"])
        screenshot(page, f"{label}.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def capture_streaming(browser, profile, theme, backgrounds, failures):
    label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-chat-loading"
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        mobile = profile["layout"] == "mobile"
        select_agent(page, "Analyst", mobile)
        new_conversation(page, mobile)
        send_message(page, "SLOW")
        wait_phase(page, "streaming")
        assistant = page.locator('[data-message-role="assistant"]').last
        expect(assistant).to_contain_text("Streaming")
        m = metrics(page)
        assert_common(m, theme, label)
        backgrounds[theme].add(m["bodyBackground"])
        screenshot(page, f"{label}.png")
        stop = page.get_by_role("button", name="Stop response")
        expect(stop).to_be_visible()
        stop.click()
        wait_phase(page, "cancelled")
        page.wait_for_timeout(300)
        expect(page.locator('[data-message-role="assistant"]')).to_have_count(0)
        expect(page.locator('[data-message-role="user"]')).to_have_count(1)
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_ime(browser, failures):
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-ime"
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", True)
        new_conversation(page, True)
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        client = context.new_cdp_session(page)
        client.send(
            "Input.imeSetComposition",
            {
                "text": IME_COMPOSITION,
                "selectionStart": len(IME_COMPOSITION),
                "selectionEnd": len(IME_COMPOSITION),
            },
        )
        page.wait_for_timeout(100)
        assert IME_COMPOSITION in textarea.input_value(), f"[{label}] composition text missing"
        assert page.locator('[data-chat="activity"]').count() == 0, (
            f"[{label}] composition started a request"
        )
        page.keyboard.press("Enter")
        page.wait_for_timeout(200)
        assert page.locator('[data-chat="activity"]').count() == 0, (
            f"[{label}] Enter submitted during IME composition"
        )
        assert page.evaluate(
            "document.activeElement === document.querySelector('textarea')"
        ), f"[{label}] focus left the textarea during composition"
        screenshot(page, "mobile-390x844-light-chat-ime-composition.png")
        client.send(
            "Input.imeSetComposition",
            {"text": "", "selectionStart": 0, "selectionEnd": 0},
        )
        textarea.fill(CJK_TEXT)
        page.keyboard.press("Enter")
        wait_completed(page)
        expect(page.locator('[data-message-role="user"]').last).to_contain_text(CJK_TEXT)
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_shift_enter(browser, failures):
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-shift-enter"
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", True)
        new_conversation(page, True)
        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        textarea.fill("line one")
        page.keyboard.press("Shift+Enter")
        page.keyboard.type("line two")
        assert "\n" in textarea.input_value(), f"[{label}] Shift+Enter did not add a newline"
        assert page.locator('[data-chat="activity"]').count() == 0, (
            f"[{label}] Shift+Enter submitted the prompt"
        )
        textarea.fill("")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_keyboard(browser, failures):
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "desktop-keyboard"
    try:
        goto(page, profile, "light")
        button = page.locator('[data-roster="list"] button').filter(has_text="Analyst").first
        button.focus()
        page.keyboard.press("Enter")
        page.wait_for_selector('[data-conversations="panel"]', timeout=10000)
        expect(
            page.locator('[data-roster="list"] button[aria-current="true"]').filter(
                has_text="Analyst"
            )
        ).to_have_count(1)
        assert page.locator('[data-navigation="mobile"]').count() == 0
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_safe_area(browser, failures):
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-safe-area"
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", True)
        new_conversation(page, True)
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
        screenshot(page, "mobile-390x844-light-chat-safe-area.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_keyboard_viewport(browser, failures):
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-keyboard"
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", True)
        new_conversation(page, True)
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
        screenshot(page, "mobile-390x430-light-chat-keyboard.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_touch_targets(browser, failures):
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "light")
    label = "mobile-touch"
    try:
        goto(page, profile, "light")
        buttons = page.locator('[data-roster="list"] button')
        assert buttons.count() >= 4, f"[{label}] roster buttons are missing"
        for index in range(buttons.count()):
            box = buttons.nth(index).bounding_box()
            assert box is not None and box["height"] + 0.5 >= 44, (
                f"[{label}] roster target {index} is shorter than 44"
            )
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def matrix(browser, failures) -> dict:
    backgrounds = {theme: set() for theme in THEMES}
    resume: dict = {}
    cases = 0
    for profile in PROFILES:
        for theme in THEMES:
            capture_normal(browser, profile, theme, backgrounds, failures, resume)
            capture_empty(browser, profile, theme, backgrounds, failures)
            capture_error(browser, profile, theme, backgrounds, failures)
            capture_long(browser, profile, theme, backgrounds, failures)
            capture_streaming(browser, profile, theme, backgrounds, failures)
            cases += 5
    for check in (
        check_ime,
        check_shift_enter,
        check_keyboard,
        check_safe_area,
        check_keyboard_viewport,
        check_touch_targets,
    ):
        check(browser, failures)
    if not backgrounds["light"] or not backgrounds["dark"]:
        failures.append(f"theme backgrounds missing: {backgrounds}")
    elif backgrounds["light"] & backgrounds["dark"]:
        failures.append(f"theme backgrounds do not differ: {backgrounds}")
    if not resume.get("conversationId"):
        failures.append("the resume conversation was not captured")
    else:
        RESUME_FILE.write_text(json.dumps(resume), encoding="utf-8")
    print(f"{cases} matrix cases plus interaction checks, {len(failures)} failures")
    return resume


def resume_check(browser, failures) -> None:
    if not RESUME_FILE.exists():
        failures.append("resume.json is missing")
        return
    resume = json.loads(RESUME_FILE.read_text(encoding="utf-8"))
    conversation_id = resume["conversationId"]
    for profile, theme, name in (
        (
            {"layout": "desktop", "width": 1440, "height": 900},
            "light",
            "desktop-1440x900-light-resume.png",
        ),
        (
            {"layout": "mobile", "width": 390, "height": 844},
            "dark",
            "mobile-390x844-dark-resume.png",
        ),
    ):
        label = f"{profile['layout']}-{profile['width']}x{profile['height']}-{theme}-resume"
        context, page, errors, foreign = open_case(browser, profile, theme)
        try:
            goto(page, profile, theme)
            select_agent(page, "Analyst", profile["layout"] == "mobile")
            item = page.locator(
                f'[data-conversations="list"] [data-conversation-id="{conversation_id}"]'
            ).first
            expect(item).to_be_visible()
            item.click()
            page.wait_for_selector(
                f'[data-chat="conversation"][data-conversation-id="{conversation_id}"]',
                timeout=15000,
            )
            expect(page.locator('[data-message-role="assistant"]').last).to_contain_text(
                resume["assistantText"]
            )
            expect(page.locator('[data-message-role="assistant"]').last).to_contain_text(
                resume["sourceUrl"]
            )
            expect(page.locator('[data-chat="usage"]')).to_contain_text(resume["usageText"])
            m = metrics(page)
            assert_common(m, theme, label)
            screenshot(page, name)
            assert_clean(errors, foreign, label)
        except Exception as exc:
            failures.append(f"[{label}] {exc}")
        finally:
            context.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=("matrix", "resume"), default="matrix")
    args = parser.parse_args()
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    failures: list[str] = []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                if args.phase == "matrix":
                    matrix(browser, failures)
                else:
                    resume_check(browser, failures)
            finally:
                browser.close()
    except PlaywrightError as exc:
        print(f"FAIL could not run headless Chrome: {exc}", file=sys.stderr)
        return 2

    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    if failures:
        return 1
    print(f"SW-0017 {args.phase} browser checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
