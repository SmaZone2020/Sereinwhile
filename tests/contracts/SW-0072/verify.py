#!/usr/bin/env python3
"""SW-0072 real-Host browser verification for communication policy/local
notifications, richer Radar controls and workspace operations.

Covers desktop/mobile light/dark/reduced-motion/zh-CN, 320/390 overflow,
keyboard focus, confirmations, error/empty states and bounded screenshots.
Loopback URLs only.
"""

import argparse
import json
import os
import sys
import time
import uuid
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0072_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0072_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0072_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0072_CREDENTIAL", "")
OWNER = os.environ.get("SW0072_OWNER", "owner-sw0072")
WORKSPACE_ROOT = os.environ.get("SW0072_WORKSPACE_ROOT", "")
TOLERANCE = 1.0
FORBIDDEN_SECRETS = [value for value in (CREDENTIAL, SETUP_CODE) if value]
REQUEST_FORBIDDEN_KEYS = {"ownerUserId", "secretKeyName", "endpoint", "price"}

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


def open_case(
    browser,
    profile: dict,
    theme: str,
    *,
    locale: str = "en-US",
    reduced: bool = False,
    storage_state: dict | None = None,
):
    mobile = profile["layout"] == "mobile"
    context = browser.new_context(
        viewport={"width": profile["width"], "height": profile["height"]},
        is_mobile=mobile,
        has_touch=mobile,
        color_scheme=theme,
        reduced_motion="reduce" if reduced else "no-preference",
        locale=locale,
        storage_state=storage_state,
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
        requests.append({"method": request.method, "url": url, "body": body})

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


def goto(page, profile: dict, theme: str, lang: str | None = None) -> None:
    query = {"layout": profile["layout"], "theme": theme}
    if lang is not None:
        query["lang"] = lang
    page.goto(f"{BASE_URL}?{urlencode(query)}", wait_until="load")
    page.evaluate("() => document.fonts.ready.then(() => true)")


def wait_setup(page, step: str) -> None:
    page.wait_for_selector(
        f'[data-setup="wizard"][data-setup-step="{step}"]', timeout=15000
    )


def wait_owner(page) -> None:
    page.wait_for_selector("[data-owner-nav]", timeout=15000)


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


def navigate(page, item: str, profile: dict | None = None) -> None:
    if profile is not None and profile["layout"] == "mobile":
        more = page.locator('[data-owner-nav="mobile"] [data-nav-item="account"]')
        assert more.count() == 1, "mobile account nav missing"
        page.locator('[data-mobile-more="trigger"]').click()
        labels = page.locator('[role="menuitemradio"]').all_inner_texts()
        assert labels, "mobile overflow menu did not open"
        page.locator('[role="menuitemradio"]').filter(has_text=item).first.click()
        return
    page.locator(f'[data-owner-nav="desktop"] [data-nav-item="{item}"]').first.click()


def mobile_label_for(section: str) -> str:
    return {
        "inbox": "Inbox",
        "radar": "Radar",
        "workspace": "Workspace",
    }[section]


def wait_until(predicate, timeout: float = 15.0, label: str = "condition") -> None:
    deadline = time.time() + timeout
    last = None
    while time.time() < deadline:
        try:
            if predicate():
                return
        except Exception as exc:
            last = exc
        time.sleep(0.05)
    raise AssertionError(f"Timed out waiting for {label}: {last}")


def screenshot(page, name: str) -> None:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(SCREENSHOTS / name), animations="disabled", caret="hide")


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def assert_body_integrity(requests: list[dict], label: str) -> None:
    for item in requests:
        path = urlparse(item["url"]).path
        body = item["body"]
        if not body:
            continue
        for forbidden in FORBIDDEN_SECRETS:
            assert forbidden not in body, f"[{label}] secret leaked in request {path}"
        try:
            parsed = json.loads(body)
        except Exception:
            parsed = None
        if isinstance(parsed, dict):
            for key in REQUEST_FORBIDDEN_KEYS:
                assert key not in parsed, f"[{label}] request {path} sent forbidden field {key}"


def focus_visible_ok(page) -> bool:
    return bool(
        page.evaluate(
            """() => {
              const el = document.activeElement;
              if (!el) return false;
              const s = getComputedStyle(el);
              return el.matches(':focus-visible') && s.outlineStyle === 'solid' && s.outlineWidth === '2px';
            }"""
        )
    )


