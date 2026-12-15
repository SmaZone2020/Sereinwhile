#!/usr/bin/env python3
"""SW-0063 real-Host browser verification for Memory, Profile and Cognition.

The Host, disposable PostgreSQL and synthetic provider are started by runner.mjs.
Uses loopback URLs only, blocks non-local requests, validates owner-scoped memory
recall/write/exclude/supersede/delete and conflicts, style-only persona editing
with permission boundaries, profile facts, cognition status and read-only loop
configuration, plus error/loading/offline, zh-CN, reduced motion, safe area,
keyboard/focus, dark/light and desktop/mobile layouts.
"""

import argparse
import json
import os
import sys
import time
from datetime import datetime, timedelta
from pathlib import Path
from urllib.parse import parse_qs, urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0063_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0063_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0063_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0063_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0063_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0063_SECRET_VALUE", "")
ENDPOINT = os.environ.get("SW0063_ENDPOINT", "")
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
FORBIDDEN_SECRETS = [value for value in (SECRET_NAME, SECRET_VALUE, ENDPOINT) if value]

DESKTOP = {"layout": "desktop", "width": 1440, "height": 900}
DESKTOP_COMPACT = {"layout": "desktop", "width": 1024, "height": 768}
MOBILE = {"layout": "mobile", "width": 390, "height": 844}
MOBILE_NARROW = {"layout": "mobile", "width": 320, "height": 640}

LONG_INSTRUCTION = (
    "Base every answer on verified evidence and state uncertainty plainly. " * 10
).strip()
LONG_MEMORY_VALUE = (
    "https://example.invalid/project-root/"
    + "/".join(f"segment-{index:02d}-abcdefghij" for index in range(16))
)
LONG_SOURCE_REFERENCE = (
    "D:/Projects/Sereinwhile/"
    + "/".join(f"workspace-{index:02d}-long-path-segment" for index in range(8))
)
LONG_PROFILE_VALUE = (
    "Asia/Shanghai/"
    + "/".join(f"office-{index:02d}-primary-region" for index in range(18))
)


def future_local(days: int) -> str:
    return (datetime.now() + timedelta(days=days)).strftime("%Y-%m-%dT%H:%M")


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


def complete_setup(page, agent_name: str | None = None) -> None:
    wait_setup(page, "access")
    page.locator('[data-setup-field="code"]').fill(SETUP_CODE)
    page.locator('[data-setup-field="credential"]').fill(CREDENTIAL)
    page.locator('[data-setup-field="confirm"]').fill(CREDENTIAL)
    page.locator('[data-setup-action="access-continue"]').click()
    wait_setup(page, "provider")
    page.locator('[data-setup-action="provider-continue"]').click()
    wait_setup(page, "agent")
    expect(page.locator('[data-setup-field="agent-name"]')).to_have_value("Lvy Ma")
    if agent_name is not None:
        page.locator('[data-setup-field="agent-name"]').fill(agent_name)
    page.locator('[data-setup-action="agent-create"]').click()
    wait_setup(page, "complete")
    page.locator('[data-setup-action="open-workspace"]').click()
    wait_owner(page)


def navigate(page, item: str) -> None:
    page.locator(f'[data-owner-nav] [data-nav-item="{item}"]').first.click()


def wait_no_selector(page, selector: str, timeout: int = 15000) -> None:
    page.wait_for_function(
        "(sel) => document.querySelector(sel) === null", arg=selector, timeout=timeout
    )


def wait_memory_settled(page) -> None:
    page.wait_for_selector('[data-memory="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const loading = document.querySelector('[data-memory="loading"]');
          const done = document.querySelector(
            '[data-memory="empty"], [data-memory="results"], [data-memory="error"]'
          );
          return !loading && !!done;
        }""",
        timeout=15000,
    )


def wait_profile_settled(page) -> None:
    page.wait_for_selector('[data-profile="view"]', timeout=15000)
    expect(page.locator('[data-profile="refresh"]')).to_be_enabled(timeout=15000)
    page.wait_for_function(
        """() => {
          const loading =
            document.querySelector('[data-profile="persona-loading"], [data-profile="facts-loading"]');
          return loading === null;
        }""",
        timeout=15000,
    )


def wait_cognition_settled(page) -> None:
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
        except Exception as exc:  # retry until deadline
            last = exc
        time.sleep(0.05)
    raise AssertionError(f"Timed out waiting for {label}: {last}")


def wait_for_request(
    page,
    requests: list[dict],
    before: int,
    method: str,
    path_predicate,
    timeout: float = 15.0,
) -> dict:
    deadline = time.time() + timeout
    while time.time() < deadline:
        for item in requests[before:]:
            if item["method"] == method and path_predicate(urlparse(item["url"]).path):
                return item
        page.wait_for_timeout(50)
    raise AssertionError(
        f"Timed out waiting for {method} request matching {path_predicate} after index {before}"
    )


def parse_body(request: dict) -> dict:
    assert request["body"], "request body is missing"
    return json.loads(request["body"])


def get_roster(page) -> list[dict]:
    return page.evaluate(
        "async () => (await (await fetch('/api/roster')).json()).agents"
    )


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
            field: el.getAttribute('data-memory-field') || el.getAttribute('data-profile-field') || null,
            auth: el.getAttribute('data-auth'),
            action: el.getAttribute('data-memory-action'),
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
            fieldBorderColor: fs ? fs.borderColor : null,
            fieldBoxShadow: fs ? fs.boxShadow : null,
            insideConfirm: el.closest('[data-memory="confirm"]') !== null,
          };
        }"""
    )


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
        text = page.locator("body").inner_text()[:1500]
        print(f"DEBUG [{label}] body: {text}", file=sys.stderr)
    except Exception:
        pass


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def assert_no_forbidden(text: str, label: str) -> None:
    for value in FORBIDDEN_SECRETS + ["secretKeyName", "ownerUserId"]:
        if value:
            assert value not in text, f"[{label}] exposed forbidden value '{value}'"


