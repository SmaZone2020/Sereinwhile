#!/usr/bin/env python3
"""SW-0075 real-Host browser verification for autonomy extensions and memory review.

Covers the official Switch autonomy controls for ModelToolCalling/MemoryExtraction
and prerequisites, pending memory candidate review with provenance, accept/dismiss/
delete confirmation, loading/error/offline/conflict states, desktop/mobile light/dark,
reduced motion, zh-CN, keyboard focus and bounded screenshots. Loopback URLs only.
"""

import argparse
import json
import os
import subprocess
import sys
import time
import uuid
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0075_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0075_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0075_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0075_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0075_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0075_SECRET_VALUE", "")
OWNER = os.environ.get("SW0075_OWNER", "owner-sw0075")
PG_BIN = os.environ.get("SW0075_PG_BIN", "")
PG_HOST = os.environ.get("SW0075_PG_HOST", "127.0.0.1")
PG_PORT = os.environ.get("SW0075_PG_PORT", "")
PG_DB = os.environ.get("SW0075_PG_DB", "sw0075_browser")
PG_USER = os.environ.get("SW0075_PG_USER", "")
PG_PASSWORD = os.environ.get("SW0075_PG_PASSWORD", "")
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
            "-h", PG_HOST,
            "-p", PG_PORT,
            "-U", PG_USER,
            "-d", PG_DB,
            "-v", "ON_ERROR_STOP=1",
            "-X", "-q", "-t", "-A",
            "-c", sql,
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


