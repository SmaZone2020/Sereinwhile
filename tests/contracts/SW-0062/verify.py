#!/usr/bin/env python3
"""SW-0062 real-Host browser verification for owner setup, login and control center.

The Host, disposable PostgreSQL and synthetic provider are started by runner.mjs.
Uses loopback URLs only, blocks non-local requests, validates the setup wizard,
login/logout/session expiry, provider-pending guidance, first-Agent creation and
skip paths, existing-workspace preservation, control center lifecycle/audit/stats,
dev-no-auth fail-closed management, keyboard/focus, reduced motion, safe area,
overflow, zh-CN browser detection and desktop/mobile light/dark states.
"""

import argparse
import json
import os
import re
import sys
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0062_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0062_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0062_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0062_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0062_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0062_SECRET_VALUE", "")
ENDPOINT = os.environ.get("SW0062_ENDPOINT", "")
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
RING_DARK = "rgb(226, 200, 143)"
FORBIDDEN_SECRETS = [value for value in (SECRET_NAME, SECRET_VALUE, ENDPOINT) if value]

DESKTOP = {"layout": "desktop", "width": 1440, "height": 900}
DESKTOP_COMPACT = {"layout": "desktop", "width": 1024, "height": 768}
MOBILE = {"layout": "mobile", "width": 390, "height": 844}
MOBILE_NARROW = {"layout": "mobile", "width": 320, "height": 640}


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


def redact(text: str) -> str:
    result = text
    for value in FORBIDDEN_SECRETS + [CREDENTIAL, SETUP_CODE]:
        if value:
            result = result.replace(value, "[redacted]")
    result = re.sub(r"\b[0-9A-F]{32}\b", "[setup-code]", result)
    return result


def open_case(
    browser,
    profile: dict,
    theme: str,
    *,
    locale: str = "en-US",
    reduced: bool = False,
    route_handler=None,
    ignore_console: list[str] | None = None,
):
    mobile = profile["layout"] == "mobile"
    context = browser.new_context(
        viewport={"width": profile["width"], "height": profile["height"]},
        is_mobile=mobile,
        has_touch=mobile,
        color_scheme=theme,
        reduced_motion="reduce" if reduced else "no-preference",
        locale=locale,
    )
    page = context.new_page()
    errors: list[str] = []
    foreign: list[str] = []
    requests: list[dict] = []
    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))

    def console_error(message):
        if message.type != "error":
            return
        text = message.text
        if "favicon" in text.lower():
            return
        location = (message.location or {}).get("url", "")
        if text.startswith("Failed to load resource:") and "/api/" in location:
            return
        if ignore_console and any(part in text for part in ignore_console):
            return
        errors.append(text)

    page.on("console", console_error)

    def on_request(request):
        url = request.url
        body = None
        if "/api/" in url and request.method != "GET":
            try:
                body = request.post_data
            except Exception:
                body = None
        requests.append(
            {
                "method": request.method,
                "url": url,
                "body": body,
            }
        )

    page.on("request", on_request)

    def block(route):
        url = route.request.url
        if not is_local(url):
            foreign.append(url)
            route.abort()
            return
        if route_handler is not None and route_handler(route):
            return
        route.continue_()

    context.route("**/*", block)
    return context, page, errors, foreign, requests


def goto(page, profile: dict, theme: str, lang: str | None = None) -> None:
    query = {"layout": profile["layout"], "theme": theme}
    if lang is not None:
        query["lang"] = lang
    page.goto(f"{BASE_URL}?{urlencode(query)}", wait_until="load")
    page.evaluate("() => document.fonts.ready.then(() => true)")


def wait_setup(page, step: str | None = None) -> None:
    selector = (
        f'[data-setup="wizard"][data-setup-step="{step}"]'
        if step is not None
        else '[data-setup="wizard"]'
    )
    page.wait_for_selector(selector, timeout=15000)


def wait_login(page) -> None:
    page.wait_for_selector('[data-auth="login"]', timeout=15000)


def wait_owner(page) -> None:
    page.wait_for_selector("[data-owner-nav]", timeout=15000)


def fill_access(page, code: str, credential: str, confirm: str | None = None) -> None:
    page.locator('[data-setup-field="code"]').fill(code)
    page.locator('[data-setup-field="credential"]').fill(credential)
    page.locator('[data-setup-field="confirm"]').fill(
        credential if confirm is None else confirm
    )


def submit_access(page) -> None:
    page.locator('[data-setup-action="access-continue"]').click()


def continue_provider(page) -> None:
    page.locator('[data-setup-action="provider-continue"]').click()


def open_workspace(page) -> None:
    page.locator('[data-setup-action="open-workspace"]').click()
    wait_owner(page)


def login(page, credential: str) -> None:
    wait_login(page)
    page.locator('[data-auth="credential"]').fill(credential)
    page.locator('[data-auth="submit"]').click()
    wait_owner(page)


def navigate(page, item: str) -> None:
    page.locator(f'[data-owner-nav] [data-nav-item="{item}"]').first.click()


def wait_control_loaded(page) -> None:
    page.wait_for_selector('[data-control="agents"]', timeout=15000)
    page.wait_for_selector(
        '[data-control="agents"] [data-control="agent-list"], '
        '[data-control="agents"] [data-control="empty"], '
        '[data-control="agents"] [data-control="error"]',
        state="visible",
        timeout=15000,
    )


