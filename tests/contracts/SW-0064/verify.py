#!/usr/bin/env python3
"""SW-0064 real-Host browser verification for owner Tasks, Tools and Inbox.

The Host, disposable PostgreSQL, synthetic provider, local mock MCP stdio
fixture and reviewed-skill fixture are started by runner.mjs. Uses loopback
URLs only, blocks non-local requests, and covers task plans/checkpoints,
scoped approval cards/decisions, tool grants, read-only skills, read-only and
approval-gated tool execution with result/isError display, durable Inbox
lifecycle, loading/empty/error/offline/conflict/expired states, zh-CN, dark,
light, reduced motion, keyboard/focus, safe area and desktop/mobile layouts.
"""

import argparse
import json
import os
import sys
import time
from datetime import datetime, timedelta
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0064_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0064_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0064_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0064_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0064_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0064_SECRET_VALUE", "")
ENDPOINT = os.environ.get("SW0064_ENDPOINT", "")
SKILL_NAME = os.environ.get("SW0064_SKILL_NAME", "reviewed-check")
OWNER = "owner-sw0064-browser"
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
FORBIDDEN_SECRETS = [
    value for value in (SECRET_NAME, SECRET_VALUE, ENDPOINT) if value
]

DESKTOP = {"layout": "desktop", "width": 1440, "height": 900}
DESKTOP_COMPACT = {"layout": "desktop", "width": 1024, "height": 768}
MOBILE = {"layout": "mobile", "width": 390, "height": 844}
MOBILE_NARROW = {"layout": "mobile", "width": 320, "height": 640}


def future_local(days: int = 1, minutes: int = 0) -> str:
    return (datetime.now() + timedelta(days=days, minutes=minutes)).strftime(
        "%Y-%m-%dT%H:%M"
    )


def past_local(minutes: int = 5) -> str:
    return (datetime.now() - timedelta(minutes=minutes)).strftime("%Y-%m-%dT%H:%M")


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
    logs: list[str] = []
    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))

    def console_message(message):
        if message.type in {"log", "info", "debug", "warning"}:
            logs.append(message.text)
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

    page.on("console", console_message)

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
    return context, page, errors, foreign, requests, logs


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


def navigate_mobile(page, label: str) -> None:
    trigger = page.locator('[data-mobile-more="trigger"]')
    expect(trigger).to_be_visible(timeout=10000)
    trigger.click()
    item = page.locator('[role="menuitemradio"]').filter(has_text=label).first
    expect(item).to_be_visible(timeout=5000)
    item.click()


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
            if item["method"] == method and path_predicate(
                urlparse(item["url"]).path
            ):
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
            field: el.getAttribute('data-tasks-field') ||
              el.getAttribute('data-tools-field') || null,
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
            fieldBorderColor: fs ? fs.borderColor : null,
            fieldBoxShadow: fs ? fs.boxShadow : null,
            insideCancel: el.closest('[data-tasks="cancel-confirm"]') !== null,
            insideDecision: el.closest('[data-tasks="decision-confirm"]') !== null,
            insideExecute: el.closest('[data-tasks="execution-confirm"]') !== null,
            insideRevoke: el.closest('[data-tools="grant-confirm"]') !== null,
          };
        }"""
    )


def screenshot(page, name: str) -> None:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(SCREENSHOTS / name), animations="disabled", caret="hide")


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def assert_no_forbidden(text: str, label: str) -> None:
    for value in FORBIDDEN_SECRETS + [CREDENTIAL, SETUP_CODE]:
        if value:
            assert value not in text, f"[{label}] exposed forbidden value '{value}'"


def assert_body_integrity(requests: list[dict], start: int, label: str) -> None:
    for item in requests[start:]:
        path = urlparse(item["url"]).path
        body = item["body"]
        if body:
            for forbidden in FORBIDDEN_SECRETS + [CREDENTIAL, SETUP_CODE]:
                if forbidden:
                    assert forbidden not in body, (
                        f"[{label}] secret leaked in request {path}"
                    )
            try:
                parsed = json.loads(body)
            except Exception:
                parsed = None
            if isinstance(parsed, dict):
                for key in (
                    "ownerUserId",
                    "agentId",
                    "secretKeyName",
                    "endpoint",
                    "price",
                ):
                    assert key not in parsed, (
                        f"[{label}] request {path} sent forbidden field {key}"
                    )


def wait_tasks_settled(page) -> None:
    page.wait_for_selector('[data-tasks="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const loading = document.querySelector('[data-tasks="loading"]');
          const done = document.querySelector(
            '[data-tasks="empty"], [data-tasks="rows"], [data-tasks="error"]'
          );
          return !loading && !!done;
        }""",
        timeout=15000,
    )


def wait_detail_ready(page) -> None:
    page.wait_for_function(
        """() => {
          const loading = document.querySelector('[data-tasks="detail-loading"]');
          const ready = document.querySelector(
            '[data-tasks="detail"] [data-tasks="state"]'
          );
          const error = document.querySelector('[data-tasks="detail-error"]');
          return !loading && (!!ready || !!error);
        }""",
        timeout=15000,
    )


def wait_tools_settled(page) -> None:
    page.wait_for_selector('[data-tools="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const catalogLoading =
            document.querySelector('[data-tools="catalog-loading"]');
          const grantsLoading =
            document.querySelector('[data-tools="grants-loading"]');
          const catalogDone = document.querySelector(
            '[data-tools="mcp"], [data-tools="catalog-error"]'
          );
          const grantsDone = document.querySelector(
            '[data-tools="grants-list"], [data-tools="grants-empty"], [data-tools="grants-error"]'
          );
          return !catalogLoading && !grantsLoading && !!catalogDone && !!grantsDone;
        }""",
        timeout=15000,
    )


def wait_inbox_settled(page) -> None:
    page.wait_for_selector('[data-inbox="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const loading = document.querySelector('[data-inbox="loading"]');
          const done = document.querySelector(
            '[data-inbox="empty"], [data-inbox="list"], [data-inbox="error"]'
          );
          return !loading && !!done;
        }""",
        timeout=15000,
    )


def select_menu_option(page, trigger_selector: str, option_text: str) -> None:
    page.locator(trigger_selector).click()
    item = page.locator('[role="menuitemradio"]').filter(has_text=option_text).first
    expect(item).to_be_visible(timeout=5000)
    item.click()


def create_task_api(page, agent_id: str, payload: dict) -> dict:
    result = page.evaluate(
        """async ({agentId, payload}) => {
          const response = await fetch(`/api/agents/${agentId}/tasks`, {
            method: 'POST',
            headers: {'content-type': 'application/json'},
            body: JSON.stringify(payload),
          });
          return {status: response.status, body: await response.json()};
        }""",
        {"agentId": agent_id, "payload": payload},
    )
    assert result["status"] == 200, f"API task create failed: {result}"
    return result["body"]["task"]


def start_task_api(page, agent_id: str, task_id: str) -> dict:
    result = page.evaluate(
        """async ({agentId, taskId}) => {
          const response = await fetch(
            `/api/agents/${agentId}/tasks/${taskId}/start`,
            {method: 'POST'}
          );
          return {status: response.status, body: await response.json()};
        }""",
        {"agentId": agent_id, "taskId": task_id},
    )
    assert result["status"] == 200, f"API task start failed: {result}"
    return result["body"]