def wait_memory_settled(page) -> None:
    page.wait_for_selector('[data-memory="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const loading = document.querySelector(
            '[data-memory="loading"], [data-memory-review="loading"]'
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
                assert set(parsed["settings"].keys()) == set(AUTONOMY_KEYS), (
                    f"[{label}] autonomy settings keys: {sorted(parsed['settings'].keys())}"
                )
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


def all_off(**overrides) -> dict:
    settings = {key: False for key in AUTONOMY_KEYS}
    settings.update(overrides)
    return settings


def focus_info(page) -> dict:
    return page.evaluate(
        """() => {
          const el = document.activeElement;
          if (!el) return {};
          const s = getComputedStyle(el);
          const control = el.closest('[data-autonomy-control]');
          const candidate = el.closest('[data-memory-review="candidate"]');
          return {
            tag: el.tagName,
            role: el.getAttribute('role'),
            control: control ? control.getAttribute('data-autonomy-control') : null,
            action: el.getAttribute('data-memory-review-action'),
            candidate: candidate ? candidate.getAttribute('data-candidate-id') : null,
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
          };
        }"""
    )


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
      outlineColor: s.outlineColor,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
      backgroundColor: s.backgroundColor,
      color: s.color,
      borderColor: s.borderColor,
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
    card: style(cardSelector),
    cardRect: rect(cardSelector),
    button: style('button.shape-control'),
    switchRect: rect('[data-autonomy-control="dreaming"] [role="switch"]'),
    reveal: style('.view-reveal'),
    mobileNav: rect('[data-owner-nav="mobile"]'),
  };
}
"""


def metrics(page, card_selector: str) -> dict:
    return page.evaluate(METRICS_JS, card_selector)


def assert_layout(m: dict, theme: str, reduced: bool, label: str, *, check_switch: bool) -> None:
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
        f"[{label}] card wider than viewport"
    )
    if m["button"] is not None:
        assert m["button"]["borderRadius"] == "12px", (
            f"[{label}] superellipse button radius {m['button']['borderRadius']}"
        )
    if check_switch:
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


def seed_candidate(
    agent_id: str,
    subject: str,
    predicate: str,
    value: str,
    confidence: float,
) -> dict:
    cycle_id = str(uuid.uuid4())
    candidate_id = str(uuid.uuid4())
    conversation_id = str(uuid.uuid4())
    user_message_id = str(uuid.uuid4())
    assistant_message_id = str(uuid.uuid4())
    value_sql = value.replace("'", "''")
    psql(
        f"""
        INSERT INTO sereinwhile.memory_extraction_cycle
          (owner_user_id, agent_id, cycle_id, conversation_id, turn_id,
           user_message_id, assistant_message_id, model_provider, model_id,
           status, error_code, candidate_count, created_at)
        VALUES
          ('{OWNER}', '{agent_id}', '{cycle_id}', '{conversation_id}', '{user_message_id}',
           '{user_message_id}', '{assistant_message_id}', 'synthetic', 'fixture-model',
           'Succeeded', NULL, 1, now());
        INSERT INTO sereinwhile.memory_extraction_candidate
          (owner_user_id, agent_id, candidate_id, cycle_id, subject, predicate, value,
           confidence, status, source_conversation_id, source_user_message_id,
           source_assistant_message_id, model_provider, model_id, created_at,
           reviewed_at, reviewed_by, committed_memory_id)
        VALUES
          ('{OWNER}', '{agent_id}', '{candidate_id}', '{cycle_id}', '{subject}', '{predicate}',
           '{value_sql}', {confidence}, 'Pending', '{conversation_id}', '{user_message_id}',
           '{assistant_message_id}', 'synthetic', 'fixture-model', now(),
           NULL, NULL, NULL);
        """
    )
    return {
        "candidate_id": candidate_id,
        "cycle_id": cycle_id,
        "conversation_id": conversation_id,
        "user_message_id": user_message_id,
        "assistant_message_id": assistant_message_id,
    }


def open_cognition(page, profile, theme, lang=None) -> None:
    goto(page, profile, theme, lang)
    wait_owner(page)
    if profile["layout"] == "mobile":
        page.locator('[data-owner-nav="mobile"] [data-nav-item="cognition"]').first.click()
    else:
        navigate(page, "cognition")
    wait_cognition_settled(page)


def open_memory(page, profile, theme, lang=None) -> None:
    goto(page, profile, theme, lang)
    wait_owner(page)
    if profile["layout"] == "mobile":
        page.locator('[data-owner-nav="mobile"] [data-nav-item="memory"]').first.click()
    else:
        navigate(page, "memory")
    wait_memory_settled(page)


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
            wait_cognition_settled(page)
            assert page.locator("h1").inner_text() == "Cognition"
            expect(page.locator('[data-autonomy="controls"] [role="switch"]')).to_have_count(7)
            expect(page.locator('[data-autonomy="default-off-note"]')).to_contain_text("Host opt-in")
            for key in AUTONOMY_KEYS:
                control = page.locator(f'[data-autonomy-control="{key}"]')
                expect(control).to_have_attribute("data-autonomy-checked", "false")
                expect(control.locator('[role="switch"]')).to_have_attribute("aria-checked", "false")
            expect(page.locator('[data-autonomy-action="save"]')).to_be_disabled()
            screenshot(page, "desktop-1440x900-light-cognition-default.png")

            # Enabling tool calling without model cognition fails closed with typed guidance.
            page.locator('[data-autonomy-control="toolCalling"] [role="switch"]').click()
            expect(page.locator('[data-autonomy="tool-calling-prerequisite"]')).to_be_visible()
            page.locator('[data-autonomy-action="save"]').click()
            error = page.locator('[data-autonomy="save-error"]')
            expect(error).to_have_attribute("data-error-code", "ModelCognitionRequired", timeout=10000)
            expect(error).to_contain_text("model cognition")
            expect(page.locator('[data-autonomy="notice"]')).to_have_count(0)
            screenshot(page, "desktop-1440x900-light-cognition-model-required.png")

            page.locator('[data-autonomy-control="modelCognition"] [role="switch"]').click()
            expect(page.locator('[data-autonomy="tool-calling-prerequisite"]')).to_have_count(0)
            page.locator('[data-autonomy-action="save"]').click()
            expect(page.locator('[data-autonomy="notice"]')).to_contain_text("saved", timeout=10000)
            expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 1")
            saved = get_autonomy_api(page, agent_id)
            assert saved["status"] == 200
            assert saved["body"]["settings"] == all_off(modelCognition=True, toolCalling=True)
            screenshot(page, "desktop-1440x900-light-cognition-tool-calling-saved.png")

            page.locator('[data-autonomy-control="memoryExtraction"] [role="switch"]').click()
            page.locator('[data-autonomy-action="save"]').click()
            expect(page.locator('[data-autonomy="notice"]')).to_contain_text("saved", timeout=10000)
            expect(page.locator('[data-autonomy="version"]')).to_contain_text("Version 2")
            saved2 = get_autonomy_api(page, agent_id)
            assert saved2["body"]["settings"] == all_off(
                modelCognition=True, toolCalling=True, memoryExtraction=True
            )
            screenshot(page, "desktop-1440x900-light-cognition-autonomy-saved.png")

            # Keyboard focus/space toggle remains on the new official Switch control.
            page.locator("h1").first.click()
            focused = False
            for _ in range(40):
                page.keyboard.press("Tab")
                info = focus_info(page)
                if info.get("role") == "switch" and info.get("control") == "toolCalling":
                    focused = True
                    assert info.get("focusVisible"), f"switch focus not :focus-visible: {info}"
                    assert info.get("outlineStyle") == "solid"
                    assert info.get("outlineWidth") == "2px"
                    break
            assert focused, "keyboard Tab did not reach the Tool calling Switch"

            # Seed pending candidates with provenance for the review UI.
            candidate_a = seed_candidate(
                agent_id, "user.preference", "likes", "SW0075_UI_GREEN_TEA_CANDIDATE", 0.9
            )
            candidate_b = seed_candidate(
                agent_id, "user.timezone", "is", "Asia/Shanghai", 0.85
            )
            candidate_c = seed_candidate(
                agent_id,
                "project.notes",
                "mention",
                "Prefers concise status updates with concrete evidence and clear next steps.",
                0.7,
            )

            navigate(page, "memory")
            wait_memory_settled(page)
            expect(page.locator('[data-memory-review="panel"]')).to_contain_text(
                "Pending memory candidates"
            )
            expect(page.locator('[data-memory-review="summary"]')).to_contain_text("3 pending")
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(3)
            row_a = page.locator(
                f'[data-memory-review="candidate"][data-candidate-id="{candidate_a["candidate_id"]}"]'
            )
            expect(row_a.locator('[data-memory-review="candidate-value"]')).to_have_text(
                "SW0075_UI_GREEN_TEA_CANDIDATE"
            )
            expect(row_a.locator('[data-memory-review="candidate-confidence"]')).to_have_text("0.90")
            expect(row_a.locator('[data-memory-review="candidate-conversation"]')).to_have_text(
                candidate_a["conversation_id"]
            )
            expect(row_a.locator('[data-memory-review="candidate-cycle"]')).to_have_text(
                candidate_a["cycle_id"]
            )
            expect(row_a.locator('[data-memory-review="candidate-user-message"]')).to_have_text(
                candidate_a["user_message_id"]
            )
            expect(row_a.locator('[data-memory-review="candidate-assistant-message"]')).to_have_text(
                candidate_a["assistant_message_id"]
            )
            expect(row_a.locator('[data-memory-review="candidate-model"]')).to_contain_text(
                "synthetic / fixture-model"
            )
            screenshot(page, "desktop-1440x900-light-memory-review.png")

            # Accept commits through the existing memory path.
            before_accept = len(requests)
            row_a.locator('[data-memory-review-action="accept"]').click()
            expect(page.locator('[data-memory-review="notice"]')).to_contain_text(
                "Candidate saved to memory.", timeout=10000
            )
            expect(page.locator('[data-memory-review="summary"]')).to_contain_text("2 pending")
            assert any(
                item["method"] == "POST"
                and urlparse(item["url"]).path
                == f"/api/agents/{agent_id}/memory/candidates/{candidate_a['candidate_id']}/accept"
                for item in requests[before_accept:]
            ), "accept action did not call the real candidate accept endpoint"
            assert psql(
                f"SELECT count(*) FROM sereinwhile.memory_fact "
                f"WHERE owner_user_id='{OWNER}' AND agent_id='{agent_id}' "
                f"AND memory_id='{candidate_a['candidate_id']}' AND status='Active'"
            ) == "1", "accepted candidate did not commit a memory fact"
            screenshot(page, "desktop-1440x900-light-memory-review-accepted.png")

            # Dismiss removes from pending and marks reviewed.
            row_b = page.locator(
                f'[data-memory-review="candidate"][data-candidate-id="{candidate_b["candidate_id"]}"]'
            )
            row_b.locator('[data-memory-review-action="dismiss"]').click()
            expect(page.locator('[data-memory-review="notice"]')).to_contain_text(
                "Candidate dismissed.", timeout=10000
            )
            expect(page.locator('[data-memory-review="summary"]')).to_contain_text("1 pending")
            assert psql(
                f"SELECT status FROM sereinwhile.memory_extraction_candidate "
                f"WHERE owner_user_id='{OWNER}' AND agent_id='{agent_id}' "
                f"AND candidate_id='{candidate_b['candidate_id']}'"
            ) == "Rejected", "dismiss did not mark the candidate rejected"

            # Delete requires confirmation, supports cancel, then permanently removes.
            row_c = page.locator(
                f'[data-memory-review="candidate"][data-candidate-id="{candidate_c["candidate_id"]}"]'
            )
            row_c.locator('[data-memory-review-action="delete"]').click()
            confirm = page.locator('[data-memory-review="confirm"]')
            expect(confirm).to_be_visible()
            screenshot(page, "desktop-1440x900-light-memory-review-delete-confirm.png")
            confirm.locator('[data-memory-review-action="confirm-cancel"]').click()
            expect(page.locator('[data-memory-review="confirm"]')).to_have_count(0)
            expect(row_c).to_be_visible()
            row_c.locator('[data-memory-review-action="delete"]').click()
            page.locator('[data-memory-review-action="confirm-delete"]').click()
            expect(page.locator('[data-memory-review="notice"]')).to_contain_text(
                "Candidate deleted.", timeout=10000
            )
            expect(page.locator('[data-memory-review="summary"]')).to_contain_text("0 pending")
            expect(page.locator('[data-memory-review="empty"]')).to_be_visible()
            assert psql(
                f"SELECT count(*) FROM sereinwhile.memory_extraction_candidate "
                f"WHERE owner_user_id='{OWNER}' AND agent_id='{agent_id}' "
                f"AND candidate_id='{candidate_c['candidate_id']}'"
            ) == "0", "delete did not remove the candidate row"
            screenshot(page, "desktop-1440x900-light-memory-review-empty.png")

            # Seed one more pending candidate for dark/mobile/zh-CN review views.
            seed_candidate(agent_id, "user.note", "says", "Prefers morning deep-work blocks.", 0.8)
            page.locator('[data-memory-review-action="refresh"]').click()
            wait_memory_settled(page)
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(1)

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
            open_memory(page, DESKTOP, "dark")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "dark", False, "desktop-dark-memory", check_switch=False)
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(1)
            screenshot(page, "desktop-1440x900-dark-memory-review.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            m2 = metrics(page, '[data-cognition="autonomy"]')
            assert_layout(m2, "dark", False, "desktop-dark-cognition", check_switch=True)
            expect(page.locator('[data-autonomy="tool-calling-prerequisite"]')).to_have_count(0)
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
            open_memory(page, DESKTOP, "light", lang="zh-CN")
            expect(page.locator("h1")).to_have_text("记忆")
            expect(page.locator('[data-memory-review="panel"]')).to_contain_text("待审核记忆候选")
            expect(page.locator('[data-memory-review-action="accept"]').first).to_contain_text(
                "接受并写入记忆"
            )
            screenshot(page, "desktop-1440x900-light-memory-review-zh-CN.png")
            navigate(page, "cognition")
            wait_cognition_settled(page)
            expect(page.locator("h1")).to_have_text("认知")
            expect(page.locator('[data-autonomy-control="toolCalling"]')).to_contain_text(
                "模型工具调用"
            )
            expect(page.locator('[data-autonomy-control="memoryExtraction"]')).to_contain_text(
                "记忆提取"
            )
            screenshot(page, "desktop-1440x900-light-cognition-zh-CN.png")
            assert_clean(errors, foreign, "desktop-zh")
        finally:
            context.close()

    wrap("desktop-zh", desktop_zh)

    def mobile_light():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", storage_state=state
        )
        try:
            open_memory(page, MOBILE, "light")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "light", False, "mobile-light-memory", check_switch=False)
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(1)
            screenshot(page, "mobile-390x844-light-memory-review.png")
            page.locator('[data-owner-nav="mobile"] [data-nav-item="cognition"]').first.click()
            wait_cognition_settled(page)
            m2 = metrics(page, '[data-cognition="autonomy"]')
            assert_layout(m2, "light", False, "mobile-light-cognition", check_switch=True)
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
            open_memory(page, MOBILE, "dark")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "dark", False, "mobile-dark-memory", check_switch=False)
            screenshot(page, "mobile-390x844-dark-memory-review.png")
            page.locator('[data-owner-nav="mobile"] [data-nav-item="cognition"]').first.click()
            wait_cognition_settled(page)
            m2 = metrics(page, '[data-cognition="autonomy"]')
            assert_layout(m2, "dark", False, "mobile-dark-cognition", check_switch=True)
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
            open_memory(page, MOBILE, "dark")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "dark", True, "mobile-reduced-memory", check_switch=False)
            button = page.locator('[data-memory-review-action="refresh"]')
            before = button.inner_text()
            screenshot(page, "mobile-390x844-dark-memory-review-reduced-motion.png")
            assert before in {"Refresh", "Refreshing…"}
            assert_clean(errors, foreign, "mobile-reduced")
        finally:
            context.close()

    wrap("mobile-reduced", mobile_reduced)

    def mobile_narrow():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE_NARROW, "light", storage_state=state
        )
        try:
            open_memory(page, MOBILE_NARROW, "light")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "light", False, "mobile-narrow-memory", check_switch=False)
            screenshot(page, "mobile-320x640-light-memory-review.png")
            assert_clean(errors, foreign, "mobile-narrow")
        finally:
            context.close()

    wrap("mobile-narrow", mobile_narrow)

    def mobile_zh():
        context, page, errors, foreign, requests = open_case(
            browser, MOBILE, "light", locale="zh-CN", storage_state=state
        )
        try:
            open_memory(page, MOBILE, "light", lang="zh-CN")
            expect(page.locator("h1")).to_have_text("记忆")
            expect(page.locator('[data-memory-review="panel"]')).to_contain_text("待审核记忆候选")
            m = metrics(page, '[data-memory-review="panel"]')
            assert_layout(m, "light", False, "mobile-zh-memory", check_switch=False)
            screenshot(page, "mobile-390x844-light-memory-review-zh-CN.png")
            assert_clean(errors, foreign, "mobile-zh")
        finally:
            context.close()

    wrap("mobile-zh", mobile_zh)

    def error_and_loading():
        modes = {"candidates": "ok", "accept": "ok"}
        held = []

        def handler(route):
            request = route.request
            path = urlparse(request.url).path
            if request.method == "GET" and path == f"/api/agents/{agent_id}/memory/candidates":
                key = "candidates"
            elif request.method == "POST" and path.endswith("/accept"):
                key = "accept"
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
            if mode == "conflict":
                route.fulfill(
                    status=409,
                    content_type="application/json",
                    body=json.dumps(
                        {
                            "error": "Conflict",
                            "message": "An overlapping memory fact already exists.",
                        }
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
            modes["candidates"] = "hold"
            goto(page, DESKTOP_COMPACT, "light")
            wait_owner(page)
            navigate(page, "memory")
            page.wait_for_selector('[data-memory-review="loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-memory-review-loading.png")
            release_held(page)
            wait_memory_settled(page)
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(1)

            modes["candidates"] = "error"
            page.locator('[data-memory-review-action="refresh"]').click()
            page.wait_for_selector('[data-memory-review="error"]', timeout=10000)
            expect(page.locator('[data-memory-review="error"]')).to_contain_text(
                "memory extraction store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-memory-review-error.png")

            modes["candidates"] = "offline"
            page.locator('[data-memory-review-action="retry"]').click()
            page.wait_for_selector(
                '[data-memory-review="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-memory-review="error"]')).to_contain_text("unreachable")
            modes["candidates"] = "ok"
            page.locator('[data-memory-review-action="retry"]').click()
            wait_memory_settled(page)
            expect(page.locator('[data-memory-review="candidate"]')).to_have_count(1)

            modes["accept"] = "conflict"
            page.locator('[data-memory-review-action="accept"]').first.click()
            page.wait_for_selector('[data-memory-review="candidate"] [role="alert"]', timeout=10000)
            expect(page.locator('[data-memory-review="candidate"] [role="alert"]').first).to_contain_text(
                "overlapping memory fact"
            )
            screenshot(page, "desktop-1024x768-light-memory-review-conflict.png")
            assert_clean(errors, foreign, "error-loading")
        finally:
            context.close()

    wrap("error-loading", error_and_loading)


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
        print(f"SW-0075 UI fatal: {exc}", file=sys.stderr)
        failures.append(f"[fatal] {exc}")
    if failures:
        print("SW-0075 UI FAILURES:", file=sys.stderr)
        for failure in failures:
            print(f"- {failure}", file=sys.stderr)
        return 1
    print("SW-0075 UI checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
