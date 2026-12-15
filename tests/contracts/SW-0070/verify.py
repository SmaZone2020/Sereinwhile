#!/usr/bin/env python3
"""SW-0070 real-Host browser verification for per-Agent autonomy controls.

Covers the official Switch controls for Dreaming/Cognitive/ModelCognition/Radar/
WorldWatch, default-off/all-autonomy-off copy, required provider/grant/budget
guidance, optimistic version save/conflict/error/loading, paused/revoked setting
storage and provider-pending handling, desktop/mobile light/dark, reduced
motion, zh-CN, keyboard focus and fresh screenshots. Uses loopback URLs only.
"""

import argparse
import json
import os
import subprocess
import sys
import time
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0070_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0070_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0070_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0070_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0070_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0070_SECRET_VALUE", "")
OWNER = os.environ.get("SW0070_OWNER", "owner-sw0070")
PG_BIN = os.environ.get("SW0070_PG_BIN", "")
PG_HOST = os.environ.get("SW0070_PG_HOST", "127.0.0.1")
PG_PORT = os.environ.get("SW0070_PG_PORT", "")
PG_DB = os.environ.get("SW0070_PG_DB", "sw0070_browser")
PG_USER = os.environ.get("SW0070_PG_USER", "")
PG_PASSWORD = os.environ.get("SW0070_PG_PASSWORD", "")
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
FORBIDDEN_SECRETS = [
    value
    for value in (SECRET_NAME, SECRET_VALUE, CREDENTIAL, SETUP_CODE)
    if value
]
REQUEST_FORBIDDEN_KEYS = {
    "ownerUserId",
    "secretKeyName",
    "endpoint",
    "price",
}
AUTONOMY_KEYS = (
    "dreaming",
    "cognitive",
    "modelCognition",
    "radar",
    "worldWatch",
    "toolCalling",
    "memoryExtraction",
)

DESKTOP = {"layout": "desktop", "width": 1440, "height": 900}
DESKTOP_COMPACT = {"layout": "desktop", "width": 1024, "height": 768}
MOBILE = {"layout": "mobile", "width": 390, "height": 844}
MOBILE_NARROW = {"layout": "mobile", "width": 320, "height": 640}


def psql(sql: str) -> str:
    env = dict(os.environ)
    env["PGPASSWORD"] = PG_PASSWORD
    result = subprocess.run(
        [
            PG_BIN,
            "-h",
            PG_HOST,
            "-p",
            PG_PORT,
            "-U",
            PG_USER,
            "-d",
            PG_DB,
            "-v",
            "ON_ERROR_STOP=1",
            "-X",
            "-q",
            "-t",
            "-A",
            "-c",
            sql,
        ],
        env=env,
        capture_output=True,
        text=True,
        timeout=30,
    )
    if result.returncode != 0:
        raise AssertionError(f"psql failed: {result.stderr.strip()}")
    return result.stdout.strip()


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
        requests.append({"method": request.method, "url": url, "body": body})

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


def navigate(page, item: str) -> None:
    page.locator(f'[data-owner-nav] [data-nav-item="{item}"]').first.click()


def wait_autonomy_settled(page) -> None:
    page.wait_for_selector('[data-cognition="view"]', timeout=15000)
    expect(page.locator('[data-cognition="refresh"]')).to_be_enabled(timeout=15000)
    page.wait_for_function(
        """() => {
          const loading = document.querySelector(
            '[data-cognition="loading"], [data-cognition="loops-loading"], [data-autonomy="loading"]'
          );
          return loading === null;
        }""",
        timeout=15000,
    )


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


def assert_no_forbidden(text: str, label: str) -> None:
    for value in FORBIDDEN_SECRETS:
        if value:
            assert value not in text, f"[{label}] exposed forbidden value '{value}'"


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
            if item["method"] == "PUT" and path.endswith("/autonomy"):
                assert set(parsed.keys()) == {"expectedVersion", "settings"}, (
                    f"[{label}] autonomy body keys: {sorted(parsed.keys())}"
                )
                assert isinstance(parsed["expectedVersion"], int)
                assert set(parsed["settings"].keys()) == set(AUTONOMY_KEYS)
                assert all(isinstance(value, bool) for value in parsed["settings"].values())