def wait_inbox_api(page, agent_id: str, minimum: int, timeout: float = 35.0) -> list[dict]:
    deadline = time.time() + timeout
    last = []
    while time.time() < deadline:
        last = page.evaluate(
            "async (agentId) => (await (await fetch(`/api/agents/${agentId}/inbox`)).json()).items ?? []",
            agent_id,
        )
        if len(last) >= minimum:
            return last
        page.wait_for_timeout(300)
    raise AssertionError(
        f"Timed out waiting for {minimum} Inbox items; last count {len(last)}"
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
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
    };
  };
  const scroll = document.querySelector('.scroll-region');
  return {
    viewport: {width: window.innerWidth, height: window.innerHeight},
    shell: rect('[data-shell]'),
    scrollRegion: scroll ? {
      scrollWidth: scroll.scrollWidth, clientWidth: scroll.clientWidth,
      scrollHeight: scroll.scrollHeight, clientHeight: scroll.clientHeight,
    } : null,
    heading: rect('h1'),
    card: rect('[data-tasks="detail"], [data-tasks="list"], [data-tools="catalog"], [data-inbox="panel"]'),
    cardStyle: style('[data-tasks="detail"], [data-tasks="list"], [data-tools="catalog"], [data-inbox="panel"]'),
    buttonStyle: style('button.shape-control'),
    inputStyle: style('.input-field'),
    reveal: style('.view-reveal'),
    docScrollWidth: document.documentElement.scrollWidth,
    mobileNav: rect('[data-owner-nav="mobile"]'),
    mobileMore: rect('[data-mobile-more="trigger"]'),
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
    expect_card: bool = True,
    expect_input: bool = False,
) -> None:
    vw = m["viewport"]["width"]
    vh = m["viewport"]["height"]
    assert m["shell"] is not None, f"[{label}] missing app shell"
    assert m["shell"]["width"] <= vw + TOLERANCE, f"[{label}] shell wider than viewport"
    assert m["shell"]["height"] <= vh + TOLERANCE, f"[{label}] shell taller than viewport"
    assert m["docScrollWidth"] <= vw + TOLERANCE, (
        f"[{label}] document horizontal overflow: {m['docScrollWidth']} > {vw}"
    )
    if m["scrollRegion"] is not None:
        assert (
            m["scrollRegion"]["scrollWidth"]
            <= m["scrollRegion"]["clientWidth"] + TOLERANCE + 1
        ), f"[{label}] main scroll region horizontal overflow: {m['scrollRegion']}"
    assert m["heading"] is not None and m["heading"]["height"] > 0, (
        f"[{label}] heading missing"
    )
    if expect_card:
        assert m["card"] is not None and m["cardStyle"] is not None, (
            f"[{label}] card surface missing"
        )
        assert m["cardStyle"]["borderRadius"] in {"20px", "24px"}, (
            f"[{label}] superellipse card radius {m['cardStyle']['borderRadius']}"
        )
    if m["buttonStyle"] is not None:
        assert m["buttonStyle"]["borderRadius"] == "12px", (
            f"[{label}] superellipse button radius {m['buttonStyle']['borderRadius']}"
        )
    if expect_input and m["inputStyle"] is not None:
        assert m["inputStyle"]["borderRadius"] == "14px", (
            f"[{label}] superellipse input radius {m['inputStyle']['borderRadius']}"
        )
    if reduced:
        assert m["reveal"] is None or m["reveal"]["animationName"] == "none", (
            f"[{label}] reduced-motion reveal animated"
        )
        if m["buttonStyle"] is not None:
            durations = m["buttonStyle"]["transitionDuration"].replace(",", " ").split()
            assert all(part == "0s" for part in durations), (
                f"[{label}] reduced-motion button transition remains: {m['buttonStyle']['transitionDuration']}"
            )


def open_task_detail(page, title: str) -> str:
    row = page.locator('[data-tasks="row"]').filter(has_text=title).first
    expect(row).to_be_visible(timeout=10000)
    task_id = row.get_attribute("data-task-id")
    assert task_id, f"task row for {title} has no id"
    row.click()
    wait_detail_ready(page)
    expect(page.locator('[data-tasks="detail"]')).to_contain_text(title)
    return task_id


def fill_create_task(
    page,
    *,
    title: str,
    steps: list[tuple[str, str]],
    deadline: str,
    max_checkpoints: str | None = None,
) -> None:
    if page.locator('[data-tasks="create"]').count() > 0:
        page.locator('[data-tasks-action="create-cancel"]').click()
    page.locator('[data-tasks="new"]').click()
    expect(page.locator('[data-tasks="create"]')).to_be_visible()
    page.locator('[data-tasks-field="create-title"]').fill(title)
    while page.locator('[data-tasks="create-step"]').count() < len(steps):
        page.locator('[data-tasks-action="add-step"]').click()
    for index, (step_id, description) in enumerate(steps):
        step = page.locator('[data-tasks="create-step"]').nth(index)
        step.locator('[data-tasks-field="create-step-id"]').fill(step_id)
        step.locator('[data-tasks-field="create-step-description"]').fill(description)
    if max_checkpoints is not None:
        page.locator('[data-tasks-field="create-max-checkpoints"]').fill(max_checkpoints)
    page.locator('[data-tasks-field="create-deadline"]').fill(deadline)