def tab_to_focus_visible(page, limit: int = 60) -> bool:
    page.locator("h1").first.click()
    for _ in range(limit):
        page.keyboard.press("Tab")
        if focus_visible_ok(page):
            return True
    return False


METRICS_JS = """
(cardSelector) => {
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
      outlineStyle: s.outlineStyle,
      outlineWidth: s.outlineWidth,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
    };
  };
  const navButtons = [...document.querySelectorAll('[data-owner-nav="mobile"] button')].map((el) => {
    const r = el.getBoundingClientRect();
    return { height: r.height, width: r.width };
  });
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
    card: style(cardSelector),
    cardRect: rect(cardSelector),
    button: style('button.shape-control'),
    reveal: style('.view-reveal'),
    mobileNav: rect('[data-owner-nav="mobile"]'),
    mobileMore: rect('[data-mobile-more="trigger"]'),
    navButtons,
  };
}
"""


def metrics(page, card_selector: str) -> dict:
    return page.evaluate(METRICS_JS, card_selector)


def assert_layout(m: dict, theme: str, reduced: bool, label: str, *, mobile: bool) -> None:
    assert m["dark"] == (theme == "dark"), f"[{label}] theme class mismatch"
    assert m["reduced"] == reduced, f"[{label}] reduced-motion media mismatch"
    assert "vivo Sans" in m["bodyFamily"], f"[{label}] vivo Sans is not the body font"
    assert m["fonts"]["body"], f"[{label}] vivo Sans is unavailable"
    assert m["fonts"]["heading"], f"[{label}] Source Han Serif SC is unavailable"
    assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
        f"[{label}] horizontal overflow: {m['documentWidth']} > {m['documentClientWidth']}"
    )
    assert m["shell"] is not None, f"[{label}] app shell missing"
    assert m["shell"]["height"] <= m["viewport"]["height"] + TOLERANCE, (
        f"[{label}] shell taller than viewport"
    )
    assert m["shell"]["width"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] shell wider than viewport"
    )
    assert m["heading"] is not None and m["heading"]["height"] > 0, f"[{label}] heading missing"
    assert m["card"] is not None and m["card"]["borderRadius"] in {"20px", "24px"}, (
        f"[{label}] superellipse card radius {m['card']}"
    )
    assert m["cardRect"]["width"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] card wider than viewport"
    )
    if m["button"] is not None:
        assert m["button"]["borderRadius"] == "12px", (
            f"[{label}] button radius {m['button']['borderRadius']}"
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
    if mobile:
        assert m["mobileNav"] is not None, f"[{label}] mobile bottom nav missing"
        assert m["mobileMore"] is not None, f"[{label}] mobile overflow trigger missing"
        assert len(m["navButtons"]) == 6, f"[{label}] expected six mobile bottom-nav targets, got {len(m['navButtons'])}"
        assert all(button["height"] >= 44 for button in m["navButtons"]), (
            f"[{label}] mobile bottom-nav target below 44px: {m['navButtons']}"
        )


def api_eval(page, script: str, arg=None):
    if arg is None:
        return page.evaluate(script)
    return page.evaluate(script, arg)


def get_agent(page) -> dict:
    agents = page.evaluate("async () => (await (await fetch('/api/roster')).json()).agents")
    assert len(agents) >= 1, "expected at least one Agent"
    return agents[0]


def wait_inbox_settled(page) -> None:
    page.wait_for_selector('[data-inbox="view"]', timeout=15000)
    page.wait_for_selector('[data-communication="policy"]', timeout=15000)
    wait_until(
        lambda: page.locator('[data-communication="policy-loading"]').count() == 0
        and page.locator('[data-communication="notifications-loading"]').count() == 0,
        label="inbox communication settled",
    )


def wait_radar_settled(page) -> None:
    page.wait_for_selector('[data-radar="view"]', timeout=15000)
    wait_until(
        lambda: page.locator('[data-radar="topics-loading"]').count() == 0
        and page.locator('[data-radar="sources"]').count() == 1,
        label="radar settled",
    )


def wait_workspace_settled(page) -> None:
    page.wait_for_selector('[data-workspace="view"]', timeout=15000)
    wait_until(
        lambda: page.locator('[data-workspace="roots-loading"]').count() == 0
        and page.locator('[data-workspace="grants-loading"]').count() == 0
        and page.locator('[data-workspace="commands-loading"]').count() == 0,
        label="workspace settled",
    )


def phase_browser(browser, failures: list[str]) -> None:
    state_info: dict = {}

    def wrap(label, fn):
        try:
            fn()
        except Exception as exc:
            failures.append(f"[{label}] {exc}")

    def primary_flow():
        label = "primary-desktop"
        context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
        try:
            goto(page, DESKTOP, "light")
            complete_setup(page)
            boundary_start = len(requests)
            agent = get_agent(page)
            agent_id = agent["agentId"]
            state_info["agent_id"] = agent_id

            # ---- Inbox communication policy + local notifications ----
            navigate(page, "inbox")
            wait_inbox_settled(page)
            panel = page.locator('[data-communication="policy"]')
            expect(panel).to_contain_text("off by default")
            expect(page.locator('[data-communication="policy-version"]')).to_contain_text("Version 0")
            expect(page.locator('[data-communication="notifications-empty"]')).to_be_visible()
            screenshot(page, "desktop-1440x900-light-inbox-policy-default.png")

            # Validation errors: client quiet-hours check and server time-zone validation.
            page.locator('[data-communication-field="quiet-start"]').fill("22:00")
            page.locator('[data-communication-action="review-policy"]').click()
            expect(panel).to_contain_text("both quiet-hour")
            page.locator('[data-communication-field="quiet-start"]').fill("")
            page.locator('[data-communication-field="time-zone"]').fill("Bad/Zone")
            page.locator('[data-communication-action="review-policy"]').click()
            expect(page.locator('[data-communication="confirm"]')).to_be_visible()
            page.locator('[data-communication-action="confirm-policy"]').click()
            expect(page.locator('[data-communication="policy-save-error"]')).to_have_attribute(
                "data-error-code", "InvalidRequest", timeout=10000
            )
            page.locator('[data-communication-field="time-zone"]').fill("UTC")

            # Policy change confirmation, cancel, then confirm.
            page.locator('[data-communication-control="proactive"] [role="switch"]').click()
            page.locator('[data-communication-field="muted-topics"]').fill("noise")
            page.locator('[data-communication-action="review-policy"]').click()
            expect(page.locator('[data-communication="confirm"]')).to_be_visible()
            page.locator('[data-communication-action="cancel-policy"]').click()
            expect(page.locator('[data-communication="confirm"]')).to_have_count(0)
            page.locator('[data-communication-action="review-policy"]').click()
            expect(page.locator('[data-communication="confirm"]')).to_contain_text("Confirm")
            page.locator('[data-communication-action="confirm-policy"]').click()
            expect(page.locator('[data-communication="policy-notice"]')).to_contain_text("saved", timeout=10000)
            expect(page.locator('[data-communication="policy-version"]')).to_contain_text("Version 1")
            saved = api_eval(page, f"async () => (await fetch('/api/agents/{agent_id}/communication/policy')).json()")
            assert saved["proactiveEnabled"] is True and saved["version"] == 1, f"policy not saved: {saved}"

            # Version conflict error from an external update followed by refresh.
            api_eval(
                page,
                """async (agentId) => {
                  const r = await fetch(`/api/agents/${agentId}/communication/policy`, {
                    method: 'PUT', headers: {'content-type': 'application/json'},
                    body: JSON.stringify({
                      expectedVersion: 1, proactiveEnabled: true, timeZone: 'UTC',
                      quietStart: null, quietEnd: null, dailyLimit: 5,
                      minimumIntervalMinutes: 0, minimumValue: 0.55,
                      allowedChannels: ['local-inbox'], mutedTopics: ['noise']
                    })
                  });
                  return r.status;
                }""",
                agent_id,
            )
            page.locator('[data-communication-field="daily-limit"]').fill("4")
            page.locator('[data-communication-action="review-policy"]').click()
            page.locator('[data-communication-action="confirm-policy"]').click()
            expect(page.locator('[data-communication="policy-save-error"]')).to_have_attribute(
                "data-error-code", "VersionConflict", timeout=10000
            )
            screenshot(page, "desktop-1440x900-light-inbox-policy-conflict.png")
            page.locator('[data-communication-action="refresh-policy"]').click()
            wait_until(
                lambda: "Version 2" in page.locator('[data-communication="policy-version"]').inner_text(),
                label="policy refresh version 2",
            )

            # Seed an eligible local notification through the owner API and review it.
            seeded = api_eval(
                page,
                """async (agentId) => {
                  const now = Date.now();
                  const r = await fetch(`/api/agents/${agentId}/communication/evaluate`, {
                    method: 'POST', headers: {'content-type': 'application/json'},
                    body: JSON.stringify({
                      kind: 'Discovery', title: 'SW0072 UI local notification',
                      body: 'Local notification body for UI verification.',
                      evidenceRefs: ['https://evidence.example/ui'], topic: 'radar',
                      dedupeKey: 'ui-notification-' + now,
                      createdAt: new Date(now - 60000).toISOString(),
                      expiresAt: new Date(now + 3600000).toISOString(),
                      score: { relevance: 1, novelty: 1, importance: 1, actionability: 1,
                               timeliness: 1, confidence: 1, interruption: 0, redundancy: 0 },
                      channel: 'local-inbox'
                    })
                  });
                  return { status: r.status, body: await r.json() };
                }""",
                agent_id,
            )
            assert seeded["status"] == 200 and seeded["body"]["decision"] == "Send", f"seed evaluate failed: {seeded}"
            page.locator('[data-communication-action="refresh-notifications"]').click()
            item = page.locator('[data-communication-notification]')
            expect(item).to_have_count(1)
            expect(item).to_contain_text("SW0072 UI local notification")
            expect(item).to_contain_text("local-inbox")
            expect(item).to_contain_text("Delivered")
            page.locator('[data-communication-action="mark-read"]').click()
            expect(page.locator('[data-communication="notification-notice"]')).to_contain_text("read", timeout=10000)
            expect(item).to_have_attribute("data-notification-status", "Read")
            screenshot(page, "desktop-1440x900-light-inbox-notification.png")

            # ---- Radar richer source/search and per-topic controls ----
            navigate(page, "radar")
            wait_radar_settled(page)
            expect(page.locator('[data-radar="no-network-note"]')).to_contain_text("browser never fetches")
            expect(page.locator('[data-radar="sources-list"]')).to_contain_text("feed-0")
            expect(page.locator('[data-radar="topics-empty"]')).to_be_visible()
            # Validation error for invalid source id.
            page.locator('[data-radar-field="question"]').fill("UI radar topic")
            page.locator('[data-radar-field="source-ids"]').fill("bad id!")
            page.locator('[data-radar-action="create"]').click()
            expect(page.locator('[data-radar="create"]')).to_contain_text("source ids")
            page.locator('[data-radar-field="source-ids"]').fill("feed-0")
            page.locator('[data-radar-field="search-terms"]').fill("needle")
            page.locator('[data-radar-field="max-sources"]').fill("2")
            page.locator('[data-radar-field="max-discoveries"]').fill("5")
            page.locator('[data-radar-action="create-opt-in"]').click()
            expect(page.locator('[data-radar="create-opt-in-note"]')).to_contain_text("Opted in")
            page.locator('[data-radar-action="create"]').click()
            expect(page.locator('[data-radar="form-notice"]')).to_contain_text("created", timeout=10000)
            topic_item = page.locator("[data-radar-topic]").first
            expect(topic_item).to_contain_text("UI radar topic")
            expect(topic_item).to_contain_text("feed-0")
            expect(topic_item).to_contain_text("needle")
            expect(topic_item.locator('[data-radar="topic-version"]')).to_contain_text("Version 1")
            screenshot(page, "desktop-1440x900-light-radar-topic.png")

            # Edit controls with optimistic version, then opt-in pause.
            topic_item.locator('[data-radar-action="edit-topic"]').click()
            edit_form = topic_item.locator('[data-radar="edit-form"]')
            expect(edit_form).to_be_visible()
            edit_form.locator('[data-radar-edit-field="search-terms"]').fill("updated needle")
            edit_form.locator('[data-radar-edit-field="max-discoveries"]').fill("8")
            edit_form.locator('[data-radar-action="save-edit"]').click()
            expect(page.locator('[data-radar="topics-notice"]')).to_contain_text("updated", timeout=10000)
            expect(topic_item).to_contain_text("updated needle")
            expect(topic_item.locator('[data-radar="topic-version"]')).to_contain_text("Version 2")
            topic_item.locator('[data-radar-action="toggle-opt-in"]').click()
            expect(page.locator('[data-radar="topics-notice"]')).to_contain_text("paused", timeout=10000)
            expect(topic_item.locator('[data-radar="topic-status"]')).to_contain_text("Paused")
            expect(topic_item.locator('[data-radar="topic-version"]')).to_contain_text("Version 3")
            screenshot(page, "desktop-1440x900-light-radar-edited.png")

            # ---- Workspace roots/grants/files/write/execute ----
            navigate(page, "workspace")
            wait_workspace_settled(page)
            expect(page.locator('[data-workspace="roots-empty"]')).to_be_visible()
            expect(page.locator('[data-workspace="grants-empty"]')).to_be_visible()
            expect(page.locator('[data-workspace="selected-grant"]')).to_contain_text("Select or issue")
            expect(page.locator('[data-workspace="commands"]')).to_contain_text("echo-ok")

            page.locator('[data-workspace-field="root-workspace-id"]').fill("ws-ui")
            page.locator('[data-workspace-field="root-path"]').fill(WORKSPACE_ROOT)
            page.locator('[data-workspace-field="root-prefixes"]').fill("notes")
            page.locator('[data-workspace-field="root-operations"]').fill("Read, Write, Execute")
            page.locator('[data-workspace-action="register-root"]').last.click()
            expect(page.locator('[data-workspace="root-notice"]')).to_contain_text("registered", timeout=10000)
            expect(page.locator('[data-workspace-root="ws-ui"]')).to_contain_text("ws-ui")

            page.locator('[data-workspace-field="grant-workspace-id"]').fill("ws-ui")
            page.locator('[data-workspace-field="grant-prefixes"]').fill("notes")
            page.locator('[data-workspace-field="grant-operations"]').fill("Read, Write, Execute")
            page.locator('[data-workspace-action="issue-grant"]').last.click()
            expect(page.locator('[data-workspace="grant-notice"]')).to_contain_text("issued", timeout=10000)
            grant_item = page.locator("[data-workspace-grant]").first
            expect(grant_item).to_contain_text("notes")
            grant_id = grant_item.get_attribute("data-workspace-grant")
            assert grant_id, "issued grant id missing"
            expect(page.locator('[data-workspace="selected-grant"]')).to_contain_text("ws-ui")

            # Path validation error state.
            page.locator('[data-workspace-field="browse-path"]').fill("../escape")
            page.locator('[data-workspace-action="list"]').click()
            expect(page.locator('[data-workspace="op-error"]')).to_have_attribute(
                "data-error-code", "InvalidRequest"
            )
            page.locator('[data-workspace-field="browse-path"]').fill("notes")
            page.locator('[data-workspace-action="list"]').click()
            expect(page.locator('[data-workspace="list-result"]')).to_be_visible()
            expect(page.locator('[data-workspace="entries"]')).to_contain_text("seed.txt")
            screenshot(page, "desktop-1440x900-light-workspace-empty-state.png")

            # Write with confirmation.
            page.locator('[data-workspace-field="write-path"]').fill("notes/ui-widget.txt")
            page.locator('[data-workspace-field="write-content"]').fill("hello sw0072 ui")
            page.locator('[data-workspace-action="review-write"]').click()
            expect(page.locator('[data-workspace="confirm-write"]')).to_be_visible()
            page.locator('[data-workspace-action="confirm-write"]').click()
            expect(page.locator('[data-workspace="op-notice"]')).to_contain_text("written", timeout=10000)
            expect(page.locator('[data-workspace="write-result"]')).to_contain_text("Saved SHA-256")

            # List + read preview from the real file.
            page.locator('[data-workspace-field="browse-path"]').fill("notes")
            page.locator('[data-workspace-action="list"]').click()
            expect(page.locator('[data-workspace="entries"]')).to_contain_text("ui-widget.txt")
            page.locator('[data-workspace-entry="notes/ui-widget.txt"] [data-workspace-action="read-entry"]').click()
            expect(page.locator('[data-workspace="read-content"]')).to_contain_text("hello sw0072 ui")
            screenshot(page, "desktop-1440x900-light-workspace-files.png")

            # Execute with confirmation.
            page.locator('[data-workspace-field="execute-path"]').fill("notes")
            page.locator('[data-workspace-field="execute-command"]').fill("echo-ok")
            page.locator('[data-workspace-field="execute-arguments"]').fill("alpha")
            page.locator('[data-workspace-action="review-execute"]').click()
            expect(page.locator('[data-workspace="confirm-execute"]')).to_be_visible()
            page.locator('[data-workspace-action="confirm-execute"]').click()
            expect(page.locator('[data-workspace="op-notice"]')).to_contain_text("finished", timeout=15000)
            expect(page.locator('[data-workspace="execute-stdout"]')).to_contain_text("args=alpha")
            expect(page.locator('[data-workspace="execute-exit-code"]')).to_have_text("0")

            # Read-only grant denied write (typed denial).
            page.locator('[data-workspace-field="grant-workspace-id"]').fill("ws-ui")
            page.locator('[data-workspace-field="grant-prefixes"]').fill("notes")
            page.locator('[data-workspace-field="grant-operations"]').fill("Read")
            page.locator('[data-workspace-action="issue-grant"]').last.click()
            expect(page.locator('[data-workspace="grant-notice"]')).to_contain_text("issued", timeout=10000)
            read_only_id = page.locator("[data-workspace-grant]").first.get_attribute("data-workspace-grant")
            page.locator('[data-workspace="selected-grant"]').click()
            page.locator(f'[data-workspace-action="select-grant"][data-grant-id="{read_only_id}"]').click()
            page.locator('[data-workspace-field="write-path"]').fill("notes/denied-ui.txt")
            page.locator('[data-workspace-field="write-content"]').fill("denied")
            page.locator('[data-workspace-action="review-write"]').click()
            page.locator('[data-workspace-action="confirm-write"]').click()
            expect(page.locator('[data-workspace="op-error"]')).to_have_attribute(
                "data-error-code", "DeniedOperation", timeout=10000
            )
            screenshot(page, "desktop-1440x900-light-workspace-denied.png")

            # Revoke grant and root with confirmations.
            page.locator(f'[data-workspace-action="revoke-grant"][data-grant-id="{grant_id}"]').click()
            expect(page.locator('[data-workspace="confirm-revoke-grant"]')).to_be_visible()
            page.locator('[data-workspace-action="confirm-revoke-grant"]').click()
            expect(page.locator('[data-workspace="grant-notice"]')).to_contain_text("revoked", timeout=10000)
            page.locator('[data-workspace-action="revoke-root"][data-workspace-id="ws-ui"]').click()
            expect(page.locator('[data-workspace="confirm-revoke-root"]')).to_be_visible()
            page.locator('[data-workspace-action="confirm-revoke-root"]').click()
            expect(page.locator('[data-workspace="root-notice"]')).to_contain_text("revoked", timeout=10000)
            expect(page.locator('[data-workspace-root="ws-ui"]')).to_have_attribute("data-root-revoked", "true")
            screenshot(page, "desktop-1440x900-light-workspace-revoked.png")

            # Keyboard focus on an official control.
            assert tab_to_focus_visible(page), "Tab did not reach a focus-visible control"
            assert_body_integrity(requests[boundary_start:], label)
            assert_no_forbidden(page, label)
            assert_clean(errors, foreign, label)
            state_info["storage"] = context.storage_state()
        finally:
            context.close()

    def assert_no_forbidden(page, label: str) -> None:
        text = page.locator("body").inner_text()
        for value in FORBIDDEN_SECRETS:
            assert value not in text, f"[{label}] exposed forbidden value in page"

    def mobile_overflow_and_bottom_nav():
        label = "mobile-nav"
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", storage_state=state_info["storage"]
        )
        try:
            goto(page, MOBILE, "light")
            wait_owner(page)
            page.locator('[data-mobile-more="trigger"]').click()
            labels = page.locator('[role="menuitemradio"]').all_inner_texts()
            for expected in ("Tasks", "Tools", "Inbox", "Radar", "Workspace"):
                assert any(expected in entry for entry in labels), f"mobile overflow missing {expected}: {labels}"
            page.locator('[role="menuitemradio"]').filter(has_text="Workspace").first.click()
            wait_workspace_settled(page)
            m = metrics(page, '[data-workspace="roots"]')
            assert_layout(m, "light", False, label, mobile=True)
            screenshot(page, "mobile-390x844-light-workspace.png")
            # Mobile overflow navigation to Inbox and Radar.
            navigate(page, "Inbox", MOBILE)
            wait_inbox_settled(page)
            screenshot(page, "mobile-390x844-light-inbox.png")
            navigate(page, "Radar", MOBILE)
            wait_radar_settled(page)
            screenshot(page, "mobile-390x844-light-radar.png")
            assert_body_integrity(requests, label)
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    def theme_and_locale_matrix():
        for name, profile, theme, locale, reduced, section, shot in [
            ("desktop-dark", DESKTOP, "dark", "en-US", False, "workspace", "desktop-1440x900-dark-workspace.png"),
            ("desktop-compact", DESKTOP_COMPACT, "light", "en-US", False, "radar", "desktop-1024x768-light-radar.png"),
            ("mobile-dark", MOBILE, "dark", "en-US", False, "workspace", "mobile-390x844-dark-workspace.png"),
            ("mobile-reduced", MOBILE, "light", "en-US", True, "inbox", "mobile-390x844-light-reduced-inbox.png"),
            ("mobile-narrow", MOBILE_NARROW, "light", "en-US", False, "workspace", "mobile-320x640-light-workspace.png"),
        ]:
            label = name
            context, page, errors, foreign, requests = open_case(
                browser,
                profile,
                theme,
                locale=locale,
                reduced=reduced,
                storage_state=state_info["storage"],
            )
            try:
                goto(page, profile, theme)
                wait_owner(page)
                if profile["layout"] == "mobile":
                    navigate(page, mobile_label_for(section), profile)
                else:
                    navigate(page, section)
                if section == "workspace":
                    wait_workspace_settled(page)
                    card_selector = '[data-workspace="roots"]'
                elif section == "radar":
                    wait_radar_settled(page)
                    card_selector = '[data-radar="topics-card"]'
                else:
                    wait_inbox_settled(page)
                    card_selector = '[data-communication="policy"]'
                page.wait_for_function(
                    """(selector) => {
                      const el = document.querySelector(selector);
                      return el !== null && el.getBoundingClientRect().width > 0;
                    }""",
                    arg=card_selector,
                )
                m = metrics(page, card_selector)
                assert_layout(m, theme, reduced, label, mobile=profile["layout"] == "mobile")
                screenshot(page, shot)
                assert_body_integrity(requests, label)
                assert_clean(errors, foreign, label)
            finally:
                context.close()

    def zh_cn_flow():
        label = "zh-cn"
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", locale="zh-CN", storage_state=state_info["storage"]
        )
        try:
            goto(page, MOBILE, "light", lang="zh-CN")
            wait_owner(page)
            navigate(page, "工作区", MOBILE)
            wait_workspace_settled(page)
            assert page.locator("h1").inner_text() == "工作区"
            expect(page.locator('[data-workspace="roots"]')).to_contain_text("工作区根目录")
            m = metrics(page, '[data-workspace="roots"]')
            assert_layout(m, "light", False, label, mobile=True)
            screenshot(page, "mobile-390x844-light-workspace-zh-CN.png")
            navigate(page, "收件箱", MOBILE)
            wait_inbox_settled(page)
            expect(page.locator('[data-communication="policy"]')).to_contain_text("沟通策略")
            screenshot(page, "mobile-390x844-light-inbox-zh-CN.png")
            assert_body_integrity(requests, label)
            assert_clean(errors, foreign, label)
        finally:
            context.close()

    wrap("primary-desktop", primary_flow)
    if "storage" in state_info:
        wrap("mobile-nav", mobile_overflow_and_bottom_nav)
        wrap("theme-locale-matrix", theme_and_locale_matrix)
        wrap("zh-CN", zh_cn_flow)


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
                os.environ.get("SW0072_BROWSER_EXECUTABLE", ""),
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
    print(f"PASS  SW-0072 browser checks passed ({count} bounded screenshots).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