def get_roster(page) -> list[dict]:
    return page.evaluate(
        "async () => (await (await fetch('/api/roster')).json()).agents"
    )


def get_autonomy_api(page, agent_id: str) -> dict:
    return page.evaluate(
        """async (agentId) => {
          const r = await fetch(`/api/agents/${agentId}/autonomy`);
          return { status: r.status, body: await r.json() };
        }""",
        agent_id,
    )


def put_autonomy_api(page, agent_id: str, expected_version: int, settings: dict) -> dict:
    return page.evaluate(
        """async ({ agentId, expectedVersion, settings }) => {
          const r = await fetch(`/api/agents/${agentId}/autonomy`, {
            method: "PUT",
            headers: { "content-type": "application/json" },
            body: JSON.stringify({ expectedVersion, settings }),
          });
          return { status: r.status, body: await r.json() };
        }""",
        {"agentId": agent_id, "expectedVersion": expected_version, "settings": settings},
    )


def all_off(**overrides) -> dict:
    settings = {key: False for key in AUTONOMY_KEYS}
    settings.update(overrides)
    return settings


def management_agent(page, agent_id: str) -> dict:
    return page.evaluate(
        """async (agentId) => {
          const r = await fetch(`/api/management/agents/${agentId}`);
          return await r.json();
        }""",
        agent_id,
    )


def management_status(page, agent_id: str, action: str, command_id: str) -> dict:
    return page.evaluate(
        """async ({ agentId, action, commandId }) => {
          const detail = await (await fetch(`/api/management/agents/${agentId}`)).json();
          const r = await fetch(`/api/management/agents/${agentId}/${action}`, {
            method: "POST",
            headers: { "content-type": "application/json" },
            body: JSON.stringify({ commandId, expectedVersion: detail.version }),
          });
          return { status: r.status, body: await r.json() };
        }""",
        {"agentId": agent_id, "action": action, "commandId": command_id},
    )


