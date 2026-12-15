#!/usr/bin/env python3
"""SW-0061 real-Host chat image/effort browser verification.

The Host and deterministic synthetic provider must already run. Uses loopback
URLs only, blocks non-local requests, validates image upload/preview/removal,
persisted history image rendering after Host restart, reasoning-effort menu and
keyboard behavior, capability fail-closed behavior, reduced motion, safe area,
narrow overflow and zh-CN copy. Captures real desktop/mobile light/dark and
interaction screenshots.
"""

import argparse
import json
import os
import struct
import sys
import zlib
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import expect, sync_playwright

BASE_URL = os.environ.get("SW0061_BASE_URL", "http://127.0.0.1:5217/")
BASE_PARSED = urlparse(BASE_URL)
SCREENSHOTS = Path(
    os.environ.get(
        "SW0061_SCREENSHOTS",
        str(Path(__file__).resolve().parent / "screenshots"),
    )
)
RESUME_FILE = Path(
    os.environ.get(
        "SW0061_RESUME_FILE",
        str(Path(__file__).resolve().parent / "resume.json"),
    )
)
TOLERANCE = 1.0
MESSAGE_TEXT = "Describe this image"
ASSISTANT_TEXT = "Synthetic answer."
SOURCE_URL = "https://example.invalid/reference/runtime"
RING_LIGHT = "rgb(107, 81, 32)"
RING_DARK = "rgb(226, 200, 143)"


def png_chunk(kind: bytes, data: bytes) -> bytes:
    return (
        struct.pack(">I", len(data))
        + kind
        + data
        + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    )


def make_png(width: int = 160, height: int = 100) -> bytes:
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        for _ in range(width):
            if y < height * 0.35:
                rgb = (120, 150, 107)
            elif y < height * 0.7:
                rgb = (182, 201, 165)
            else:
                rgb = (201, 167, 108)
            raw.extend(rgb)
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + png_chunk(b"IHDR", ihdr)
        + png_chunk(b"IDAT", zlib.compress(bytes(raw), 9))
        + png_chunk(b"IEND", b"")
    )


PNG_BYTES = make_png()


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
    fail_images: bool = False,
    capabilities_override: dict | None = None,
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
    page.on("pageerror", lambda error: errors.append(f"pageerror: {error}"))

    def console_error(message):
        if message.type != "error":
            return
        text = message.text.lower()
        if "favicon" in text:
            return
        if fail_images and "404" in text:
            return
        errors.append(message.text)

    page.on("console", console_error)

    def block(route):
        url = route.request.url
        if not is_local(url):
            foreign.append(url)
            route.abort()
            return
        if capabilities_override is not None and "/api/chat/capabilities" in url:
            route.fulfill(
                status=200,
                content_type="application/json",
                body=json.dumps(capabilities_override),
            )
            return
        if fail_images and "/images/" in url:
            route.fulfill(
                status=404,
                content_type="application/json",
                body='{"error":"ImageNotFound","message":"The image was not found."}',
            )
            return
        route.continue_()

    context.route("**/*", block)
    return context, page, errors, foreign


def goto(page, profile: dict, theme: str, lang: str | None = None) -> None:
    query = {"layout": profile["layout"], "theme": theme}
    if lang is not None:
        query["lang"] = lang
    page.goto(f"{BASE_URL}?{urlencode(query)}", wait_until="load")
    page.evaluate("() => document.fonts.ready.then(() => true)")
    page.wait_for_selector('[data-roster="list"], [data-roster="empty"], [role="alert"]', timeout=15000)


def select_agent(page, name: str, mobile: bool) -> None:
    button = page.locator('[data-roster="list"] button').filter(has_text=name).first
    expect(button).to_be_visible()
    button.click()
    page.wait_for_selector('[data-conversations="panel"]', timeout=10000)
    if mobile:
        page.wait_for_timeout(150)


def new_conversation(page, mobile: bool, locale: str = "en") -> None:
    label = "新建对话" if locale == "zh-CN" else "New conversation"
    button = page.get_by_role("button", name=label, exact=True)
    expect(button).to_be_visible()
    existing = page.locator('[data-chat="conversation"]')
    old_id = existing.get_attribute("data-conversation-id") if existing.count() > 0 else None
    button.click()
    if old_id is None:
        page.wait_for_selector('[data-chat="conversation"]', timeout=15000)
    else:
        page.wait_for_function(
            """(previous) => {
              const el = document.querySelector('[data-chat="conversation"]');
              return Boolean(el) && el.getAttribute('data-conversation-id') !== previous;
            }""",
            arg=old_id,
            timeout=15000,
        )
    if mobile:
        page.wait_for_timeout(150)


