#!/usr/bin/env python3
"""SW-0065 real-Host browser verification for owner Radar, World and Evolution.

The Host, disposable PostgreSQL cluster and synthetic provider are started by
runner.mjs. Uses loopback URLs only, blocks non-local requests, seeds Radar
discoveries directly in the disposable PostgreSQL database, and covers topic
create/opt-in/pause/expired/discoveries, World projects/recall/remember/
conflict/duplicate/derived/get/supersede/delete, Evolution proposals/review/
revoke and Lab experiment start/list/detail/complete/abort, plus empty/loading/
error/offline/zh-CN, dark/light, reduced motion, keyboard/focus, safe area and
desktop/mobile layouts. No live/paid calls or fake browser data are used.
"""

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
import uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0065_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0065_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
SETUP_CODE = os.environ.get("SW0065_SETUP_CODE", "")
CREDENTIAL = os.environ.get("SW0065_CREDENTIAL", "")
SECRET_NAME = os.environ.get("SW0065_SECRET_NAME", "")
SECRET_VALUE = os.environ.get("SW0065_SECRET_VALUE", "")
ENDPOINT = os.environ.get("SW0065_ENDPOINT", "")
OWNER = os.environ.get("SW0065_OWNER", "owner-sw0065-browser")
TOLERANCE = 1.0
RING_LIGHT = "rgb(107, 81, 32)"
FORBIDDEN_SECRETS = [
    value for value in (SECRET_NAME, SECRET_VALUE, ENDPOINT) if value
]

DESKTOP = {"layout": "desktop", "width": 1440, "height": 900}
DESKTOP_COMPACT = {"layout": "desktop", "width": 1024, "height": 768}
MOBILE = {"layout": "mobile", "width": 390, "height": 844}
MOBILE_NARROW = {"layout": "mobile", "width": 320, "height": 640}

PROJECT_ID = "living-project-a"
WORLD_CLAIM_ID = "11111111-1111-4111-8111-111111111111"
CONFLICT_PROPOSAL_TITLE = "Conflict proposal"


def future_local(days: int = 1, minutes: int = 0) -> str:
    return (datetime.now() + timedelta(days=days, minutes=minutes)).strftime(
        "%Y-%m-%dT%H:%M"
    )


def past_local(minutes: int = 5) -> str:
    return (datetime.now() - timedelta(minutes=minutes)).strftime("%Y-%m-%dT%H:%M")


def sha256_hex(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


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
    recent = [
        (item["method"], urlparse(item["url"]).path)
        for item in requests[max(before, len(requests) - 12):]
    ]
    raise AssertionError(
        f"Timed out waiting for {method} request matching {path_predicate} after index {before}; recent={recent}"
    )


def parse_body(request: dict) -> dict:
    assert request["body"], "request body is missing"
    return json.loads(request["body"])


def get_roster(page) -> list[dict]:
    return page.evaluate(
        "async () => (await (await fetch('/api/roster')).json()).agents"
    )


def api_post(page, path: str, payload: dict | None = None) -> dict:
    result = page.evaluate(
        """async ({path, payload}) => {
          const response = await fetch(path, {
            method: 'POST',
            headers: {'content-type': 'application/json'},
            body: payload === null ? undefined : JSON.stringify(payload),
          });
          const text = await response.text();
          let body = null;
          try { body = text ? JSON.parse(text) : null; } catch { body = null; }
          return {status: response.status, body};
        }""",
        {"path": path, "payload": payload},
    )
    return result


def psql(sql: str) -> None:
    pg_bin = os.environ.get("SW0065_PG_BIN", "")
    exe_name = "psql.exe" if os.name == "nt" else "psql"
    candidate = Path(pg_bin) / exe_name if pg_bin else None
    executable = str(candidate) if candidate and candidate.exists() else (shutil.which("psql") or "psql")
    command = [
        executable,
        "-h", "127.0.0.1",
        "-p", os.environ["SW0065_PG_PORT"],
        "-U", os.environ["SW0065_PG_USER"],
        "-d", os.environ["SW0065_PG_DB"],
        "-v", "ON_ERROR_STOP=1",
        "-q",
        "-c", sql,
    ]
    env = os.environ.copy()
    env["PGPASSWORD"] = os.environ["SW0065_PG_PASSWORD"]
    proc = subprocess.run(command, env=env, capture_output=True, text=True)
    if proc.returncode != 0:
        raise AssertionError(f"psql seed failed: {proc.stderr[:800]}")


def seed_discoveries(agent_id: str, topic_id: str) -> list[dict]:
    first_id = "22222222-2222-4222-8222-222222222221"
    second_id = "22222222-2222-4222-8222-222222222222"
    first_url = "https://example.org/radar-evidence-1"
    second_url = "https://example.org/radar-evidence-2-with-a-longer-path"
    first_hash = sha256_hex("radar-discovery-one")
    second_hash = sha256_hex("radar-discovery-two")
    first_title = "Radar evidence one"
    second_title = "Radar evidence two with a longer synthetic title for wrapping checks"
    sql = f"""
    INSERT INTO sereinwhile.radar_discovery (
      owner_user_id, agent_id, topic_id, discovery_id, url, title,
      content_hash, published_at, observed_at, confidence, source_class)
    VALUES
      ('{OWNER}', '{agent_id}', '{topic_id}', '{first_id}', '{first_url}',
       '{first_title}', '{first_hash}', '2026-12-15T10:00:00Z',
       '2026-12-15T10:05:00Z', 0.75, 'web-feed'),
      ('{OWNER}', '{agent_id}', '{topic_id}', '{second_id}', '{second_url}',
       '{second_title}', '{second_hash}', '2026-12-15T11:00:00Z',
       '2026-12-15T11:05:00Z', 0.80, 'web-feed');
    """
    psql(sql)
    return [
        {
            "id": first_id,
            "url": first_url,
            "title": first_title,
            "hash": first_hash,
            "confidence": "0.75",
        },
        {
            "id": second_id,
            "url": second_url,
            "title": second_title,
            "hash": second_hash,
            "confidence": "0.80",
        },
    ]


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
            field: el.getAttribute('data-radar-field') ||
              el.getAttribute('data-world-field') ||
              el.getAttribute('data-evolution-field') || null,
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
            fieldBorderColor: fs ? fs.borderColor : null,
            fieldBoxShadow: fs ? fs.boxShadow : null,
            insideWorldConfirm: el.closest('[data-world="confirm"]') !== null,
            insideReviewConfirm: el.closest('[data-evolution="review-confirm"]') !== null,
            insideAbortConfirm: el.closest('[data-evolution="abort-confirm"]') !== null,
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


def wait_radar_settled(page) -> None:
    page.wait_for_selector('[data-radar="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const topicsLoading = document.querySelector('[data-radar="topics-loading"]');
          const topicsDone = document.querySelector(
            '[data-radar="topics-empty"], [data-radar="topics"], [data-radar="topics-error"]'
          );
          const discLoading = document.querySelector('[data-radar="discoveries-loading"]');
          return !topicsLoading && !discLoading && !!topicsDone;
        }""",
        timeout=15000,
    )


def wait_world_settled(page) -> None:
    page.wait_for_selector('[data-world="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const projectsLoading = document.querySelector('[data-world="projects-loading"]');
          const projectsDone = document.querySelector(
            '[data-world="projects-empty"], [data-world="projects-summary"], [data-world="projects-error"]'
          );
          const claimsLoading = document.querySelector('[data-world="loading"]');
          const claimsDone = document.querySelector(
            '[data-world="claims-idle"], [data-world="empty"], [data-world="claims"], [data-world="error"]'
          );
          return !projectsLoading && !claimsLoading && !!projectsDone && !!claimsDone;
        }""",
        timeout=15000,
    )