def main_phase(browser, failures: list[str]) -> None:
    state_info: dict = {}

    def primary_flow():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "light"
        )
        try:
            goto(page, DESKTOP, "light")
            complete_setup(page)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            agents = get_roster(page)
            assert len(agents) == 1 and agents[0]["name"] == "Lvy Ma", (
                f"unexpected roster {agents}"
            )
            agent_id = agents[0]["agentId"]
            boundary_start = len(requests)

            storage = page.evaluate(
                """() => ({
                  local: JSON.stringify(localStorage),
                  session: JSON.stringify(sessionStorage),
                })"""
            )
            assert CREDENTIAL not in storage["local"] + storage["session"]
            assert SETUP_CODE not in storage["local"] + storage["session"]

            # Keyboard navigation from chat to Tasks with visible focus ring.
            page.locator("h1").first.click()
            keyboard_found = False
            for _ in range(14):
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
                if info.get("item") == "tasks":
                    keyboard_found = True
                    assert info.get("focusVisible"), "keyboard focus is not :focus-visible"
                    assert info.get("outlineStyle") == "solid", f"nav focus outline {info}"
                    assert info.get("outlineWidth") == "2px", f"nav focus outline {info}"
                    assert info.get("outlineColor") == RING_LIGHT, f"nav focus color {info}"
                    break
            assert keyboard_found, "keyboard Tab did not reach the Tasks nav item"
            page.keyboard.press("Enter")
            wait_tasks_settled(page)
            expect(
                page.locator('[data-owner-nav="desktop"] [data-nav-item="tasks"]')
            ).to_have_attribute("aria-current", "page")
            expect(page.locator('[data-tasks="empty"]')).to_be_visible()
            screenshot(page, "desktop-1440x900-light-tasks-empty.png")

            # ---- Tools catalog, skill viewer and grants ----
            navigate(page, "tools")
            wait_tools_settled(page)
            expect(
                page.locator('[data-tools="mcp-tool"][data-tool-name="mock:echo"]')
            ).to_be_visible()
            expect(
                page.locator('[data-tools="mcp-tool"][data-tool-name="mock:fail"]')
            ).to_be_visible()
            expect(page.locator('[data-tools="grants-empty"]')).to_be_visible()
            skill = page.locator(
                f'[data-tools="skill"][data-skill-name="{SKILL_NAME}"]'
            )
            expect(skill).to_be_visible()
            expect(skill).to_contain_text("Reviewed skill fixture")
            expect(skill).to_contain_text("never executes")
            page.locator(
                f'[data-tools-action="view-skill"][data-skill-name="{SKILL_NAME}"]'
            ).click()
            body = page.locator('[data-tools="skill-body"]')
            expect(body).to_be_visible(timeout=10000)
            expect(body).to_contain_text("shown read-only in the owner Tools view")
            assert page.locator('[data-tools="skill-detail"] input, [data-tools="skill-detail"] textarea').count() == 0, (
                "skill viewer rendered an editable control"
            )
            screenshot(page, "desktop-1440x900-light-tools.png")

            # Grant issue validation and issue.
            page.locator('[data-tools-action="new-grant"]').click()
            expect(page.locator('[data-tools="grant-form"]')).to_be_visible()
            page.locator('[data-tools-field="grant-prefix"]').fill("/absolute")
            page.locator('[data-tools-field="grant-expires"]').fill(past_local())
            before = len(requests)
            page.locator('[data-tools-action="grant-submit"]').click()
            expect(page.locator('[data-tools-field="grant-prefix"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "grant-prefix", (
                "invalid grant prefix did not take focus"
            )
            assert not any(
                urlparse(item["url"]).path.endswith("/tool-grants")
                and item["method"] == "POST"
                for item in requests[before:]
            ), "invalid grant was submitted"
            page.locator('[data-tools-field="grant-prefix"]').fill("workspace/reports")
            page.locator('[data-tools-action="grant-submit"]').click()
            expect(page.locator('[data-tools-field="grant-expires"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "grant-expires", (
                "invalid grant expiry did not take focus"
            )
            page.locator('[data-tools-field="grant-expires"]').fill(future_local(30))
            before = len(requests)
            page.locator('[data-tools-action="grant-submit"]').click()
            issued = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tool-grants",
            )
            issued_body = parse_body(issued)
            assert sorted(issued_body.keys()) == [
                "class",
                "expiresAt",
                "resourcePrefix",
                "toolName",
            ], f"grant body fields: {sorted(issued_body.keys())}"
            assert issued_body["toolName"] == "mock:echo"
            assert issued_body["resourcePrefix"] == "workspace/reports"
            assert issued_body["class"] == "ReadOnly"
            expect(page.locator('[data-tools="grant"]')).to_have_count(1, timeout=15000)
            expect(page.locator('[data-tools="grants-notice"]')).to_contain_text(
                "Tool grant issued"
            )

            # External mock:echo grant.
            page.locator('[data-tools-action="new-grant"]').click()
            page.locator('[data-tools-field="grant-prefix"]').fill("workspace/reports")
            select_menu_option(
                page, '[data-tools="grant-class-trigger"]', "External"
            )
            page.locator('[data-tools-field="grant-expires"]').fill(future_local(30))
            before = len(requests)
            page.locator('[data-tools-action="grant-submit"]').click()
            issued_external = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tool-grants",
            )
            assert parse_body(issued_external)["class"] == "External"
            expect(page.locator('[data-tools="grant"]')).to_have_count(2, timeout=15000)

            # Read-only mock:fail grant.
            page.locator('[data-tools-action="new-grant"]').click()
            select_menu_option(
                page, '[data-tools="grant-tool-trigger"]', "mock:fail"
            )
            page.locator('[data-tools-field="grant-prefix"]').fill("workspace/reports")
            page.locator('[data-tools-field="grant-expires"]').fill(future_local(30))
            before = len(requests)
            page.locator('[data-tools-action="grant-submit"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tool-grants",
            )
            expect(page.locator('[data-tools="grant"]')).to_have_count(3, timeout=15000)

            # Temporary grant to verify revoke confirmation/cancel/confirm.
            page.locator('[data-tools-action="new-grant"]').click()
            page.locator('[data-tools-field="grant-prefix"]').fill("workspace/temp")
            page.locator('[data-tools-field="grant-expires"]').fill(future_local(30))
            page.locator('[data-tools-action="grant-submit"]').click()
            expect(page.locator('[data-tools="grant"]')).to_have_count(4, timeout=15000)
            temp = page.locator('[data-tools="grant"]').filter(has_text="workspace/temp")
            expect(temp).to_be_visible()
            temp.locator('[data-tools-action="revoke"]').click()
            confirm = temp.locator('[data-tools="grant-confirm"]')
            expect(confirm).to_be_visible()
            assert focus_info(page).get("insideRevoke"), (
                "grant revoke confirmation did not take focus"
            )
            temp.locator('[data-tools-action="revoke-cancel"]').click()
            expect(confirm).to_have_count(0)
            temp.locator('[data-tools-action="revoke"]').click()
            expect(confirm).to_be_visible()
            before = len(requests)
            temp.locator('[data-tools-action="revoke-confirm"]').click()
            revoked = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path.endswith("/revoke") and "/tool-grants/" in path,
            )
            assert revoked["body"] is None, "revoke sent an unexpected body"
            expect(
                page.locator('[data-tools="grant"]').filter(has_text="workspace/temp")
            ).to_have_attribute("data-grant-revoked", "true", timeout=10000)
            expect(page.locator('[data-tools="grants-notice"]')).to_contain_text(
                "Tool grant revoked"
            )

            # ---- Tasks ----
            navigate(page, "tasks")
            wait_tasks_settled(page)
            expect(page.locator('[data-tasks="empty"]')).to_be_visible()

            # Create validation.
            page.locator('[data-tasks="new"]').click()
            expect(page.locator('[data-tasks="create"]')).to_be_visible()
            page.locator('[data-tasks-action="create-submit"]').click()
            expect(page.locator('[data-tasks-field="create-title"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "create-title"
            page.locator('[data-tasks-field="create-title"]').fill("UI Task A")
            page.locator('[data-tasks-field="create-step-description"]').fill(
                "Prepare report"
            )
            page.locator('[data-tasks-action="add-step"]').click()
            expect(page.locator('[data-tasks="create-step"]')).to_have_count(2)
            page.locator('[data-tasks-field="create-max-checkpoints"]').fill("1")
            page.locator('[data-tasks-action="create-submit"]').click()
            expect(
                page.locator('[data-tasks-field="create-max-checkpoints"]')
            ).to_have_attribute("aria-invalid", "true")
            assert focus_info(page).get("field") == "create-max-checkpoints"
            page.locator('[data-tasks-field="create-max-checkpoints"]').fill("2")
            second_step = page.locator('[data-tasks="create-step"]').nth(1)
            second_step.locator('[data-tasks-field="create-step-id"]').fill("step-2")
            second_step.locator('[data-tasks-field="create-step-description"]').fill(
                "Run tool"
            )
            page.locator('[data-tasks-field="create-deadline"]').fill(future_local(2))
            before = len(requests)
            page.locator('[data-tasks-action="create-submit"]').click()
            created = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tasks",
            )
            create_body = parse_body(created)
            assert sorted(create_body.keys()) == [
                "deadline",
                "maxCheckpoints",
                "steps",
                "title",
            ], f"task create body fields: {sorted(create_body.keys())}"
            assert create_body["title"] == "UI Task A"
            assert create_body["maxCheckpoints"] == 2
            assert create_body["steps"] == [
                {"stepId": "step-1", "description": "Prepare report"},
                {"stepId": "step-2", "description": "Run tool"},
            ]
            wait_tasks_settled(page)
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="detail"]')).to_contain_text("UI Task A")
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Created")
            expect(page.locator('[data-tasks="next-step"]')).to_contain_text(
                "step-1 — Prepare report"
            )
            expect(page.locator('[data-tasks="step"]')).to_have_count(2)
            expect(page.locator('[data-tasks="notice"]')).to_contain_text(
                "Task plan created"
            )
            task_a_id = page.locator('[data-tasks="task-id"]').inner_text().strip()
            assert task_a_id, "task detail missing task id"

            # Start and checkpoint validation.
            before = len(requests)
            page.locator('[data-tasks-action="start"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tasks/{task_a_id}/start",
            )
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Running")
            expect(page.locator('[data-tasks="notice"]')).to_contain_text(
                "Task started"
            )
            page.locator('[data-tasks-action="checkpoint-submit"]').click()
            expect(page.locator('[data-tasks-field="checkpoint-output"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "checkpoint-output"
            page.locator('[data-tasks-field="checkpoint-output"]').fill(
                "step one output"
            )
            before = len(requests)
            page.locator('[data-tasks-action="checkpoint-submit"]').click()
            checkpoint_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/tasks/{task_a_id}/checkpoint",
            )
            checkpoint_body = parse_body(checkpoint_req)
            assert checkpoint_body == {
                "stepId": "step-1",
                "output": "step one output",
            }, f"checkpoint body: {checkpoint_body}"
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="next-step"]')).to_contain_text(
                "step-2 — Run tool"
            )
            expect(page.locator('[data-tasks="checkpoint"]')).to_have_count(1)
            expect(page.locator('[data-tasks="checkpoint"]')).to_contain_text(
                "step one output"
            )
            expect(page.locator('[data-tasks="step"]').nth(0)).to_contain_text("Done")
            expect(page.locator('[data-tasks="step"]').nth(1)).to_contain_text("Current")
            screenshot(page, "desktop-1440x900-light-task-detail.png")

            # Approval request validation.
            page.locator('[data-tasks-field="approval-resource"]').fill("/abs")
            page.locator('[data-tasks-action="approval-submit"]').click()
            expect(page.locator('[data-tasks-field="approval-resource"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "approval-resource"
            page.locator('[data-tasks-field="approval-resource"]').fill(
                "workspace/reports/q1.txt"
            )
            page.locator('[data-tasks-action="approval-submit"]').click()
            expect(page.locator('[data-tasks-field="approval-reason"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            page.locator('[data-tasks-field="approval-reason"]').fill(
                "Run approved external echo"
            )
            page.locator('[data-tasks-field="approval-lifetime"]').fill("0")
            page.locator('[data-tasks-action="approval-submit"]').click()
            expect(page.locator('[data-tasks-field="approval-lifetime"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "approval-lifetime"
            page.locator('[data-tasks-field="approval-lifetime"]').fill("600")
            before = len(requests)
            page.locator('[data-tasks-action="approval-submit"]').click()
            approval_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/tasks/{task_a_id}/approvals",
            )
            approval_body = parse_body(approval_req)
            assert sorted(approval_body.keys()) == [
                "class",
                "lifetimeSeconds",
                "reason",
                "resource",
                "toolName",
            ], f"approval request body fields: {sorted(approval_body.keys())}"
            assert approval_body["toolName"] == "mock:echo"
            assert approval_body["resource"] == "workspace/reports/q1.txt"
            assert approval_body["class"] == "External"
            assert approval_body["lifetimeSeconds"] == 600
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="approval"]')).to_have_count(1)
            approval_a = page.locator('[data-tasks="approval"]').first
            approval_a_id = approval_a.get_attribute("data-approval-id")
            assert approval_a_id
            expect(approval_a).to_contain_text("mock:echo")
            expect(approval_a).to_contain_text("workspace/reports/q1.txt")
            expect(approval_a).to_contain_text("External")
            expect(approval_a).to_contain_text("Pending")

            # Second and third pending approvals for reject/revoke decisions.
            for resource, reason in [
                ("workspace/reports/q2.txt", "Reject this external call"),
                ("workspace/reports/q3.txt", "Revoke this external call"),
            ]:
                page.locator('[data-tasks-field="approval-resource"]').fill(resource)
                page.locator('[data-tasks-field="approval-reason"]').fill(reason)
                page.locator('[data-tasks-field="approval-lifetime"]').fill("600")
                before = len(requests)
                page.locator('[data-tasks-action="approval-submit"]').click()
                wait_for_request(
                    page,
                    requests,
                    before,
                    "POST",
                    lambda path: path
                    == f"/api/agents/{agent_id}/tasks/{task_a_id}/approvals",
                )
                wait_detail_ready(page)
            expect(page.locator('[data-tasks="approval"]')).to_have_count(3)
            cards = page.locator('[data-tasks="approval"]')
            approval_ids = []
            for index in range(3):
                card = cards.nth(index)
                approval_ids.append(card.get_attribute("data-approval-id"))
            approve_id = approval_a_id
            other_ids = [value for value in approval_ids if value != approve_id]
            assert len(other_ids) == 2, "approval cards missing after creating three"

            def decide(approval_id: str, action: str, decision: str, expected_state: str):
                card = page.locator(
                    f'[data-tasks="approval"][data-approval-id="{approval_id}"]'
                )
                card.locator(f'[data-tasks-action="{action}"]').click()
                confirm = card.locator('[data-tasks="decision-confirm"]')
                expect(confirm).to_be_visible()
                confirm_text = confirm.inner_text()
                assert "mock:echo" in confirm_text
                assert "External" in confirm_text
                assert "workspace/reports/" in confirm_text
                assert focus_info(page).get("insideDecision"), (
                    "decision confirmation did not take focus"
                )
                before = len(requests)
                card.locator('[data-tasks-action="decision-confirm"]').click()
                req = wait_for_request(
                    page,
                    requests,
                    before,
                    "POST",
                    lambda path: path.endswith(
                        f"/approvals/{approval_id}/decision"
                    ),
                )
                assert parse_body(req) == {"decision": decision}
                wait_detail_ready(page)
                card = page.locator(
                    f'[data-tasks="approval"][data-approval-id="{approval_id}"]'
                )
                expect(card).to_have_attribute("data-approval-state", expected_state)
                expect(card).to_contain_text(expected_state)
                expect(card).not_to_contain_text("Approve…")
                expect(card).to_contain_text(OWNER)

            decide(approve_id, "decide-approve", "Approved", "Approved")
            decide(other_ids[0], "decide-reject", "Rejected", "Rejected")
            decide(other_ids[1], "decide-revoke", "Revoked", "Revoked")
            expect(page.locator('[data-tasks="notice"]')).to_contain_text(
                "Approval decision saved"
            )
            page.locator('[data-tasks="approvals"]').scroll_into_view_if_needed()
            screenshot(page, "desktop-1440x900-light-task-approvals.png")

            # ---- Tool execution preflight and explicit confirmation ----
            page.locator('[data-tasks-field="execution-resource"]').fill(
                "workspace/reports/read.txt"
            )
            page.locator('[data-tasks-field="execution-arguments"]').fill(
                '{"text":"readonly-ui-ok"}'
            )
            expect(page.locator('[data-tasks-preflight="task"]')).to_have_attribute(
                "data-preflight-ready", "true"
            )
            expect(page.locator('[data-tasks-preflight="grant"]')).to_have_attribute(
                "data-preflight-ready", "true"
            )
            expect(page.locator('[data-tasks-preflight="approval"]')).to_have_attribute(
                "data-preflight-ready", "true"
            )
            expect(page.locator('[data-tasks-action="execute-open"]')).to_be_enabled()
            execute_before = sum(
                1
                for item in requests
                if urlparse(item["url"]).path.endswith("/tools/execute")
            )
            page.locator('[data-tasks-action="execute-open"]').click()
            exec_confirm = page.locator('[data-tasks="execution-confirm"]')
            expect(exec_confirm).to_be_visible()
            expect(exec_confirm).to_contain_text("Read-only")
            expect(exec_confirm).to_contain_text("workspace/reports/read.txt")
            assert focus_info(page).get("insideExecute"), (
                "execution confirmation did not take focus"
            )
            page.locator('[data-tasks-action="execute-cancel"]').click()
            expect(exec_confirm).to_have_count(0)
            assert (
                sum(
                    1
                    for item in requests
                    if urlparse(item["url"]).path.endswith("/tools/execute")
                )
                == execute_before
            ), "tool execution happened before explicit confirmation"
            page.locator('[data-tasks-action="execute-open"]').click()
            expect(exec_confirm).to_be_visible()
            before = len(requests)
            page.locator('[data-tasks-action="execute-confirm"]').click()
            execute_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/tasks/{task_a_id}/tools/execute",
            )
            execute_body = parse_body(execute_req)
            assert sorted(execute_body.keys()) == [
                "arguments",
                "class",
                "resource",
                "toolName",
            ], f"read-only execute body fields: {sorted(execute_body.keys())}"
            assert execute_body["toolName"] == "mock:echo"
            assert execute_body["resource"] == "workspace/reports/read.txt"
            assert execute_body["class"] == "ReadOnly"
            assert execute_body["arguments"] == {"text": "readonly-ui-ok"}
            result = page.locator('[data-tasks="execution-result"]')
            expect(result).to_be_visible(timeout=15000)
            expect(result).to_have_attribute("data-is-error", "false")
            expect(result).to_contain_text("readonly-ui-ok")
            expect(result).to_contain_text("Tool result")

            # External execution with approved exact-scope approval card.
            select_menu_option(
                page, '[data-tasks="execution-class-trigger"]', "External"
            )
            page.locator('[data-tasks-field="execution-resource"]').fill(
                "workspace/reports/q1.txt"
            )
            page.locator('[data-tasks-field="execution-arguments"]').fill(
                '{"text":"external-ui-ok"}'
            )
            expect(page.locator('[data-tasks-preflight="grant"]')).to_have_attribute(
                "data-preflight-ready", "true"
            )
            expect(page.locator('[data-tasks-preflight="approval"]')).to_have_attribute(
                "data-preflight-ready", "true"
            )
            expect(page.locator('[data-tasks-preflight="approval"]')).to_contain_text(
                approval_a_id
            )
            page.locator('[data-tasks-action="execute-open"]').click()
            expect(exec_confirm).to_be_visible()
            expect(exec_confirm).to_contain_text("External")
            before = len(requests)
            page.locator('[data-tasks-action="execute-confirm"]').click()
            external_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/tasks/{task_a_id}/tools/execute",
            )
            external_body = parse_body(external_req)
            assert sorted(external_body.keys()) == [
                "approvalId",
                "arguments",
                "class",
                "resource",
                "toolName",
            ], f"external execute body fields: {sorted(external_body.keys())}"
            assert external_body["approvalId"] == approval_a_id
            assert external_body["class"] == "External"
            assert external_body["arguments"] == {"text": "external-ui-ok"}
            expect(result).to_have_attribute("data-is-error", "false", timeout=15000)
            expect(result).to_contain_text("external-ui-ok")

            # Tool-reported error (isError: true) display.
            select_menu_option(
                page, '[data-tasks="execution-tool-trigger"]', "mock:fail"
            )
            select_menu_option(
                page, '[data-tasks="execution-class-trigger"]', "Read-only"
            )
            page.locator('[data-tasks-field="execution-resource"]').fill(
                "workspace/reports/fail.txt"
            )
            page.locator('[data-tasks-field="execution-arguments"]').fill(
                '{"text":"ignored"}'
            )
            page.locator('[data-tasks-action="execute-open"]').click()
            expect(exec_confirm).to_be_visible()
            before = len(requests)
            page.locator('[data-tasks-action="execute-confirm"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/tasks/{task_a_id}/tools/execute",
            )
            expect(result).to_have_attribute("data-is-error", "true", timeout=15000)
            expect(result).to_have_attribute("data-tool-name", "mock:fail")
            expect(result).to_contain_text("tool-reported-error")
            expect(result).to_contain_text("Tool reported an error")
            screenshot(page, "desktop-1440x900-light-task-execution.png")

            # Preflight blocks missing approval / missing grant without requests.
            select_menu_option(
                page, '[data-tasks="execution-tool-trigger"]', "mock:echo"
            )
            select_menu_option(
                page, '[data-tasks="execution-class-trigger"]', "External"
            )
            page.locator('[data-tasks-field="execution-resource"]').fill(
                "workspace/reports/q2.txt"
            )
            expect(page.locator('[data-tasks-preflight="approval"]')).to_have_attribute(
                "data-preflight-ready", "false"
            )
            expect(page.locator('[data-tasks-action="execute-open"]')).to_be_disabled()
            execute_count = sum(
                1
                for item in requests
                if urlparse(item["url"]).path.endswith("/tools/execute")
            )
            select_menu_option(
                page, '[data-tasks="execution-class-trigger"]', "Mutating"
            )
            page.locator('[data-tasks-field="execution-resource"]').fill(
                "workspace/reports/q1.txt"
            )
            expect(page.locator('[data-tasks-preflight="grant"]')).to_have_attribute(
                "data-preflight-ready", "false"
            )
            expect(page.locator('[data-tasks-action="execute-open"]')).to_be_disabled()
            assert (
                sum(
                    1
                    for item in requests
                    if urlparse(item["url"]).path.endswith("/tools/execute")
                )
                == execute_count
            ), "disabled preflight still executed a tool"

            # Cancel confirmation/cancel and cancelled state.
            page.locator('[data-tasks-action="cancel"]').click()
            cancel_confirm = page.locator('[data-tasks="cancel-confirm"]')
            expect(cancel_confirm).to_be_visible()
            expect(cancel_confirm).to_contain_text("Cancelling stops the task")
            assert focus_info(page).get("insideCancel"), (
                "cancel confirmation did not take focus"
            )
            page.locator('[data-tasks-action="cancel-keep"]').click()
            expect(cancel_confirm).to_have_count(0)
            page.locator('[data-tasks-action="cancel"]').click()
            expect(cancel_confirm).to_be_visible()
            before = len(requests)
            page.locator('[data-tasks-action="cancel-confirm"]').click()
            cancel_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tasks/{task_a_id}/cancel",
            )
            assert cancel_req["body"] is None
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Cancelled")
            expect(page.locator('[data-tasks-action="start"]')).to_have_count(0)
            expect(page.locator('[data-tasks-action="cancel"]')).to_have_count(0)
            expect(page.locator('[data-tasks="execution-disabled"]')).to_contain_text(
                "running task"
            )
            expect(page.locator('[data-tasks="approval-disabled"]')).to_be_visible()

            # Complete a second task through checkpoint.
            fill_create_task(
                page,
                title="UI Task B",
                steps=[("only", "Finish step")],
                deadline=future_local(2),
                max_checkpoints="1",
            )
            before = len(requests)
            page.locator('[data-tasks-action="create-submit"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/tasks",
            )
            wait_tasks_settled(page)
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="detail"]')).to_contain_text("UI Task B")
            page.locator('[data-tasks-action="start"]').click()
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Running")
            page.locator('[data-tasks-field="checkpoint-output"]').fill("final output")
            page.locator('[data-tasks-action="checkpoint-submit"]').click()
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Completed")
            expect(page.locator('[data-tasks="detail"]')).to_contain_text(
                "This task is completed"
            )
            expect(page.locator('[data-tasks="step"]').first).to_contain_text("Done")

            # Stale-state/version conflict from out-of-band start.
            stale = create_task_api(
                page,
                agent_id,
                {
                    "title": "Stale task",
                    "steps": [{"stepId": "s1", "description": "Stale step"}],
                    "deadline": (
                        datetime.now().astimezone() + timedelta(hours=1)
                    ).isoformat(),
                    "maxCheckpoints": 1,
                },
            )
            page.locator('[data-tasks="refresh"]').click()
            wait_tasks_settled(page)
            stale_id = open_task_detail(page, "Stale task")
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Created")
            start_task_api(page, agent_id, stale_id)
            page.locator('[data-tasks-action="start"]').click()
            conflict = page.locator('[data-tasks="conflict"]')
            expect(conflict).to_be_visible(timeout=10000)
            expect(conflict).to_contain_text("The task changed on the Host")
            expect(conflict).to_have_attribute("data-error-code", "InvalidState")
            screenshot(page, "desktop-1440x900-light-task-conflict.png")
            page.locator('[data-tasks-action="refresh-conflict"]').click()
            wait_tasks_settled(page)
            wait_detail_ready(page)
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Running")
            expect(conflict).to_have_count(0)

            # Expired task state.
            expired_task = create_task_api(
                page,
                agent_id,
                {
                    "title": "Expired task",
                    "steps": [{"stepId": "s1", "description": "Too late"}],
                    "deadline": (
                        datetime.now().astimezone() + timedelta(milliseconds=2500)
                    ).isoformat(),
                    "maxCheckpoints": 1,
                },
            )
            assert expired_task["taskId"]
            page.wait_for_timeout(3200)
            page.locator('[data-tasks="refresh"]').click()
            wait_tasks_settled(page)
            open_task_detail(page, "Expired task")
            expect(page.locator('[data-tasks="expired"]')).to_be_visible()
            expect(page.locator('[data-tasks="state"]')).to_contain_text("Expired")
            expect(page.locator('[data-tasks-action="start"]')).to_have_count(0)
            expect(page.locator('[data-tasks="execution-disabled"]')).to_contain_text(
                "deadline has passed"
            )
            screenshot(page, "desktop-1440x900-light-task-expired.png")

            # ---- Durable Inbox lifecycle ----
            inbox_items = wait_inbox_api(page, agent_id, 6)
            assert len(inbox_items) >= 6, f"expected projected inbox items: {len(inbox_items)}"
            navigate(page, "inbox")
            wait_inbox_settled(page)
            items = page.locator('[data-inbox="item"]')
            expect(items.first).to_be_visible()
            assert items.count() >= 6, "Inbox did not render projected items"
            requested_item = items.filter(
                has_text="Tool approval requested"
            ).first
            expect(requested_item).to_be_visible()
            expect(requested_item).to_have_attribute("data-inbox-kind", "Approval")
            expect(requested_item.locator('[data-inbox="topic"]')).to_have_text("tasks")
            expect(requested_item.locator('[data-inbox="body"]')).to_contain_text(
                "requests approval for mock:echo"
            )
            expect(requested_item.locator('[data-inbox="evidence"]')).not_to_be_empty()
            expect(requested_item.locator('[data-inbox="receipt"]')).to_contain_text(
                "inbox"
            )
            expect(requested_item.locator('[data-inbox="receipt"]')).to_contain_text(
                "host-inbox-v1"
            )
            expect(requested_item.locator('[data-inbox="receipt"]')).to_contain_text(
                "Delivered"
            )
            expect(requested_item.locator('[data-inbox="created"]')).not_to_be_empty()
            decided_item = items.filter(has_text="Tool approval decided").first
            expect(decided_item).to_be_visible()
            expect(decided_item).to_have_attribute("data-inbox-kind", "Progress")
            screenshot(page, "desktop-1440x900-light-inbox.png")

            delivered_before = len(
                [
                    item
                    for item in inbox_items
                    if item.get("status") == "Delivered"
                ]
            )
            assert delivered_before >= 6, "projected inbox items were not delivered"
            first_delivered = page.locator(
                '[data-inbox="item"][data-inbox-status="Delivered"]'
            ).first
            message_id = first_delivered.get_attribute("data-message-id")
            assert message_id
            before = len(requests)
            first_delivered.locator('[data-inbox-action="mark-read"]').click()
            read_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/inbox/{message_id}/read",
            )
            assert read_req["body"] is None
            marked = page.locator(
                f'[data-inbox="item"][data-message-id="{message_id}"]'
            )
            expect(marked).to_have_attribute("data-inbox-status", "Read", timeout=10000)
            expect(marked.locator('[data-inbox-action="mark-read"]')).to_have_count(0)
            expect(page.locator('[data-inbox="notice"]')).to_contain_text(
                "Marked as read"
            )
            focus_after_read = page.evaluate(
                """() => {
                  const el = document.activeElement;
                  return {
                    tag: el ? el.tagName : null,
                    isControl: el ? ['INPUT','TEXTAREA','SELECT','BUTTON'].includes(el.tagName) : false,
                    inboxAction: el ? el.getAttribute('data-inbox-action') : null,
                  };
                }"""
            )
            assert not focus_after_read["isControl"], (
                f"marking read stole focus: {focus_after_read}"
            )
            page.locator('[data-inbox="refresh"]').click()
            wait_inbox_settled(page)
            expect(
                page.locator(f'[data-inbox="item"][data-message-id="{message_id}"]')
            ).to_have_attribute("data-inbox-status", "Read")
            screenshot(page, "desktop-1440x900-light-inbox-read.png")

            # Boundary/integrity checks.
            assert_body_integrity(requests, boundary_start, "primary")
            assert_no_forbidden(page.locator("body").inner_text(), "primary")
            for token in ("readonly-ui-ok", "external-ui-ok", "tool-reported-error"):
                assert token not in "\n".join(logs), (
                    f"tool result token '{token}' was written to console logs"
                )
            assert_clean(errors, foreign, "primary")

            state_info["state"] = context.storage_state()
            state_info["agent_id"] = agent_id
            state_info["task_a_id"] = task_a_id
            state_info["approval_a_id"] = approval_a_id
            state_info["message_id"] = message_id
        except Exception as exc:
            print(f"DEBUG [primary] errors={errors} foreign={foreign}", file=sys.stderr)
            print(f"DEBUG [primary] body={page.locator('body').inner_text()[:1200]}", file=sys.stderr)
            failures.append(f"[primary] {exc}")
        finally:
            context.close()

    def run(label: str, action) -> None:
        try:
            action()
        except Exception as exc:
            print(f"DEBUG [{label}] {exc}", file=sys.stderr)
            failures.append(f"[{label}] {exc}")

    run("primary", primary_flow)
    if "state" not in state_info:
        return

    state = state_info["state"]
    agent_id = state_info["agent_id"]

    def dark_desktop():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "dark", storage_state=state
        )
        try:
            goto(page, DESKTOP, "dark")
            wait_owner(page)
            navigate(page, "tasks")
            wait_tasks_settled(page)
            wait_detail_ready(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "tasks-dark-desktop", expect_input=False)
            screenshot(page, "desktop-1440x900-dark-tasks.png")
            navigate(page, "tools")
            wait_tools_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "tools-dark-desktop")
            screenshot(page, "desktop-1440x900-dark-tools.png")
            navigate(page, "inbox")
            wait_inbox_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "inbox-dark-desktop")
            screenshot(page, "desktop-1440x900-dark-inbox.png")
            assert_body_integrity(requests, 0, "dark-desktop")
            assert_clean(errors, foreign, "dark-desktop")
        finally:
            context.close()

    run("dark-desktop", dark_desktop)

    def zh_cn_desktop():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "light", locale="zh-CN", storage_state=state
        )
        try:
            goto(page, DESKTOP, "light", lang="zh-CN")
            wait_owner(page)
            navigate(page, "tasks")
            wait_tasks_settled(page)
            wait_detail_ready(page)
            expect(page.locator("h1")).to_have_text("任务")
            expect(page.locator('[data-tasks="new"]')).to_contain_text("新建任务")
            expect(page.locator('[data-tasks="detail"]')).to_contain_text("步骤")
            screenshot(page, "desktop-1440x900-light-tasks-zh-CN.png")
            navigate(page, "tools")
            wait_tools_settled(page)
            expect(page.locator("h1")).to_have_text("工具")
            expect(page.locator('[data-tools="catalog"]')).to_contain_text("MCP 工具")
            expect(page.locator('[data-tools="grants"]')).to_contain_text("工具授权")
            screenshot(page, "desktop-1440x900-light-tools-zh-CN.png")
            navigate(page, "inbox")
            wait_inbox_settled(page)
            expect(page.locator("h1")).to_have_text("收件箱")
            expect(page.locator('[data-inbox="panel"]')).to_contain_text("收件箱")
            screenshot(page, "desktop-1440x900-light-inbox-zh-CN.png")
            assert_clean(errors, foreign, "zh-CN-desktop")
        finally:
            context.close()

    run("zh-CN-desktop", zh_cn_desktop)

    def mobile_light():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "light", storage_state=state
        )
        try:
            goto(page, MOBILE, "light")
            wait_owner(page)
            assert page.locator('[data-owner-nav="mobile"]').is_visible()
            buttons = page.locator('[data-owner-nav="mobile"] button')
            assert buttons.count() == 6, (
                f"mobile nav should keep six items, got {buttons.count()}"
            )
            for index in range(buttons.count()):
                box = buttons.nth(index).bounding_box()
                assert box is not None and box["width"] >= 44 - TOLERANCE and box["height"] >= 44 - TOLERANCE, (
                    f"mobile nav touch target too small: {box}"
                )
            more = page.locator('[data-mobile-more="trigger"]')
            expect(more).to_be_visible()
            box = more.bounding_box()
            assert box is not None and box["width"] >= 44 - TOLERANCE and box["height"] >= 44 - TOLERANCE, (
                f"mobile overflow trigger too small: {box}"
            )
            navigate_mobile(page, "Tasks")
            wait_tasks_settled(page)
            assert page.locator('[data-owner-nav="mobile"]').is_visible()
            m = metrics(page)
            assert_layout(m, "light", False, "tasks-mobile-light", expect_card=True)
            # Current section is reflected by the checked overflow radio item.
            more.click()
            checked = page.locator('[role="menuitemradio"][aria-checked="true"]')
            expect(checked).to_have_count(1)
            expect(checked).to_contain_text("Tasks")
            page.keyboard.press("Escape")
            screenshot(page, "mobile-390x844-light-tasks.png")
            open_task_detail(page, "UI Task A")
            m = metrics(page)
            assert_layout(m, "light", False, "tasks-detail-mobile-light", expect_input=True)
            screenshot(page, "mobile-390x844-light-tasks-detail.png")
            page.locator('[data-tasks="back"]').click()
            wait_tasks_settled(page)
            navigate_mobile(page, "Tools")
            wait_tools_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "tools-mobile-light")
            screenshot(page, "mobile-390x844-light-tools.png")
            navigate_mobile(page, "Inbox")
            wait_inbox_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "inbox-mobile-light")
            screenshot(page, "mobile-390x844-light-inbox.png")
            # Safe area bottom nav stays above the injected inset.
            page.add_style_tag(
                content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
            )
            page.wait_for_timeout(150)
            m = metrics(page)
            assert m["mobileNav"] is not None
            last_button = page.locator('[data-owner-nav="mobile"] button').last.bounding_box()
            assert (
                last_button is not None
                and last_button["y"] + last_button["height"]
                <= m["viewport"]["height"] - 34 + TOLERANCE
            ), "mobile nav ignores bottom safe area"
            # Existing Account remains reachable from bottom nav.
            page.locator('[data-owner-nav="mobile"] [data-nav-item="account"]').click()
            page.wait_for_selector('[data-mode="account"]', timeout=10000)
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            assert_clean(errors, foreign, "mobile-light")
        finally:
            context.close()

    run("mobile-light", mobile_light)

    def mobile_narrow():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE_NARROW, "light", storage_state=state
        )
        try:
            goto(page, MOBILE_NARROW, "light")
            wait_owner(page)
            navigate_mobile(page, "Tasks")
            wait_tasks_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "tasks-mobile-narrow")
            screenshot(page, "mobile-320x640-light-tasks.png")
            navigate_mobile(page, "Tools")
            wait_tools_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "tools-mobile-narrow")
            screenshot(page, "mobile-320x640-light-tools.png")
            navigate_mobile(page, "Inbox")
            wait_inbox_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "inbox-mobile-narrow")
            screenshot(page, "mobile-320x640-light-inbox.png")
            assert_clean(errors, foreign, "mobile-narrow")
        finally:
            context.close()

    run("mobile-narrow", mobile_narrow)

    def mobile_dark():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "dark", storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate_mobile(page, "Tasks")
            wait_tasks_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "tasks-mobile-dark")
            screenshot(page, "mobile-390x844-dark-tasks.png")
            navigate_mobile(page, "Tools")
            wait_tools_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "tools-mobile-dark")
            screenshot(page, "mobile-390x844-dark-tools.png")
            navigate_mobile(page, "Inbox")
            wait_inbox_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "inbox-mobile-dark")
            screenshot(page, "mobile-390x844-dark-inbox.png")
            assert_clean(errors, foreign, "mobile-dark")
        finally:
            context.close()

    run("mobile-dark", mobile_dark)

    def mobile_reduced():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "dark", reduced=True, storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate_mobile(page, "Tasks")
            wait_tasks_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", True, "tasks-mobile-reduced")
            assert m["reveal"] is not None and m["reveal"]["animationName"] == "none", (
                "reduced-motion reveal is still animated"
            )
            screenshot(page, "mobile-390x844-dark-tasks-reduced-motion.png")
            assert_clean(errors, foreign, "mobile-reduced")
        finally:
            context.close()

    run("mobile-reduced", mobile_reduced)

    def error_and_loading_states():
        modes = {
            "tasks": "ok",
            "catalog": "ok",
            "grants": "ok",
            "skill": "ok",
            "inbox": "ok",
        }
        held = []

        def handler(route):
            request = route.request
            if request.method != "GET":
                return False
            path = urlparse(request.url).path
            key = None
            if path == f"/api/agents/{agent_id}/tasks":
                key = "tasks"
            elif path == "/api/tools":
                key = "catalog"
            elif path == f"/api/agents/{agent_id}/tool-grants":
                key = "grants"
            elif path.startswith("/api/skills/"):
                key = "skill"
            elif path == f"/api/agents/{agent_id}/inbox":
                key = "inbox"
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

        context, page, errors, foreign, requests, logs = open_case(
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

            # Tasks loading/error/offline.
            modes["tasks"] = "hold"
            navigate(page, "tasks")
            page.wait_for_selector('[data-tasks="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-tasks-loading.png")
            release_held(page)
            wait_tasks_settled(page)
            modes["tasks"] = "error"
            page.locator('[data-tasks="refresh"]').click()
            page.wait_for_selector('[data-tasks="error"]', timeout=10000)
            expect(page.locator('[data-tasks="error"]')).to_contain_text(
                "task store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-tasks-error.png")
            modes["tasks"] = "offline"
            page.locator('[data-tasks-action="retry"]').click()
            page.wait_for_selector(
                '[data-tasks="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-tasks="error"]')).to_contain_text("unreachable")
            screenshot(page, "desktop-1024x768-light-tasks-offline.png")
            modes["tasks"] = "ok"
            page.locator('[data-tasks-action="retry"]').click()
            wait_tasks_settled(page)

            # Tools loading/error/offline and skill error recovery.
            modes["catalog"] = "hold"
            modes["grants"] = "hold"
            navigate(page, "tools")
            page.wait_for_selector('[data-tools="catalog-loading"]', timeout=10000)
            page.wait_for_selector('[data-tools="grants-loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-tools-loading.png")
            release_held(page)
            wait_tools_settled(page)
            modes["catalog"] = "error"
            page.locator('[data-tools="refresh-catalog"]').click()
            page.wait_for_selector('[data-tools="catalog-error"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-tools-error.png")
            modes["catalog"] = "offline"
            page.locator('[data-tools-action="retry-catalog"]').click()
            page.wait_for_selector(
                '[data-tools="catalog-error"][data-error-kind="network"]',
                timeout=10000,
            )
            expect(page.locator('[data-tools="catalog-error"]')).to_contain_text(
                "unreachable"
            )
            screenshot(page, "desktop-1024x768-light-tools-offline.png")
            modes["catalog"] = "ok"
            page.locator('[data-tools-action="retry-catalog"]').click()
            wait_tools_settled(page)
            modes["skill"] = "error"
            page.locator(
                f'[data-tools-action="view-skill"][data-skill-name="{SKILL_NAME}"]'
            ).click()
            page.wait_for_selector('[data-tools="skill-error"]', timeout=10000)
            modes["skill"] = "ok"
            page.locator(
                f'[data-tools-action="view-skill"][data-skill-name="{SKILL_NAME}"]'
            ).click()
            page.wait_for_selector('[data-tools="skill-body"]', timeout=10000)
            # Grants error/offline on fresh mount, then recovery.
            modes["grants"] = "error"
            navigate(page, "inbox")
            wait_inbox_settled(page)
            navigate(page, "tools")
            page.wait_for_selector('[data-tools="grants-error"]', timeout=10000)
            modes["grants"] = "offline"
            page.locator('[data-tools-action="retry-grants"]').click()
            page.wait_for_selector(
                '[data-tools="grants-error"][data-error-kind="network"]',
                timeout=10000,
            )
            modes["grants"] = "ok"
            page.locator('[data-tools-action="retry-grants"]').click()
            wait_tools_settled(page)

            # Inbox loading/error/offline.
            modes["inbox"] = "hold"
            navigate(page, "inbox")
            page.wait_for_selector('[data-inbox="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-inbox-loading.png")
            release_held(page)
            wait_inbox_settled(page)
            modes["inbox"] = "error"
            page.locator('[data-inbox="refresh"]').click()
            page.wait_for_selector('[data-inbox="error"]', timeout=10000)
            expect(page.locator('[data-inbox="error"]')).to_contain_text(
                "Inbox store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-inbox-error.png")
            modes["inbox"] = "offline"
            page.locator('[data-inbox-action="retry"]').click()
            page.wait_for_selector(
                '[data-inbox="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-inbox="error"]')).to_contain_text("unreachable")
            screenshot(page, "desktop-1024x768-light-inbox-offline.png")
            modes["inbox"] = "ok"
            page.locator('[data-inbox-action="retry"]').click()
            wait_inbox_settled(page)
            assert_clean(errors, foreign, "error-loading-states")
        finally:
            context.close()

    run("error-loading-states", error_and_loading_states)


def empty_phase(browser, failures: list[str]) -> None:
    def empty_flow():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "light"
        )
        try:
            goto(page, DESKTOP, "light")
            complete_setup(page)
            page.wait_for_selector('[data-roster="list"]', timeout=15000)
            boundary_start = len(requests)
            navigate(page, "tasks")
            wait_tasks_settled(page)
            expect(page.locator('[data-tasks="empty"]')).to_be_visible()
            expect(page.locator('[data-tasks="select-prompt"]')).to_be_visible()
            navigate(page, "tools")
            wait_tools_settled(page)
            expect(page.locator('[data-tools="mcp-empty"]')).to_be_visible()
            expect(page.locator('[data-tools="skills-empty"]')).to_be_visible()
            expect(page.locator('[data-tools="grants-empty"]')).to_be_visible()
            expect(page.locator('[data-tools="grant-disabled"]')).to_be_visible()
            expect(page.locator('[data-tools-action="new-grant"]')).to_be_disabled()
            assert page.locator('[data-tools="mcp-tool"]').count() == 0, (
                "empty Host rendered fake MCP tools"
            )
            assert page.locator('[data-tools="skill"]').count() == 0, (
                "empty Host rendered fake skills"
            )
            screenshot(page, "desktop-1440x900-light-tools-empty.png")
            navigate(page, "inbox")
            wait_inbox_settled(page)
            expect(page.locator('[data-inbox="empty"]')).to_be_visible()
            assert page.locator('[data-inbox="item"]').count() == 0, (
                "empty Host rendered fake inbox items"
            )
            screenshot(page, "desktop-1440x900-light-inbox-empty.png")
            assert_body_integrity(requests, boundary_start, "empty")
            assert_no_forbidden(page.locator("body").inner_text(), "empty")
            assert_clean(errors, foreign, "empty")
        except Exception as exc:
            print(f"DEBUG [empty] errors={errors} foreign={foreign}", file=sys.stderr)
            failures.append(f"[empty] {exc}")
        finally:
            context.close()

    empty_flow()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=["main", "empty"], required=True)
    args = parser.parse_args()
    failures: list[str] = []
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="chrome", headless=True)
        try:
            if args.phase == "main":
                main_phase(browser, failures)
            else:
                empty_phase(browser, failures)
        finally:
            browser.close()
    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    if failures:
        print(f"SW-0064 {args.phase}: {len(failures)} failure(s)", file=sys.stderr)
        return 1
    print(f"SW-0064 {args.phase}: all browser checks passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