def wait_for_controls(page) -> None:
    page.wait_for_selector('[data-chat="attach-image"]', timeout=10000)
    page.wait_for_selector('[data-chat="effort-trigger"]', timeout=10000)
    page.wait_for_selector('[data-chat="image-input"]', state="attached", timeout=10000)


def upload_images(page, files: list[dict]) -> None:
    page.locator('[data-chat="image-input"]').set_input_files(files)


def png_file(name: str = "moss.png") -> dict:
    return {"name": name, "mimeType": "image/png", "buffer": PNG_BYTES}


def open_effort_menu(page):
    trigger = page.locator('[data-chat="effort-trigger"]')
    trigger.click()
    page.wait_for_selector('[data-menu-panel]', state="visible", timeout=5000)
    return trigger


def wait_completed(page, timeout: int = 25000) -> None:
    page.wait_for_function(
        "() => document.querySelector('[data-chat=\"activity\"]')?.getAttribute('data-phase') === 'completed'",
        timeout=timeout,
    )
    page.wait_for_selector('[data-message-role="assistant"]', timeout=10000)


def current_conversation_id(page) -> str:
    value = page.locator('[data-chat="conversation"]').get_attribute("data-conversation-id")
    assert value, "conversation id is missing"
    return value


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
      outlineStyle: s.outlineStyle,
      outlineWidth: s.outlineWidth,
      outlineColor: s.outlineColor,
      animationName: s.animationName,
    };
  };
  const firstMessage = document.querySelector('[role="log"] li');
  return {
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
    documentClientWidth: document.documentElement.clientWidth,
    documentHeight: Math.max(document.documentElement.scrollHeight, document.body.scrollHeight),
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
    form: rect('form'),
    textarea: rect('textarea'),
    messageRegion: rect('[data-chat="messages"]'),
    attach: rect('[data-chat="attach-image"]'),
    effort: rect('[data-chat="effort-trigger"]'),
    attachments: rect('[data-chat="attachments"]'),
    formStyle: style('form'),
    attachStyle: style('[data-chat="attach-image"]'),
    effortStyle: style('[data-chat="effort-trigger"]'),
    messageAnimation: firstMessage ? getComputedStyle(firstMessage).animationName : null,
  };
}
"""


def metrics(page) -> dict:
    return page.evaluate(METRICS_JS)


def assert_common(m: dict, theme: str, reduced: bool, label: str, with_controls: bool = True) -> None:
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
    assert m["form"] is not None, f"[{label}] composer missing"
    assert m["form"]["bottom"] <= m["viewport"]["height"] + TOLERANCE, (
        f"[{label}] composer leaves the viewport"
    )
    assert m["form"]["left"] >= -TOLERANCE and m["form"]["right"] <= m["viewport"]["width"] + TOLERANCE, (
        f"[{label}] composer leaves the viewport horizontally"
    )
    assert m["formStyle"]["borderRadius"] == "14px", f"[{label}] composer input radius"
    if with_controls:
        assert m["attach"] is not None and m["attach"]["width"] > 0, f"[{label}] attach trigger missing"
        assert m["effort"] is not None and m["effort"]["width"] > 0, f"[{label}] effort trigger missing"
        assert m["attachStyle"]["borderRadius"] == "12px", f"[{label}] attach shape-control radius"
        assert m["effortStyle"]["borderRadius"] == "12px", f"[{label}] effort shape-control radius"


def assert_clean(errors: list[str], foreign: list[str], label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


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
        print(f"DEBUG [{label}] body: {page.locator('body').inner_text()[:2000]}", file=sys.stderr)
    except Exception:
        pass


def verify_persisted_image_api(page, conversation_id: str) -> None:
    result = page.evaluate(
        """async (conversationId) => {
          const historyResponse = await fetch(`api/conversations/${conversationId}`);
          const historyText = await historyResponse.text();
          const history = JSON.parse(historyText);
          const users = (history.messages ?? []).filter((message) => message.role === "user");
          const user = users[users.length - 1];
          const image = user?.images?.[0];
          if (!image) {
            return { historyStatus: historyResponse.status, images: 0, historyText };
          }
          const imageResponse = await fetch(
            `api/conversations/${conversationId}/messages/${user.messageId}/images/${image.imageId}`
          );
          const bytes = Array.from(new Uint8Array(await imageResponse.arrayBuffer()));
          return {
            historyStatus: historyResponse.status,
            images: user.images.length,
            mediaType: image.mediaType,
            byteLength: image.byteLength,
            imageStatus: imageResponse.status,
            contentType: imageResponse.headers.get("content-type"),
            nosniff: imageResponse.headers.get("x-content-type-options"),
            cacheControl: imageResponse.headers.get("cache-control"),
            bytes,
            historyText,
          };
        }""",
        conversation_id,
    )
    assert result["historyStatus"] == 200, f"history API returned {result['historyStatus']}"
    assert result["images"] == 1, f"persisted image metadata count {result['images']}"
    assert result["mediaType"] == "image/png", "persisted media type"
    assert result["byteLength"] == len(PNG_BYTES), "persisted byte length"
    assert "data:image" not in result["historyText"], "history omits inline image data"
    assert "base64" not in result["historyText"], "history omits base64 image data"
    assert result["imageStatus"] == 200, "image endpoint"
    assert result["contentType"] == "image/png", "image endpoint content type"
    assert result["nosniff"] == "nosniff", "image endpoint nosniff"
    assert result["cacheControl"] == "no-store", "image endpoint no-store"
    assert bytes(result["bytes"]) == PNG_BYTES, "image endpoint bytes match upload"


def capture_chat(
    browser,
    profile: dict,
    theme: str,
    resume: dict,
    failures: list[str],
    name: str,
    *,
    preview_screenshot: str | None = None,
) -> None:
    label = name
    context, page, errors, foreign = open_case(browser, profile, theme)
    try:
        goto(page, profile, theme)
        mobile = profile["layout"] == "mobile"
        select_agent(page, "Analyst", mobile)
        new_conversation(page, mobile)
        wait_for_controls(page)
        trigger = page.locator('[data-chat="effort-trigger"]')
        expect(trigger).to_have_attribute("data-effort", "medium")
        expect(trigger).to_have_attribute("aria-label", "Reasoning effort: Medium")
        expect(page.locator('[data-chat="attach-image"]')).to_have_attribute(
            "aria-label", "Attach images"
        )

        open_effort_menu(page)
        panel_style = page.evaluate(
            """() => {
              const panel = document.querySelector('[data-menu-panel]');
              const s = getComputedStyle(panel);
              return { borderRadius: s.borderRadius, role: panel.getAttribute('role') };
            }"""
        )
        assert panel_style["role"] == "menu", f"[{label}] effort menu role"
        assert panel_style["borderRadius"] == "20px", (
            f"[{label}] effort menu shape-card radius {panel_style['borderRadius']}"
        )
        page.get_by_role("menuitemradio", name="High", exact=True).click()
        expect(trigger).to_have_attribute("data-effort", "high")
        expect(trigger).to_have_attribute("aria-label", "Reasoning effort: High")
        expect(page.locator('[data-menu-panel]')).to_have_count(0, timeout=5000)

        upload_images(page, [png_file("moss.png")])
        page.wait_for_selector('[data-chat="attachments"] li', timeout=10000)
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(1)
        expect(page.get_by_role("button", name="Remove moss.png", exact=True)).to_be_visible()
        expect(page.locator('[data-chat="attachments"] img')).to_be_visible()
        if preview_screenshot is not None:
            m_preview = metrics(page)
            assert_common(m_preview, theme, False, f"{label}-preview")
            assert m_preview["attachments"] is not None, f"[{label}] attachments strip missing"
            screenshot(page, preview_screenshot)

        textarea = page.get_by_role("textbox", name="Message")
        textarea.click()
        textarea.fill(MESSAGE_TEXT)
        page.keyboard.press("Enter")
        wait_completed(page)
        expect(page.locator('[data-chat="attachments"]')).to_have_count(0)
        user = page.locator('[data-message-role="user"]').last
        expect(user).to_contain_text(MESSAGE_TEXT)
        image = user.locator('[data-message-image][data-image-state="ready"]').last
        expect(image).to_be_visible()
        assert (image.get_attribute("src") or "").startswith("blob:"), (
            f"[{label}] persisted image was not fetched through the image endpoint"
        )
        natural_width = image.evaluate("(el) => el.naturalWidth")
        assert natural_width > 0, f"[{label}] rendered image has no natural width"
        assistant = page.locator('[data-message-role="assistant"]').last
        expect(assistant).to_contain_text(ASSISTANT_TEXT)
        expect(assistant.locator('[data-source-count]')).to_have_count(1)
        m = metrics(page)
        assert_common(m, theme, False, label)
        assert m["messageRegion"]["scrollWidth"] <= m["messageRegion"]["clientWidth"] + TOLERANCE, (
            f"[{label}] message region overflows horizontally"
        )
        conversation_id = current_conversation_id(page)
        verify_persisted_image_api(page, conversation_id)
        screenshot(page, f"{name}.png")
        if not resume:
            resume.update(
                {
                    "conversationId": conversation_id,
                    "text": MESSAGE_TEXT,
                    "assistantText": ASSISTANT_TEXT,
                    "sourceUrl": SOURCE_URL,
                }
            )
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_reduced_motion(browser, resume: dict, failures: list[str]) -> None:
    label = "mobile-reduced-motion"
    profile = {"layout": "mobile", "width": 390, "height": 844}
    context, page, errors, foreign = open_case(browser, profile, "dark", reduced=True)
    try:
        goto(page, profile, "dark")
        select_agent(page, "Analyst", True)
        item = page.locator(
            f'[data-conversations="list"] [data-conversation-id="{resume["conversationId"]}"]'
        ).first
        expect(item).to_be_visible()
        item.click()
        page.wait_for_selector(
            f'[data-chat="conversation"][data-conversation-id="{resume["conversationId"]}"]',
            timeout=15000,
        )
        page.wait_for_selector('[data-message-image][data-image-state="ready"]', timeout=15000)
        m = metrics(page)
        assert_common(m, "dark", True, label)
        assert m["messageAnimation"] == "none", f"[{label}] message reveal animation remains"
        screenshot(page, "mobile-390x844-dark-chat-reduced-motion.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_image_error(browser, resume: dict, failures: list[str]) -> None:
    label = "desktop-image-error"
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light", fail_images=True)
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", False)
        item = page.locator(
            f'[data-conversations="list"] [data-conversation-id="{resume["conversationId"]}"]'
        ).first
        expect(item).to_be_visible()
        item.click()
        page.wait_for_selector(
            f'[data-chat="conversation"][data-conversation-id="{resume["conversationId"]}"]',
            timeout=15000,
        )
        fallback = page.locator('[data-message-image][data-image-state="error"]')
        expect(fallback).to_be_visible(timeout=15000)
        expect(fallback).to_have_attribute("data-image-error", "ImageNotFound")
        expect(fallback).to_contain_text("Image unavailable")
        m = metrics(page)
        assert_common(m, "light", False, label)
        screenshot(page, "desktop-1440x900-light-chat-image-error.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def focus_info(page) -> dict:
    return page.evaluate(
        """() => {
          const el = document.activeElement;
          if (!el) return {};
          const s = getComputedStyle(el);
          return {
            tag: el.tagName,
            chat: el.getAttribute('data-chat'),
            role: el.getAttribute('role'),
            text: (el.innerText || '').trim(),
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
          };
        }"""
    )


def check_effort_keyboard(browser, failures: list[str]) -> None:
    label = "desktop-effort-keyboard"
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light")
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", False)
        new_conversation(page, False)
        wait_for_controls(page)
        trigger = page.locator('[data-chat="effort-trigger"]')
        focused = None
        for _ in range(40):
            page.keyboard.press("Tab")
            info = focus_info(page)
            if info.get("chat") == "effort-trigger":
                focused = info
                break
        assert focused is not None, f"[{label}] effort trigger was not reached by Tab"
        assert focused["focusVisible"], f"[{label}] effort trigger is not :focus-visible"
        assert focused["outlineStyle"] == "solid", f"[{label}] focus outline style"
        assert focused["outlineWidth"] == "2px", f"[{label}] focus outline width"
        assert focused["outlineColor"] == RING_LIGHT, f"[{label}] focus outline color"
        screenshot(page, "desktop-1440x900-light-chat-effort-focus.png")

        page.keyboard.press("Enter")
        page.wait_for_selector('[data-menu-panel]', state="visible", timeout=5000)
        page.wait_for_function(
            "() => document.activeElement?.getAttribute('role') === 'menuitemradio'",
            timeout=5000,
        )
        first = focus_info(page)
        assert first.get("role") == "menuitemradio" and first.get("text") == "Low", (
            f"[{label}] first menu item focus: {first}"
        )
        page.keyboard.press("ArrowDown")
        page.keyboard.press("ArrowDown")
        page.wait_for_function(
            "() => document.activeElement?.innerText.trim() === 'High'",
            timeout=5000,
        )
        second = focus_info(page)
        assert second.get("role") == "menuitemradio" and second.get("text") == "High", (
            f"[{label}] arrow navigation focus: {second}"
        )
        page.keyboard.press("Enter")
        expect(trigger).to_have_attribute("data-effort", "high")
        expect(page.locator('[data-menu-panel]')).to_have_count(0, timeout=5000)
        assert focus_info(page).get("chat") == "effort-trigger", (
            f"[{label}] focus did not return to the effort trigger"
        )

        trigger.focus()
        page.keyboard.press("ArrowDown")
        page.wait_for_selector('[data-menu-panel]', state="visible", timeout=5000)
        page.keyboard.press("Escape")
        expect(page.locator('[data-menu-panel]')).to_have_count(0, timeout=5000)
        assert focus_info(page).get("chat") == "effort-trigger", (
            f"[{label}] Escape did not return focus to the effort trigger"
        )
        expect(trigger).to_have_attribute("data-effort", "high")

        open_effort_menu(page)
        checked = page.locator('[role="menuitemradio"][aria-checked="true"]')
        expect(checked).to_have_count(1)
        expect(checked).to_contain_text("High")
        screenshot(page, "desktop-1440x900-light-chat-effort-menu.png")
        page.keyboard.press("Escape")
        expect(page.locator('[data-menu-panel]')).to_have_count(0, timeout=5000)
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_attachment_validation(browser, failures: list[str]) -> None:
    label = "desktop-attachment-validation"
    profile = {"layout": "desktop", "width": 1024, "height": 768}
    context, page, errors, foreign = open_case(browser, profile, "light")
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", False)
        new_conversation(page, False)
        wait_for_controls(page)

        upload_images(
            page,
            [{"name": "notes.txt", "mimeType": "text/plain", "buffer": b"not an image"}],
        )
        error = page.locator('[data-chat="image-error"]')
        expect(error).to_be_visible()
        expect(error).to_contain_text("Unsupported image type: text/plain.")
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(0)

        upload_images(
            page,
            [{"name": "huge.png", "mimeType": "image/png", "buffer": b"x" * 1_500_001}],
        )
        expect(error).to_contain_text("Each image must be at most 1.5 MB.")
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(0)

        upload_images(page, [png_file(f"image-{index}.png") for index in range(5)])
        expect(error).to_contain_text("Up to 4 images can be attached.")
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(4)
        page.wait_for_timeout(150)
        m = metrics(page)
        assert_common(m, "light", False, label)
        assert m["attachments"] is not None, f"[{label}] attachments strip missing"
        assert m["attachments"]["scrollWidth"] <= m["attachments"]["clientWidth"] + TOLERANCE, (
            f"[{label}] attachments overflow horizontally"
        )
        screenshot(page, "desktop-1024x768-light-chat-attachments.png")

        page.get_by_role("button", name="Remove image-0.png", exact=True).click()
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(3)
        expect(page.locator('[data-chat="image-error"]')).to_have_count(0)
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_mobile_narrow_and_keyboard(browser, failures: list[str]) -> None:
    label = "mobile-narrow-controls"
    profile = {"layout": "mobile", "width": 320, "height": 640}
    context, page, errors, foreign = open_case(browser, profile, "light")
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", True)
        new_conversation(page, True)
        wait_for_controls(page)
        upload_images(page, [png_file(f"narrow-{index}.png") for index in range(4)])
        expect(page.locator('[data-chat="attachments"] li')).to_have_count(4)
        m = metrics(page)
        assert_common(m, "light", False, label)
        assert m["attachments"]["scrollWidth"] <= m["attachments"]["clientWidth"] + TOLERANCE, (
            f"[{label}] attachments overflow horizontally"
        )
        assert m["attach"]["left"] >= -TOLERANCE and m["effort"]["right"] <= m["viewport"]["width"] + TOLERANCE, (
            f"[{label}] composer controls leave the narrow viewport"
        )
        screenshot(page, "mobile-320x640-light-chat-attachments.png")

        page.set_viewport_size({"width": 390, "height": 430})
        page.wait_for_timeout(250)
        m = metrics(page)
        assert m["viewport"]["height"] == 430, f"[{label}] viewport resize failed"
        assert m["form"]["bottom"] <= 430 + TOLERANCE, (
            f"[{label}] composer is below the reduced viewport"
        )
        assert m["effort"] is not None and m["effort"]["bottom"] <= 430 + TOLERANCE, (
            f"[{label}] effort trigger is hidden by the reduced viewport"
        )
        assert page.locator('[data-chat="attach-image"]').is_visible(), (
            f"[{label}] attach trigger is hidden by the reduced viewport"
        )
        screenshot(page, "mobile-390x430-light-chat-keyboard.png")

        page.set_viewport_size({"width": 390, "height": 844})
        page.add_style_tag(
            content=":root{--safe-top:24px;--safe-bottom:34px;--safe-left:10px;--safe-right:10px;}"
        )
        page.wait_for_timeout(200)
        m = metrics(page)
        assert m["heading"]["top"] >= 24 - TOLERANCE, f"[{label}] top safe inset ignored"
        assert m["form"]["bottom"] <= m["viewport"]["height"] - 34 + TOLERANCE, (
            f"[{label}] composer ignores bottom safe inset"
        )
        assert m["form"]["left"] >= 10 - TOLERANCE, f"[{label}] left safe inset ignored"
        assert m["form"]["right"] <= m["viewport"]["width"] - 10 + TOLERANCE, (
            f"[{label}] right safe inset ignored"
        )
        screenshot(page, "mobile-390x844-light-chat-safe-area.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_disabled_controls(browser, failures: list[str]) -> None:
    label = "desktop-controls-disabled"
    profile = {"layout": "desktop", "width": 1024, "height": 768}
    override = {
        "imageInputEnabled": False,
        "maxImagesPerMessage": 4,
        "maxImageBytes": 1500000,
        "allowedImageMediaTypes": ["image/png", "image/jpeg", "image/webp", "image/gif"],
        "defaultReasoningEffort": None,
        "effortOptions": [],
    }
    context, page, errors, foreign = open_case(
        browser, profile, "light", capabilities_override=override
    )
    try:
        goto(page, profile, "light")
        select_agent(page, "Analyst", False)
        new_conversation(page, False)
        page.wait_for_timeout(300)
        assert page.locator('[data-chat="attach-image"]').count() == 0, (
            f"[{label}] attach trigger should be hidden when image input is disabled"
        )
        assert page.locator('[data-chat="image-input"]').count() == 0, (
            f"[{label}] file input should be absent when image input is disabled"
        )
        assert page.locator('[data-chat="effort-trigger"]').count() == 0, (
            f"[{label}] effort selector should be hidden when no options are advertised"
        )
        textarea = page.get_by_role("textbox", name="Message")
        textarea.fill("Hello without optional controls")
        page.keyboard.press("Enter")
        wait_completed(page)
        expect(page.locator('[data-message-role="assistant"]').last).to_contain_text(ASSISTANT_TEXT)
        m = metrics(page)
        assert_common(m, "light", False, label, with_controls=False)
        screenshot(page, "desktop-1024x768-light-chat-controls-disabled.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_i18n_zh(browser, failures: list[str]) -> None:
    label = "desktop-zh-CN"
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light", locale="en-US")
    try:
        goto(page, profile, "light", lang="zh-CN")
        select_agent(page, "Analyst", False)
        new_conversation(page, False, "zh-CN")
        wait_for_controls(page)
        trigger = page.locator('[data-chat="effort-trigger"]')
        expect(trigger).to_have_attribute("aria-label", "推理强度：中")
        expect(trigger).to_contain_text("中")
        expect(page.locator('[data-chat="attach-image"]')).to_have_attribute(
            "aria-label", "添加图片"
        )
        upload_images(
            page,
            [{"name": "notes.txt", "mimeType": "text/plain", "buffer": b"not an image"}],
        )
        expect(page.locator('[data-chat="image-error"]')).to_contain_text(
            "不支持的图片类型：text/plain。"
        )
        open_effort_menu(page)
        expect(page.locator('[data-menu-panel]')).to_contain_text("推理强度")
        expect(page.get_by_role("menuitemradio", name="低", exact=True)).to_be_visible()
        page.get_by_role("menuitemradio", name="高", exact=True).click()
        expect(trigger).to_have_attribute("data-effort", "high")
        expect(trigger).to_have_attribute("aria-label", "推理强度：高")
        upload_images(page, [png_file("moss.png")])
        page.wait_for_selector('[data-chat="attachments"] li', timeout=10000)
        expect(page.locator('[data-chat="image-error"]')).to_have_count(0)
        expect(page.get_by_role("button", name="移除 moss.png", exact=True)).to_be_visible()
        textarea = page.get_by_role("textbox", name="消息")
        textarea.fill(MESSAGE_TEXT)
        page.keyboard.press("Enter")
        wait_completed(page)
        user = page.locator('[data-message-role="user"]').last
        expect(user.locator('[data-message-image][data-image-state="ready"]').last).to_be_visible()
        m = metrics(page)
        assert_common(m, "light", False, label)
        screenshot(page, "desktop-1440x900-light-chat-images-zh-CN.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_right_drag_guard(browser, failures: list[str]) -> None:
    label = "desktop-right-drag-guard"
    profile = {"layout": "desktop", "width": 1440, "height": 900}
    context, page, errors, foreign = open_case(browser, profile, "light")
    try:
        goto(page, profile, "light")
        page.evaluate(
            """() => {
              window.__rightDragCheck = {
                contextmenu: 0, contextPrevented: 0,
                selectstart: 0, selectPrevented: 0,
                dragstart: 0, dragPrevented: 0,
                auxclick: 0, auxPrevented: 0,
                pointerMove: 0, pointerMovePrevented: 0,
              };
              document.addEventListener("contextmenu", (event) => {
                window.__rightDragCheck.contextmenu += 1;
                if (event.defaultPrevented) window.__rightDragCheck.contextPrevented += 1;
              }, true);
              document.addEventListener("selectstart", (event) => {
                window.__rightDragCheck.selectstart += 1;
                if (event.defaultPrevented) window.__rightDragCheck.selectPrevented += 1;
              }, true);
              document.addEventListener("dragstart", (event) => {
                window.__rightDragCheck.dragstart += 1;
                if (event.defaultPrevented) window.__rightDragCheck.dragPrevented += 1;
              }, true);
              document.addEventListener("auxclick", (event) => {
                window.__rightDragCheck.auxclick += 1;
                if (event.defaultPrevented) window.__rightDragCheck.auxPrevented += 1;
              }, true);
              document.addEventListener("pointermove", (event) => {
                if ((event.buttons & 2) !== 0) {
                  window.__rightDragCheck.pointerMove += 1;
                  if (event.defaultPrevented) window.__rightDragCheck.pointerMovePrevented += 1;
                }
              }, true);
            }"""
        )
        box = page.locator(".app-shell").bounding_box()
        assert box is not None, f"[{label}] app shell is missing"
        start_x = box["x"] + box["width"] / 2
        start_y = box["y"] + box["height"] / 2
        page.mouse.move(start_x, start_y)
        page.mouse.down(button="right")
        page.mouse.move(start_x + 36, start_y + 18, steps=4)
        during = page.evaluate(
            """() => ({
              down: document.documentElement.dataset.rightButtonDown ?? null,
              dragging: document.documentElement.dataset.rightDragging ?? null,
              selection: window.getSelection()?.toString() ?? "",
              contextPrevented: (() => {
                const event = new MouseEvent("contextmenu", { bubbles: true, cancelable: true });
                document.body.dispatchEvent(event);
                return event.defaultPrevented;
              })(),
            })"""
        )
        assert during["down"] == "true", f"[{label}] right-button state was not recorded"
        assert during["dragging"] == "true", f"[{label}] right-drag state was not recorded"
        assert during["contextPrevented"], f"[{label}] context menu was not suppressed during right drag"
        assert during["selection"] == "", f"[{label}] right drag selected page content"
        page.mouse.up(button="right")
        page.wait_for_timeout(40)
        after = page.evaluate(
            """() => ({
              down: document.documentElement.dataset.rightButtonDown ?? null,
              dragging: document.documentElement.dataset.rightDragging ?? null,
            })"""
        )
        assert after["down"] is None and after["dragging"] is None, (
            f"[{label}] right-drag state was not cleared on release"
        )
        check = page.evaluate("() => window.__rightDragCheck")
        assert check["pointerMove"] >= 1, f"[{label}] right-drag pointer moves were not observed"
        assert check["pointerMovePrevented"] == check["pointerMove"], (
            f"[{label}] right-drag pointer moves were not prevented"
        )
        assert check["contextPrevented"] == check["contextmenu"], (
            f"[{label}] a context menu event was not prevented"
        )
        assert check["selectPrevented"] == check["selectstart"], (
            f"[{label}] a selectstart event was not prevented"
        )
        assert check["dragPrevented"] == check["dragstart"], (
            f"[{label}] a dragstart event was not prevented"
        )
        assert check["auxPrevented"] == check["auxclick"], (
            f"[{label}] an auxclick event was not prevented"
        )
        page.mouse.down(button="left")
        left_down = page.evaluate(
            "() => document.documentElement.dataset.rightButtonDown ?? null"
        )
        page.mouse.up(button="left")
        assert left_down is None, f"[{label}] left button triggered the right-drag guard"
        assert_clean(errors, foreign, label)
    except Exception as exc:
        print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
        diagnose(page, label)
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def matrix(browser, failures: list[str]) -> dict:
    resume: dict = {}
    for profile, theme, name, preview in (
        (
            {"layout": "desktop", "width": 1440, "height": 900},
            "light",
            "desktop-1440x900-light-chat-images",
            None,
        ),
        (
            {"layout": "desktop", "width": 1440, "height": 900},
            "dark",
            "desktop-1440x900-dark-chat-images",
            None,
        ),
        (
            {"layout": "mobile", "width": 390, "height": 844},
            "light",
            "mobile-390x844-light-chat-images",
            "mobile-390x844-light-chat-attachment-preview.png",
        ),
        (
            {"layout": "mobile", "width": 390, "height": 844},
            "dark",
            "mobile-390x844-dark-chat-images",
            None,
        ),
    ):
        capture_chat(
            browser,
            profile,
            theme,
            resume,
            failures,
            name,
            preview_screenshot=preview,
        )
    if not resume.get("conversationId"):
        failures.append("the persisted image conversation was not captured in the matrix")
    else:
        RESUME_FILE.write_text(json.dumps(resume), encoding="utf-8")
        check_reduced_motion(browser, resume, failures)
        check_image_error(browser, resume, failures)
    check_effort_keyboard(browser, failures)
    check_attachment_validation(browser, failures)
    check_mobile_narrow_and_keyboard(browser, failures)
    check_disabled_controls(browser, failures)
    check_i18n_zh(browser, failures)
    check_right_drag_guard(browser, failures)
    print(f"SW-0061 matrix checked; {len(failures)} failures")
    return resume


def resume_check(browser, failures: list[str]) -> None:
    if not RESUME_FILE.exists():
        failures.append("resume.json is missing")
        return
    resume = json.loads(RESUME_FILE.read_text(encoding="utf-8"))
    conversation_id = resume["conversationId"]
    cases = (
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
    )
    for profile, theme, name in cases:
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
            wait_for_controls(page)
            trigger = page.locator('[data-chat="effort-trigger"]')
            expect(trigger).to_have_attribute("data-effort", "medium")
            assistant = page.locator('[data-message-role="assistant"]').last
            expect(assistant).to_contain_text(resume["assistantText"])
            expect(assistant).to_contain_text(resume["sourceUrl"])
            user = page.locator('[data-message-role="user"]').last
            expect(user).to_contain_text(resume["text"])
            image = user.locator('[data-message-image][data-image-state="ready"]').last
            expect(image).to_be_visible(timeout=15000)
            assert (image.get_attribute("src") or "").startswith("blob:"), (
                f"[{label}] persisted image did not load from the image endpoint"
            )
            natural_width = image.evaluate("(el) => el.naturalWidth")
            assert natural_width > 0, f"[{label}] persisted image has no natural width"
            m = metrics(page)
            assert_common(m, theme, False, label)
            verify_persisted_image_api(page, conversation_id)
            screenshot(page, name)
            assert_clean(errors, foreign, label)
        except Exception as exc:
            print(f"DEBUG [{label}] errors={errors} foreign={foreign}", file=sys.stderr)
            diagnose(page, label)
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
    print(f"SW-0061 {args.phase} browser checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