def wait_evolution_settled(page) -> None:
    page.wait_for_selector('[data-evolution="view"]', timeout=15000)
    page.wait_for_function(
        """() => {
          const pLoading = document.querySelector('[data-evolution="proposals-loading"]');
          const pDone = document.querySelector(
            '[data-evolution="proposals-empty"], [data-evolution="proposals"], [data-evolution="proposals-error"]'
          );
          const eLoading = document.querySelector('[data-evolution="experiments-loading"]');
          const eDone = document.querySelector(
            '[data-evolution="experiments-empty"], [data-evolution="experiments"], [data-evolution="experiments-error"]'
          );
          return !pLoading && !eLoading && !!pDone && !!eDone;
        }""",
        timeout=15000,
    )


def select_menu_option(page, trigger_selector: str, option_text: str) -> None:
    page.locator(trigger_selector).click()
    item = page.locator('[role="menuitemradio"]').filter(has_text=option_text).first
    expect(item).to_be_visible(timeout=5000)
    item.click()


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
    card: rect('[data-radar="topics-card"], [data-world="recall"], [data-evolution="proposals-card"]'),
    cardStyle: style('[data-radar="topics-card"], [data-world="recall"], [data-evolution="proposals-card"]'),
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

            # Keyboard navigation from chat to Radar with visible focus ring.
            page.locator("h1").first.click()
            keyboard_found = False
            for _ in range(24):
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
                if info.get("item") == "radar":
                    keyboard_found = True
                    assert info.get("focusVisible"), "keyboard focus is not :focus-visible"
                    assert info.get("outlineStyle") == "solid", f"nav focus outline {info}"
                    assert info.get("outlineWidth") == "2px", f"nav focus outline {info}"
                    assert info.get("outlineColor") == RING_LIGHT, f"nav focus color {info}"
                    break
            assert keyboard_found, "keyboard Tab did not reach the Radar nav item"
            page.keyboard.press("Enter")
            wait_radar_settled(page)
            expect(
                page.locator('[data-owner-nav="desktop"] [data-nav-item="radar"]')
            ).to_have_attribute("aria-current", "page")
            expect(page.locator('[data-radar="topics-empty"]')).to_be_visible()
            expect(page.locator('[data-radar="no-topic"]')).to_be_visible()
            screenshot(page, "desktop-1440x900-light-radar-empty.png")

            # ---- Radar create, validation, discoveries, opt-in ----
            page.locator('[data-radar-action="create"]').click()
            expect(page.locator('[data-radar-field="question"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "question", (
                "invalid Radar question did not take focus"
            )
            expect(page.locator('[data-radar="create-opt-in-note"]')).to_contain_text(
                "off by default"
            )
            page.locator('[data-radar-field="question"]').fill("Synthetic radar topic")
            page.locator('[data-radar-field="question"]').focus()
            page.wait_for_timeout(250)
            focused = focus_info(page)
            assert focused.get("fieldBorderColor") == RING_LIGHT, (
                f"Radar input focus border {focused}"
            )
            assert RING_LIGHT in (focused.get("fieldBoxShadow") or ""), (
                f"Radar input focus ring {focused}"
            )
            page.locator('[data-radar-field="max-sources"]').fill("0")
            page.locator('[data-radar-action="create"]').click()
            expect(page.locator('[data-radar-field="max-sources"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "max-sources"
            page.locator('[data-radar-field="max-sources"]').fill("3")
            page.locator('[data-radar-field="max-discoveries"]').fill("5")
            page.locator('[data-radar-field="deadline"]').fill(future_local(1))
            page.locator('[data-radar-field="min-confidence"]').fill("0.5")
            before = len(requests)
            page.locator('[data-radar-action="create"]').click()
            created_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/radar/topics",
            )
            created_body = parse_body(created_req)
            assert sorted(created_body.keys()) == [
                "allowedSourceClasses",
                "allowedSourceIds",
                "deadline",
                "maxDiscoveries",
                "maxSources",
                "minConfidence",
                "optedIn",
                "question",
                "searchTerms",
            ], f"Radar topic body fields: {sorted(created_body.keys())}"
            assert created_body["question"] == "Synthetic radar topic"
            assert created_body["allowedSourceClasses"] == ["web-feed"]
            assert created_body["allowedSourceIds"] == []
            assert created_body["searchTerms"] == []
            assert created_body["maxSources"] == 3
            assert created_body["maxDiscoveries"] == 5
            assert created_body["minConfidence"] == 0.5
            assert created_body["optedIn"] is False
            wait_radar_settled(page)
            topic_row = page.locator("[data-radar-topic]").first
            expect(topic_row).to_have_attribute("data-opted-in", "false")
            expect(topic_row).to_contain_text("Paused")
            expect(page.locator('[data-radar="discoveries-empty"]')).to_be_visible()
            topic_id = topic_row.get_attribute("data-topic-id")
            assert topic_id, "created Radar topic missing id"

            discoveries = seed_discoveries(agent_id, topic_id)
            before = len(requests)
            page.locator('[data-radar="refresh-discoveries"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "GET",
                lambda path: path == f"/api/agents/{agent_id}/radar/discoveries",
            )
            expect(page.locator("[data-radar-discovery]")).to_have_count(2, timeout=15000)
            first_discovery = page.locator(
                f'[data-radar-discovery][data-discovery-id="{discoveries[0]["id"]}"]'
            )
            expect(first_discovery).to_contain_text(discoveries[0]["title"])
            link = first_discovery.locator(
                '[data-radar-discovery-field="url"] a'
            )
            expect(link).to_have_attribute("href", discoveries[0]["url"])
            expect(link).to_have_attribute("target", "_blank")
            rel = link.get_attribute("rel") or ""
            assert "noopener" in rel and "noreferrer" in rel and "nofollow" in rel, (
                f"Radar discovery link rel: {rel}"
            )
            expect(first_discovery).to_contain_text(discoveries[0]["hash"])
            expect(
                first_discovery.locator('[data-radar-discovery-field="confidence"]')
            ).to_have_text(discoveries[0]["confidence"])
            expect(
                first_discovery.locator('[data-radar-discovery-field="source-class"]')
            ).to_have_text("web-feed")
            expect(
                first_discovery.locator('[data-radar-discovery-field="published"]')
            ).not_to_be_empty()
            expect(
                first_discovery.locator('[data-radar-discovery-field="observed"]')
            ).not_to_be_empty()

            # Toggle opt-in on, then pause with clear consequence copy.
            before = len(requests)
            topic_row.locator('[data-radar-action="toggle-opt-in"]').click()
            opt_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path.endswith(f"/radar/topics/{topic_id}/opted-in"),
            )
            opt_body = parse_body(opt_req)
            assert sorted(opt_body.keys()) == ["expectedVersion", "optedIn"], (
                f"Radar opt-in body fields: {sorted(opt_body.keys())}"
            )
            assert opt_body["optedIn"] is True, f"Radar opt-in body: {opt_body}"
            assert isinstance(opt_body["expectedVersion"], int), (
                f"Radar opt-in expectedVersion: {opt_body}"
            )
            expect(topic_row).to_have_attribute("data-opted-in", "true", timeout=10000)
            expect(topic_row).to_contain_text("Opted in")
            expect(page.locator('[data-radar="topics-notice"]')).to_contain_text(
                "Opt-in enabled"
            )
            expect(topic_row.locator('[data-radar="opt-in-note"]')).to_contain_text(
                "Opted in"
            )
            before = len(requests)
            topic_row.locator('[data-radar-action="toggle-opt-in"]').click()
            pause_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path.endswith(f"/radar/topics/{topic_id}/opted-in"),
            )
            pause_body = parse_body(pause_req)
            assert sorted(pause_body.keys()) == ["expectedVersion", "optedIn"], (
                f"Radar pause body fields: {sorted(pause_body.keys())}"
            )
            assert pause_body["optedIn"] is False, f"Radar pause body: {pause_body}"
            assert isinstance(pause_body["expectedVersion"], int), (
                f"Radar pause expectedVersion: {pause_body}"
            )
            expect(topic_row).to_have_attribute("data-opted-in", "false", timeout=10000)
            expect(page.locator('[data-radar="topics-notice"]')).to_contain_text(
                "Opt-in paused"
            )
            expect(topic_row.locator('[data-radar="opt-in-note"]')).to_contain_text(
                "no source reads or network activity"
            )
            screenshot(page, "desktop-1440x900-light-radar.png")

            # Create topic with explicit opt-in enabled in the create form.
            page.locator('[data-radar-field="question"]').fill("Opted-in radar topic")
            page.locator('[data-radar-field="max-sources"]').fill("2")
            page.locator('[data-radar-field="max-discoveries"]').fill("4")
            page.locator('[data-radar-field="deadline"]').fill(future_local(1))
            page.locator('[data-radar-action="create-opt-in"]').click()
            expect(page.locator('[data-radar-action="create-opt-in"]')).to_have_attribute(
                "aria-pressed", "true"
            )
            expect(page.locator('[data-radar="create-opt-in-note"]')).to_contain_text(
                "Opted in"
            )
            before = len(requests)
            page.locator('[data-radar-action="create"]').click()
            opt_created_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/radar/topics",
            )
            assert parse_body(opt_created_req)["optedIn"] is True
            expect(page.locator("[data-radar-topic]")).to_have_count(2, timeout=15000)

            # Seed an expired topic through the Host API and refresh the list.
            expired = api_post(
                page,
                f"/api/agents/{agent_id}/radar/topics",
                {
                    "question": "Expired radar topic",
                    "allowedSourceClasses": ["web-feed"],
                    "maxSources": 1,
                    "maxDiscoveries": 1,
                    "deadline": (
                        datetime.now(timezone.utc) + timedelta(hours=2)
                    ).isoformat(),
                    "minConfidence": 0.5,
                    "optedIn": False,
                    "expiresAt": (
                        datetime.now(timezone.utc) - timedelta(hours=1)
                    ).isoformat(),
                },
            )
            assert expired["status"] == 200, f"expired topic API failed: {expired}"
            page.locator('[data-radar="refresh-topics"]').click()
            wait_radar_settled(page)
            expired_row = page.locator("[data-radar-topic]").filter(
                has_text="Expired radar topic"
            )
            expect(expired_row).to_have_attribute("data-expired", "true")
            expect(expired_row).to_contain_text("Expired")
            expect(expired_row.locator('[data-radar="opt-in-note"]')).to_contain_text(
                "Host will not read sources"
            )
            expect(expired_row.locator('[data-radar-action="toggle-opt-in"]')).to_be_disabled()

            # ---- World model ----
            navigate(page, "world")
            wait_world_settled(page)
            expect(page.locator('[data-world="projects-empty"]')).to_be_visible()
            expect(page.locator('[data-world="claims-idle"]')).to_be_visible()
            screenshot(page, "desktop-1440x900-light-world-empty.png")

            page.locator('[data-world-action="remember"]').click()
            expect(page.locator('[data-world-field="project"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "project", (
                "invalid World project did not take focus"
            )
            page.locator('[data-world-field="project"]').fill(PROJECT_ID)
            page.locator('[data-world-field="remember-subject"]').fill("service")
            page.locator('[data-world-field="remember-predicate"]').fill("status")
            page.locator('[data-world-field="remember-value"]').fill("green")
            page.locator('[data-world-field="remember-source-hash"]').fill(
                sha256_hex("world-green")
            )
            before = len(requests)
            page.locator('[data-world-action="remember"]').click()
            remember_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/world/claims",
            )
            remember_body = parse_body(remember_req)
            assert sorted(remember_body.keys()) == [
                "predicate",
                "projectId",
                "sourceHash",
                "sourceKind",
                "sourceReference",
                "subject",
                "value",
            ], f"world remember body fields: {sorted(remember_body.keys())}"
            assert remember_body["projectId"] == PROJECT_ID
            assert remember_body["value"] == "green"
            expect(page.locator("[data-world-claim]")).to_have_count(1, timeout=15000)
            expect(page.locator('[data-world="form-notice"]')).to_contain_text(
                "Claim stored"
            )
            expect(page.locator('[data-world="project-list"]')).to_contain_text(PROJECT_ID)
            parent_row = page.locator("[data-world-claim]").first
            parent_id = parent_row.get_attribute("data-claim-id")
            assert parent_id, "world claim row missing id"
            expect(parent_row.locator('[data-world-claim-field="status"]')).to_have_text(
                "Active"
            )
            expect(parent_row.locator('[data-world-claim-field="source-hash"]')).to_have_text(
                sha256_hex("world-green")
            )
            expect(parent_row.locator('[data-world-claim-field="provenance"]')).to_contain_text(
                "owner · owner-ui"
            )
            expect(parent_row.locator('[data-world-claim-field="derived"]')).to_have_text(
                "None"
            )

            # Conflict and duplicate presentation.
            page.locator('[data-world-field="remember-subject"]').fill("service")
            page.locator('[data-world-field="remember-predicate"]').fill("status")
            page.locator('[data-world-field="remember-value"]').fill("red")
            page.locator('[data-world-field="remember-source-hash"]').fill(
                sha256_hex("world-red")
            )
            before = len(requests)
            page.locator('[data-world-action="remember"]').click()
            conflict_resp = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/world/claims",
            )
            assert conflict_resp is not None
            expect(page.locator('[data-world="conflict"]')).to_be_visible(timeout=10000)
            expect(page.locator('[data-world="conflict"]')).to_contain_text(
                "different value: green"
            )
            expect(page.locator("[data-world-claim]")).to_have_count(1)
            page.locator('[data-world-field="remember-value"]').fill("green")
            page.locator('[data-world-field="remember-source-hash"]').fill(
                sha256_hex("world-green")
            )
            page.locator('[data-world-action="remember"]').click()
            expect(page.locator('[data-world="duplicate"]')).to_be_visible(timeout=10000)
            expect(page.locator('[data-world="duplicate"]')).to_contain_text(
                "already exists: green"
            )
            expect(page.locator("[data-world-claim]")).to_have_count(1)

            # Derived claim with optional claimId/derivedFrom.
            page.locator('[data-world-field="remember-subject"]').fill("service")
            page.locator('[data-world-field="remember-predicate"]').fill("owner")
            page.locator('[data-world-field="remember-value"]').fill("team-a")
            page.locator('[data-world-field="remember-source-hash"]').fill(
                sha256_hex("world-owner")
            )
            page.locator('[data-world-field="remember-claim-id"]').fill(WORLD_CLAIM_ID)
            page.locator('[data-world-field="remember-derived-from"]').fill(parent_id)
            page.locator('[data-world-field="remember-value"]').focus()
            page.wait_for_timeout(250)
            focused = focus_info(page)
            assert focused.get("fieldBorderColor") == RING_LIGHT, (
                f"World input focus border {focused}"
            )
            before = len(requests)
            page.locator('[data-world-action="remember"]').click()
            derived_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/world/claims",
            )
            derived_body = parse_body(derived_req)
            assert derived_body["claimId"] == WORLD_CLAIM_ID
            assert derived_body["derivedFrom"] == [parent_id]
            expect(page.locator("[data-world-claim]")).to_have_count(2, timeout=15000)
            derived_row = page.locator(
                f'[data-world-claim][data-claim-id="{WORLD_CLAIM_ID}"]'
            )
            expect(derived_row.locator('[data-world-claim-field="derived"]')).to_contain_text(
                parent_id
            )

            # Recall filters and historical time filter.
            page.locator('[data-world-field="subject-filter"]').fill("service")
            page.locator('[data-world-field="predicate-filter"]').fill("status")
            page.locator('[data-world-action="recall"]').click()
            expect(page.locator("[data-world-claim]")).to_have_count(1, timeout=15000)
            page.locator('[data-world-field="subject-filter"]').fill("")
            page.locator('[data-world-field="predicate-filter"]').fill("")
            page.locator('[data-world-field="at"]').fill(past_local(120))
            page.locator('[data-world-action="recall"]').click()
            expect(page.locator('[data-world="empty"]')).to_be_visible(timeout=15000)
            page.locator('[data-world-field="at"]').fill("")
            page.locator('[data-world-action="recall"]').click()
            expect(page.locator("[data-world-claim]")).to_have_count(2, timeout=15000)

            # Get claim action.
            parent_row = page.locator(
                f'[data-world-claim][data-claim-id="{parent_id}"]'
            )
            before = len(requests)
            parent_row.locator('[data-world-action="get-claim"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "GET",
                lambda path: path
                == f"/api/agents/{agent_id}/world/claims/{parent_id}",
            )
            expect(page.locator('[data-world="notice"]')).to_contain_text(
                "Claim details refreshed"
            )

            # Supersede with confirmation (cancel then confirm).
            parent_row.locator('[data-world-action="supersede"]').click()
            confirm = parent_row.locator('[data-world="confirm"]')
            expect(confirm).to_be_visible()
            expect(confirm).to_contain_text("removes it from active recall")
            assert focus_info(page).get("insideWorldConfirm"), (
                "World supersede confirmation did not take focus"
            )
            parent_row.locator('[data-world-action="confirm-cancel"]').click()
            expect(confirm).to_have_count(0)
            parent_row.locator('[data-world-action="supersede"]').click()
            before = len(requests)
            parent_row.locator('[data-world-action="confirm-submit"]').click()
            supersede_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/world/claims/{parent_id}/supersede",
            )
            assert parse_body(supersede_req) == {"projectId": PROJECT_ID}
            expect(page.locator('[data-world="notice"]')).to_contain_text(
                "Claim superseded"
            )
            expect(page.locator("[data-world-claim]")).to_have_count(1, timeout=15000)

            # Delete derived claim with explicit consequence confirmation.
            derived_row = page.locator(
                f'[data-world-claim][data-claim-id="{WORLD_CLAIM_ID}"]'
            )
            derived_row.locator('[data-world-action="delete"]').click()
            delete_confirm = derived_row.locator('[data-world="confirm"]')
            expect(delete_confirm).to_be_visible()
            expect(delete_confirm).to_contain_text(
                "every claim derived from it as Deleted"
            )
            before = len(requests)
            derived_row.locator('[data-world-action="confirm-submit"]').click()
            delete_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/world/claims/{WORLD_CLAIM_ID}/delete",
            )
            assert parse_body(delete_req) == {"projectId": PROJECT_ID}
            expect(page.locator('[data-world="notice"]')).to_contain_text(
                "Claim deleted"
            )
            expect(page.locator('[data-world="empty"]')).to_be_visible(timeout=15000)
            expect(page.locator('[data-world="project-list"]')).to_contain_text(PROJECT_ID)

            # Long-value claim wrapping check.
            long_value = "Long world value " + ("0123456789" * 36)
            page.locator('[data-world-field="remember-subject"]').fill("service")
            page.locator('[data-world-field="remember-predicate"]').fill("notes")
            page.locator('[data-world-field="remember-value"]').fill(long_value)
            page.locator('[data-world-field="remember-source-hash"]').fill(
                sha256_hex("world-long")
            )
            page.locator('[data-world-action="remember"]').click()
            expect(page.locator("[data-world-claim]")).to_have_count(1, timeout=15000)
            m = metrics(page)
            assert_layout(m, "light", False, "world-long-desktop")
            screenshot(page, "desktop-1440x900-light-world-long.png")

            # ---- Evolution & Lab ----
            navigate(page, "evolution")
            wait_evolution_settled(page)
            expect(page.locator('[data-evolution="proposals-empty"]')).to_be_visible()
            expect(page.locator('[data-evolution="experiments-empty"]')).to_be_visible()
            expect(page.locator('[data-evolution="no-auto-apply"]')).to_contain_text(
                "never apply, install or activate"
            )
            screenshot(page, "desktop-1440x900-light-evolution-empty.png")

            page.locator('[data-evolution-action="new-proposal"]').click()
            expect(page.locator('[data-evolution="proposal-form"]')).to_be_visible()
            page.locator('[data-evolution-field="title"]').fill("Prompt clarity proposal")
            page.locator('[data-evolution-field="rationale"]').fill(
                "Improve clarity without changing permissions"
            )
            page.locator('[data-evolution-field="source-hash"]').fill("abc")
            page.locator('[data-evolution-action="create-proposal"]').click()
            expect(page.locator('[data-evolution-field="source-hash"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "source-hash", (
                "invalid proposal hash did not take focus"
            )
            page.locator('[data-evolution-action="compute-hash"]').click()
            expect(page.locator('[data-evolution="hash-error"]')).to_contain_text(
                "Enter source text"
            )
            page.locator('[data-evolution-field="source-text"]').fill("Prompt source text")
            page.locator('[data-evolution-action="compute-hash"]').click()
            expect(page.locator('[data-evolution="hash-notice"]')).to_be_visible(timeout=10000)
            expected_hash = sha256_hex("Prompt source text")
            expect(page.locator('[data-evolution-field="source-hash"]')).to_have_value(
                expected_hash
            )
            select_menu_option(page, '[data-evolution="kind-trigger"]', "Prompt")
            before = len(requests)
            page.locator('[data-evolution-action="create-proposal"]').click()
            proposal_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path == f"/api/agents/{agent_id}/evolution/proposals",
            )
            proposal_body = parse_body(proposal_req)
            assert sorted(proposal_body.keys()) == [
                "kind",
                "rationale",
                "sourceHash",
                "title",
            ], f"evolution proposal body fields: {sorted(proposal_body.keys())}"
            assert proposal_body["kind"] == "Prompt"
            assert proposal_body["sourceHash"] == expected_hash
            wait_evolution_settled(page)
            proposal_row = page.locator("[data-evolution-proposal]").first
            expect(proposal_row).to_have_attribute("data-proposal-state", "Draft")
            expect(proposal_row).to_contain_text("Prompt clarity proposal")
            expect(proposal_row).to_contain_text("Not reviewed")
            proposal_a_id = proposal_row.get_attribute("data-proposal-id")
            assert proposal_a_id, "proposal row missing id"
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "Draft proposal created"
            )

            # Proposal detail.
            proposal_row.locator('[data-evolution-action="view-proposal"]').click()
            detail = page.locator('[data-evolution="proposal-detail"]')
            expect(detail).to_have_attribute("data-evolution-detail-state", "ready", timeout=10000)
            expect(detail).to_contain_text("Improve clarity without changing permissions")
            expect(detail).to_contain_text(expected_hash)
            expect(detail).to_contain_text("Not reviewed")

            # Approve with confirmation and reviewer owner.
            proposal_row.locator('[data-evolution-action="approve"]').click()
            review_confirm = proposal_row.locator('[data-evolution="review-confirm"]')
            expect(review_confirm).to_be_visible()
            expect(review_confirm).to_contain_text("recorded as the reviewer")
            expect(review_confirm).to_contain_text("does not apply, install")
            assert focus_info(page).get("insideReviewConfirm"), (
                "review confirmation did not take focus"
            )
            proposal_row.locator('[data-evolution-action="confirm-cancel"]').click()
            expect(review_confirm).to_have_count(0)
            proposal_row.locator('[data-evolution-action="approve"]').click()
            before = len(requests)
            proposal_row.locator('[data-evolution-action="confirm-submit"]').click()
            review_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/evolution/proposals/{proposal_a_id}/review",
            )
            assert parse_body(review_req) == {"approve": True}
            expect(proposal_row).to_have_attribute(
                "data-proposal-state", "Approved", timeout=10000
            )
            expect(proposal_row.locator('[data-evolution-proposal-field="reviewer"]')).to_have_text(
                OWNER
            )
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "No change was applied or installed"
            )
            expect(detail).to_contain_text(OWNER)

            # Start Lab experiment with validation.
            proposal_row.locator('[data-evolution-action="start-experiment"]').click()
            start_form = proposal_row.locator('[data-evolution="start-experiment"]')
            expect(start_form).to_be_visible()
            start_form.locator('[data-evolution-action="submit-start"]').click()
            expect(start_form.locator('[data-evolution-field="hypothesis"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            assert focus_info(page).get("field") == "hypothesis"
            start_form.locator('[data-evolution-field="hypothesis"]').fill(
                "Prompt clarity improves"
            )
            before = len(requests)
            start_form.locator('[data-evolution-action="submit-start"]').click()
            start_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/evolution/proposals/{proposal_a_id}/experiments",
            )
            assert parse_body(start_req) == {"hypothesis": "Prompt clarity improves"}
            expect(page.locator("[data-evolution-experiment]")).to_have_count(1, timeout=15000)
            experiment_row = page.locator("[data-evolution-experiment]").first
            expect(experiment_row).to_have_attribute("data-experiment-state", "Running")
            expect(experiment_row).to_contain_text("No metrics recorded")
            experiment_id = experiment_row.get_attribute("data-experiment-id")
            assert experiment_id, "experiment row missing id"
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "Lab experiment started"
            )

            # Experiment detail via GET endpoint.
            experiment_row.locator('[data-evolution-action="view-experiment"]').click()
            exp_detail = page.locator('[data-evolution="experiment-detail"]')
            expect(exp_detail).to_have_attribute(
                "data-evolution-detail-state", "ready", timeout=10000
            )
            expect(exp_detail).to_contain_text("Prompt clarity improves")

            # Complete with metrics validation.
            experiment_row.locator('[data-evolution-action="complete-experiment"]').click()
            complete_form = experiment_row.locator('[data-evolution="complete-experiment"]')
            expect(complete_form).to_be_visible()
            complete_form.locator('[data-evolution-action="submit-complete"]').click()
            expect(complete_form.locator('[data-evolution-field="metrics"]')).to_have_attribute(
                "aria-invalid", "true"
            )
            complete_form.locator('[data-evolution-field="metrics"]').fill("accuracy=0.9")
            before = len(requests)
            complete_form.locator('[data-evolution-action="submit-complete"]').click()
            complete_req = wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path
                == f"/api/agents/{agent_id}/evolution/experiments/{experiment_id}/complete",
            )
            assert parse_body(complete_req) == {"metrics": "accuracy=0.9"}
            expect(experiment_row).to_have_attribute(
                "data-experiment-state", "Completed", timeout=10000
            )
            expect(experiment_row).to_contain_text("accuracy=0.9")
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "nothing was applied or installed"
            )
            expect(exp_detail).to_contain_text("accuracy=0.9")

            # Second experiment abort with confirmation.
            proposal_row.locator('[data-evolution-action="start-experiment"]').click()
            start_form = proposal_row.locator('[data-evolution="start-experiment"]')
            start_form.locator('[data-evolution-field="hypothesis"]').fill("Abort path")
            start_form.locator('[data-evolution-action="submit-start"]').click()
            expect(page.locator("[data-evolution-experiment]")).to_have_count(2, timeout=15000)
            abort_row = page.locator("[data-evolution-experiment]").filter(
                has_text="Abort path"
            )
            expect(abort_row).to_have_attribute("data-experiment-state", "Running")
            abort_row.locator('[data-evolution-action="abort-experiment"]').click()
            abort_confirm = abort_row.locator('[data-evolution="abort-confirm"]')
            expect(abort_confirm).to_be_visible()
            expect(abort_confirm).to_contain_text("without storing new metrics")
            assert focus_info(page).get("insideAbortConfirm"), (
                "abort confirmation did not take focus"
            )
            abort_row.locator('[data-evolution-action="abort-cancel"]').click()
            expect(abort_confirm).to_have_count(0)
            abort_row.locator('[data-evolution-action="abort-experiment"]').click()
            before = len(requests)
            abort_row.locator('[data-evolution-action="abort-confirm"]').click()
            wait_for_request(
                page,
                requests,
                before,
                "POST",
                lambda path: path.endswith("/abort"),
            )
            expect(abort_row).to_have_attribute(
                "data-experiment-state", "Aborted", timeout=10000
            )
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "Experiment aborted"
            )
            expect(proposal_row).to_have_attribute("data-proposal-state", "Approved")

            # Second proposal rejected.
            page.locator('[data-evolution-action="new-proposal"]').click()
            page.locator('[data-evolution-field="title"]').fill("Rule draft")
            page.locator('[data-evolution-field="rationale"]').fill(
                "Tighten review rule without changing behavior"
            )
            page.locator('[data-evolution-field="source-hash"]').fill(sha256_hex("Rule source"))
            select_menu_option(page, '[data-evolution="kind-trigger"]', "Rule")
            page.locator('[data-evolution-action="create-proposal"]').click()
            expect(page.locator("[data-evolution-proposal]")).to_have_count(2, timeout=15000)
            rule_row = page.locator("[data-evolution-proposal]").filter(has_text="Rule draft")
            rule_row.locator('[data-evolution-action="reject"]').click()
            reject_confirm = rule_row.locator('[data-evolution="review-confirm"]')
            expect(reject_confirm).to_contain_text("No changes are applied")
            rule_row.locator('[data-evolution-action="confirm-submit"]').click()
            expect(rule_row).to_have_attribute(
                "data-proposal-state", "Rejected", timeout=10000
            )
            expect(rule_row.locator('[data-evolution-proposal-field="reviewer"]')).to_have_text(
                OWNER
            )
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "Proposal rejected"
            )

            # Stale state conflict on review.
            conflict_created = api_post(
                page,
                f"/api/agents/{agent_id}/evolution/proposals",
                {
                    "kind": "Skill",
                    "title": CONFLICT_PROPOSAL_TITLE,
                    "rationale": "Conflict path proposal",
                    "sourceHash": sha256_hex("conflict proposal"),
                },
            )
            assert conflict_created["status"] == 200, f"conflict proposal API: {conflict_created}"
            conflict_id = conflict_created["body"]["proposal"]["proposalId"]
            page.locator('[data-evolution="refresh"]').click()
            wait_evolution_settled(page)
            conflict_row = page.locator(
                f'[data-evolution-proposal][data-proposal-id="{conflict_id}"]'
            )
            conflict_row.locator('[data-evolution-action="approve"]').click()
            expect(conflict_row.locator('[data-evolution="review-confirm"]')).to_be_visible()
            external = api_post(
                page,
                f"/api/agents/{agent_id}/evolution/proposals/{conflict_id}/review",
                {"approve": True},
            )
            assert external["status"] == 200, f"external review API: {external}"
            conflict_row.locator('[data-evolution-action="confirm-submit"]').click()
            expect(conflict_row.locator("[data-evolution-proposal-error]")).to_contain_text(
                "changed state", timeout=10000
            )
            wait_evolution_settled(page)
            conflict_row = page.locator(
                f'[data-evolution-proposal][data-proposal-id="{conflict_id}"]'
            )
            expect(conflict_row).to_have_attribute("data-proposal-state", "Approved")

            # Revoke approved proposal with consequences and retained experiments.
            proposal_row = page.locator(
                f'[data-evolution-proposal][data-proposal-id="{proposal_a_id}"]'
            )
            proposal_row.locator('[data-evolution-action="revoke"]').click()
            revoke_confirm = proposal_row.locator('[data-evolution="review-confirm"]')
            expect(revoke_confirm).to_contain_text("Existing experiment records remain")
            expect(revoke_confirm).to_contain_text("nothing was auto-applied")
            proposal_row.locator('[data-evolution-action="confirm-submit"]').click()
            expect(proposal_row).to_have_attribute(
                "data-proposal-state", "Revoked", timeout=10000
            )
            expect(proposal_row.locator('[data-evolution-action="start-experiment"]')).to_have_count(0)
            expect(page.locator("[data-evolution-experiment]")).to_have_count(2)
            expect(page.locator('[data-evolution="notice"]')).to_contain_text(
                "Proposal revoked"
            )
            screenshot(page, "desktop-1440x900-light-evolution.png")

            # Request body/field/secret/console boundary checks.
            assert_body_integrity(requests, boundary_start, "primary")
            assert_no_forbidden(page.locator("body").inner_text(), "primary")
            assert_clean(errors, foreign, "primary")
            state_info["state"] = context.storage_state()
            state_info["agent_id"] = agent_id
        except Exception as exc:
            failures.append(f"[primary] {exc} (errors={errors}, foreign={foreign})")
        finally:
            context.close()

    primary_flow()
    state = state_info.get("state")
    agent_id = state_info.get("agent_id")
    if state is None or agent_id is None:
        return

    def desktop_dark():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "dark", storage_state=state
        )
        try:
            goto(page, DESKTOP, "dark")
            wait_owner(page)
            navigate(page, "radar")
            wait_radar_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "radar-desktop-dark", expect_input=True)
            screenshot(page, "desktop-1440x900-dark-radar.png")
            navigate(page, "world")
            wait_world_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "world-desktop-dark", expect_input=True)
            screenshot(page, "desktop-1440x900-dark-world.png")
            navigate(page, "evolution")
            wait_evolution_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "evolution-desktop-dark")
            screenshot(page, "desktop-1440x900-dark-evolution.png")
            assert_clean(errors, foreign, "desktop-dark")
        finally:
            context.close()

    def wrap(name, fn):
        try:
            fn()
        except Exception as exc:
            failures.append(f"[{name}] {exc}")

    wrap("desktop-dark", desktop_dark)

    def zh_cn_desktop():
        context, page, errors, foreign, requests, logs = open_case(
            browser, DESKTOP, "light", locale="zh-CN", storage_state=state
        )
        try:
            goto(page, DESKTOP, "light", lang="zh-CN")
            wait_owner(page)
            navigate(page, "radar")
            wait_radar_settled(page)
            expect(page.locator("h1")).to_contain_text("雷达")
            screenshot(page, "desktop-1440x900-light-radar-zh-CN.png")
            navigate(page, "world")
            wait_world_settled(page)
            expect(page.locator("h1")).to_contain_text("世界模型")
            screenshot(page, "desktop-1440x900-light-world-zh-CN.png")
            navigate(page, "evolution")
            wait_evolution_settled(page)
            expect(page.locator("h1")).to_contain_text("演化")
            screenshot(page, "desktop-1440x900-light-evolution-zh-CN.png")
            assert_clean(errors, foreign, "zh-CN")
        finally:
            context.close()

    wrap("zh-CN-desktop", zh_cn_desktop)

    def mobile_light():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "light", storage_state=state
        )
        try:
            goto(page, MOBILE, "light")
            wait_owner(page)
            buttons = page.locator('[data-owner-nav="mobile"] button')
            assert buttons.count() == 6, (
                f"mobile nav should keep six items, got {buttons.count()}"
            )
            for index in range(buttons.count()):
                box = buttons.nth(index).bounding_box()
                assert (
                    box is not None
                    and box["width"] >= 44 - TOLERANCE
                    and box["height"] >= 44 - TOLERANCE
                ), f"mobile nav touch target too small: {box}"
            more = page.locator('[data-mobile-more="trigger"]')
            expect(more).to_be_visible()
            box = more.bounding_box()
            assert box is not None and box["width"] >= 44 - TOLERANCE and box["height"] >= 44 - TOLERANCE, (
                f"mobile overflow trigger too small: {box}"
            )
            more.click()
            labels = page.locator('[role="menuitemradio"]').all_inner_texts()
            for expected in ("Tasks", "Tools", "Inbox", "Radar", "World model", "Evolution"):
                assert any(expected in label for label in labels), (
                    f"mobile overflow missing {expected}: {labels}"
                )
            page.keyboard.press("Escape")
            navigate_mobile(page, "Radar")
            wait_radar_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "radar-mobile-light", expect_input=True)
            screenshot(page, "mobile-390x844-light-radar.png")
            more.click()
            checked = page.locator('[role="menuitemradio"][aria-checked="true"]')
            expect(checked).to_have_count(1)
            expect(checked).to_contain_text("Radar")
            page.keyboard.press("Escape")
            navigate_mobile(page, "World model")
            wait_world_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "world-mobile-light", expect_input=True)
            screenshot(page, "mobile-390x844-light-world.png")
            navigate_mobile(page, "Evolution")
            wait_evolution_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "evolution-mobile-light")
            screenshot(page, "mobile-390x844-light-evolution.png")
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
            page.locator('[data-owner-nav="mobile"] [data-nav-item="account"]').click()
            page.wait_for_selector('[data-mode="account"]', timeout=10000)
            expect(page.locator('[data-auth="logout"]')).to_be_visible()
            assert_clean(errors, foreign, "mobile-light")
        finally:
            context.close()

    wrap("mobile-light", mobile_light)

    def mobile_narrow():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE_NARROW, "light", storage_state=state
        )
        try:
            goto(page, MOBILE_NARROW, "light")
            wait_owner(page)
            navigate_mobile(page, "Radar")
            wait_radar_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "radar-mobile-narrow", expect_input=True)
            screenshot(page, "mobile-320x640-light-radar.png")
            navigate_mobile(page, "World model")
            wait_world_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "world-mobile-narrow", expect_input=True)
            screenshot(page, "mobile-320x640-light-world.png")
            navigate_mobile(page, "Evolution")
            wait_evolution_settled(page)
            m = metrics(page)
            assert_layout(m, "light", False, "evolution-mobile-narrow")
            screenshot(page, "mobile-320x640-light-evolution.png")
            assert_clean(errors, foreign, "mobile-narrow")
        finally:
            context.close()

    wrap("mobile-narrow", mobile_narrow)

    def mobile_dark():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "dark", storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate_mobile(page, "Radar")
            wait_radar_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "radar-mobile-dark", expect_input=True)
            screenshot(page, "mobile-390x844-dark-radar.png")
            navigate_mobile(page, "World model")
            wait_world_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "world-mobile-dark", expect_input=True)
            screenshot(page, "mobile-390x844-dark-world.png")
            navigate_mobile(page, "Evolution")
            wait_evolution_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", False, "evolution-mobile-dark")
            screenshot(page, "mobile-390x844-dark-evolution.png")
            assert_clean(errors, foreign, "mobile-dark")
        finally:
            context.close()

    wrap("mobile-dark", mobile_dark)

    def mobile_reduced():
        context, page, errors, foreign, requests, logs = open_case(
            browser, MOBILE, "dark", reduced=True, storage_state=state
        )
        try:
            goto(page, MOBILE, "dark")
            wait_owner(page)
            navigate_mobile(page, "Radar")
            wait_radar_settled(page)
            m = metrics(page)
            assert_layout(m, "dark", True, "radar-mobile-reduced", expect_input=True)
            assert m["reveal"] is not None and m["reveal"]["animationName"] == "none", (
                "reduced-motion reveal is still animated"
            )
            screenshot(page, "mobile-390x844-dark-radar-reduced-motion.png")
            assert_clean(errors, foreign, "mobile-reduced")
        finally:
            context.close()

    wrap("mobile-reduced", mobile_reduced)

    def error_and_loading_states():
        modes = {
            "radar-topics": "ok",
            "radar-discoveries": "ok",
            "world-projects": "ok",
            "world-claims": "ok",
            "evolution-proposals": "ok",
            "evolution-experiments": "ok",
        }
        held = []

        def handler(route):
            request = route.request
            if request.method != "GET":
                return False
            path = urlparse(request.url).path
            key = None
            if path == f"/api/agents/{agent_id}/radar/topics":
                key = "radar-topics"
            elif path == f"/api/agents/{agent_id}/radar/discoveries":
                key = "radar-discoveries"
            elif path == f"/api/agents/{agent_id}/world/projects":
                key = "world-projects"
            elif path == f"/api/agents/{agent_id}/world/claims":
                key = "world-claims"
            elif path == f"/api/agents/{agent_id}/evolution/proposals":
                key = "evolution-proposals"
            elif path == f"/api/agents/{agent_id}/evolution/experiments":
                key = "evolution-experiments"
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

            # Radar loading/error/offline.
            modes["radar-topics"] = "hold"
            modes["radar-discoveries"] = "hold"
            navigate(page, "radar")
            page.wait_for_selector('[data-radar="topics-loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-radar-loading.png")
            release_held(page)
            modes["radar-discoveries"] = "ok"
            wait_radar_settled(page)
            modes["radar-topics"] = "error"
            page.locator('[data-radar="refresh-topics"]').click()
            page.wait_for_selector('[data-radar="topics-error"]', timeout=10000)
            expect(page.locator('[data-radar="topics-error"]')).to_contain_text(
                "Radar store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-radar-error.png")
            modes["radar-topics"] = "offline"
            page.locator('[data-radar-action="retry-topics"]').click()
            page.wait_for_selector(
                '[data-radar="topics-error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-radar="topics-error"]')).to_contain_text(
                "unreachable"
            )
            screenshot(page, "desktop-1024x768-light-radar-offline.png")
            modes["radar-topics"] = "ok"
            page.locator('[data-radar-action="retry-topics"]').click()
            wait_radar_settled(page)
            modes["radar-discoveries"] = "error"
            page.locator('[data-radar="refresh-discoveries"]').click()
            page.wait_for_selector('[data-radar="discoveries-error"]', timeout=10000)
            modes["radar-discoveries"] = "ok"
            page.locator('[data-radar-action="retry-discoveries"]').click()
            wait_radar_settled(page)

            # World loading/error/offline.
            modes["world-projects"] = "hold"
            modes["world-claims"] = "hold"
            navigate(page, "world")
            page.wait_for_selector('[data-world="projects-loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-world-loading.png")
            release_held(page)
            modes["world-claims"] = "ok"
            wait_world_settled(page)
            modes["world-claims"] = "error"
            page.locator('[data-world="refresh"]').click()
            page.wait_for_selector('[data-world="error"]', timeout=10000)
            expect(page.locator('[data-world="error"]')).to_contain_text(
                "world model store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-world-error.png")
            modes["world-claims"] = "offline"
            page.locator('[data-world-action="retry-claims"]').click()
            page.wait_for_selector(
                '[data-world="error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-world="error"]')).to_contain_text("unreachable")
            screenshot(page, "desktop-1024x768-light-world-offline.png")
            modes["world-claims"] = "ok"
            page.locator('[data-world-action="retry-claims"]').click()
            wait_world_settled(page)
            modes["world-projects"] = "error"
            navigate(page, "evolution")
            wait_evolution_settled(page)
            navigate(page, "world")
            page.wait_for_selector('[data-world="projects-error"]', timeout=10000)
            modes["world-projects"] = "ok"
            page.locator('[data-world-action="retry-projects"]').click()
            wait_world_settled(page)

            # Evolution loading/error/offline.
            modes["evolution-proposals"] = "hold"
            modes["evolution-experiments"] = "hold"
            navigate(page, "evolution")
            page.wait_for_selector('[data-evolution="proposals-loading"]', timeout=10000)
            page.wait_for_selector('[data-evolution="experiments-loading"]', timeout=10000)
            screenshot(page, "desktop-1024x768-light-evolution-loading.png")
            release_held(page)
            modes["evolution-proposals"] = "ok"
            modes["evolution-experiments"] = "ok"
            wait_evolution_settled(page)
            modes["evolution-proposals"] = "error"
            modes["evolution-experiments"] = "error"
            page.locator('[data-evolution="refresh"]').click()
            page.wait_for_selector('[data-evolution="proposals-error"]', timeout=10000)
            page.wait_for_selector('[data-evolution="experiments-error"]', timeout=10000)
            expect(page.locator('[data-evolution="proposals-error"]')).to_contain_text(
                "evolution store is unavailable"
            )
            screenshot(page, "desktop-1024x768-light-evolution-error.png")
            modes["evolution-proposals"] = "offline"
            modes["evolution-experiments"] = "offline"
            page.locator('[data-evolution-action="retry-proposals"]').click()
            page.wait_for_selector(
                '[data-evolution="proposals-error"][data-error-kind="network"]', timeout=10000
            )
            page.locator('[data-evolution-action="retry-experiments"]').click()
            page.wait_for_selector(
                '[data-evolution="experiments-error"][data-error-kind="network"]', timeout=10000
            )
            expect(page.locator('[data-evolution="proposals-error"]')).to_contain_text(
                "unreachable"
            )
            screenshot(page, "desktop-1024x768-light-evolution-offline.png")
            modes["evolution-proposals"] = "ok"
            modes["evolution-experiments"] = "ok"
            page.locator('[data-evolution-action="retry-proposals"]').click()
            page.locator('[data-evolution-action="retry-experiments"]').click()
            wait_evolution_settled(page)
            assert_clean(errors, foreign, "error-loading-states")
        finally:
            context.close()

    wrap("error-loading-states", error_and_loading_states)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=["main"], required=True)
    args = parser.parse_args()
    failures: list[str] = []
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="chrome", headless=True)
        try:
            if args.phase == "main":
                main_phase(browser, failures)
        finally:
            browser.close()
    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    if failures:
        print(f"SW-0065 {args.phase}: {len(failures)} failure(s)", file=sys.stderr)
        return 1
    print(f"SW-0065 {args.phase}: all browser checks passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