def focus_info(page) -> dict:
    return page.evaluate(
        """() => {
          const el = document.activeElement;
          if (!el) return {};
          const s = getComputedStyle(el);
          const control = el.closest('[data-autonomy-control]');
          return {
            tag: el.tagName,
            role: el.getAttribute('role'),
            control: control ? control.getAttribute('data-autonomy-control') : null,
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
          };
        }"""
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
  const style = (selector) => {
    const el = document.querySelector(selector);
    if (!el) return null;
    const s = getComputedStyle(el);
    return {
      borderRadius: s.borderRadius,
      outlineStyle: s.outlineStyle,
      outlineWidth: s.outlineWidth,
      outlineColor: s.outlineColor,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
      backgroundColor: s.backgroundColor,
      color: s.color,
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
    card: style('[data-cognition="autonomy"]'),
    cardRect: rect('[data-cognition="autonomy"]'),
    button: style('button.shape-control'),
    switchRect: rect('[data-autonomy-control="dreaming"] [role="switch"]'),
    reveal: style('.view-reveal'),
    mobileNav: rect('[data-owner-nav="mobile"]'),
  };
}
"""


def metrics(page) -> dict:
    return page.evaluate(METRICS_JS)


def assert_layout(m: dict, theme: str, reduced: bool, label: str) -> None:
    assert m["dark"] == (theme == "dark"), f"[{label}] theme class mismatch"
    assert m["reduced"] == reduced, f"[{label}] reduced-motion media mismatch"
    assert "vivo Sans" in m["bodyFamily"], f"[{label}] vivo Sans is not the body font"
    assert m["fonts"]["body"], f"[{label}] vivo Sans is unavailable"
    assert m["fonts"]["heading"], f"[{label}] Source Han Serif SC is unavailable"
    assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
        f"[{label}] document overflows horizontally: {m['documentWidth']} > {m['documentClientWidth']}"
    )
    assert m["shell"] is not None, f"[{label}] app shell is missing"
    assert m["shell"]["height"] <= m["viewport"]["height"] + TOLERANCE, (
        f"[{label}] shell is taller than the viewport"
    )
    assert m["shell"]["width"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] shell is wider than the viewport"
    )
    assert m["heading"] is not None and m["heading"]["height"] > 0, f"[{label}] heading missing"
    assert m["card"] is not None and m["card"]["borderRadius"] in {"20px", "24px"}, (
        f"[{label}] superellipse card radius {m['card']}"
    )
    assert m["cardRect"]["width"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] autonomy card wider than viewport"
    )
    if m["button"] is not None:
        assert m["button"]["borderRadius"] == "12px", (
            f"[{label}] superellipse button radius {m['button']['borderRadius']}"
        )
    assert m["switchRect"] is not None and m["switchRect"]["width"] > 0, (
        f"[{label}] Switch is missing or collapsed"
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


def assert_default_autonomy(page) -> None:
    expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text(
        "off by default"
    )
    expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text(
        "Host opt-in"
    )
    for key in AUTONOMY_KEYS:
        control = page.locator(f'[data-autonomy-control="{key}"]')
        expect(control).to_have_attribute("data-autonomy-checked", "false")
        switch = control.locator('[role="switch"]')
        expect(switch).to_have_attribute("aria-checked", "false")
        expect(switch).to_be_enabled()
    for prereq in ("provider", "grant", "budget"):
        expect(page.locator(f'[data-prerequisite="{prereq}"]')).to_have_attribute(
            "data-ready", "true"
        )
    expect(page.locator('[data-autonomy="prerequisites"]')).to_have_attribute(
        "data-ready", "true"
    )
    expect(page.locator('[data-autonomy-action="save"]')).to_be_disabled()
    expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 0")


def open_cognition_desktop(page, profile, theme, lang=None) -> None:
    goto(page, profile, theme, lang)
    wait_owner(page)
    navigate(page, "cognition")
    wait_autonomy_settled(page)


def open_cognition_mobile(page, profile, theme, lang=None) -> None:
    goto(page, profile, theme, lang)
    wait_owner(page)
    page.locator('[data-owner-nav="mobile"] [data-nav-item="cognition"]').first.click()
    wait_autonomy_settled(page)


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
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            agents = get_roster(page)
            assert len(agents) == 1, f"expected one Agent, got {len(agents)}"
            agent_id = agents[0]["agentId"]

            navigate(page, "cognition")
            wait_autonomy_settled(page)
            assert page.locator("h1").inner_text() == "Cognition"
            expect(page.locator('[data-cognition="autonomy"]')).to_contain_text(
                "Per-Agent autonomy"
            )
            assert_default_autonomy(page)
            screenshot(page, "desktop-1440x900-light-cognition-default.png")

            # Keyboard focus ring and Space toggle on the official Switch.
            page.locator("h1").first.click()
            focused = False
            for _ in range(20):
                page.keyboard.press("Tab")
                info = focus_info(page)
                if info.get("role") == "switch" and info.get("control") == "dreaming":
                    focused = True
                    assert info.get("focusVisible"), f"switch focus not :focus-visible: {info}"
                    assert info.get("outlineStyle") == "solid", f"switch focus outline: {info}"
                    assert info.get("outlineWidth") == "2px", f"switch focus width: {info}"
                    break
            assert focused, "keyboard Tab did not reach the Dreaming Switch"
            page.keyboard.press("Space")
            expect(
                page.locator('[data-autonomy-control="dreaming"] [role="switch"]')
            ).to_have_attribute("aria-checked", "true")
            expect(page.locator('[data-autonomy="dirty"]')).to_be_visible()
            expect(page.locator('[data-autonomy-action="save"]')).to_be_enabled()

            before = len(requests)
            page.locator('[data-autonomy-action="save"]').click()
            expect(page.locator('[data-autonomy="notice"]')).to_contain_text(
                "saved", timeout=10000
            )
            expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 1")
            saved_request = requests[before:]
            assert any(
                item["method"] == "PUT"
                and urlparse(item["url"]).path == f"/api/agents/{agent_id}/autonomy"
                for item in saved_request
            ), "Save did not issue a real autonomy PUT"
            saved_state = get_autonomy_api(page, agent_id)
            assert saved_state["status"] == 200
            assert saved_state["body"]["version"] == 1
            assert saved_state["body"]["settings"] == all_off(dreaming=True)
            audit = page.evaluate(
                "async () => await (await fetch('/api/management/audit?category=management&limit=50')).json()"
            )
            assert any(
                event["action"] == "autonomy.update"
                and event["outcome"] == "Succeeded"
                and event["agentId"] == agent_id
                for event in audit["events"]
            ), "successful autonomy save was not audited"
            screenshot(page, "desktop-1440x900-light-cognition-saved.png")

            # Version conflict: external update bumps version, stale UI save is rejected.
            external = put_autonomy_api(page, agent_id, 1, all_off())
            assert external["status"] == 200 and external["body"]["version"] == 2
            page.locator('[data-autonomy-control="radar"] [role="switch"]').click()
            expect(page.locator('[data-autonomy-action="save"]')).to_be_enabled()
            page.locator('[data-autonomy-action="save"]').click()
            error = page.locator('[data-autonomy="save-error"]')
            expect(error).to_be_visible(timeout=10000)
            expect(error).to_have_attribute("data-error-code", "VersionConflict")
            expect(error).to_contain_text("changed since they were loaded")
            expect(page.locator('[data-autonomy="notice"]')).to_have_count(0)
            screenshot(page, "desktop-1440x900-light-cognition-conflict.png")
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 2")
            expect(
                page.locator('[data-autonomy-control="dreaming"] [role="switch"]')
            ).to_have_attribute("aria-checked", "false")
            expect(
                page.locator('[data-autonomy-control="radar"] [role="switch"]')
            ).to_have_attribute("aria-checked", "false")

            # Real grant prerequisite failure and guidance.
            psql(
                f"UPDATE sereinwhile.agent_grant SET revoked = true "
                f"WHERE owner_user_id = '{OWNER}' AND agent_id = '{agent_id}'"
            )
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-prerequisite="grant"]')).to_have_attribute(
                "data-ready", "false"
            )
            expect(page.locator('[data-autonomy="prerequisites"]')).to_have_attribute(
                "data-ready", "false"
            )
            expect(page.locator('[data-autonomy="prerequisites"]')).to_contain_text(
                "active matching model grant"
            )
            page.locator(
                '[data-autonomy-control="modelCognition"] [role="switch"]'
            ).click()
            page.locator('[data-autonomy-action="save"]').click()
            error = page.locator('[data-autonomy="save-error"]')
            expect(error).to_have_attribute("data-error-code", "ModelGrantMissing", timeout=10000)
            expect(error).to_contain_text("active matching model grant")
            expect(page.locator('[data-autonomy="notice"]')).to_have_count(0)
            screenshot(page, "desktop-1440x900-light-cognition-grant-missing.png")
            psql(
                f"UPDATE sereinwhile.agent_grant SET revoked = false "
                f"WHERE owner_user_id = '{OWNER}' AND agent_id = '{agent_id}'"
            )

            # Real budget prerequisite failure and guidance.
            psql(
                f"UPDATE sereinwhile.agent_budget_allocation SET limit_units = 0 "
                f"WHERE owner_user_id = '{OWNER}' AND agent_id = '{agent_id}' "
                f"AND category = 'UserInteraction'"
            )
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-prerequisite="budget"]')).to_have_attribute(
                "data-ready", "false"
            )
            page.locator(
                '[data-autonomy-control="modelCognition"] [role="switch"]'
            ).click()
            page.locator('[data-autonomy-action="save"]').click()
            error = page.locator('[data-autonomy="save-error"]')
            expect(error).to_have_attribute(
                "data-error-code", "BudgetAllocationMissing", timeout=10000
            )
            expect(error).to_contain_text("hard user-interaction budget allocation")
            psql(
                f"UPDATE sereinwhile.agent_budget_allocation SET limit_units = 100000 "
                f"WHERE owner_user_id = '{OWNER}' AND agent_id = '{agent_id}' "
                f"AND category = 'UserInteraction'"
            )
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-prerequisite="grant"]')).to_have_attribute(
                "data-ready", "true"
            )

            # Paused Agent stores settings but shows status warning.
            paused = management_status(page, agent_id, "pause", "sw0070-ui-pause")
            assert paused["status"] == 200, f"pause API failed: {paused}"
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-autonomy="agent-status"]')).to_have_attribute(
                "data-agent-status", "Paused"
            )
            expect(page.locator('[data-autonomy="agent-status"]')).to_contain_text(
                "paused"
            )
            page.locator(
                '[data-autonomy-control="dreaming"] [role="switch"]'
            ).click()
            page.locator('[data-autonomy-action="save"]').click()
            expect(page.locator('[data-autonomy="notice"]')).to_contain_text(
                "saved", timeout=10000
            )
            expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 3")
            screenshot(page, "desktop-1440x900-light-cognition-paused.png")

            revoked = management_status(page, agent_id, "revoke", "sw0070-ui-revoke")
            assert revoked["status"] == 200, f"revoke API failed: {revoked}"
            page.locator('[data-cognition="refresh"]').click()
            wait_autonomy_settled(page)
            expect(page.locator('[data-autonomy="agent-status"]')).to_have_attribute(
                "data-agent-status", "Revoked"
            )
            expect(page.locator('[data-autonomy="agent-status"]')).to_contain_text(
                "never run"
            )
            expect(page.locator('[data-autonomy="controls"] [role="switch"]')).to_have_count(7)

            body_text = page.locator("body").inner_text()
            assert_no_forbidden(body_text, label)
            assert_body_integrity(requests[boundary_start:], label)
            assert_clean(errors, foreign, label)
            state_info["state"] = context.storage_state()
            state_info["agent_id"] = agent_id
        finally:
            context.close()

    wrap("primary-desktop", primary_flow)
    if "state" not in state_info:
        return
    state = state_info["state"]
    agent_id = state_info["agent_id"]

    def desktop_dark():
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "dark", storage_state=state
        )
        try:
            open_cognition_desktop(page, DESKTOP, "dark")
            m = metrics(page)
            assert_layout(m, "dark", False, "desktop-dark")
            screenshot(page, "desktop-1440x900-dark-cognition.png")
            assert_body_integrity(requests, "desktop-dark")
            assert_clean(errors, foreign, "desktop-dark")
        finally:
            context.close()

    wrap("desktop-dark", desktop_dark)

    def desktop_zh():
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "light", locale="zh-CN", storage_state=state
        )
        try:
            open_cognition_desktop(page, DESKTOP, "light", lang="zh-CN")
            expect(page.locator("h1")).to_have_text("认知")
            expect(page.locator('[data-cognition="autonomy"]')).to_contain_text("代理自主设置")
            expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text("默认关闭")
            expect(page.locator('[data-autonomy-control="modelCognition"]')).to_contain_text(
                "模型认知"
            )
            expect(page.locator('[data-autonomy-action="save"]')).to_contain_text("保存自主设置")
            screenshot(page, "desktop-1440x900-light-cognition-zh-CN.png")
            assert_clean(errors, foreign, "desktop-zh")
        finally:
            context.close()

    wrap("desktop-zh", desktop_zh)

    def desktop_provider_pending():
        current = get_autonomy_api_via_browser(browser, state, agent_id)
        assert current["status"] == 200
        base_body = current["body"]
        pending_body = dict(base_body)
        pending_body["settings"] = all_off()
        pending_body["version"] = 0
        pending_body["modelCognitionPrerequisites"] = {
            "providerRouteReady": False,
            "modelGrantActive": True,
            "budgetAllocated": True,
            "ready": False,
        }

        def handler(route):
            request = route.request
            path = urlparse(request.url).path
            if request.method == "GET" and path == f"/api/agents/{agent_id}/autonomy":
                route.fulfill(
                    status=200,
                    content_type="application/json",
                    body=json.dumps(pending_body),
                )
                return True
            if request.method == "PUT" and path == f"/api/agents/{agent_id}/autonomy":
                route.fulfill(
                    status=409,
                    content_type="application/json",
                    body=json.dumps(
                        {
                            "error": "ProviderNotReady",
                            "message": "The Host provider route is not ready for this Agent.",
                        }
                    ),
                )
                return True
            return False

        context, page, errors, foreign, requests = open_case(
            browser,
            DESKTOP_COMPACT,
            "light",
            storage_state=state,
            route_handler=handler,
        )
        try:
            open_cognition_desktop(page, DESKTOP_COMPACT, "light")
            expect(page.locator('[data-autonomy="provider-pending"]')).to_be_visible()
            expect(page.locator('[data-prerequisite="provider"]')).to_have_attribute(
                "data-ready", "false"
            )
            expect(page.locator('[data-autonomy="prerequisites"]')).to_have_attribute(
                "data-ready", "false"
            )
            screenshot(page, "desktop-1024x768-light-cognition-provider-pending.png")
            page.locator(
                '[data-autonomy-control="modelCognition"] [role="switch"]'
            ).click()
            page.locator('[data-autonomy-action="save"]').click()
            error = page.locator('[data-autonomy="save-error"]')
            expect(error).to_have_attribute("data-error-code", "ProviderNotReady", timeout=10000)
            expect(error).to_contain_text("provider route is not ready")
            expect(page.locator('[data-autonomy="notice"]')).to_have_count(0)
            assert_clean(errors, foreign, "desktop-provider-pending")
        finally:
            context.close()

    wrap("desktop-provider-pending", desktop_provider_pending)

    def mobile_light():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", storage_state=state
        )
        try:
            open_cognition_mobile(page, MOBILE, "light")
            m = metrics(page)
            assert_layout(m, "light", False, "mobile-light")
            expect(page.locator('[data-autonomy="controls"] [role="switch"]')).to_have_count(7)
            screenshot(page, "mobile-390x844-light-cognition.png")
            assert_body_integrity(requests, "mobile-light")
            assert_clean(errors, foreign, "mobile-light")
        finally:
            context.close()

    wrap("mobile-light", mobile_light)

    def mobile_dark():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "dark", storage_state=state
        )
        try:
            open_cognition_mobile(page, MOBILE, "dark")
            m = metrics(page)
            assert_layout(m, "dark", False, "mobile-dark")
            screenshot(page, "mobile-390x844-dark-cognition.png")
            assert_clean(errors, foreign, "mobile-dark")
        finally:
            context.close()

    wrap("mobile-dark", mobile_dark)

    def mobile_reduced():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "dark", reduced=True, storage_state=state
        )
        try:
            open_cognition_mobile(page, MOBILE, "dark")
            m = metrics(page)
            assert_layout(m, "dark", True, "mobile-reduced")
            switch = page.locator('[data-autonomy-control="radar"] [role="switch"]')
            before = switch.get_attribute("aria-checked")
            switch.focus()
            page.keyboard.press("Space")
            expect(switch).to_have_attribute("aria-checked", "true" if before == "false" else "false")
            screenshot(page, "mobile-390x844-dark-cognition-reduced-motion.png")
            assert_clean(errors, foreign, "mobile-reduced")
        finally:
            context.close()

    wrap("mobile-reduced", mobile_reduced)

    def mobile_narrow():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE_NARROW, "light", storage_state=state
        )
        try:
            open_cognition_mobile(page, MOBILE_NARROW, "light")
            m = metrics(page)
            assert_layout(m, "light", False, "mobile-narrow")
            screenshot(page, "mobile-320x640-light-cognition.png")
            assert_clean(errors, foreign, "mobile-narrow")
        finally:
            context.close()

    wrap("mobile-narrow", mobile_narrow)

    def mobile_zh():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", locale="zh-CN", storage_state=state
        )
        try:
            open_cognition_mobile(page, MOBILE, "light", lang="zh-CN")
            expect(page.locator("h1")).to_have_text("认知")
            expect(page.locator('[data-cognition="autonomy"]')).to_contain_text("代理自主设置")
            m = metrics(page)
            assert_layout(m, "light", False, "mobile-zh")
            screenshot(page, "mobile-390x844-light-cognition-zh-CN.png")
            assert_clean(errors, foreign, "mobile-zh")
        finally:
            context.close()

    wrap("mobile-zh", mobile_zh)

    def error_and_loading():
        modes = {"autonomy": "ok", "put": "ok"}
        held = []

        def handler(route):
            request = route.request
            path = urlparse(request.url).path
            if request.method == "GET" and path == f"/api/agents/{agent_id}/autonomy":
                key = "autonomy"
            elif request.method == "PUT" and path == f"/api/agents/{agent_id}/autonomy":
                key = "put"
            else:
                return False
            mode = modes[key]
            if mode == "hold":
                held.append(route)
                return True
            if mode == "error":
                route.fulfill(
                    status=503,
                    content_type="application/json",
                    body=json.dumps(
                        {"error": "StoreFailure", "message": "Store unavailable."}
                    ),
                )
                return True
            if mode == "offline":
                route.abort()
                return True
            return False

        def release_held(page):
            page.wait_for_timeout(50)
            routes = list(held)
            held.clear()
            for route in routes:
                try:
                    route.continue_()
                except Exception:
                    pass

        context, page, errors, foreign, requests = open_case(
            browser,
            DESKTOP_COMPACT,
            "light",
            storage_state=state,
            route_handler=handler,
            ignore_console=["Failed to load resource", "net::ERR_FAILED"],
        )
        try:
            modes["autonomy"] = "hold"
            goto(page, DESKTOP_COMPACT, "light")
            wait_owner(page)
            navigate(page, "cognition")
            page.wait_for_selector('[data-autonomy="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-cognition-loading.png")
            release_held(page)
            wait_autonomy_settled(page)

            modes["autonomy"] = "error"
            page.locator('[data-cognition="refresh"]').click()
            page.wait_for_selector('[data-autonomy="error"]', timeout=10000)
            expect(page.locator('[data-autonomy="error"]')).to_contain_text(
                "cognitive store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-cognition-error.png")

            modes["autonomy"] = "offline"
            page.locator('[data-autonomy-action="retry-load"]').click()
            page.wait_for_selector(
                '[data-autonomy="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-autonomy="error"]')).to_contain_text("unreachable")
            modes["autonomy"] = "ok"
            page.locator('[data-autonomy-action="retry-load"]').click()
            wait_autonomy_settled(page)

            modes["put"] = "hold"
            page.locator(
                '[data-autonomy-control="radar"] [role="switch"]'
            ).click()
            page.locator('[data-autonomy-action="save"]').click()
            expect(page.locator('[data-autonomy-action="save"]')).to_be_disabled()
            expect(page.locator('[data-autonomy-action="save"]')).to_contain_text("Saving")
            expect(page.locator('[data-autonomy="controls"] [role="switch"]').first).to_be_disabled()
            screenshot(page, "desktop-1024x768-light-cognition-saving.png")
            release_held(page)
            expect(page.locator('[data-autonomy="notice"]')).to_contain_text(
                "saved", timeout=10000
            )
            assert_clean(errors, foreign, "error-loading")
        finally:
            context.close()

    wrap("error-loading", error_and_loading)


def get_autonomy_api_via_browser(browser, storage_state: dict, agent_id: str) -> dict:
    context = browser.new_context(storage_state=storage_state)
    try:
        page = context.new_page()
        page.goto(BASE_URL, wait_until="load")
        return get_autonomy_api(page, agent_id)
    finally:
        context.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=["browser"], required=True)
    args = parser.parse_args()
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    failures: list[str] = []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                if args.phase == "browser":
                    phase_browser(browser, failures)
            finally:
                browser.close()
    except Exception as exc:
        print(f"DEBUG [fatal] {exc}", file=sys.stderr)
        failures.append(f"[fatal] {exc}")
    if failures:
        print("SW-0070 UI FAILURES:", file=sys.stderr)
        for failure in failures:
            print(f"- {failure}", file=sys.stderr)
        return 1
    print("SW-0070 UI checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
