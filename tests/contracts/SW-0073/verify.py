#!/usr/bin/env python3
"""SW-0073 real-Host browser accessibility, localization and performance checks.

Real Host + disposable PostgreSQL + synthetic provider are started by runner.mjs.
Browser automation uses Playwright Chromium (system Chrome fallback) on loopback
only. Covers language detection/override + html lang, landmarks/accessible names/
live errors, keyboard focus and Escape-cancelled confirmations, reduced motion,
forced-colors emulation, 200% viewport-derived zoom and 320px reflow, touch target
size, localized SW-0072 workspace labels, initial load/API/DOM/listener budgets
and a bounded view-switch performance soak. Native shells, real OS IME/keyboard,
physical safe areas, real screen readers and native 200% zoom are Not Run.
"""

import argparse
import json
import os
import sys
import uuid
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0073_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0073_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0073_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0073_CREDENTIAL", "")
WORKSPACE_ROOT = os.environ.get("SW0073_WORKSPACE_ROOT", "")
BUDGETS_PATH = os.environ.get(
    "SW0073_BUDGETS",
    str(Path(__file__).resolve().parent.parent.parent.parent / "config" / "performance-budgets.json"),
)
BUDGETS = json.loads(Path(BUDGETS_PATH).read_text(encoding="utf-8"))
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
FORBIDDEN_SECRETS = [value for value in (CREDENTIAL, SETUP_CODE) if value]

DESKTOP = {"width": 1440, "height": 900, "mobile": False}
MOBILE = {"width": 390, "height": 844, "mobile": True}
NARROW = {"width": 320, "height": 640, "mobile": True}
ZOOM = {"width": 640, "height": 512, "mobile": False}

MOBILE_MENU_LABELS = {
    "en": {
        "control": "Control center",
        "memory": "Memory",
        "inbox": "Inbox",
        "radar": "Radar",
        "workspace": "Workspace",
    },
    "zh-CN": {
        "workspace": "工作区",
        "inbox": "收件箱",
    },
}

INIT_TRACKING = """
(() => {
  const state = { listeners: new Map(), intervals: new Set() };
  const add = EventTarget.prototype.addEventListener;
  const remove = EventTarget.prototype.removeEventListener;
  EventTarget.prototype.addEventListener = function(type, listener, options) {
    if (this === window || this === document) {
      const key = String(type);
      state.listeners.set(key, (state.listeners.get(key) || 0) + 1);
    }
    return add.call(this, type, listener, options);
  };
  EventTarget.prototype.removeEventListener = function(type, listener, options) {
    if (this === window || this === document) {
      const key = String(type);
      state.listeners.set(key, Math.max(0, (state.listeners.get(key) || 0) - 1));
    }
    return remove.call(this, type, listener, options);
  };
  const setI = window.setInterval;
  const clearI = window.clearInterval;
  window.setInterval = function(...args) {
    const id = setI.apply(this, args);
    state.intervals.add(id);
    return id;
  };
  window.clearInterval = function(id) {
    state.intervals.delete(id);
    return clearI.call(this, id);
  };
  window.__sw073 = {
    activeListeners() {
      let total = 0;
      for (const value of state.listeners.values()) total += value;
      return total;
    },
    activeIntervals() {
      return state.intervals.size;
    },
  };
})();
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


def open_case(
    browser,
    profile: dict,
    theme: str,
    *,
    locale: str = "en-US",
    reduced: bool = False,
    forced_colors: str | None = None,
    storage_state: dict | None = None,
    init_script: str | None = None,
):
    mobile = bool(profile.get("mobile"))
    options = {
        "viewport": {"width": profile["width"], "height": profile["height"]},
        "is_mobile": mobile,
        "has_touch": mobile,
        "color_scheme": theme,
        "reduced_motion": "reduce" if reduced else "no-preference",
        "locale": locale,
        "storage_state": storage_state,
    }
    if forced_colors is not None:
        options["forced_colors"] = forced_colors
    context = browser.new_context(**options)
    if init_script is not None:
        context.add_init_script(init_script)
    page = context.new_page()
    errors: list[str] = []
    foreign: list[str] = []
    requests: list[dict] = []
    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))

    def on_console(message):
        if message.type != "error":
            return
        text = message.text
        if "favicon" in text.lower():
            return
        location = (message.location or {}).get("url", "")
        if text.startswith("Failed to load resource:") and "/api/" in location:
            return
        errors.append(text)

    page.on("console", on_console)

    def on_request(request):
        requests.append(
            {
                "method": request.method,
                "url": request.url,
                "path": urlparse(request.url).path,
            }
        )

    page.on("request", on_request)

    def block(route):
        url = route.request.url
        if not is_local(url):
            foreign.append(url)
            route.abort()
            return
        route.continue_()

    context.route("**/*", block)
    return context, page, errors, foreign, requests


def goto(page, theme: str, *, layout: str | None = None, lang: str | None = None) -> None:
    query = {"theme": theme}
    if layout is not None:
        query["layout"] = layout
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
    page.wait_for_selector("main", timeout=15000)


def complete_setup(page) -> None:
    wait_setup(page, "access")
    page.locator('[data-setup-field="code"]').fill(SETUP_CODE)
    page.locator('[data-setup-field="credential"]').fill(CREDENTIAL)
    page.locator('[data-setup-field="confirm"]').fill(CREDENTIAL)
    page.locator('[data-setup-action="access-continue"]').click()
    wait_setup(page, "provider")
    page.locator('[data-setup-action="provider-continue"]').click()
    wait_setup(page, "agent")
    page.locator('[data-setup-action="agent-create"]').click()
    wait_setup(page, "complete")
    page.locator('[data-setup-action="open-workspace"]').click()
    wait_owner(page)


def wait_mode(page, mode: str) -> None:
    page.wait_for_function(
        "(mode) => document.documentElement.dataset.mode === mode",
        arg=mode,
        timeout=10000,
    )


def navigate_desktop(page, section: str) -> None:
    page.locator(f'[data-owner-nav="desktop"] [data-nav-item="{section}"]').first.click()
    wait_mode(page, section)


def navigate_mobile_more(page, section: str, lang: str = "en") -> None:
    page.locator('[data-mobile-more="trigger"]').click()
    label = MOBILE_MENU_LABELS[lang][section]
    item = page.locator('[role="menuitemradio"]').filter(has_text=label).first
    expect(item).to_be_visible(timeout=5000)
    item.click()
    wait_mode(page, section)


def wait_workspace_ready(page) -> None:
    page.wait_for_selector('[data-workspace="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const roots = document.querySelector('[data-workspace="roots-loading"]');
          const grants = document.querySelector('[data-workspace="grants-loading"]');
          const commands = document.querySelector('[data-workspace="commands-loading"]');
          return roots === null && grants === null && commands === null;
        }""",
        timeout=15000,
    )