def assert_body_integrity(requests: list[dict], start: int, label: str) -> None:
    for item in requests[start:]:
        path = urlparse(item["url"]).path
        body = item["body"]
        if body:
            for forbidden in FORBIDDEN_SECRETS + [CREDENTIAL, SETUP_CODE]:
                if forbidden:
                    assert forbidden not in body, f"[{label}] secret leaked in request {path}"
            try:
                parsed = json.loads(body)
            except Exception:
                parsed = None
            if isinstance(parsed, dict):
                for key in ("ownerUserId", "secretKeyName", "endpoint", "price"):
                    assert key not in parsed, f"[{label}] request {path} sent forbidden field {key}"
        if item["method"] == "GET" and path.endswith("/cognition"):
            pass
        if path.endswith("/cognition") or path == "/api/management/stats":
            assert item["method"] == "GET", (
                f"[{label}] read-only cognition/loop route received {item['method']}"
            )
        if item["method"] == "GET" and path.endswith("/memory"):
            keys = set(parse_qs(urlparse(item["url"]).query).keys())
            assert keys <= {"query", "subject", "predicate", "limit", "at", "maxCharacters"}, (
                f"[{label}] memory recall query included unexpected keys {keys}"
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


def select_agent(page, name: str) -> None:
    trigger = page.locator('[data-agent-scope="selector"] [data-agent-selector="trigger"]')
    trigger.click()
    item = page.locator('[role="menuitemradio"]').filter(has_text=name).first
    expect(item).to_be_visible(timeout=5000)
    item.click()
    expect(trigger).to_contain_text(name, timeout=10000)


def ensure_scoped_agent(page, name: str, settle) -> None:
    settle(page)
    trigger = page.locator('[data-agent-scope="selector"] [data-agent-selector="trigger"]')
    expect(trigger).to_be_visible(timeout=10000)
    if name not in trigger.inner_text():
        select_agent(page, name)
        settle(page)


def search_memory(
    page,
    requests: list[dict],
    agent_id: str,
    *,
    query: str | None = None,
    subject: str | None = None,
    predicate: str | None = None,
    limit: str | None = None,
) -> None:
    if query is not None:
        page.locator('[data-memory-field="query"]').fill(query)
    if subject is not None:
        page.locator('[data-memory-field="subject"]').fill(subject)
    if predicate is not None:
        page.locator('[data-memory-field="predicate"]').fill(predicate)
    if limit is not None:
        page.locator('[data-memory-field="limit"]').fill(limit)
    before = len(requests)
    page.locator('[data-memory-action="search"]').click()
    wait_for_request(
        page,
        requests,
        before,
        "GET",
        lambda path: path == f"/api/agents/{agent_id}/memory",
    )
    wait_memory_settled(page)


def fill_write_form(
    page,
    *,
    subject: str,
    predicate: str,
    value: str,
    source_kind: str = "owner",
    source_reference: str = "owner-ui",
    confidence: str = "0.9",
    valid_until: str = "",
) -> None:
    page.locator('[data-memory-field="write-subject"]').fill(subject)
    page.locator('[data-memory-field="write-predicate"]').fill(predicate)
    page.locator('[data-memory-field="write-value"]').fill(value)
    page.locator('[data-memory-field="write-source-kind"]').fill(source_kind)
    page.locator('[data-memory-field="write-source-reference"]').fill(source_reference)
    page.locator('[data-memory-field="write-confidence"]').fill(confidence)
    page.locator('[data-memory-field="write-valid-until"]').fill(valid_until)


def submit_fact_saved(
    page, requests: list[dict], agent_id: str
) -> dict:
    before = len(requests)
    page.locator('[data-memory-action="remember"]').click()
    request = wait_for_request(
        page,
        requests,
        before,
        "POST",
        lambda path: path == f"/api/agents/{agent_id}/memory",
    )
    expect(page.locator('[data-memory-field="write-subject"]')).to_have_value("", timeout=15000)
    expect(page.locator('[data-memory="write-notice"]')).to_be_visible(timeout=15000)
    wait_memory_settled(page)
    return request


def phase_main(browser, failures: list[str]) -> None:
    state_info: dict = {}

    def primary_flow():
        context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
        try:
            goto(page, DESKTOP, "light")
            complete_setup(page)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            agents = get_roster(page)
            assert len(agents) == 1 and agents[0]["name"] == "Lvy Ma", f"unexpected roster {agents}"
            agent_id = agents[0]["agentId"]
            boundary_start = len(requests)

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

            # Keyboard navigation and visible focus ring from chat to Memory.
            page.locator("h1").first.click()
            keyboard_found = False
            for _ in range(8):
                page.keyboard.press("Tab")
                info = page.evaluate(
                    """() => {
                      const el = document.activeElement;
                      if (!el) return {};
                      const s = getComputedStyle(el);
                      return {
                        item: el.getAttribute('data-nav-item'),
                        focusVisible: el.matches(':focus-visible'),
                        outlineStyle: s.outlineStyle,
                        outlineWidth: s.outlineWidth,
                        outlineColor: s.outlineColor,
                      };
                    }"""
                )
                if info.get("item") == "memory":
                    keyboard_found = True
                    assert info.get("focusVisible"), "keyboard focus is not :focus-visible"
                    assert info.get("outlineStyle") == "solid", f"nav focus outline {info}"
                    assert info.get("outlineWidth") == "2px", f"nav focus outline {info}"
                    assert info.get("outlineColor") == RING_LIGHT, f"nav focus color {info}"
                    break
            assert keyboard_found, "keyboard Tab did not reach the Memory nav item"
            page.keyboard.press("Enter")
            wait_memory_settled(page)

            assert page.locator("h1").inner_text() == "Memory"
            expect(
                page.locator('[data-owner-nav="desktop"] [data-nav-item="memory"]')
            ).to_have_attribute("aria-current", "page")
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            expect(page.locator('[data-agent-selector="trigger"]')).to_contain_text("Lvy Ma")
            expect(page.locator('[data-memory="empty"]')).to_be_visible()
            expect(page.locator('[data-memory="view"]')).to_contain_text("Recall")
            expect(page.locator('[data-memory="view"]')).to_contain_text("Remember a fact")

            # Input focus ring token.
            page.locator('[data-memory-field="query"]').focus()
            page.wait_for_timeout(250)
            focus = focus_info(page)
            assert focus.get("fieldBoxShadow") and RING_LIGHT in focus["fieldBoxShadow"], (
                f"memory input focus ring missing: {focus}"
            )

            # Recall filter validation.
            page.locator('[data-memory-field="limit"]').fill("0")
            page.locator('[data-memory-action="search"]').click()
            expect(page.locator('[data-memory-field="limit"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(page.locator('[data-memory="recall-form"] [role="alert"]').first).to_contain_text(
                "whole number"
            )
            assert focus_info(page).get("field") == "limit", "invalid limit did not take focus"
            page.locator('[data-memory-field="limit"]').fill("12")

            # Write validation.
            page.locator('[data-memory-action="remember"]').click()
            expect(page.locator('[data-memory-field="write-subject"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(page.locator('[data-memory="write"] [role="alert"]').first).to_contain_text(
                "Enter a subject"
            )
            assert focus_info(page).get("field") == "write-subject", (
                "invalid subject did not take focus"
            )

            # Remember fact A with validity.
            valid_until = future_local(30)
            fill_write_form(
                page,
                subject="user.timezone",
                predicate="is",
                value="Asia/Shanghai",
                source_kind="owner",
                source_reference="preferences",
                confidence="0.9",
                valid_until=valid_until,
            )
            request_a = submit_fact_saved(page, requests, agent_id)
            body_a = parse_body(request_a)
            assert sorted(body_a.keys()) == [
                "confidence",
                "predicate",
                "sourceId",
                "sourceKind",
                "sourceReference",
                "subject",
                "validUntil",
                "value",
            ], f"memory write body fields: {sorted(body_a.keys())}"
            assert body_a["subject"] == "user.timezone"
            assert body_a["predicate"] == "is"
            assert body_a["value"] == "Asia/Shanghai"
            assert body_a["sourceKind"] == "owner"
            assert body_a["sourceReference"] == "preferences"
            assert abs(body_a["confidence"] - 0.9) < 1e-9
            assert isinstance(body_a["sourceId"], str) and body_a["sourceId"].startswith("ui-")
            assert body_a["validUntil"].endswith("Z")
            hit_a = page.locator("[data-memory-hit]").filter(has_text="Asia/Shanghai")
            expect(hit_a).to_be_visible(timeout=15000)
            expect(hit_a.locator('[data-memory="fact-status"]')).to_have_text("Active")
            expect(hit_a.locator('[data-memory="fact-identity"]')).to_contain_text(
                "user.timezone / is"
            )
            expect(hit_a.locator('[data-memory="fact-source"]')).to_contain_text(
                "owner · preferences"
            )
            expect(hit_a.locator('[data-memory="fact-confidence"]')).to_have_text("0.90")
            expect(hit_a.locator('[data-memory="fact-validity"]')).to_contain_text("until")
            expect(hit_a.locator('[data-memory="fact-derived"]')).to_have_text("None")
            expect(hit_a.locator('[data-memory="fact-source-id"]')).not_to_be_empty()
            fact_a_id = hit_a.get_attribute("data-memory-id")
            assert fact_a_id, "rendered fact is missing data-memory-id"

            # Remember fact B with a long value and long source path.
            fill_write_form(
                page,
                subject="project.root",
                predicate="is",
                value=LONG_MEMORY_VALUE,
                source_kind="filesystem",
                source_reference=LONG_SOURCE_REFERENCE,
                confidence="0.75",
            )
            submit_fact_saved(page, requests, agent_id)
            hit_b = page.locator("[data-memory-hit]").filter(has_text="segment-00-abcdefghij")
            expect(hit_b).to_be_visible(timeout=15000)
            expect(hit_b.locator('[data-memory="fact-source"]')).to_contain_text(
                "workspace-07-long-path-segment"
            )
            expect(page.locator("[data-memory-hit]")).to_have_count(2)
            m = metrics(page)
            assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
                "long memory value widens the page"
            )

            # Overlapping conflict (409 typed warning with existing fact).
            fill_write_form(
                page,
                subject="user.timezone",
                predicate="is",
                value="Europe/Paris",
                source_kind="owner",
                source_reference="conflict-check",
                confidence="0.8",
            )
            before = len(requests)
            page.locator('[data-memory-action="remember"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/memory",
            )
            conflict = page.locator('[data-memory="conflict"]')
            expect(conflict).to_be_visible(timeout=15000)
            expect(conflict).to_contain_text("Asia/Shanghai")
            expect(conflict).to_contain_text("user.timezone")
            wait_memory_settled(page)
            expect(page.locator("[data-memory-hit]").filter(has_text="Europe/Paris")).to_have_count(0)
            expect(page.locator("[data-memory-hit]")).to_have_count(2)
            screenshot(page, "desktop-1440x900-light-memory.png")

            # Recall filters: query, subject, predicate, limit.
            search_memory(page, requests, agent_id, query="timezone", subject="", predicate="", limit="12")
            expect(page.locator("[data-memory-hit]")).to_have_count(1)
            expect(page.locator("[data-memory-hit]").first).to_contain_text("Asia/Shanghai")
            expect(page.locator('[data-memory="summary"]')).to_contain_text("1 shown")
            search_memory(
                page,
                requests,
                agent_id,
                query="",
                subject="project.root",
                predicate="is",
                limit="1",
            )
            expect(page.locator("[data-memory-hit]")).to_have_count(1)
            expect(page.locator("[data-memory-hit]").first).to_contain_text("segment-00-abcdefghij")
            search_memory(page, requests, agent_id, query="", subject="", predicate="", limit="12")
            expect(page.locator("[data-memory-hit]")).to_have_count(2)

            # Exclude with explicit confirmation + consequence copy + future-time validation.
            hit_a = page.locator(f'[data-memory-hit][data-memory-id="{fact_a_id}"]')
            hit_a.locator('[data-memory-action="exclude"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="exclude"]')
            expect(confirm).to_be_visible()
            assert "Hidden from recall" in confirm.inner_text()
            assert focus_info(page).get("insideConfirm"), "exclude confirmation did not take focus"
            screenshot(page, "desktop-1440x900-light-memory-confirm.png")
            confirm.locator('[data-memory-action="confirm-cancel"]').click()
            expect(page.locator('[data-memory="confirm"]')).to_have_count(0)
            expect(hit_a).to_be_visible()
            hit_a.locator('[data-memory-action="exclude"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="exclude"]')
            expect(confirm).to_be_visible()
            confirm.locator('[data-memory-field="exclude-until"]').fill("")
            confirm.locator('[data-memory-action="confirm-submit"]').click()
            expect(confirm.locator('[data-memory-field="exclude-until"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(confirm.get_by_role("alert").first).to_contain_text("future exclude time")
            assert focus_info(page).get("field") == "exclude-until", (
                "invalid exclude time did not focus the field"
            )
            exclude_until = future_local(2)
            confirm.locator('[data-memory-field="exclude-until"]').fill(exclude_until)
            before = len(requests)
            confirm.locator('[data-memory-action="confirm-submit"]').click()
            exclude_request = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/memory/{fact_a_id}/exclude",
            )
            exclude_body = parse_body(exclude_request)
            assert list(exclude_body.keys()) == ["until"], f"exclude body: {exclude_body}"
            expect(page.locator('[data-memory="notice"]')).to_contain_text(
                "Fact excluded until", timeout=15000
            )
            wait_memory_settled(page)
            expect(page.locator(f'[data-memory-hit][data-memory-id="{fact_a_id}"]')).to_have_count(0)
            expect(page.locator("[data-memory-hit]")).to_have_count(1)

            # Supersede with explicit confirmation and history consequence copy.
            hit_b = page.locator("[data-memory-hit]").filter(has_text="segment-00-abcdefghij")
            fact_b_id = hit_b.get_attribute("data-memory-id")
            hit_b.locator('[data-memory-action="supersede"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="supersede"]')
            expect(confirm).to_be_visible()
            assert "history remains stored" in confirm.inner_text()
            focused = focus_info(page)
            assert focused.get("insideConfirm"), "supersede confirmation did not take focus"
            before = len(requests)
            confirm.locator('[data-memory-action="confirm-submit"]').click()
            supersede_request = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/memory/{fact_b_id}/supersede",
            )
            assert supersede_request["body"] in (None, ""), "supersede must not send a body"
            expect(page.locator('[data-memory="notice"]')).to_contain_text(
                "Fact superseded", timeout=15000
            )
            wait_memory_settled(page)
            expect(page.locator('[data-memory="empty"]')).to_be_visible()

            # Delete a third fact with explicit confirmation and derived-deletion copy.
            fill_write_form(
                page,
                subject="note.temp",
                predicate="is",
                value="Delete me",
                source_kind="owner",
                source_reference="test",
                confidence="1",
            )
            submit_fact_saved(page, requests, agent_id)
            hit_c = page.locator("[data-memory-hit]").filter(has_text="Delete me")
            expect(hit_c).to_be_visible(timeout=15000)
            fact_c_id = hit_c.get_attribute("data-memory-id")
            hit_c.locator('[data-memory-action="delete"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="delete"]')
            expect(confirm).to_be_visible()
            assert "Permanently deletes" in confirm.inner_text()
            assert "derived" in confirm.inner_text()
            assert focus_info(page).get("insideConfirm"), "delete confirmation did not take focus"
            confirm.locator('[data-memory-action="confirm-cancel"]').click()
            expect(page.locator('[data-memory="confirm"]')).to_have_count(0)
            expect(hit_c).to_be_visible()
            hit_c.locator('[data-memory-action="delete"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="delete"]')
            before = len(requests)
            confirm.locator('[data-memory-action="confirm-submit"]').click()
            delete_request = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/memory/{fact_c_id}/delete",
            )
            assert delete_request["body"] in (None, ""), "delete must not send a body"
            expect(page.locator('[data-memory="notice"]')).to_contain_text(
                "Fact deleted", timeout=15000
            )
            wait_memory_settled(page)
            expect(page.locator('[data-memory="empty"]')).to_be_visible()

            # Leave one active fact for secondary visual/dark/mobile contexts.
            fill_write_form(
                page,
                subject="user.locale",
                predicate="is",
                value="zh-CN",
                source_kind="owner",
                source_reference="mobile-check",
                confidence="1",
            )
            submit_fact_saved(page, requests, agent_id)
            expect(
                page.locator("[data-memory-hit]").filter(has_text="zh-CN")
            ).to_be_visible(timeout=15000)

            # Create a second Agent through Control center, then test Agent-scoped views.
            navigate(page, "control")
            page.wait_for_selector('[data-control="agents"]', timeout=15000)
            expect(page.locator('[data-control="agent-row"]')).to_have_count(1, timeout=15000)
            page.locator('[data-control="new-agent"]').click()
            page.wait_for_selector('[data-control="create-form"]', timeout=10000)
            page.locator('[data-control-field="agent-name"]').fill("Second Agent")
            page.locator('[data-control-field="agent-budget"]').fill("5000")
            page.locator('[data-control="create-submit"]').click()
            page.wait_for_selector('[data-control="detail"]', timeout=15000)
            expect(page.locator('[data-control="detail"]')).to_contain_text("Second Agent")
            agents = get_roster(page)
            assert len(agents) == 2, f"expected two Agents, got {len(agents)}"
            second = next(agent for agent in agents if agent["name"] == "Second Agent")
            second_agent_id = second["agentId"]

            navigate(page, "memory")
            wait_memory_settled(page)
            expect(page.locator('[data-agent-selector="trigger"]')).to_contain_text("Lvy Ma")
            select_agent(page, "Second Agent")
            wait_memory_settled(page)
            expect(page.locator('[data-memory="empty"]')).to_be_visible()
            select_agent(page, "Lvy Ma")
            wait_memory_settled(page)
            expect(page.locator("[data-memory-hit]").filter(has_text="zh-CN")).to_be_visible()

            # Profile: style-only persona, permission boundary, facts.
            navigate(page, "profile")
            wait_profile_settled(page)
            assert page.locator("h1").inner_text() == "Profile"
            expect(
                page.locator('[data-owner-nav="desktop"] [data-nav-item="profile"]')
            ).to_have_attribute("aria-current", "page")
            expect(page.locator('[data-profile="persona-empty"]')).to_be_visible()
            expect(page.locator('[data-profile="facts-empty"]')).to_be_visible()
            expect(page.locator('[data-profile="requested-permissions"]')).to_have_text("None")
            expect(page.locator('[data-profile="active-grants"]')).to_contain_text("model.completion")
            expect(page.locator('[data-profile="permissions"]')).to_contain_text(
                "cannot grant permissions"
            )
            expect(page.locator('[data-profile="permissions"]')).to_contain_text(
                "cannot exceed this Agent's active grants"
            )

            # Persona validation and creation (style-only, no permission request).
            page.locator('[data-profile-action="save-persona"]').click()
            expect(page.locator('[data-profile-field="persona-tone"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(page.locator('[data-profile="persona-form"] [role="alert"]').first).to_contain_text(
                "Enter a tone"
            )
            assert focus_info(page).get("field") == "persona-tone", "tone error did not take focus"
            page.locator('[data-profile-field="persona-tone"]').fill("calm and precise")
            page.locator('[data-profile-field="persona-instruction"]').first.fill(
                "Answer with concise evidence."
            )
            page.locator('[data-profile-action="add-instruction"]').click()
            expect(page.locator('[data-profile-field="persona-instruction"]')).to_have_count(2)
            page.locator('[data-profile-field="persona-instruction"]').nth(1).fill(
                "Prefer primary sources."
            )
            before = len(requests)
            page.locator('[data-profile-action="save-persona"]').click()
            persona_request = wait_for_request(
                page,
                requests,
                before,
                "PUT",
                lambda path: path == f"/api/agents/{agent_id}/profile/persona",
            )
            persona_body = parse_body(persona_request)
            assert sorted(persona_body.keys()) == [
                "instructions",
                "name",
                "requestedPermissions",
                "tone",
            ], f"persona create body fields: {sorted(persona_body.keys())}"
            assert persona_body["name"] == "Lvy Ma"
            assert persona_body["tone"] == "calm and precise"
            assert persona_body["instructions"] == [
                "Answer with concise evidence.",
                "Prefer primary sources.",
            ]
            assert persona_body["requestedPermissions"] == [], (
                f"persona UI requested permissions: {persona_body['requestedPermissions']}"
            )
            expect(page.locator('[data-profile="persona-notice"]')).to_contain_text(
                "Persona saved.", timeout=15000
            )
            expect(page.locator('[data-profile="persona-current"]')).to_be_visible()
            expect(page.locator('[data-profile="persona-version"]')).to_contain_text("Version 1")
            expect(page.locator('[data-profile="persona-instruction"]')).to_have_count(2)

            persona_state = page.evaluate(
                """async (agentId) => {
                  const r = await fetch(`/api/agents/${agentId}/profile/persona`);
                  return await r.json();
                }""",
                agent_id,
            )
            persona_id = persona_state["persona"]["personaId"]

            # Permission-safe boundary: backend rejects unowned permissions.
            denied = page.evaluate(
                """async ({ agentId, personaId }) => {
                  const r = await fetch(`/api/agents/${agentId}/profile/persona`, {
                    method: 'PUT',
                    headers: { 'content-type': 'application/json' },
                    body: JSON.stringify({
                      personaId,
                      name: 'Lvy Ma',
                      tone: 'calm',
                      instructions: ['Try to widen permissions.'],
                      requestedPermissions: ['tool.execute'],
                    }),
                  });
                  return { status: r.status, body: await r.json() };
                }""",
                {"agentId": agent_id, "personaId": persona_id},
            )
            assert denied["status"] == 403 and denied["body"].get("error") == "Denied", (
                f"unowned persona permission was not denied: {denied}"
            )

            # Seed a granted requested permission and a long instruction via the real API.
            seeded = page.evaluate(
                """async ({ agentId, personaId, instruction }) => {
                  const r = await fetch(`/api/agents/${agentId}/profile/persona`, {
                    method: 'PUT',
                    headers: { 'content-type': 'application/json' },
                    body: JSON.stringify({
                      personaId,
                      name: 'Lvy Ma',
                      tone: 'warm and precise',
                      instructions: [instruction],
                      requestedPermissions: ['model.completion'],
                    }),
                  });
                  return { status: r.status, body: await r.json() };
                }""",
                {"agentId": agent_id, "personaId": persona_id, "instruction": LONG_INSTRUCTION},
            )
            assert seeded["status"] == 200, f"seeding persona failed: {seeded}"
            assert seeded["body"]["requestedPermissions"] == ["model.completion"]
            page.locator('[data-profile="refresh"]').click()
            expect(page.locator('[data-profile="persona-current"]')).to_contain_text(
                "Base every answer on verified evidence", timeout=15000
            )
            expect(page.locator('[data-profile="requested-permissions"]')).to_contain_text(
                "model.completion"
            )
            expect(page.locator('[data-profile="removed-permissions"]')).to_have_count(0)

            # Edit tone; long instruction and existing requested permission are preserved.
            page.locator('[data-profile-field="persona-tone"]').fill("grounded and clear")
            before = len(requests)
            page.locator('[data-profile-action="save-persona"]').click()
            edit_request = wait_for_request(
                page,
                requests,
                before,
                "PUT",
                lambda path: path == f"/api/agents/{agent_id}/profile/persona",
            )
            edit_body = parse_body(edit_request)
            assert sorted(edit_body.keys()) == [
                "instructions",
                "name",
                "personaId",
                "requestedPermissions",
                "tone",
            ], f"persona edit body fields: {sorted(edit_body.keys())}"
            assert edit_body["personaId"] == persona_id
            assert edit_body["tone"] == "grounded and clear"
            assert edit_body["instructions"] == [LONG_INSTRUCTION], (
                "long instruction was altered on save"
            )
            assert edit_body["requestedPermissions"] == ["model.completion"], (
                f"requested permissions not preserved: {edit_body['requestedPermissions']}"
            )
            expect(page.locator('[data-profile="persona-notice"]')).to_contain_text(
                "Persona saved.", timeout=15000
            )
            expect(page.locator('[data-profile="persona-current"]')).to_contain_text(
                "grounded and clear"
            )

            # Profile fact validation, create, update, long value.
            page.locator('[data-profile-action="save-fact"]').click()
            expect(page.locator('[data-profile-field="fact-key"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(page.locator('[data-profile="fact-form"] [role="alert"]').first).to_contain_text(
                "Enter a fact key"
            )
            assert focus_info(page).get("field") == "fact-key", "fact key error did not take focus"
            page.locator('[data-profile-field="fact-key"]').fill("bad/key")
            page.locator('[data-profile-field="fact-value"]').fill("x")
            page.locator('[data-profile-action="save-fact"]').click()
            expect(page.locator('[data-profile-field="fact-key"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            expect(page.locator('[data-profile="fact-form"] [role="alert"]').first).to_contain_text(
                "without control characters or slashes"
            )
            page.locator('[data-profile-field="fact-key"]').fill("timezone")
            page.locator('[data-profile-field="fact-value"]').fill("")
            page.locator('[data-profile-action="save-fact"]').click()
            expect(page.locator('[data-profile-field="fact-value"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            page.locator('[data-profile-field="fact-value"]').fill("Asia/Shanghai")
            page.locator('[data-profile-field="fact-source"]').fill("owner")
            before = len(requests)
            page.locator('[data-profile-action="save-fact"]').click()
            fact_request = wait_for_request(
                page,
                requests,
                before,
                "PUT",
                lambda path: path == f"/api/agents/{agent_id}/profile/facts/timezone",
            )
            fact_body = parse_body(fact_request)
            assert sorted(fact_body.keys()) == ["source", "value"], f"fact body {fact_body}"
            assert fact_body == {"value": "Asia/Shanghai", "source": "owner"}
            fact_item = page.locator('[data-profile-fact][data-fact-key="timezone"]')
            expect(fact_item).to_be_visible(timeout=15000)
            expect(fact_item.locator('[data-profile="fact-value"]')).to_have_text("Asia/Shanghai")
            expect(fact_item.locator('[data-profile="fact-meta"]')).to_contain_text(
                "owner · version 1"
            )
            fact_item.locator('[data-profile-action="edit-fact"]').click()
            expect(page.locator('[data-profile-field="fact-key"]')).to_have_value("timezone")
            expect(page.locator('[data-profile-field="fact-value"]')).to_have_value(
                "Asia/Shanghai"
            )
            page.locator('[data-profile-field="fact-value"]').fill(LONG_PROFILE_VALUE)
            page.locator('[data-profile-field="fact-source"]').fill("owner-note")
            before = len(requests)
            page.locator('[data-profile-action="save-fact"]').click()
            update_request = wait_for_request(
                page,
                requests,
                before,
                "PUT",
                lambda path: path == f"/api/agents/{agent_id}/profile/facts/timezone",
            )
            update_body = parse_body(update_request)
            assert update_body == {"value": LONG_PROFILE_VALUE, "source": "owner-note"}
            fact_item = page.locator('[data-profile-fact][data-fact-key="timezone"]')
            expect(fact_item.locator('[data-profile="fact-value"]')).to_contain_text(
                "office-17-primary-region", timeout=15000
            )
            expect(fact_item.locator('[data-profile="fact-meta"]')).to_contain_text(
                "owner-note · version 2"
            )
            facts_api = page.evaluate(
                """async (agentId) => {
                  const r = await fetch(`/api/agents/${agentId}/profile/facts`);
                  return { status: r.status, body: await r.json() };
                }""",
                agent_id,
            )
            assert facts_api["status"] == 200
            assert len(facts_api["body"]["facts"]) == 1
            assert facts_api["body"]["facts"][0]["key"] == "timezone"
            assert facts_api["body"]["facts"][0]["value"] == LONG_PROFILE_VALUE
            assert facts_api["body"]["facts"][0]["version"] == 2
            second_facts = page.evaluate(
                """async (agentId) => {
                  const r = await fetch(`/api/agents/${agentId}/profile/facts`);
                  return { status: r.status, body: await r.json() };
                }""",
                second_agent_id,
            )
            assert second_facts["status"] == 200 and second_facts["body"]["facts"] == []
            m = metrics(page)
            assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
                "long profile values widen the page"
            )
            screenshot(page, "desktop-1440x900-light-profile.png")

            # Profile view is Agent-scoped.
            select_agent(page, "Second Agent")
            wait_profile_settled(page)
            expect(page.locator('[data-profile="persona-empty"]')).to_be_visible()
            expect(page.locator('[data-profile="facts-empty"]')).to_be_visible()
            select_agent(page, "Lvy Ma")
            wait_profile_settled(page)
            expect(page.locator('[data-profile="persona-current"]')).to_be_visible()
            expect(page.locator('[data-profile-fact][data-fact-key="timezone"]')).to_be_visible()

            # Cognition status, per-Agent autonomy switches (all default off) and Host opt-in info.
            navigate(page, "cognition")
            wait_cognition_settled(page)
            assert page.locator("h1").inner_text() == "Cognition"
            expect(
                page.locator('[data-owner-nav="desktop"] [data-nav-item="cognition"]')
            ).to_have_attribute("aria-current", "page")
            expect(page.locator('[data-agent-selector="trigger"]')).to_contain_text("Lvy Ma")
            expect(page.locator('[data-cognition="version"]')).to_have_text("0")
            expect(page.locator('[data-cognition="focus"]')).to_have_text("None")
            expect(page.locator('[data-cognition="pending-reflections"]')).to_have_text("0")
            expect(page.locator('[data-cognition="updated-at"]')).not_to_be_empty()
            expect(page.locator('[data-cognition="committed-empty"]')).to_be_visible()
            expect(page.locator('[data-cognition="autonomy"]')).to_contain_text(
                "Per-Agent autonomy"
            )
            expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text(
                "off by default"
            )
            expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text(
                "Host opt-in"
            )
            for control_key in (
                "dreaming",
                "cognitive",
                "modelCognition",
                "radar",
                "worldWatch",
                "toolCalling",
                "memoryExtraction",
            ):
                control = page.locator(f'[data-autonomy-control="{control_key}"]')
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
            loops = page.locator('[data-cognition="loops-list"]')
            for loop_key in ("dreaming", "cognitive", "radar", "worldWatch"):
                row = loops.locator(f'[data-loop="{loop_key}"]')
                expect(row).to_have_attribute("data-loop-enabled", "false")
                expect(row).to_contain_text("Off")
            expect(page.locator('[data-cognition="loops-note"]')).to_contain_text("Host opt-in")
            screenshot(page, "desktop-1440x900-light-cognition.png")

            # Request boundary, no raw secrets, no autonomy mutations.
            assert_body_integrity(requests, boundary_start, "main-primary")
            body_text = page.locator("body").inner_text()
            assert_no_forbidden(body_text, "main-primary")
            all_paths = [(item["method"], urlparse(item["url"]).path) for item in requests]
            assert any(
                method == "POST" and path == f"/api/agents/{agent_id}/memory"
                for method, path in all_paths
            )
            assert any(
                method == "POST" and path.endswith("/delete") for method, path in all_paths
            )
            assert not any(
                method != "GET"
                and (path.endswith("/cognition") or path == "/api/management/stats")
                for method, path in all_paths
            ), "autonomy or cognition read-only route was mutated"
            assert_clean(errors, foreign, "main-primary")

            state_info.update(
                {
                    "state": context.storage_state(),
                    "agent_id": agent_id,
                    "second_agent_id": second_agent_id,
                }
            )
        except Exception as exc:
            print(f"DEBUG [main-primary] errors={errors} foreign={foreign}", file=sys.stderr)
            diagnose(page, "main-primary")
            failures.append(f"[main-primary] {exc}")
        finally:
            context.close()

    def run(label: str, action) -> None:
        try:
            action()
        except Exception as exc:
            print(f"DEBUG [{label}] {exc}", file=sys.stderr)
            failures.append(f"[{label}] {exc}")

    run("main-primary", primary_flow)
    if "state" not in state_info:
        return

    state = state_info["state"]

    def dark_desktop():
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "dark", storage_state=state
        )
        try:
            goto(page, DESKTOP, "dark")
            wait_owner(page)
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            m = metrics(page)
            assert_layout(m, "dark", False, "memory-dark-desktop")
            expect(page.locator("[data-memory-hit]").filter(has_text="zh-CN")).to_be_visible()
            screenshot(page, "desktop-1440x900-dark-memory.png")
            navigate(page, "profile")
            wait_profile_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "profile-dark-desktop")
            expect(page.locator('[data-profile="persona-current"]')).to_be_visible()
            expect(page.locator('[data-profile-fact][data-fact-key="timezone"]')).to_be_visible()
            screenshot(page, "desktop-1440x900-dark-profile.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "cognition-dark-desktop", expect_input=False)
            expect(page.locator('[data-cognition="version"]')).to_have_text("0")
            screenshot(page, "desktop-1440x900-dark-cognition.png")
            assert_clean(errors, foreign, "dark-desktop")
        finally:
            context.close()

    run("dark-desktop", dark_desktop)

    def zh_cn_desktop():
        context, page, errors, foreign, requests = open_case(
            browser, DESKTOP, "light", locale="zh-CN", storage_state=state
        )
        try:
            goto(page, DESKTOP, "light")
            wait_owner(page)
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            expect(page.locator("h1")).to_have_text("记忆")
            expect(page.locator('[data-memory="recall"]')).to_contain_text("回忆检索")
            expect(page.locator('[data-memory="recall"]')).to_contain_text("查询")
            expect(page.locator('[data-memory="recall"]')).to_contain_text("条数上限")
            expect(page.locator('[data-memory="write"]')).to_contain_text("记住一条事实")
            expect(page.locator("[data-memory-hit]")).to_contain_text("有效")
            screenshot(page, "desktop-1440x900-light-memory-zh-CN.png")
            navigate(page, "profile")
            wait_profile_settled(page)
            expect(page.locator("h1")).to_have_text("画像")
            expect(page.locator('[data-profile="persona"]')).to_contain_text("当前人设")
            expect(page.locator('[data-profile="facts"]')).to_contain_text("画像事实")
            expect(page.locator('[data-profile="permissions"]')).to_contain_text(
                "只控制风格"
            )
            screenshot(page, "desktop-1440x900-light-profile-zh-CN.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            expect(page.locator("h1")).to_have_text("认知")
            expect(page.locator('[data-cognition="status"]')).to_contain_text("认知状态")
            expect(page.locator('[data-cognition="autonomy"]')).to_contain_text("代理自主设置")
            expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text(
                "默认关闭"
            )
            expect(page.locator('[data-cognition="loops"]')).to_contain_text("后台循环")
            expect(page.locator('[data-cognition="loops-note"]')).to_contain_text("主机")
            screenshot(page, "desktop-1440x900-light-cognition-zh-CN.png")
            assert_clean(errors, foreign, "zh-CN-desktop")
        finally:
            context.close()

    run("zh-CN-desktop", zh_cn_desktop)

    def mobile_fleet():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", storage_state=state
        )
        try:
            goto(page, MOBILE, "light")
            wait_owner(page)
            assert page.locator('[data-owner-nav="mobile"]').is_visible()
            buttons = page.locator('[data-owner-nav="mobile"] button')
            assert buttons.count() == 6, f"mobile nav should have six items, got {buttons.count()}"
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            m = metrics(page)
            assert_layout(m, "light", False, "memory-mobile-light")
            expect(
                page.locator('[data-owner-nav="mobile"] [data-nav-item="memory"]')
            ).to_have_attribute("aria-current", "page")
            for index in range(buttons.count()):
                box = buttons.nth(index).bounding_box()
                assert box is not None and box["width"] >= 44 - TOLERANCE and box["height"] >= 44 - TOLERANCE, (
                    f"mobile nav touch target too small: {box}"
                )
            expect(page.locator("[data-memory-hit]").filter(has_text="zh-CN")).to_be_visible()
            screenshot(page, "mobile-390x844-light-memory.png")
            page.add_style_tag(
                content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
            )
            page.wait_for_timeout(150)
            m = metrics(page)
            assert m["mobileNav"] is not None, "mobile bottom nav missing"
            last_button = page.locator('[data-owner-nav="mobile"] button').last.bounding_box()
            assert (
                last_button is not None
                and last_button["y"] + last_button["height"]
                <= m["viewport"]["height"] - 34 + TOLERANCE
            ), "mobile nav ignores bottom safe area"
            # Mobile exclude confirmation focus and cancel.
            hit = page.locator("[data-memory-hit]").filter(has_text="zh-CN")
            hit.locator('[data-memory-action="exclude"]').click()
            confirm = page.locator('[data-memory="confirm"][data-memory-confirm="exclude"]')
            expect(confirm).to_be_visible()
            assert focus_info(page).get("insideConfirm"), "mobile confirmation did not take focus"
            screenshot(page, "mobile-390x844-light-memory-confirm.png")
            confirm.locator('[data-memory-action="confirm-cancel"]').click()
            expect(page.locator('[data-memory="confirm"]')).to_have_count(0)

            navigate(page, "profile")
            wait_profile_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "profile-mobile-light")
            expect(page.locator('[data-owner-nav="mobile"] [data-nav-item="profile"]')).to_have_attribute(
                "aria-current", "page"
            )
            expect(page.locator('[data-profile="persona-current"]')).to_be_visible()
            expect(page.locator('[data-profile-fact][data-fact-key="timezone"]')).to_contain_text(
                "office-17-primary-region"
            )
            screenshot(page, "mobile-390x844-light-profile.png")

            navigate(page, "cognition")
            wait_cognition_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "cognition-mobile-light", expect_input=False)
            expect(page.locator('[data-cognition="loops-list"]')).to_be_visible()
            screenshot(page, "mobile-390x844-light-cognition.png")

            navigate(page, "account")
            page.wait_for_selector('[data-mode="account"]', timeout=10000)
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            assert_clean(errors, foreign, "mobile-light")
        finally:
            context.close()

    run("mobile-light", mobile_fleet)

    def mobile_narrow():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE_NARROW, "light", storage_state=state
        )
        try:
            goto(page, MOBILE_NARROW, "light")
            wait_owner(page)
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            m = metrics(page)
            assert_layout(m, "light", False, "memory-mobile-narrow")
            buttons = page.locator('[data-owner-nav="mobile"] button')
            assert buttons.count() == 6
            for index in range(buttons.count()):
                box = buttons.nth(index).bounding_box()
                assert box is not None and box["width"] >= 44 - TOLERANCE, (
                    f"narrow mobile nav target too small: {box}"
                )
            screenshot(page, "mobile-320x640-light-memory.png")
            navigate(page, "profile")
            wait_profile_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "profile-mobile-narrow")
            screenshot(page, "mobile-320x640-light-profile.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "cognition-mobile-narrow", expect_input=False)
            screenshot(page, "mobile-320x640-light-cognition.png")
            assert_clean(errors, foreign, "mobile-narrow")
        finally:
            context.close()

    run("mobile-narrow", mobile_narrow)

    def mobile_dark():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "dark", storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            m = metrics(page)
            assert_layout(m, "dark", False, "memory-mobile-dark")
            screenshot(page, "mobile-390x844-dark-memory.png")
            navigate(page, "profile")
            wait_profile_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "profile-mobile-dark")
            screenshot(page, "mobile-390x844-dark-profile.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "cognition-mobile-dark", expect_input=False)
            screenshot(page, "mobile-390x844-dark-cognition.png")
            assert_clean(errors, foreign, "mobile-dark")
        finally:
            context.close()

    run("mobile-dark", mobile_dark)

    def mobile_reduced():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "dark", reduced=True, storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate(page, "memory")
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            m = metrics(page)
            assert_layout(m, "dark", True, "memory-mobile-reduced")
            assert m["reveal"] is not None and m["reveal"]["animationName"] == "none", (
                "reduced-motion reveal is still animated"
            )
            screenshot(page, "mobile-390x844-dark-memory-reduced-motion.png")
            assert_clean(errors, foreign, "mobile-reduced")
        finally:
            context.close()

    run("mobile-reduced", mobile_reduced)

    def error_states():
        modes = {
            "memory": "hold",
            "persona": "ok",
            "facts": "ok",
            "cognition": "ok",
            "stats": "ok",
        }
        held = []

        def handler(route):
            request = route.request
            if request.method != "GET":
                return False
            path = urlparse(request.url).path
            key = None
            if path.endswith("/memory"):
                key = "memory"
            elif path.endswith("/profile/persona"):
                key = "persona"
            elif path.endswith("/profile/facts"):
                key = "facts"
            elif path.endswith("/cognition"):
                key = "cognition"
            elif path == "/api/management/stats":
                key = "stats"
            if key is None:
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
            goto(page, DESKTOP_COMPACT, "light")
            wait_owner(page)

            navigate(page, "memory")
            page.wait_for_selector('[data-memory="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-memory-loading.png")
            release_held(page)
            ensure_scoped_agent(page, "Lvy Ma", wait_memory_settled)
            expect(page.locator("[data-memory-hit]").filter(has_text="zh-CN")).to_be_visible()

            modes["memory"] = "error"
            page.locator('[data-memory-action="refresh"]').click()
            page.wait_for_selector('[data-memory="error"]', timeout=10000)
            expect(page.locator('[data-memory="error"]')).to_contain_text(
                "memory store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-memory-error.png")

            modes["memory"] = "offline"
            page.locator('[data-memory-action="retry"]').click()
            page.wait_for_selector(
                '[data-memory="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-memory="error"]')).to_contain_text("unreachable")
            modes["memory"] = "ok"
            page.locator('[data-memory-action="retry"]').click()
            wait_memory_settled(page)
            expect(page.locator("[data-memory-hit]").filter(has_text="zh-CN")).to_be_visible()

            modes["persona"] = "hold"
            modes["facts"] = "error"
            navigate(page, "profile")
            page.wait_for_selector('[data-profile="persona-loading"]', timeout=10000)
            page.wait_for_selector('[data-profile="facts-error"]', timeout=10000)
            expect(page.locator('[data-profile="facts-error"]')).to_contain_text(
                "profile store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-profile-loading.png")
            release_held(page)
            page.wait_for_selector('[data-profile="persona-current"]', timeout=10000)
            expect(page.locator('[data-profile="facts-error"]')).to_be_visible()
            screenshot(page, "desktop-1024x768-light-profile-error.png")

            modes["facts"] = "offline"
            page.locator('[data-profile-action="retry-facts"]').click()
            page.wait_for_selector(
                '[data-profile="facts-error"][data-error-kind="network"]', timeout=10000
            )
            modes["facts"] = "ok"
            page.locator('[data-profile-action="retry-facts"]').click()
            wait_profile_settled(page)
            expect(page.locator('[data-profile-fact][data-fact-key="timezone"]')).to_be_visible()

            modes["cognition"] = "hold"
            modes["stats"] = "error"
            navigate(page, "cognition")
            page.wait_for_selector('[data-cognition="loading"]', timeout=10000)
            page.wait_for_selector('[data-cognition="loops-error"]', timeout=10000)
            expect(page.locator('[data-cognition="loops-error"]')).to_contain_text(
                "Loop configuration did not load"
            )
            release_held(page)
            page.wait_for_selector('[data-cognition="committed-empty"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-cognition-error.png")

            modes["cognition"] = "offline"
            modes["stats"] = "offline"
            page.locator('[data-cognition="refresh"]').click()
            page.wait_for_selector(
                '[data-cognition="error"][data-error-kind="network"]', timeout=10000
            )
            page.wait_for_selector(
                '[data-cognition="loops-error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-cognition="error"]')).to_contain_text("unreachable")
            modes["cognition"] = "ok"
            modes["stats"] = "ok"
            page.locator('[data-cognition="refresh"]').click()
            wait_cognition_settled(page)
            expect(page.locator('[data-cognition="version"]')).to_have_text("0")
            expect(page.locator('[data-cognition="loops-list"]')).to_be_visible()
            assert not foreign, f"error states external requests: {foreign}"
            assert not errors, f"error states browser errors: {errors}"
        finally:
            for route in held:
                try:
                    route.abort()
                except Exception:
                    pass
            context.close()

    run("error-states", error_states)


def phase_loops(browser, failures: list[str]) -> None:
    label = "loops-on"
    context, page, errors, foreign, requests = open_case(browser, DESKTOP, "light")
    try:
        goto(page, DESKTOP, "light")
        complete_setup(page)
        page.wait_for_selector('[data-roster="list"]', timeout=15000)
        agents = get_roster(page)
        assert len(agents) == 1
        agent_id = agents[0]["agentId"]
        # The Host env opt-in alone is insufficient: opt this Agent into the
        # deterministic Cognitive loop explicitly through the owner API.
        opted_in = page.evaluate(
            """async (agentId) => {
              const r = await fetch(`/api/agents/${agentId}/autonomy`, {
                method: "PUT",
                headers: { "content-type": "application/json" },
                body: JSON.stringify({
                  expectedVersion: 0,
                  settings: {
                    dreaming: false,
                    cognitive: true,
                    modelCognition: false,
                    radar: false,
                    worldWatch: false,
                  },
                }),
              });
              return { status: r.status, body: await r.json() };
            }""",
            agent_id,
        )
        assert opted_in["status"] == 200 and opted_in["body"]["version"] == 1, (
            f"per-Agent cognitive opt-in failed: {opted_in}"
        )
        boundary_start = len(requests)

        deadline = time.time() + 20
        committed = None
        while time.time() < deadline:
            state = page.evaluate(
                """async (agentId) => {
                  const r = await fetch(`/api/agents/${agentId}/cognition`);
                  return await r.json();
                }""",
                agent_id,
            )
            if state.get("committed"):
                committed = state["committed"]
                break
            page.wait_for_timeout(400)
        assert committed is not None, "cognitive loop did not commit an action"
        assert committed["action"] in {
            "Observe",
            "Explore",
            "Learn",
            "Continue",
            "Reflect",
            "Propose",
            "Communicate",
            "Wait",
            "Rest",
            "ExecuteAuthorized",
        }, f"unexpected committed action: {committed}"

        navigate(page, "cognition")
        wait_cognition_settled(page)
        expect(page.locator('[data-cognition="committed-empty"]')).to_have_count(0)
        expect(page.locator('[data-cognition="committed-action"]')).not_to_be_empty()
        expect(page.locator('[data-cognition="committed-scope"]')).not_to_be_empty()
        expect(page.locator('[data-cognition="committed-outcome"]')).not_to_be_empty()
        expect(page.locator('[data-cognition="committed-time"]')).not_to_be_empty()
        expect(page.locator('[data-cognition="committed-proposal"]')).not_to_be_empty()
        cognitive_row = page.locator('[data-loop="cognitive"]')
        expect(cognitive_row).to_have_attribute("data-loop-enabled", "true")
        expect(cognitive_row).to_contain_text("On")
        expect(cognitive_row).to_contain_text("1s interval")
        for loop_key in ("dreaming", "radar", "worldWatch"):
            row = page.locator(f'[data-loop="{loop_key}"]')
            expect(row).to_have_attribute("data-loop-enabled", "false")
            expect(row).to_contain_text("Off")
        expect(
            page.locator('[data-autonomy-control="cognitive"] [role="switch"]')
        ).to_have_attribute("aria-checked", "true")
        for control_key in (
            "dreaming",
            "modelCognition",
            "radar",
            "worldWatch",
            "toolCalling",
            "memoryExtraction",
        ):
            expect(
                page.locator(f'[data-autonomy-control="{control_key}"] [role="switch"]')
            ).to_have_attribute("aria-checked", "false")
        expect(page.locator('[data-autonomy="controls"] [role="switch"]')).to_have_count(7)
        expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text("off by default")
        expect(page.locator('[data-cognition="loops-note"]')).to_contain_text("Host opt-in")
        assert_body_integrity(requests, boundary_start, label)
        assert_no_forbidden(page.locator("body").inner_text(), label)
        screenshot(page, "desktop-1440x900-light-cognition-loop-on.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=("main", "loops"), required=True)
    args = parser.parse_args()
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    failures: list[str] = []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                if args.phase == "main":
                    phase_main(browser, failures)
                else:
                    phase_loops(browser, failures)
            finally:
                browser.close()
    except Exception as exc:
        print(f"DEBUG [fatal] {exc}", file=sys.stderr)
        failures.append(f"[fatal] {exc}")
    if failures:
        print("SW-0063 FAILURES:", file=sys.stderr)
        for failure in failures:
            print(f"- {failure}", file=sys.stderr)
        return 1
    print(f"SW-0063 {args.phase} phase passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