def wait_control_ready(page) -> None:
    navigate(page, "control")
    wait_control_loaded(page)
    page.wait_for_selector('[data-control="stats"] [data-control="stats-outbox"]', timeout=15000)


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
        text = redact(page.locator("body").inner_text()[:1500])
        print(f"DEBUG [{label}] body: {text}", file=sys.stderr)
    except Exception:
        pass


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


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
  const style = (selector) => {
    const el = document.querySelector(selector);
    if (!el) return null;
    const s = getComputedStyle(el);
    return {
      borderRadius: s.borderRadius,
      borderColor: s.borderColor,
      boxShadow: s.boxShadow,
      outlineStyle: s.outlineStyle,
      outlineWidth: s.outlineWidth,
      outlineColor: s.outlineColor,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
      backgroundColor: s.backgroundColor,
    };
  };
  return {
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
    documentClientWidth: document.documentElement.clientWidth,
    viewport: { width: innerWidth, height: innerHeight },
    reduced: matchMedia('(prefers-reduced-motion: reduce)').matches,
    dark: document.documentElement.classList.contains('dark'),
    bodyFamily: getComputedStyle(document.body).fontFamily,
    fonts: {
      body: document.fonts.check('16px "vivo Sans"'),
      heading: document.fonts.check('20px "Source Han Serif SC"'),
    },
    shell: rect('.app-shell'),
    heading: rect('h1'),
    headingText: document.querySelector('h1')?.innerText ?? '',
    card: style('[data-slot="card"]'),
    inputField: style('.input-field'),
    button: style('.app-shell button'),
    reveal: style('.view-reveal'),
    mobileNav: rect('[data-owner-nav="mobile"]'),
    composer: rect('form textarea'),
  };
}
"""


def metrics(page) -> dict:
    return page.evaluate(METRICS_JS)


def assert_layout(
    m: dict,
    theme: str,
    reduced: bool,
    label: str,
    *,
    expect_input: bool = True,
    expect_card: bool = True,
) -> None:
    assert m["dark"] == (theme == "dark"), f"[{label}] theme class mismatch"
    assert m["reduced"] == reduced, f"[{label}] reduced-motion media mismatch"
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
    assert m["heading"] is not None and m["heading"]["height"] > 0, f"[{label}] heading missing"
    if expect_card:
        assert m["card"] is not None, f"[{label}] card surface missing"
        assert m["card"]["borderRadius"] in {"20px", "24px"}, (
            f"[{label}] superellipse card radius {m['card']['borderRadius']}"
        )
    if expect_input:
        assert m["inputField"] is not None, f"[{label}] input field missing"
        assert m["inputField"]["borderRadius"] == "14px", (
            f"[{label}] superellipse input radius {m['inputField']['borderRadius']}"
        )
    if m["button"] is not None:
        assert m["button"]["borderRadius"] == "12px", (
            f"[{label}] superellipse button radius {m['button']['borderRadius']}"
        )
    if reduced:
        assert m["reveal"] is None or m["reveal"]["animationName"] == "none", (
            f"[{label}] reduced-motion reveal remains"
        )
        if m["button"] is not None:
            durations = m["button"]["transitionDuration"].replace(",", " ")
            assert all(part == "0s" for part in durations.split()), (
                f"[{label}] reduced-motion button transition remains: {m['button']['transitionDuration']}"
            )


def assert_no_forbidden(text: str, label: str) -> None:
    for value in FORBIDDEN_SECRETS + ["secretKeyName", "ownerUserId"]:
        assert value not in text, f"[{label}] exposed forbidden value '{value}'"


def find_requests(requests: list[dict], method: str, path_suffix: str) -> list[dict]:
    return [
        item
        for item in requests
        if item["method"] == method and urlparse(item["url"]).path == path_suffix
    ]


def parse_body(request: dict) -> dict:
    assert request["body"], "request body is missing"
    return json.loads(request["body"])


def focus_info(page) -> dict:
    return page.evaluate(
        """() => {
          const el = document.activeElement;
          if (!el) return {};
          const s = getComputedStyle(el);
          const field = el.closest('.input-field');
          const fs = field ? getComputedStyle(field) : null;
          return {
            tag: el.tagName,
            type: el.getAttribute('type'),
            auth: el.getAttribute('data-auth'),
            ariaLabel: el.getAttribute('aria-label'),
            ariaPressed: el.getAttribute('aria-pressed'),
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
            fieldBorderColor: fs ? fs.borderColor : null,
            fieldBoxShadow: fs ? fs.boxShadow : null,
          };
        }"""
    )


def check_right_drag_guard(page, label: str) -> None:
    page.evaluate(
        """() => {
          window.__rightDragCheck = { contextmenu: 0, prevented: 0 };
          document.addEventListener('contextmenu', (event) => {
            window.__rightDragCheck.contextmenu += 1;
            if (event.defaultPrevented) window.__rightDragCheck.prevented += 1;
          }, true);
        }"""
    )
    box = page.locator(".app-shell").bounding_box()
    assert box is not None, f"[{label}] app shell missing for right-drag check"
    x = box["x"] + box["width"] / 2
    y = box["y"] + box["height"] / 2
    page.mouse.move(x, y)
    page.mouse.down(button="right")
    page.mouse.move(x + 30, y + 14, steps=4)
    during = page.evaluate(
        """() => ({
          down: document.documentElement.dataset.rightButtonDown ?? null,
          dragging: document.documentElement.dataset.rightDragging ?? null,
          prevented: (() => {
            const event = new MouseEvent('contextmenu', { bubbles: true, cancelable: true });
            document.body.dispatchEvent(event);
            return event.defaultPrevented;
          })(),
        })"""
    )
    assert during["down"] == "true", f"[{label}] right-button state not recorded"
    assert during["dragging"] == "true", f"[{label}] right-drag state not recorded"
    assert during["prevented"], f"[{label}] context menu not suppressed"
    page.mouse.up(button="right")
    page.wait_for_timeout(40)
    after = page.evaluate(
        """() => ({
          down: document.documentElement.dataset.rightButtonDown ?? null,
          dragging: document.documentElement.dataset.rightDragging ?? null,
        })"""
    )
    assert after["down"] is None and after["dragging"] is None, (
        f"[{label}] right-drag state not cleared"
    )
    check = page.evaluate("() => window.__rightDragCheck")
    assert check["contextmenu"] >= 1 and check["prevented"] == check["contextmenu"], (
        f"[{label}] context menu events were not prevented"
    )


def assert_login_focus(browser, theme: str, label: str, name: str) -> None:
    context, page, errors, foreign, _ = open_case(browser, DESKTOP, theme)
    try:
        goto(page, DESKTOP, theme)
        wait_login(page)
        page.keyboard.press("Tab")
        page.wait_for_timeout(250)
        active = focus_info(page)
        assert active.get("tag") == "INPUT", f"[{label}] first Tab did not focus the credential input"
        assert active.get("auth") == "credential", f"[{label}] wrong first focus target: {active}"
        ring = RING_DARK if theme == "dark" else RING_LIGHT
        assert active.get("fieldBoxShadow") and ring in active["fieldBoxShadow"], (
            f"[{label}] input focus ring token missing: {active}"
        )
        page.keyboard.press("Tab")
        toggle = focus_info(page)
        assert toggle.get("auth") == "toggle-credential", (
            f"[{label}] second Tab did not focus show/hide control: {toggle}"
        )
        assert toggle.get("focusVisible"), f"[{label}] toggle is not :focus-visible"
        assert toggle.get("outlineStyle") == "solid", f"[{label}] toggle focus outline style"
        assert toggle.get("outlineWidth") == "2px", f"[{label}] toggle focus outline width"
        assert toggle.get("outlineColor") == ring, f"[{label}] toggle focus outline color"
        expect(page.locator('[data-auth="credential"]')).to_have_attribute("type", "password")
        page.keyboard.press("Enter")
        expect(page.locator('[data-auth="credential"]')).to_have_attribute("type", "text")
        expect(page.locator('[data-auth="toggle-credential"]')).to_have_attribute(
            "aria-pressed", "true"
        )
        screenshot(page, name)
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        raise AssertionError(str(exc)) from exc
    finally:
        context.close()


def phase_pending(browser, failures: list[str]) -> None:
    def run(label: str, action) -> None:
        try:
            action()
        except Exception as exc:
            print(f"DEBUG [{label}] {exc}", file=sys.stderr)
            failures.append(f"[{label}] {exc}")

    # Pre-setup captures in isolated contexts before the one-time code is consumed.
    def pre_capture():
        context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
        try:
            goto(page, DESKTOP, "light")
            wait_setup(page, "access")
            page.wait_for_function(
                "() => document.querySelector('[data-setup=\"wizard\"]') !== null"
            )
            paths = [urlparse(item["url"]).path for item in requests]
            for forbidden_path in (
                "/api/roster",
                "/api/chat/capabilities",
                "/api/management/agents",
            ):
                assert forbidden_path not in paths, (
                    f"setup access made chat/management request {forbidden_path}"
                )
            assert page.locator("textarea").count() == 0, "composer rendered before auth"
            m = metrics(page)
            assert_layout(m, "light", False, "setup-access-desktop")
            assert m["headingText"] == "Set up Sereinwhile"
            screenshot(page, "desktop-1440x900-light-setup-access.png")
            assert_clean(errors, foreign, "setup-access-desktop")
        finally:
            context.close()

    def pre_mobile_reduced():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "dark", reduced=True)
        try:
            goto(page, MOBILE, "dark")
            wait_setup(page, "access")
            m = metrics(page)
            assert_layout(m, "dark", True, "setup-access-mobile-reduced")
            screenshot(page, "mobile-390x844-dark-setup-access-reduced.png")
            assert_clean(errors, foreign, "setup-access-mobile-reduced")
        finally:
            context.close()

    def pre_zh():
        profile = {"layout": "desktop", "width": 1024, "height": 768}
        context, page, errors, foreign, _ = open_case(browser, profile, "light", locale="zh-CN")
        try:
            goto(page, profile, "light")
            wait_setup(page, "access")
            m = metrics(page)
            assert_layout(m, "light", False, "setup-access-zh-CN")
            assert m["headingText"] == "设置 Sereinwhile", f"zh heading was {m['headingText']}"
            expect(page.locator('[data-setup-field="code"]')).to_be_visible()
            expect(page.locator("label", has_text="设置代码")).to_be_visible()
            screenshot(page, "desktop-1024x768-light-setup-zh-CN.png")
            assert_clean(errors, foreign, "setup-access-zh-CN")
        finally:
            context.close()

    run("pending-pre-setup", pre_capture)
    run("pending-mobile-reduced", pre_mobile_reduced)
    run("pending-zh-CN", pre_zh)

    def primary_flow():
        context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
        try:
            goto(page, DESKTOP, "light")
            wait_setup(page, "access")
            page.locator('[data-setup-action="access-continue"]').click()
            expect(page.locator('[data-setup-field="code"]')).to_have_attribute("aria-invalid", "true")
            expect(page.locator('[data-setup-panel="access"] [role="alert"]:not([inert])').first).to_be_visible()
            fill_access(page, "0" * 32, CREDENTIAL, "different-owner-pass-123")
            submit_access(page)
            expect(page.locator('[data-setup-panel="access"] [role="alert"]:not([inert])')).to_contain_text(
                "do not match"
            )
            page.locator('[data-setup-field="confirm"]').fill(CREDENTIAL)
            submit_access(page)
            expect(page.locator('[data-setup="error"]')).to_contain_text(
                "invalid, expired, or locked"
            )
            wait_setup(page, "access")
            storage = page.evaluate(
                """() => ({
                  local: JSON.stringify(localStorage),
                  session: JSON.stringify(sessionStorage),
                })"""
            )
            assert CREDENTIAL not in storage["local"] + storage["session"], (
                "credential stored in browser storage"
            )
            assert SETUP_CODE not in storage["local"] + storage["session"], (
                "setup code stored in browser storage"
            )

            fill_access(page, SETUP_CODE, CREDENTIAL, CREDENTIAL)
            submit_access(page)
            wait_setup(page, "provider")
            for flag in ("configured", "routeValid", "secretAvailable", "ready"):
                expect(page.locator(f'[data-provider-flag="{flag}"]')).to_have_attribute(
                    "data-value", "false"
                )
            expect(page.locator('[data-setup="provider-pending-note"]')).to_be_visible()
            provider_text = page.locator('[data-setup-panel="provider"]').inner_text()
            assert "SEREINWHILE_PROVIDER" in provider_text, "configured env guidance missing"
            assert "SEREINWHILE_SECRET_KEY_NAME" in provider_text, "secret env guidance missing"
            assert_no_forbidden(provider_text, "provider-pending-step")
            m = metrics(page)
            assert_layout(
                m, "light", False, "provider-pending-step", expect_input=False
            )
            screenshot(page, "desktop-1440x900-light-setup-provider-pending.png")

            continue_provider(page)
            wait_setup(page, "complete")
            expect(page.locator('[data-setup-panel="complete"]')).to_have_attribute(
                "data-finish-kind", "pending"
            )
            expect(page.locator('[data-setup-panel="complete"]')).to_contain_text(
                "Provider pending"
            )
            open_workspace(page)
            page.wait_for_selector('[data-guidance="provider-pending"]', timeout=15000)
            assert page.locator("textarea").count() == 0, "chat composer rendered while provider pending"
            expect(page.locator('[data-guidance-action="recheck-provider"]')).to_be_visible()
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            m = metrics(page)
            assert_layout(m, "light", False, "pending-workspace-desktop", expect_input=False)
            screenshot(page, "desktop-1440x900-light-pending-workspace.png")
            check_right_drag_guard(page, "pending-workspace-desktop")

            navigate(page, "control")
            wait_control_loaded(page)
            expect(page.locator('[data-control="provider-pending"]')).to_be_visible()
            expect(page.locator('[data-control="new-agent"]')).to_be_disabled()
            expect(page.locator('[data-control="empty"]')).to_be_visible()
            assert page.locator("textarea").count() == 0, "chat composer rendered in control center"
            screenshot(page, "desktop-1440x900-light-control-pending.png")

            page.locator('[data-auth="logout"]').click()
            wait_login(page)
            page.locator('[data-auth="credential"]').fill("wrong-owner-passphrase")
            page.locator('[data-auth="submit"]').click()
            expect(page.locator('[data-auth="error"]')).to_contain_text("incorrect")
            screenshot(page, "desktop-1440x900-light-login-error.png")
            page.locator('[data-auth="credential"]').fill(CREDENTIAL)
            page.locator('[data-auth="submit"]').click()
            wait_owner(page)
            page.wait_for_selector('[data-guidance="provider-pending"]', timeout=15000)

            context.clear_cookies()
            page.locator('[data-guidance-action="open-control"]').click()
            page.wait_for_selector('[data-auth="session-expired"]', timeout=15000)
            expect(page.locator('[data-auth="login"]')).to_be_visible()
            assert page.locator('[data-control="agents"]').count() == 0, (
                "control center data remained after session expiry"
            )
            assert page.locator("textarea").count() == 0, "chat data remained after session expiry"
            screenshot(page, "desktop-1440x900-light-login-session-expired.png")
            login(page, CREDENTIAL)
            assert_clean(errors, foreign, "pending-primary")
        finally:
            context.close()

    run("pending-primary", primary_flow)

    def mobile_light():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "light")
        try:
            goto(page, MOBILE, "light")
            wait_login(page)
            assert page.locator('[data-setup="wizard"]').count() == 0, (
                "setup wizard shown after owner setup completed"
            )
            login(page, CREDENTIAL)
            page.wait_for_selector('[data-guidance="provider-pending"]', timeout=15000)
            assert page.locator('[data-owner-nav="mobile"]').is_visible()
            m = metrics(page)
            assert_layout(m, "light", False, "pending-workspace-mobile", expect_input=False)
            page.add_style_tag(
                content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
            )
            page.wait_for_timeout(150)
            m = metrics(page)
            assert m["mobileNav"] is not None, "mobile bottom nav missing"
            buttons = page.locator('[data-owner-nav="mobile"] button')
            assert buttons.count() == 3, "mobile nav should have three items"
            last = buttons.last.bounding_box()
            assert last is not None and last["y"] + last["height"] <= m["viewport"]["height"] - 34 + TOLERANCE, (
                "mobile nav ignores bottom safe area"
            )
            screenshot(page, "mobile-390x844-light-pending-workspace.png")
            navigate(page, "account")
            page.wait_for_selector('[data-mode="account"]', timeout=10000)
            page.locator('[data-auth="logout"]').click()
            wait_login(page)
            assert_clean(errors, foreign, "pending-mobile-light")
        finally:
            context.close()

    run("pending-mobile-light", mobile_light)

    def mobile_dark():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "dark")
        try:
            goto(page, MOBILE, "dark")
            login(page, CREDENTIAL)
            page.wait_for_selector('[data-guidance="provider-pending"]', timeout=15000)
            navigate(page, "control")
            wait_control_loaded(page)
            expect(page.locator('[data-control="provider-pending"]')).to_be_visible()
            expect(page.locator('[data-control="new-agent"]')).to_be_disabled()
            m = metrics(page)
            assert_layout(m, "dark", False, "control-pending-mobile", expect_input=False)
            screenshot(page, "mobile-390x844-dark-control-pending.png")
            assert_clean(errors, foreign, "pending-mobile-dark")
        finally:
            context.close()

    run("pending-mobile-dark", mobile_dark)

    def login_focus_and_rate_limit():
        assert_login_focus(browser, "light", "login-focus", "desktop-1440x900-light-login-focus.png")
        profile = DESKTOP_COMPACT

        def rate_limit_handler(route):
            if urlparse(route.request.url).path != "/api/auth/login":
                return False
            route.fulfill(
                status=429,
                headers={"Retry-After": "30", "content-type": "application/json"},
                body=json.dumps(
                    {
                        "error": "TooManyRequests",
                        "message": "Too many failed authentication attempts.",
                    }
                ),
            )
            return True

        context, page, errors, foreign, _ = open_case_route(
            browser,
            profile,
            "light",
            rate_limit_handler,
        )
        try:
            goto(page, profile, "light")
            wait_login(page)
            page.locator('[data-auth="credential"]').fill(CREDENTIAL)
            page.locator('[data-auth="submit"]').click()
            expect(page.locator('[data-auth="error"]')).to_contain_text("30 seconds")
            screenshot(page, "desktop-1024x768-light-login-rate-limit.png")
            status = page.evaluate(
                """async () => {
                  const management = await fetch('/api/management/agents');
                  const setupAgent = await fetch('/api/setup/agent', {
                    method: 'POST',
                    headers: { 'content-type': 'application/json' },
                    body: '{}',
                  });
                  return { management: management.status, setupAgent: setupAgent.status };
                }"""
            )
            assert status["management"] == 401, f"unauth management returned {status['management']}"
            assert status["setupAgent"] == 401, f"unauth setup agent returned {status['setupAgent']}"
            assert_clean(errors, foreign, "login-rate-limit")
        finally:
            context.close()

    run("pending-login-states", login_focus_and_rate_limit)


def open_case_route(browser, profile: dict, theme: str, handler):
    mobile = profile["layout"] == "mobile"
    context = browser.new_context(
        viewport={"width": profile["width"], "height": profile["height"]},
        is_mobile=mobile,
        has_touch=mobile,
        color_scheme=theme,
        reduced_motion="no-preference",
        locale="en-US",
    )
    page = context.new_page()
    errors: list[str] = []
    foreign: list[str] = []

    def on_console(message):
        if message.type != "error" or "favicon" in message.text.lower():
            return
        location = (message.location or {}).get("url", "")
        if message.text.startswith("Failed to load resource:") and "/api/" in location:
            return
        errors.append(message.text)

    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))
    page.on("console", on_console)

    def block(route):
        url = route.request.url
        if not is_local(url):
            foreign.append(url)
            route.abort()
            return
        if handler(route):
            return
        route.continue_()

    context.route("**/*", block)
    return context, page, errors, foreign, []


def phase_ready(browser, failures: list[str]) -> None:
    def run(label: str, action) -> None:
        try:
            action()
        except Exception as exc:
            print(f"DEBUG [{label}] {exc}", file=sys.stderr)
            failures.append(f"[{label}] {exc}")

    def primary_flow():
        context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
        try:
            goto(page, DESKTOP, "light")
            wait_setup(page, "access")
            fill_access(page, SETUP_CODE, CREDENTIAL, CREDENTIAL)
            submit_access(page)
            wait_setup(page, "provider")
            for flag in ("configured", "routeValid", "secretAvailable", "ready"):
                expect(page.locator(f'[data-provider-flag="{flag}"]')).to_have_attribute(
                    "data-value", "true"
                )
            provider_text = page.locator('[data-setup-panel="provider"]').inner_text()
            assert "openai-compatible" in provider_text and "fixture-model" in provider_text
            assert "SEREINWHILE_PROVIDER" in provider_text
            assert_no_forbidden(provider_text, "provider-ready-step")
            screenshot(page, "desktop-1440x900-light-setup-provider-ready.png")

            continue_provider(page)
            wait_setup(page, "agent")
            expect(page.locator('[data-setup-field="agent-name"]')).to_have_value("Lvy Ma")
            expect(page.locator('[data-setup-field="agent-budget"]')).to_have_value("100000")
            agent_text = page.locator('[data-setup-panel="agent"]').inner_text()
            assert "model.completion" in agent_text, "grant explanation missing"
            assert "autonomous" in agent_text.lower(), "autonomy explanation missing"
            screenshot(page, "desktop-1440x900-light-setup-agent.png")

            page.locator('[data-setup-field="agent-name"]').fill("   ")
            page.locator('[data-setup-action="agent-create"]').click()
            expect(page.locator('[data-setup-panel="agent"] [role="alert"]:not([inert])')).to_contain_text(
                "Enter an Agent name"
            )
            page.locator('[data-setup-field="agent-name"]').fill("Lvy Ma")
            page.locator('[data-setup-field="agent-budget"]').fill("abc")
            page.locator('[data-setup-action="agent-create"]').click()
            expect(page.locator('[data-setup-panel="agent"] [role="alert"]:not([inert])')).to_contain_text(
                "whole number"
            )
            page.locator('[data-setup-field="agent-budget"]').fill("120000")
            page.locator('[data-setup-action="agent-create"]').click()
            wait_setup(page, "complete")
            expect(page.locator('[data-setup-panel="complete"]')).to_have_attribute(
                "data-finish-kind", "created"
            )
            expect(page.locator('[data-setup-panel="complete"]')).to_contain_text("Lvy Ma")
            expect(page.locator('[data-setup-panel="complete"]')).to_contain_text("120000")
            open_workspace(page)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            expect(page.locator('[data-roster="list"]')).to_contain_text("Lvy Ma")
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            page.get_by_role("button", name="New conversation", exact=True).click()
            page.wait_for_selector('[data-chat="conversation"]', timeout=15000)
            textarea = page.get_by_role("textbox", name="Message")
            textarea.fill("Hello synthetic provider")
            page.keyboard.press("Enter")
            page.wait_for_selector('[data-message-role="assistant"]', timeout=25000)
            expect(page.locator('[data-message-role="assistant"]').last).to_contain_text(
                "Synthetic answer."
            )
            body_text = page.locator("body").inner_text()
            assert_no_forbidden(body_text, "owner-chat")
            storage = page.evaluate(
                """() => ({
                  local: JSON.stringify(localStorage),
                  session: JSON.stringify(sessionStorage),
                })"""
            )
            assert CREDENTIAL not in storage["local"] + storage["session"], (
                "credential persisted in browser storage"
            )
            assert SETUP_CODE not in storage["local"] + storage["session"], (
                "setup code persisted in browser storage"
            )
            management_text = page.evaluate(
                "async () => (await fetch('/api/management/agents')).text()"
            )
            assert_no_forbidden(management_text, "management-api")
            screenshot(page, "desktop-1440x900-light-owner-chat.png")

            navigate(page, "control")
            wait_control_ready(page)
            expect(page.locator('[data-control="agent-row"]')).to_have_count(1)
            expect(page.locator('[data-control="detail"]')).to_contain_text("Lvy Ma")
            expect(page.locator('[data-control="agent-budget"]')).to_contain_text("120000")
            expect(page.locator('[data-control="grant"]')).to_contain_text("model.completion")
            expect(page.locator('[data-control="grant"]')).to_have_attribute(
                "data-grant-revoked", "false"
            )
            expect(page.locator('[data-control="audit"]')).to_contain_text("First Agent created")
            screenshot(page, "desktop-1440x900-light-control-center.png")

            page.locator('[data-control="new-agent"]').click()
            page.wait_for_selector('[data-control="create-form"]', timeout=10000)
            expect(page.locator('[data-control="form-model"]')).to_contain_text(
                "openai-compatible / fixture-model"
            )
            page.locator('[data-control-field="agent-name"]').fill("Second Agent")
            page.locator('[data-control-field="agent-budget"]').fill("5000")
            before = len(requests)
            page.locator('[data-control="create-submit"]').click()
            page.wait_for_selector('[data-control="detail"]', timeout=15000)
            expect(page.locator('[data-control="detail"]')).to_contain_text("Second Agent")
            expect(page.locator('[data-control="notice"]')).to_be_visible()
            create_requests = [
                item for item in requests[before:]
                if item["method"] == "POST"
                and urlparse(item["url"]).path == "/api/management/agents"
            ]
            assert len(create_requests) == 1, f"expected one create request, got {len(create_requests)}"
            create_body = parse_body(create_requests[0])
            assert sorted(create_body.keys()) == ["budgetLimitUnits", "commandId", "name"], (
                f"create body fields were {sorted(create_body.keys())}"
            )
            assert create_body["name"] == "Second Agent"
            assert create_body["budgetLimitUnits"] == 5000
            expect(page.locator('[data-control="agent-row"]')).to_have_count(2)
            expect(page.locator('[data-control="detail"]')).to_contain_text("Second Agent")
            expect(page.locator('[data-control="agent-budget"]')).to_contain_text("5000")
            version = int(page.locator('[data-control="detail-version"]').inner_text())
            expect(page.locator('[data-control="audit"]')).to_contain_text("Agent created")

            before = len(requests)
            page.locator('[data-control-action="apply-route"]').click()
            expect(page.locator('[data-control="detail-notice"]')).to_contain_text(
                "Host trusted route"
            )
            put_requests = [
                item for item in requests[before:]
                if item["method"] == "PUT" and "/api/management/agents/" in item["url"]
            ]
            assert len(put_requests) == 1, f"expected one model PUT, got {len(put_requests)}"
            put_body = parse_body(put_requests[0])
            assert sorted(put_body.keys()) == ["commandId", "expectedVersion"], (
                f"model PUT body fields were {sorted(put_body.keys())}"
            )
            version += 1
            expect(page.locator('[data-control="detail-version"]')).to_have_text(str(version))
            expect(page.locator('[data-control="audit"]')).to_contain_text("Model route configured")

            before = len(requests)
            page.locator('[data-control-action="pause"]').click()
            expect(page.locator('[data-control="detail"]')).to_have_attribute(
                "data-agent-status", "Paused"
            )
            pause_requests = [
                item for item in requests[before:]
                if urlparse(item["url"]).path.endswith("/pause")
            ]
            assert len(pause_requests) == 1
            pause_body = parse_body(pause_requests[0])
            assert sorted(pause_body.keys()) == ["commandId", "expectedVersion"]
            version += 1
            expect(page.locator('[data-control="detail-version"]')).to_have_text(str(version))
            expect(page.locator('[data-control="audit"]')).to_contain_text("Agent paused")

            before = len(requests)
            page.locator('[data-control-action="resume"]').click()
            expect(page.locator('[data-control="detail"]')).to_have_attribute(
                "data-agent-status", "Available"
            )
            resume_requests = [
                item for item in requests[before:]
                if urlparse(item["url"]).path.endswith("/resume")
            ]
            assert len(resume_requests) == 1
            assert sorted(parse_body(resume_requests[0]).keys()) == [
                "commandId",
                "expectedVersion",
            ]
            version += 1
            expect(page.locator('[data-control="detail-version"]')).to_have_text(str(version))

            page.locator('[data-control-action="revoke"]').click()
            confirm = page.locator('[data-control="revoke-confirm"]')
            expect(confirm).to_be_visible()
            assert "permanent" in confirm.inner_text().lower()
            assert "cannot resume" in confirm.inner_text().lower()
            screenshot(page, "desktop-1440x900-light-control-revoke-confirm.png")
            confirm.get_by_role("button", name="Cancel", exact=True).click()
            expect(confirm).to_have_count(0)
            expect(page.locator('[data-control="detail"]')).to_have_attribute(
                "data-agent-status", "Available"
            )
            page.locator('[data-control-action="revoke"]').click()
            before = len(requests)
            page.locator('[data-control-action="revoke-confirm"]').click()
            expect(page.locator('[data-control="detail"]')).to_have_attribute(
                "data-agent-status", "Revoked"
            )
            revoke_requests = [
                item for item in requests[before:]
                if urlparse(item["url"]).path.endswith("/revoke")
            ]
            assert len(revoke_requests) == 1
            assert sorted(parse_body(revoke_requests[0]).keys()) == [
                "commandId",
                "expectedVersion",
            ]
            expect(page.locator('[data-control="grant"]')).to_have_attribute(
                "data-grant-revoked", "true"
            )
            assert page.locator('[data-control-action="pause"]').count() == 0
            assert page.locator('[data-control-action="resume"]').count() == 0
            assert page.locator('[data-control-action="revoke"]').count() == 0
            assert page.locator('[data-control-action="apply-route"]').is_disabled()
            expect(page.locator('[data-control="audit"]')).to_contain_text("Agent revoked")

            # Version conflict: mutate Lvy Ma outside the page, then use stale UI.
            first_row = page.locator('[data-control="agent-row"]').filter(has_text="Lvy Ma").first
            first_id = first_row.get_attribute("data-agent-id")
            stale_version = int(first_row.get_attribute("data-agent-version"))
            changed = page.evaluate(
                """async ({ agentId, version }) => {
                  const response = await fetch(`/api/management/agents/${agentId}/pause`, {
                    method: 'POST',
                    headers: { 'content-type': 'application/json' },
                    body: JSON.stringify({
                      commandId: 'sw0062-external-pause',
                      expectedVersion: version,
                    }),
                  });
                  return response.status;
                }""",
                {"agentId": first_id, "version": stale_version},
            )
            assert changed == 200, f"external pause returned {changed}"
            first_row.click()
            page.locator('[data-control-action="pause"]').click()
            expect(page.locator('[data-control="detail-error"]')).to_contain_text(
                "changed since it was loaded"
            )
            screenshot(page, "desktop-1440x900-light-control-version-conflict.png")
            page.locator('[data-control="refresh"]').click()
            page.wait_for_function(
                """(agentId) => {
                  const row = document.querySelector(`[data-control="agent-row"][data-agent-id="${agentId}"]`);
                  return row && row.getAttribute('data-agent-status') === 'Paused';
                }""",
                arg=first_id,
                timeout=15000,
            )
            page.locator(f'[data-control="agent-row"][data-agent-id="{first_id}"]').click()
            page.locator('[data-control-action="resume"]').click()
            expect(page.locator('[data-control="detail"]')).to_have_attribute(
                "data-agent-status", "Available"
            )
            check_right_drag_guard(page, "control-center-desktop")
            assert_clean(errors, foreign, "ready-primary")
        finally:
            context.close()

    run("ready-primary", primary_flow)

    def dark_desktop():
        context, page, errors, foreign, _ = open_case(browser, DESKTOP, "dark")
        try:
            goto(page, DESKTOP, "dark")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "control-dark-desktop", expect_input=False)
            assert_no_forbidden(page.locator("body").inner_text(), "control-dark-desktop")
            screenshot(page, "desktop-1440x900-dark-control-center.png")
            assert_clean(errors, foreign, "control-dark-desktop")
        finally:
            context.close()

    run("ready-dark-desktop", dark_desktop)

    def zh_control():
        context, page, errors, foreign, _ = open_case(browser, DESKTOP, "light", locale="zh-CN")
        try:
            goto(page, DESKTOP, "light")
            wait_login(page)
            expect(page.locator("h1")).to_have_text("登录")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            expect(page.locator("h1")).to_have_text("控制中心")
            expect(page.get_by_role("button", name="新建代理", exact=True)).to_be_visible()
            expect(page.locator('[data-control="agent-row"]').first).to_contain_text("可用")
            expect(page.locator('[data-control="audit"]')).to_contain_text("最近审计")
            screenshot(page, "desktop-1440x900-light-control-center-zh-CN.png")
            assert_clean(errors, foreign, "control-zh-CN")
        finally:
            context.close()

    run("ready-zh-CN", zh_control)

    def compact_desktop():
        context, page, errors, foreign, _ = open_case(browser, DESKTOP_COMPACT, "light")
        try:
            goto(page, DESKTOP_COMPACT, "light")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            m = metrics(page)
            assert_layout(m, "light", False, "control-compact-desktop", expect_input=False)
            screenshot(page, "desktop-1024x768-light-control-center.png")
            assert_clean(errors, foreign, "control-compact-desktop")
        finally:
            context.close()

    run("ready-compact-desktop", compact_desktop)

    def mobile_light():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "light")
        try:
            goto(page, MOBILE, "light")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            m = metrics(page)
            assert_layout(m, "light", False, "control-mobile-light", expect_input=False)
            screenshot(page, "mobile-390x844-light-control-center.png")
            page.locator('[data-control="new-agent"]').click()
            page.wait_for_selector('[data-control="create-form"]', timeout=10000)
            expect(page.locator('[data-control="form-model"]')).to_contain_text(
                "openai-compatible / fixture-model"
            )
            m = metrics(page)
            assert_layout(m, "light", False, "control-mobile-create", expect_input=True)
            screenshot(page, "mobile-390x844-light-control-create.png")
            page.locator('[data-control-field="agent-name"]').fill("Mobile Agent")
            page.locator('[data-control-field="agent-budget"]').fill("2500")
            page.locator('[data-control="create-submit"]').click()
            page.wait_for_selector('[data-control="detail"]', timeout=15000)
            expect(page.locator('[data-control="detail"]')).to_contain_text("Mobile Agent")
            expect(page.locator('[data-control="back"]')).to_be_visible()
            page.locator('[data-control="back"]').click()
            page.wait_for_selector('[data-control="agent-row"]', timeout=10000)
            page.locator('[data-control="agent-row"]').filter(has_text="Lvy Ma").first.click()
            page.wait_for_selector('[data-control="detail"]', timeout=10000)
            expect(page.locator('[data-control="back"]')).to_be_visible()
            expect(page.locator('[data-control="detail"]')).to_contain_text("Lvy Ma")
            m = metrics(page)
            assert_layout(m, "light", False, "control-mobile-detail", expect_input=False)
            screenshot(page, "mobile-390x844-light-control-detail.png")
            navigate(page, "account")
            page.wait_for_selector('[data-mode="account"]', timeout=10000)
            page.locator('[data-auth="logout"]').click()
            wait_login(page)
            login(page, CREDENTIAL)
            assert_clean(errors, foreign, "control-mobile-light")
        finally:
            context.close()

    run("ready-mobile-light", mobile_light)

    def mobile_narrow():
        context, page, errors, foreign, _ = open_case(browser, MOBILE_NARROW, "light")
        try:
            goto(page, MOBILE_NARROW, "light")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            m = metrics(page)
            assert_layout(m, "light", False, "control-mobile-narrow", expect_input=False)
            screenshot(page, "mobile-320x640-light-control-center.png")
            assert_clean(errors, foreign, "control-mobile-narrow")
        finally:
            context.close()

    run("ready-mobile-narrow", mobile_narrow)

    def mobile_dark():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "dark")
        try:
            goto(page, MOBILE, "dark")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            page.locator('[data-control="agent-row"]').filter(has_text="Lvy Ma").first.click()
            page.wait_for_selector('[data-control="detail"]', timeout=10000)
            m = metrics(page)
            assert_layout(m, "dark", False, "control-mobile-dark", expect_input=False)
            screenshot(page, "mobile-390x844-dark-control-detail.png")
            assert_clean(errors, foreign, "control-mobile-dark")
        finally:
            context.close()

    run("ready-mobile-dark", mobile_dark)

    def reduced_motion():
        context, page, errors, foreign, _ = open_case(browser, MOBILE, "dark", reduced=True)
        try:
            goto(page, MOBILE, "dark")
            login(page, CREDENTIAL)
            wait_control_ready(page)
            m = metrics(page)
            assert_layout(m, "dark", True, "control-mobile-reduced", expect_input=False)
            assert m["card"] is not None and m["card"]["transitionDuration"] == "0s", (
                f"reduced-motion card transition remains: {m['card']}"
            )
            screenshot(page, "mobile-390x844-dark-control-reduced-motion.png")
            assert_clean(errors, foreign, "control-mobile-reduced")
        finally:
            context.close()

    run("ready-reduced-motion", reduced_motion)

    def loading_state():
        context = browser.new_context(
            viewport={"width": DESKTOP_COMPACT["width"], "height": DESKTOP_COMPACT["height"]},
            color_scheme="light",
            locale="en-US",
        )
        page = context.new_page()
        held = []
        errors: list[str] = []
        foreign: list[str] = []
        page.on("pageerror", lambda error: errors.append(str(error)))

        def block(route):
            url = route.request.url
            if not is_local(url):
                foreign.append(url)
                route.abort()
                return
            if urlparse(url).path == "/api/management/agents" and route.request.method == "GET":
                held.append(route)
                return
            route.continue_()

        context.route("**/*", block)
        try:
            goto(page, DESKTOP_COMPACT, "light")
            login(page, CREDENTIAL)
            page.locator('[data-owner-nav] [data-nav-item="control"]').first.click()
            page.wait_for_selector('[data-control="agents"]', timeout=10000)
            page.wait_for_selector('[data-control="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-control-loading.png")
            assert not foreign and not errors, f"loading state errors={errors} foreign={foreign}"
        finally:
            for route in held:
                try:
                    route.abort()
                except Exception:
                    pass
            context.close()

    run("ready-loading-state", loading_state)

    def error_state():
        def handler(route):
            if urlparse(route.request.url).path == "/api/management/agents":
                route.fulfill(
                    status=503,
                    content_type="application/json",
                    body=json.dumps(
                        {"error": "StoreFailure", "message": "The Agent store is unavailable."}
                    ),
                )
                return True
            return False

        context, page, errors, foreign, _ = open_case_route(
            browser, DESKTOP_COMPACT, "light", handler
        )
        try:
            goto(page, DESKTOP_COMPACT, "light")
            login(page, CREDENTIAL)
            page.locator('[data-owner-nav] [data-nav-item="control"]').first.click()
            page.wait_for_selector('[data-control="agents"] [data-control="error"]', timeout=15000)
            expect(page.locator('[data-control="agents"] [data-control="error"]')).to_contain_text(
                "store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-control-error.png")
            assert_clean(errors, foreign, "control-error-state")
        finally:
            context.close()

    run("ready-error-state", error_state)

    def offline_state():
        context, page, errors, foreign, _ = open_case(
            browser,
            DESKTOP_COMPACT,
            "light",
            ignore_console=["Failed to load resource", "net::ERR_FAILED"],
        )
        try:
            context.route(
                "**/api/management/agents",
                lambda route: route.abort()
                if route.request.method == "GET"
                else route.continue_(),
            )
            goto(page, DESKTOP_COMPACT, "light")
            login(page, CREDENTIAL)
            page.locator('[data-owner-nav] [data-nav-item="control"]').first.click()
            page.wait_for_selector(
                '[data-control="agents"] [data-control="error"][data-error-kind="network"]',
                timeout=15000,
            )
            expect(page.locator('[data-control="agents"] [data-control="error"]')).to_contain_text(
                "unreachable"
            )
            page.wait_for_selector('[data-control="stats"] [data-control="stats-outbox"]', timeout=15000)
            screenshot(page, "desktop-1024x768-light-control-offline.png")
            assert not foreign, f"offline state external requests: {foreign}"
        finally:
            context.close()

    run("ready-offline-state", offline_state)


def phase_skip(browser, failures: list[str]) -> None:
    label = "skip-flow"
    context, page, errors, foreign, requests = open_case(browser, DESKTOP_COMPACT, "light")
    try:
        goto(page, DESKTOP_COMPACT, "light")
        wait_setup(page, "access")
        fill_access(page, SETUP_CODE, CREDENTIAL, CREDENTIAL)
        submit_access(page)
        wait_setup(page, "provider")
        continue_provider(page)
        wait_setup(page, "agent")
        page.locator('[data-setup-action="agent-skip"]').click()
        wait_setup(page, "complete")
        expect(page.locator('[data-setup-panel="complete"]')).to_have_attribute(
            "data-finish-kind", "skipped"
        )
        expect(page.locator('[data-setup-panel="complete"]')).to_contain_text("skipped")
        screenshot(page, "desktop-1024x768-light-setup-skipped.png")
        open_workspace(page)
        page.wait_for_selector('[data-guidance="no-agents"]', timeout=15000)
        expect(page.locator('[data-guidance-action="open-control"]')).to_be_visible()
        page.locator('[data-guidance-action="open-control"]').click()
        wait_control_loaded(page)
        expect(page.locator('[data-control="empty"]')).to_be_visible()
        expect(page.locator('[data-control="new-agent"]')).to_be_enabled()
        screenshot(page, "desktop-1024x768-light-control-empty.png")
        page.locator('[data-control="new-agent"]').click()
        page.wait_for_selector('[data-control="create-form"]', timeout=10000)
        expect(page.locator('[data-control-field="agent-name"]')).to_have_value("Lvy Ma")
        expect(page.locator('[data-control-field="agent-budget"]')).to_have_value("100000")
        before = len(requests)
        page.locator('[data-control="create-submit"]').click()
        page.wait_for_selector('[data-control="detail"]', timeout=15000)
        expect(page.locator('[data-control="detail"]')).to_contain_text("Lvy Ma")
        create_requests = [
            item for item in requests[before:]
            if item["method"] == "POST"
            and urlparse(item["url"]).path == "/api/management/agents"
        ]
        assert len(create_requests) == 1
        body = parse_body(create_requests[0])
        assert sorted(body.keys()) == ["budgetLimitUnits", "commandId", "name"]
        expect(page.locator('[data-control="agent-row"]')).to_have_count(1)
        navigate(page, "chat")
        page.wait_for_selector('[data-roster="list"]', timeout=15000)
        expect(page.locator('[data-roster="list"]')).to_contain_text("Lvy Ma")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def phase_existing(browser, failures: list[str]) -> None:
    label = "existing-workspace"
    context, page, errors, foreign, _ = open_case(browser, DESKTOP, "light")
    try:
        goto(page, DESKTOP, "light")
        wait_setup(page, "access")
        fill_access(page, SETUP_CODE, CREDENTIAL, CREDENTIAL)
        submit_access(page)
        wait_setup(page, "provider")
        continue_provider(page)
        wait_setup(page, "complete")
        expect(page.locator('[data-setup-panel="complete"]')).to_have_attribute(
            "data-finish-kind", "existing"
        )
        expect(page.locator('[data-setup-panel="complete"]')).to_contain_text("already has Agents")
        screenshot(page, "desktop-1440x900-light-setup-existing-workspace.png")
        open_workspace(page)
        page.wait_for_selector('[data-roster="list"]', timeout=15000)
        expect(page.locator('[data-roster="list"]')).to_contain_text("Existing Agent")
        assert page.locator('[data-roster="list"] button').count() == 1, (
            "existing workspace should keep exactly one Agent"
        )
        agents_text = page.evaluate(
            "async () => (await fetch('/api/management/agents')).text()"
        )
        agents = json.loads(agents_text)["agents"]
        assert len(agents) == 1 and agents[0]["name"] == "Existing Agent", (
            f"existing workspace changed: {len(agents)} agents"
        )
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def phase_devnoauth(browser, failures: list[str]) -> None:
    label = "dev-no-auth"
    context, page, errors, foreign, _ = open_case(browser, DESKTOP, "light")
    try:
        goto(page, DESKTOP, "light")
        page.wait_for_selector('[data-roster="list"]', timeout=15000)
        assert page.locator('[data-setup="wizard"]').count() == 0, "setup wizard shown in dev no-auth"
        assert page.locator('[data-auth="login"]').count() == 0, "login shown in dev no-auth"
        assert page.locator('[data-auth="logout"]').count() == 0, "logout shown in dev no-auth"
        assert page.locator("[data-owner-nav]").count() == 0, "owner nav shown in dev no-auth"
        expect(page.locator('[data-roster="list"]')).to_contain_text("Analyst")
        result = page.evaluate(
            """async () => {
              const management = await fetch('/api/management/agents');
              const managementBody = await management.json();
              const setup = await fetch('/api/setup/complete', {
                method: 'POST',
                headers: { 'content-type': 'application/json' },
                body: JSON.stringify({ setupCode: '0'.repeat(32), credential: 'dev-no-auth-pass-123' }),
              });
              const setupBody = await setup.json();
              const loginResponse = await fetch('/api/auth/login', {
                method: 'POST',
                headers: { 'content-type': 'application/json' },
                body: JSON.stringify({ credential: 'dev-no-auth-pass-123' }),
              });
              const loginBody = await loginResponse.json();
              return {
                managementStatus: management.status,
                managementError: managementBody.error,
                setupStatus: setup.status,
                setupError: setupBody.error,
                loginStatus: loginResponse.status,
                loginError: loginBody.error,
              };
            }"""
        )
        assert result["managementStatus"] == 403 and result["managementError"] == "ManagementRequiresOwnerAuth", (
            f"dev no-auth management did not fail closed: {result}"
        )
        assert result["setupStatus"] == 409 and result["setupError"] == "SetupDisabled", (
            f"dev no-auth setup did not fail closed: {result}"
        )
        assert result["loginStatus"] == 409 and result["loginError"] == "AuthDisabled", (
            f"dev no-auth login did not fail closed: {result}"
        )
        screenshot(page, "desktop-1440x900-light-dev-noauth.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--phase",
        choices=("pending", "ready", "skip", "existing", "devnoauth"),
        required=True,
    )
    args = parser.parse_args()
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    failures: list[str] = []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                if args.phase == "pending":
                    phase_pending(browser, failures)
                elif args.phase == "ready":
                    phase_ready(browser, failures)
                elif args.phase == "skip":
                    phase_skip(browser, failures)
                elif args.phase == "existing":
                    phase_existing(browser, failures)
                else:
                    phase_devnoauth(browser, failures)
            finally:
                browser.close()
    except PlaywrightError as exc:
        print(f"FAIL could not run headless Chrome: {redact(str(exc))}", file=sys.stderr)
        return 2

    for failure in failures:
        print(f"FAIL {redact(failure)}", file=sys.stderr)
    if failures:
        return 1
    print(f"SW-0062 {args.phase} browser checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