def wait_control_ready(page) -> None:
    page.wait_for_selector('[data-control="agents"]', timeout=15000)
    page.wait_for_function(
        """() => document.querySelector('[data-control="loading"]') === null""",
        timeout=15000,
    )


def wait_workspace_settled(page) -> None:
    wait_workspace_ready(page)


def screenshot(page, name: str) -> None:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(SCREENSHOTS / name), animations="disabled", caret="hide")


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def assert_no_secret_text(page, label: str) -> None:
    text = page.locator("body").inner_text()
    for value in FORBIDDEN_SECRETS:
        assert value not in text, f"[{label}] page exposed forbidden secret value"


def assert_landmarks(page, label: str, *, require_nav: bool = False) -> None:
    assert page.locator("main").count() == 1, f"[{label}] expected one main landmark"
    assert page.locator("h1").count() >= 1, f"[{label}] missing h1 heading"
    if require_nav:
        assert page.get_by_role("navigation").count() >= 1, f"[{label}] missing navigation landmark"


def assert_accessible_names(page, label: str) -> list[str]:
    issues = page.evaluate(
        """() => {
          const visible = (el) => {
            if (el.getClientRects().length === 0) return false;
            const s = getComputedStyle(el);
            return s.visibility !== 'hidden' && s.display !== 'none';
          };
          const nameFor = (el) => {
            const labelledby = el.getAttribute('aria-labelledby');
            if (labelledby) {
              const text = labelledby.split(/\\s+/)
                .map((id) => document.getElementById(id)?.innerText ?? '')
                .join(' ').trim();
              if (text) return text;
            }
            const label = el.getAttribute('aria-label');
            if (label && label.trim()) return label.trim();
            if (el.id) {
              const explicit = document.querySelector(`label[for="${CSS.escape(el.id)}"]`);
              if (explicit && explicit.innerText.trim()) return explicit.innerText.trim();
            }
            if (el.labels && el.labels.length > 0) {
              const text = [...el.labels].map((item) => item.innerText).join(' ').trim();
              if (text) return text;
            }
            if (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.tagName === 'SELECT') {
              if (el.getAttribute('placeholder')) return el.getAttribute('placeholder');
            }
            const text = (el.innerText || '').trim();
            if (text) return text;
            if (el.getAttribute('title')) return el.getAttribute('title');
            const img = el.querySelector('img[alt]');
            if (img && img.alt.trim()) return img.alt.trim();
            return '';
          };
          const problems = [];
          for (const el of document.querySelectorAll('button, a[href], input, textarea, select')) {
            if (el.getAttribute('aria-hidden') === 'true') continue;
            if (el.tagName === 'INPUT' && el.getAttribute('type') === 'hidden') continue;
            if (!visible(el)) continue;
            if (!nameFor(el)) {
              problems.push(`${el.tagName.toLowerCase()}:${el.getAttribute('data-slot') || ''}:${(el.outerHTML || '').slice(0, 140)}`);
            }
          }
          return problems;
        }"""
    )
    assert not issues, f"[{label}] controls without accessible names: {issues[:5]}"
    return issues


def assert_aria_snapshot(page, label: str) -> None:
    snapshot = page.locator("main").first.aria_snapshot()
    assert len(snapshot.strip()) > 0, f"[{label}] empty main aria snapshot"
    assert "heading" in snapshot, f"[{label}] main aria snapshot has no heading role: {snapshot[:200]}"


def assert_no_horizontal_overflow(page, label: str) -> dict:
    metrics = page.evaluate(
        """() => {
          const shell = document.querySelector('.app-shell');
          const rect = shell ? shell.getBoundingClientRect() : null;
          return {
            documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
            clientWidth: document.documentElement.clientWidth,
            viewportWidth: window.innerWidth,
            viewportHeight: window.innerHeight,
            layout: document.documentElement.dataset.layout || null,
            shellWidth: rect ? rect.width : 0,
            shellHeight: rect ? rect.height : 0,
            shellLeft: rect ? rect.left : 0,
            shellTop: rect ? rect.top : 0,
          };
        }"""
    )
    assert metrics["documentWidth"] <= metrics["clientWidth"] + TOLERANCE, (
        f"[{label}] horizontal overflow {metrics['documentWidth']} > {metrics['clientWidth']}"
    )
    assert metrics["shellWidth"] <= metrics["viewportWidth"] + TOLERANCE, (
        f"[{label}] shell wider than viewport {metrics['shellWidth']} > {metrics['viewportWidth']}"
    )
    assert metrics["shellHeight"] <= metrics["viewportHeight"] + TOLERANCE, (
        f"[{label}] shell taller than viewport {metrics['shellHeight']} > {metrics['viewportHeight']}"
    )
    assert metrics["shellLeft"] >= -TOLERANCE and metrics["shellTop"] >= -TOLERANCE, (
        f"[{label}] shell clipped at origin"
    )
    return metrics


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
            auth: el.getAttribute('data-auth'),
            setupField: el.getAttribute('data-setup-field'),
            controlAction: el.getAttribute('data-control-action'),
            workspaceAction: el.getAttribute('data-workspace-action'),
            ariaLabel: el.getAttribute('aria-label'),
            text: (el.innerText || '').trim().slice(0, 80),
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
            fieldFocusWithin: field ? field.matches(':focus-within') : false,
            fieldBoxShadow: fs ? fs.boxShadow : null,
          };
        }"""
    )


def assert_focus_visible(info: dict, label: str) -> None:
    assert info.get("focusVisible"), f"[{label}] active element is not :focus-visible: {info}"
    assert info.get("outlineStyle") == "solid", f"[{label}] focus outline style: {info}"
    assert info.get("outlineWidth") == "2px", f"[{label}] focus outline width: {info}"
    assert info.get("outlineColor") not in {"", "rgba(0, 0, 0, 0)", "transparent"}, (
        f"[{label}] focus outline color missing: {info}"
    )


def tab_to_element(page, predicate, limit: int = 80) -> dict:
    page.locator("h1").first.click()
    for _ in range(limit):
        page.keyboard.press("Tab")
        info = focus_info(page)
        if predicate(info):
            page.wait_for_timeout(180)
            return focus_info(page)
    raise AssertionError("Tab did not reach expected element")


def api_call(page, method: str, path: str, body=None) -> dict:
    return page.evaluate(
        """async ({ method, path, body }) => {
          const response = await fetch(path, {
            method,
            headers: body === null ? {} : { 'content-type': 'application/json' },
            body: body === null ? undefined : JSON.stringify(body),
          });
          const text = await response.text();
          let parsed = null;
          try { parsed = JSON.parse(text); } catch (error) { parsed = null; }
          return { status: response.status, text, body: parsed };
        }""",
        {"method": method, "path": path, "body": body},
    )


def seed_workspace_fixture(page) -> None:
    agents = page.evaluate(
        "async () => (await (await fetch('/api/roster')).json()).agents"
    )
    assert agents, "expected at least one Agent before seeding workspace fixture"
    agent_id = agents[0]["agentId"]
    root = api_call(
        page,
        "POST",
        "/api/workspace/roots",
        {
            "workspaceId": "ws-sw0073",
            "rootPath": WORKSPACE_ROOT,
            "allowedPrefixes": ["notes"],
            "allowedOperations": ["Read", "Write", "Execute"],
        },
    )
    assert root["status"] == 200, f"workspace root seed failed: {root}"
    grant = api_call(
        page,
        "POST",
        f"/api/agents/{agent_id}/workspace/grants",
        {
            "grantId": str(uuid.uuid4()),
            "workspaceId": "ws-sw0073",
            "relativePrefixes": ["notes"],
            "operations": ["Read", "Write"],
        },
    )
    assert grant["status"] == 200, f"workspace grant seed failed: {grant}"


def touch_target_issues(page) -> list[dict]:
    return page.evaluate(
        """(minimum) => {
          const problems = [];
          for (const el of document.querySelectorAll('button')) {
            if (el.getAttribute('role') === 'switch') continue;
            if (el.closest('[data-chat="conversation"] form') &&
                !el.closest('[data-chat="attach-image"]') &&
                !el.closest('[data-chat="effort-trigger"]')) continue;
            if (el.disabled) continue;
            const style = getComputedStyle(el);
            if (style.display === 'none' || style.visibility === 'hidden') continue;
            const rect = el.getBoundingClientRect();
            if (rect.width <= 0 || rect.height <= 0) continue;
            if (rect.width + 0.5 < minimum || rect.height + 0.5 < minimum) {
              problems.push({
                label: el.getAttribute('aria-label') || (el.innerText || '').trim().slice(0, 40),
                action: el.getAttribute('data-control-action') || el.getAttribute('data-workspace-action') || '',
                width: Math.round(rect.width * 10) / 10,
                height: Math.round(rect.height * 10) / 10,
              });
            }
          }
          return problems;
        }""",
        float(BUDGETS["browser"]["touchTargetPx"]),
    )


def assert_touch_targets(page, label: str) -> None:
    problems = touch_target_issues(page)
    assert not problems, f"[{label}] touch targets below 44px: {problems[:8]}"


def nav_button_boxes(page, selector: str) -> list[dict]:
    return page.evaluate(
        """(selector) => [...document.querySelectorAll(selector)].map((el) => {
          const r = el.getBoundingClientRect();
          return { left: r.left, top: r.top, right: r.right, bottom: r.bottom, width: r.width, height: r.height };
        })""",
        selector,
    )


def assert_secondary_controls_in_viewport(page, label: str) -> None:
    boxes = nav_button_boxes(page, "main button:not([disabled])")
    for box in boxes:
        if box["width"] <= 0 or box["height"] <= 0:
            continue
        assert box["left"] >= -TOLERANCE and box["right"] <= page.viewport_size["width"] + TOLERANCE, (
            f"[{label}] action clipped horizontally: {box}"
        )


def phase_browser(browser, failures: list[str]) -> None:
    state_info: dict = {}

    def wrap(label, fn):
        try:
            fn()
        except Exception as exc:
            failures.append(f"[{label}] {exc}")

    def locale_and_setup():
        # Browser-language detection.
        label = "locale-zh-auto"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="zh-CN"
        )
        try:
            goto(page, "light", layout="desktop")
            wait_setup(page, "access")
            assert page.evaluate("document.documentElement.lang") == "zh-CN", f"[{label}] html lang"
            assert page.evaluate("document.documentElement.dataset.locale") == "zh-CN"
            assert page.locator("h1").inner_text() == "设置 Sereinwhile"
            assert_landmarks(page, label)
            assert_accessible_names(page, label)
            page.locator('[data-setup-action="access-continue"]').click()
            expect(page.locator('[role="alert"]').first).to_be_visible()
            assert focus_info(page).get("setupField") == "code", f"[{label}] error focus did not return to code field"
            screenshot(page, "desktop-1440x900-light-setup-zh-CN.png")
            assert_no_horizontal_overflow(page, label)
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        # ?lang=zh-CN overrides en-US browser language.
        label = "locale-query-zh"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="en-US"
        )
        try:
            goto(page, "light", layout="desktop", lang="zh-CN")
            wait_setup(page, "access")
            assert page.evaluate("document.documentElement.lang") == "zh-CN"
            assert page.locator("h1").inner_text() == "设置 Sereinwhile"
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        # ?lang=en overrides a zh-CN browser.
        label = "locale-query-en"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="zh-CN"
        )
        try:
            goto(page, "light", layout="desktop", lang="en")
            wait_setup(page, "access")
            assert page.evaluate("document.documentElement.lang") == "en"
            assert page.locator("h1").inner_text() == "Set up Sereinwhile"
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        # Complete the real setup wizard once for owner session storage.
        label = "setup-owner"
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "light", locale="en-US"
        )
        try:
            goto(page, "light", layout="desktop")
            wait_setup(page, "access")
            assert page.evaluate("document.documentElement.lang") == "en"
            assert_landmarks(page, label)
            assert_accessible_names(page, label)
            first_focus = tab_to_element(page, lambda info: info.get("setupField") == "code")
            assert first_focus.get("fieldFocusWithin"), f"[{label}] setup input focus ring missing: {first_focus}"
            assert RING_LIGHT in (first_focus.get("fieldBoxShadow") or ""), (
                f"[{label}] setup input focus ring token missing: {first_focus}"
            )
            complete_setup(page)
            assert page.evaluate("document.documentElement.lang") == "en"
            assert page.evaluate("document.documentElement.dataset.layout") == "desktop"
            assert_landmarks(page, label, require_nav=True)
            assert_accessible_names(page, label)
            assert_aria_snapshot(page, label)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            page.get_by_role("button", name="New conversation", exact=True).click()
            page.wait_for_selector('[data-chat="conversation"] form textarea', timeout=15000)
            assert_accessible_names(page, f"{label}-chat")
            assert_no_horizontal_overflow(page, label)
            assert_no_secret_text(page, label)
            assert_clean(errors, foreign, label)
            state_info["storage"] = context.storage_state()
        finally:
            context.close()
        return state_info.get("storage")

    def login_keyboard_and_errors():
        label = "login-keyboard"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="en-US"
        )
        try:
            goto(page, "light", layout="desktop")
            wait_login(page)
            assert page.evaluate("document.documentElement.lang") == "en"
            assert_landmarks(page, label)
            assert_accessible_names(page, label)
            expect(page.get_by_label("Owner credential")).to_be_visible()
            page.keyboard.press("Tab")
            page.wait_for_timeout(180)
            info = focus_info(page)
            assert info.get("auth") == "credential", f"[{label}] first Tab did not reach credential: {info}"
            assert info.get("fieldFocusWithin"), f"[{label}] credential focus-within missing"
            assert RING_LIGHT in (info.get("fieldBoxShadow") or ""), (
                f"[{label}] credential focus ring token missing: {info}"
            )
            page.keyboard.type("short")
            page.keyboard.press("Enter")
            expect(page.locator('[role="alert"]').first).to_be_visible()
            assert page.locator('[data-auth="credential"]').get_attribute("aria-invalid") == "true"
            assert focus_info(page).get("auth") == "credential"
            page.locator('[data-auth="credential"]').fill(CREDENTIAL)
            page.locator('[data-auth="credential"]').press("Enter")
            wait_owner(page)
            assert page.locator("h1").first.is_visible()
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def desktop_owner_accessibility_and_confirm():
        label = "desktop-owner-a11y"
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "light", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            goto(page, "light", layout="desktop")
            wait_owner(page)
            assert page.evaluate("document.documentElement.lang") == "en"
            assert page.locator('[data-shell="desktop"]').count() == 1
            assert_landmarks(page, label, require_nav=True)
            assert_accessible_names(page, label)
            assert_aria_snapshot(page, label)
            nav_focus = tab_to_element(
                page, lambda info: info.get("text") in {"Control center", "Control"}
            )
            assert_focus_visible(nav_focus, f"{label} nav")
            page.keyboard.press("Enter")
            wait_mode(page, "control")
            expect(page.locator("h1")).to_have_text("Control center")
            wait_control_ready(page)
            assert_landmarks(page, f"{label}-control", require_nav=True)
            assert_accessible_names(page, f"{label}-control")
            assert_aria_snapshot(page, f"{label}-control")
            revoke = page.locator('[data-control-action="revoke"]').first
            expect(revoke).to_be_visible(timeout=10000)
            revoke.focus()
            page.keyboard.press("Enter")
            confirm = page.locator('[data-control="revoke-confirm"]')
            expect(confirm).to_be_visible()
            active = focus_info(page)
            assert active.get("controlAction") == "revoke-cancel", (
                f"[{label}] revoke confirm did not focus cancel: {active}"
            )
            assert_focus_visible(active, f"{label}-confirm")
            screenshot(page, "desktop-1440x900-light-confirm-focus.png")
            page.keyboard.press("Escape")
            expect(confirm).to_have_count(0)

            seed_workspace_fixture(page)
            navigate_desktop(page, "workspace")
            wait_workspace_ready(page)
            expect(page.locator('[data-workspace-root="ws-sw0073"]')).to_contain_text("Active")
            expect(page.locator('[data-workspace-root="ws-sw0073"]')).to_contain_text("Read, Write, Execute")
            page.locator('[data-workspace-field="write-path"]').fill("notes/a11y.txt")
            page.locator('[data-workspace-field="write-content"]').fill("hello accessibility")
            review_write = page.locator('[data-workspace-action="review-write"]')
            review_write.focus()
            page.keyboard.press("Enter")
            write_confirm = page.locator('[data-workspace="confirm-write"]')
            expect(write_confirm).to_be_visible()
            active = focus_info(page)
            assert active.get("workspaceAction") == "cancel-write", (
                f"[{label}] write confirm did not focus cancel: {active}"
            )
            assert_focus_visible(active, f"{label}-write-confirm")
            page.keyboard.press("Escape")
            expect(write_confirm).to_have_count(0)
            assert_no_horizontal_overflow(page, label)
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def desktop_dark_and_zh_workspace():
        label = "desktop-dark"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "dark", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            goto(page, "dark", layout="desktop")
            wait_owner(page)
            navigate_desktop(page, "control")
            wait_control_ready(page)
            assert page.evaluate("document.documentElement.classList.contains('dark')")
            assert_landmarks(page, label, require_nav=True)
            assert_accessible_names(page, label)
            assert_no_horizontal_overflow(page, label)
            screenshot(page, "desktop-1440x900-dark-control.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "desktop-zh-CN"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            goto(page, "light", layout="desktop", lang="zh-CN")
            wait_owner(page)
            assert page.evaluate("document.documentElement.lang") == "zh-CN"
            navigate_desktop(page, "control")
            wait_control_ready(page)
            expect(page.locator("h1")).to_have_text("控制中心")
            navigate_desktop(page, "workspace")
            wait_workspace_ready(page)
            expect(page.locator("h1")).to_have_text("工作区")
            root = page.locator('[data-workspace-root="ws-sw0073"]')
            expect(root).to_contain_text("可用")
            expect(root).to_contain_text("读取, 写入, 执行")
            expect(page.locator("[data-workspace-grant]").first).to_contain_text("读取, 写入")
            assert_accessible_names(page, label)
            assert_no_horizontal_overflow(page, label)
            screenshot(page, "desktop-1440x900-light-zh-CN-workspace.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def reduced_and_forced_colors():
        label = "reduced-motion"
        context, page, errors, foreign, _ = open_case(
            browser,
            DESKTOP,
            "light",
            locale="en-US",
            reduced=True,
            storage_state=state_info["storage"],
        )
        try:
            goto(page, "light", layout="desktop")
            wait_owner(page)
            navigate_desktop(page, "control")
            wait_control_ready(page)
            m = page.evaluate(
                """() => {
                  const probe = (selector) => {
                    const el = document.querySelector(selector);
                    if (!el) return null;
                    const s = getComputedStyle(el);
                    return { animationName: s.animationName, transitionDuration: s.transitionDuration };
                  };
                  return {
                    reduced: matchMedia('(prefers-reduced-motion: reduce)').matches,
                    view: probe('.view-reveal'),
                    button: probe('button.shape-control'),
                  };
                }"""
            )
            assert m["reduced"], f"[{label}] reduced-motion emulation inactive"
            assert m["view"] is None or m["view"]["animationName"] == "none", f"[{label}] reveal animates: {m}"
            if m["button"] is not None:
                durations = m["button"]["transitionDuration"].replace(",", " ").split()
                assert all(part == "0s" for part in durations), f"[{label}] transition remains: {m['button']}"
            screenshot(page, "desktop-1440x900-light-reduced-motion.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "forced-colors"
        context, page, errors, foreign, _ = open_case(
            browser,
            DESKTOP,
            "light",
            locale="en-US",
            forced_colors="active",
            storage_state=state_info["storage"],
        )
        try:
            goto(page, "light", layout="desktop")
            wait_owner(page)
            navigate_desktop(page, "control")
            wait_control_ready(page)
            forced = page.evaluate("matchMedia('(forced-colors: active)').matches")
            assert forced, f"[{label}] forced-colors emulation inactive"
            shell_bg = page.evaluate(
                "getComputedStyle(document.querySelector('.workstation-shell')).backgroundImage"
            )
            assert shell_bg == "none", f"[{label}] ambient background remains in forced colors: {shell_bg}"
            page.locator("h1").first.click()
            page.keyboard.press("Tab")
            info = focus_info(page)
            assert_focus_visible(info, label)
            screenshot(page, "desktop-1440x900-light-forced-colors.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def mobile_touch_and_reflow():
        label = "mobile-light"
        context, page, errors, foreign, _ = open_case(
            browser, MOBILE, "light", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            goto(page, "light", layout="mobile")
            wait_owner(page)
            assert page.locator('[data-shell="mobile"]').count() == 1
            assert_landmarks(page, label, require_nav=True)
            assert_accessible_names(page, label)
            mobile_nav = nav_button_boxes(page, '[data-owner-nav="mobile"] button')
            assert len(mobile_nav) == 6, f"[{label}] expected six mobile nav targets: {len(mobile_nav)}"
            assert all(
                box["width"] + 0.5 >= 44 and box["height"] + 0.5 >= 44
                for box in mobile_nav
            ), f"[{label}] bottom nav touch target below 44px: {mobile_nav}"
            more = page.locator('[data-mobile-more="trigger"]').bounding_box()
            assert more is not None and more["width"] + 0.5 >= 44 and more["height"] + 0.5 >= 44, (
                f"[{label}] mobile overflow trigger below 44px: {more}"
            )
            assert_touch_targets(page, label)
            navigate_mobile_more(page, "workspace", "en")
            wait_workspace_settled(page)
            assert_touch_targets(page, f"{label}-workspace")
            assert_no_horizontal_overflow(page, f"{label}-workspace")
            screenshot(page, "mobile-390x844-light-workspace.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "mobile-dark"
        context, page, errors, foreign, _ = open_case(
            browser, MOBILE, "dark", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            goto(page, "dark", layout="mobile")
            wait_owner(page)
            page.locator('[data-owner-nav="mobile"] [data-nav-item="control"]').click()
            wait_mode(page, "control")
            wait_control_ready(page)
            assert page.evaluate("document.documentElement.classList.contains('dark')")
            assert_accessible_names(page, label)
            assert_no_horizontal_overflow(page, label)
            screenshot(page, "mobile-390x844-dark-control.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "mobile-zh"
        context, page, errors, foreign, _ = open_case(
            browser, MOBILE, "light", locale="zh-CN", storage_state=state_info["storage"]
        )
        try:
            goto(page, "light", layout="mobile")
            wait_owner(page)
            assert page.evaluate("document.documentElement.lang") == "zh-CN"
            page.locator('[data-owner-nav="mobile"] [data-nav-item="control"]').click()
            wait_mode(page, "control")
            wait_control_ready(page)
            expect(page.locator("h1")).to_have_text("控制中心")
            navigate_mobile_more(page, "workspace", "zh-CN")
            wait_workspace_settled(page)
            expect(page.locator("h1")).to_have_text("工作区")
            expect(page.locator('[data-workspace-root="ws-sw0073"]')).to_contain_text("可用")
            assert_touch_targets(page, label)
            assert_no_horizontal_overflow(page, label)
            screenshot(page, "mobile-390x844-light-zh-CN-workspace.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "reflow-320"
        context, page, errors, foreign, _ = open_case(
            browser, NARROW, "light", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            # No layout query: the client picks mobile from the 320px viewport.
            goto(page, "light")
            wait_owner(page)
            assert page.evaluate("document.documentElement.dataset.layout") == "mobile"
            assert page.locator('[data-shell="mobile"]').count() == 1
            assert_no_horizontal_overflow(page, label)
            assert_accessible_names(page, label)
            nav_boxes = nav_button_boxes(page, '[data-owner-nav="mobile"] button')
            assert len(nav_boxes) == 6
            for box in nav_boxes:
                assert box["width"] + 0.5 >= 44 and box["height"] + 0.5 >= 44, f"[{label}] nav target: {box}"
                assert box["left"] >= -TOLERANCE and box["right"] <= 320 + TOLERANCE, f"[{label}] nav clipped: {box}"
            page.locator('[data-owner-nav="mobile"] [data-nav-item="control"]').click()
            wait_mode(page, "control")
            wait_control_ready(page)
            assert_no_horizontal_overflow(page, label)
            assert_secondary_controls_in_viewport(page, label)
            assert_touch_targets(page, label)
            screenshot(page, "mobile-320x640-light-reflow-400.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

        label = "zoom-200"
        context, page, errors, foreign, _ = open_case(
            browser, DESKTOP, "light", locale="en-US", storage_state=state_info["storage"]
        )
        try:
            # Simulated 200% browser zoom = half CSS viewport; resize while open
            # must switch from desktop to the independent mobile layout.
            goto(page, "light")
            wait_owner(page)
            assert page.locator('[data-shell="desktop"]').count() == 1
            page.set_viewport_size({"width": ZOOM["width"], "height": ZOOM["height"]})
            page.wait_for_selector('[data-shell="mobile"]', timeout=10000)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            assert page.evaluate("document.documentElement.dataset.layout") == "mobile"
            assert_no_horizontal_overflow(page, label)
            assert_touch_targets(page, label)
            screenshot(page, "desktop-640x512-light-zoom-200.png")
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def performance_and_soak():
        label = "performance"
        context, page, errors, foreign, requests = open_case(
            browser,
            DESKTOP,
            "light",
            locale="en-US",
            storage_state=state_info["storage"],
            init_script=INIT_TRACKING,
        )
        try:
            goto(page, "light", layout="desktop")
            wait_owner(page)
            expect(page.locator('[data-chat="conversation"] form textarea')).to_be_visible(timeout=15000)
            navigation = page.evaluate(
                """() => {
                  const entries = performance.getEntriesByType('navigation');
                  const entry = entries[0];
                  return {
                    duration: entry ? entry.duration : 0,
                    domContentLoaded: entry ? entry.domContentLoadedEventEnd : 0,
                  };
                }"""
            )
            assert navigation["duration"] <= BUDGETS["browser"]["initialLoadMs"], (
                f"[{label}] initial load {navigation['duration']:.0f} ms exceeds budget"
            )
            initial_api = sum(1 for item in requests if item["path"].startswith("/api/"))
            assert initial_api <= BUDGETS["browser"]["initialApiRequests"], (
                f"[{label}] initial API requests {initial_api} exceed budget"
            )
            initial_nodes = page.evaluate("document.getElementsByTagName('*').length")
            assert initial_nodes <= BUDGETS["browser"]["initialDomNodes"], (
                f"[{label}] initial DOM nodes {initial_nodes} exceed budget"
            )
            initial_listeners = page.evaluate("window.__sw073.activeListeners()")
            initial_intervals = page.evaluate("window.__sw073.activeIntervals()")

            sections = [
                "control",
                "memory",
                "profile",
                "cognition",
                "mind",
                "prompts",
                "skills",
                "plugins",
                "radar",
                "world",
                "evolution",
                "tasks",
                "tools",
                "inbox",
                "workspace",
                "chat",
            ]
            view_request_counts: dict[str, int] = {}
            peak_nodes = initial_nodes
            for section in sections:
                before = len(requests)
                navigate_desktop(page, section)
                page.wait_for_timeout(350)
                api_delta = sum(
                    1 for item in requests[before:] if item["path"].startswith("/api/")
                )
                view_request_counts[section] = api_delta
                assert api_delta <= BUDGETS["browser"]["viewSwitchApiRequests"], (
                    f"[{label}] {section} issued {api_delta} API requests"
                )
                assert page.locator("h1").count() >= 1 and page.locator("main").count() == 1, (
                    f"[{label}] {section} lost landmarks/heading"
                )
                assert_accessible_names(page, f"{label}-{section}")
                nodes = page.evaluate("document.getElementsByTagName('*').length")
                peak_nodes = max(peak_nodes, nodes)
                assert nodes <= BUDGETS["browser"]["maxDomNodes"], (
                    f"[{label}] {section} DOM nodes {nodes} exceed budget"
                )
                assert_no_horizontal_overflow(page, f"{label}-{section}")

            cycle_nodes = []
            for cycle in range(BUDGETS["soak"]["viewCycles"]):
                for section in ("memory", "inbox", "radar", "workspace", "chat", "control"):
                    navigate_desktop(page, section)
                    page.wait_for_timeout(120)
                nodes = page.evaluate("document.getElementsByTagName('*').length")
                cycle_nodes.append(nodes)
                assert nodes <= BUDGETS["browser"]["maxDomNodes"], (
                    f"[{label}] cycle {cycle} DOM nodes {nodes} exceed budget"
                )
            dom_growth = max(0, cycle_nodes[-1] - cycle_nodes[0])
            assert dom_growth <= BUDGETS["browser"]["domNodeGrowthAfterCycles"], (
                f"[{label}] DOM grew by {dom_growth} nodes across view cycles: {cycle_nodes}"
            )
            final_listeners = page.evaluate("window.__sw073.activeListeners()")
            final_intervals = page.evaluate("window.__sw073.activeIntervals()")
            listener_growth = max(0, final_listeners - initial_listeners)
            interval_growth = max(0, final_intervals - initial_intervals)
            assert listener_growth <= BUDGETS["browser"]["activeListenerGrowth"], (
                f"[{label}] tracked window/document listeners grew by {listener_growth}"
            )
            assert interval_growth <= BUDGETS["browser"]["activeIntervalGrowth"], (
                f"[{label}] active intervals grew by {interval_growth}"
            )
            assert_no_horizontal_overflow(page, label)
            assert_clean(errors, foreign, label)
            metrics = {
                "initialLoadMs": round(navigation["duration"], 1),
                "domContentLoadedMs": round(navigation["domContentLoaded"], 1),
                "initialApiRequests": initial_api,
                "viewSwitchApiRequests": view_request_counts,
                "initialDomNodes": initial_nodes,
                "peakDomNodes": peak_nodes,
                "cycleDomNodes": cycle_nodes,
                "domNodeGrowthAfterCycles": dom_growth,
                "listenerGrowth": listener_growth,
                "intervalGrowth": interval_growth,
            }
            print(f"SW-0073 metrics: {json.dumps(metrics, sort_keys=True)}")
        finally:
            context.close()

    wrap("locale-and-setup", locale_and_setup)
    if "storage" in state_info:
        wrap("login-keyboard", login_keyboard_and_errors)
        wrap("desktop-owner-a11y", desktop_owner_accessibility_and_confirm)
        wrap("desktop-dark-zh", desktop_dark_and_zh_workspace)
        wrap("reduced-forced-colors", reduced_and_forced_colors)
        wrap("mobile-reflow", mobile_touch_and_reflow)
        wrap("performance-soak", performance_and_soak)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", default="browser")
    args = parser.parse_args()
    if args.phase != "browser":
        print(f"Unsupported phase: {args.phase}", file=sys.stderr)
        return 2
    failures: list[str] = []
    with sync_playwright() as playwright:
        try:
            browser = playwright.chromium.launch(headless=True)
        except Exception:
            candidates = [
                os.environ.get("SW0073_BROWSER_EXECUTABLE", ""),
                r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            ]
            executable = next((item for item in candidates if item and Path(item).exists()), None)
            if executable is None:
                raise
            browser = playwright.chromium.launch(headless=True, executable_path=executable)
        try:
            phase_browser(browser, failures)
        finally:
            browser.close()
    if failures:
        for failure in failures:
            print(f"FAIL  {failure}", file=sys.stderr)
        return 1
    count = len(list(SCREENSHOTS.glob("*.png"))) if SCREENSHOTS.exists() else 0
    print(f"PASS  SW-0073 browser checks passed ({count} bounded screenshots).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
