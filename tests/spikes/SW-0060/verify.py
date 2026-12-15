#!/usr/bin/env python3
"""SW-0060 browser verification for the Digital Humanism beUI foundation.

The preview server must already run on 127.0.0.1:4174 with the production
build from src/Sereinwhile.MobileWeb. Uses local fixture mode only, blocks
non-local requests, captures desktop/mobile light/dark/reduced-motion and
zh-CN screenshots, and checks superellipse tokens, focus, overflow and i18n.
"""

import sys
from pathlib import Path
from urllib.parse import urlencode, urlparse

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import sync_playwright

BASE_URL = "http://127.0.0.1:4174/"
SCREENSHOTS = Path(__file__).resolve().parent / "screenshots"
LOCAL_HOSTS, LOCAL_PORT = {"127.0.0.1", "localhost"}, 4174
TOLERANCE = 1.0

PROFILES = {
    "desktop": {"layout": "desktop", "width": 1440, "height": 900},
    "desktop-compact": {"layout": "desktop", "width": 1024, "height": 768},
    "mobile": {"layout": "mobile", "width": 390, "height": 844},
    "mobile-narrow": {"layout": "mobile", "width": 320, "height": 640},
}

TOKENS = {
    "light": {
        "background": "#f1f3eb",
        "foreground": "#151d19",
        "primary": "#6f8c61",
        "ring": "#6b5120",
        "ringRgb": "rgb(107, 81, 32)",
        "controlBorder": "rgb(101, 119, 107)",
        "mutedForeground": "rgb(79, 94, 83)",
        "bodyBg": "rgb(241, 243, 235)",
        "bodyFg": "rgb(21, 29, 25)",
    },
    "dark": {
        "background": "#151d19",
        "foreground": "#f6f7f2",
        "primary": "#b6c9a5",
        "ring": "#e2c88f",
        "ringRgb": "rgb(226, 200, 143)",
        "controlBorder": "rgb(120, 137, 124)",
        "mutedForeground": "rgb(169, 183, 172)",
        "bodyBg": "rgb(21, 29, 25)",
        "bodyFg": "rgb(246, 247, 242)",
    },
}

RADII = {
    "small": 8,
    "control": 12,
    "input": 14,
    "message": 18,
    "card": 20,
    "surface": 24,
    "dialog": 28,
    "sheet": 32,
}

METRICS_JS = """
() => {
  const root = getComputedStyle(document.documentElement);
  const body = getComputedStyle(document.body);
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
      cornerShape: s.cornerShape,
      backgroundColor: s.backgroundColor,
      color: s.color,
      borderColor: s.borderColor,
      boxShadow: s.boxShadow,
      backgroundImage: s.backgroundImage,
      backdropFilter: s.backdropFilter,
      outlineStyle: s.outlineStyle,
      outlineWidth: s.outlineWidth,
      outlineColor: s.outlineColor,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
      fontFamily: s.fontFamily,
    };
  };
  const probe = (className) => {
    const el = document.createElement('div');
    el.className = className;
    el.style.position = 'absolute';
    el.style.visibility = 'hidden';
    document.body.appendChild(el);
    const s = getComputedStyle(el);
    const result = {
      borderRadius: s.borderRadius,
      cornerShape: s.cornerShape,
      animationName: s.animationName,
      transitionDuration: s.transitionDuration,
    };
    el.remove();
    return result;
  };
  const findSupportsRule = (rules) => {
    for (const rule of rules) {
      if (rule.constructor.name === 'CSSSupportsRule'
          && /corner-shape/i.test(rule.conditionText || '')
          && /squircle/i.test(rule.conditionText || '')) {
        return true;
      }
      if (rule.cssRules && findSupportsRule(rule.cssRules)) return true;
    }
    return false;
  };
  let supportsRule = false;
  for (const sheet of document.styleSheets) {
    try {
      if (findSupportsRule(sheet.cssRules)) supportsRule = true;
    } catch (error) {
      // Same-origin stylesheets are readable; ignore any inaccessible sheet.
    }
  }
  const textarea = document.querySelector('textarea');
  const placeholder = textarea ? getComputedStyle(textarea, '::placeholder') : null;
  const heading = document.querySelector('h1, h2');
  return {
    supports: CSS.supports('corner-shape', 'squircle'),
    supportsRule,
    dark: document.documentElement.classList.contains('dark'),
    colorScheme: document.documentElement.style.colorScheme,
    lang: document.documentElement.lang,
    localeDataset: document.documentElement.dataset.locale,
    title: document.title,
    reducedMedia: matchMedia('(prefers-reduced-motion: reduce)').matches,
    tokens: {
      background: root.getPropertyValue('--background').trim().toLowerCase(),
      foreground: root.getPropertyValue('--foreground').trim().toLowerCase(),
      primary: root.getPropertyValue('--primary').trim().toLowerCase(),
      ring: root.getPropertyValue('--ring').trim().toLowerCase(),
      radiusControl: root.getPropertyValue('--radius-control').trim(),
      radiusInput: root.getPropertyValue('--radius-input').trim(),
      radiusMessage: root.getPropertyValue('--radius-message').trim(),
      radiusDialog: root.getPropertyValue('--radius-dialog').trim(),
      radiusSheet: root.getPropertyValue('--radius-sheet').trim(),
    },
    body: {
      backgroundColor: body.backgroundColor,
      color: body.color,
      fontFamily: body.fontFamily,
      backgroundImage: body.backgroundImage,
    },
    fonts: {
      body: document.fonts.check('16px "vivo Sans"'),
      heading: document.fonts.check('22px "Source Han Serif SC"'),
    },
    heading: heading ? {
      height: heading.getBoundingClientRect().height,
      fontFamily: getComputedStyle(heading).fontFamily,
    } : null,
    placeholder: placeholder ? { color: placeholder.color, opacity: placeholder.opacity } : null,
    shell: rect('.app-shell'),
    form: rect('form'),
    textarea: rect('textarea'),
    messageRegion: rect('[role="log"]'),
    navigation: rect('[data-navigation]'),
    shellStyle: style('.app-shell'),
    appButton: style('button.shape-control'),
    formStyle: style('form'),
    messageItem: style('[role="log"] li'),
    navButton: style('[data-navigation] button'),
    shapeProbes: Object.fromEntries(
      ['small', 'control', 'input', 'message', 'card', 'surface', 'dialog', 'sheet']
        .map((name) => [name, probe('shape-' + name)]),
    ),
    statusProbe: probe('status-pulse'),
    viewProbe: probe('view-reveal'),
    documentWidth: Math.max(document.documentElement.scrollWidth, document.body.scrollWidth),
    documentClientWidth: document.documentElement.clientWidth,
    viewport: { width: innerWidth, height: innerHeight },
  };
}
"""


def is_local(url: str) -> bool:
    parsed = urlparse(url)
    return parsed.scheme in {"about", "blob", "data", "chrome", "chrome-extension"} or (
        parsed.scheme in {"http", "https", "ws", "wss"}
        and (parsed.hostname or "") in LOCAL_HOSTS
        and (parsed.port or (443 if parsed.scheme in {"https", "wss"} else 80))
        == LOCAL_PORT
    )


def open_case(browser, profile, theme, locale="en-US", reduced=False):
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
    page.on(
        "console",
        lambda message: message.type == "error"
        and "favicon" not in message.text.lower()
        and errors.append(message.text),
    )

    def block(route):
        if is_local(route.request.url):
            route.continue_()
            return
        foreign.append(route.request.url)
        route.abort()

    context.route("**/*", block)
    return context, page, errors, foreign


def goto_fixture(page, profile, theme, view="chat", state="normal", lang=None) -> None:
    query = {
        "mode": "fixture",
        "layout": profile["layout"],
        "view": view,
        "theme": theme,
        "state": state,
    }
    if lang is not None:
        query["lang"] = lang
    page.goto(f"{BASE_URL}?{urlencode(query)}", wait_until="load")
    page.wait_for_selector("[data-shell]", timeout=10000)
    page.evaluate("() => document.fonts.ready.then(() => true)")
    page.wait_for_timeout(300)


def metrics(page) -> dict:
    return page.evaluate(METRICS_JS)


def assert_clean(errors, foreign, label: str) -> None:
    assert not errors, f"[{label}] browser errors: {errors}"
    assert not foreign, f"[{label}] external requests: {foreign}"


def assert_common(m: dict, theme: str, expected_lang: str, reduced: bool, label: str) -> None:
    expected = TOKENS[theme]
    assert m["dark"] == (theme == "dark"), f"[{label}] theme class mismatch"
    assert m["colorScheme"] == theme, f"[{label}] color-scheme mismatch"
    assert m["lang"] == expected_lang, f"[{label}] html lang {m['lang']!r}"
    assert m["localeDataset"] == expected_lang, f"[{label}] locale dataset {m['localeDataset']!r}"
    assert m["reducedMedia"] == reduced, f"[{label}] reduced-motion media mismatch"
    assert "vivo Sans" in m["body"]["fontFamily"], f"[{label}] vivo Sans is not the body font"
    assert m["fonts"]["body"], f"[{label}] vivo Sans is unavailable"
    assert m["fonts"]["heading"], f"[{label}] Source Han Serif SC is unavailable"
    assert m["heading"] is not None and m["heading"]["height"] > 0, f"[{label}] heading missing"
    assert "Source Han Serif SC" in m["heading"]["fontFamily"], (
        f"[{label}] heading font is not Source Han Serif SC"
    )
    assert m["body"]["backgroundColor"] == expected["bodyBg"], f"[{label}] body background"
    assert m["body"]["color"] == expected["bodyFg"], f"[{label}] body foreground"
    assert m["tokens"]["background"] == expected["background"], f"[{label}] --background token"
    assert m["tokens"]["foreground"] == expected["foreground"], f"[{label}] --foreground token"
    assert m["tokens"]["primary"] == expected["primary"], f"[{label}] --primary token"
    assert m["tokens"]["ring"] == expected["ring"], f"[{label}] --ring token"
    assert m["tokens"]["radiusControl"] == "12px", f"[{label}] --radius-control"
    assert m["tokens"]["radiusInput"] == "14px", f"[{label}] --radius-input"
    assert m["tokens"]["radiusMessage"] == "18px", f"[{label}] --radius-message"
    assert m["tokens"]["radiusDialog"] == "28px", f"[{label}] --radius-dialog"
    assert m["tokens"]["radiusSheet"] == "32px", f"[{label}] --radius-sheet"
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
    assert "radial-gradient" in m["shellStyle"]["backgroundImage"], (
        f"[{label}] restrained ambient shell light is missing"
    )
    assert m["shellStyle"]["backdropFilter"] == "none", f"[{label}] shell uses backdrop filter"
    assert m["supportsRule"], f"[{label}] CSS @supports (corner-shape: squircle) rule is missing"
    assert m["formStyle"] is not None, f"[{label}] composer form is missing"
    assert m["formStyle"]["borderRadius"] == "14px", f"[{label}] composer radius fallback"
    assert m["formStyle"]["borderColor"] == expected["controlBorder"], f"[{label}] composer border token"
    assert m["formStyle"]["backdropFilter"] == "none", f"[{label}] composer uses no backdrop filter"
    assert "rgba" in m["formStyle"]["boxShadow"] or "rgb" in m["formStyle"]["boxShadow"], (
        f"[{label}] composer elevation token missing"
    )
    assert m["placeholder"] is not None, f"[{label}] placeholder metrics missing"
    assert m["placeholder"]["color"] == expected["mutedForeground"], f"[{label}] placeholder color"
    assert m["placeholder"]["opacity"] == "1", f"[{label}] placeholder opacity"
    assert m["appButton"] is not None, f"[{label}] app button is missing"
    assert m["appButton"]["borderRadius"] == "12px", f"[{label}] app button radius fallback"
    for name, value in RADII.items():
        probe = m["shapeProbes"][name]
        assert probe["borderRadius"] == f"{value}px", (
            f"[{label}] .shape-{name} radius fallback {probe['borderRadius']}"
        )
        if m["supports"]:
            assert "superellipse(2)" in probe["cornerShape"] or "squircle" in probe["cornerShape"], (
                f"[{label}] .shape-{name} is not squircle: {probe['cornerShape']}"
            )
    if reduced:
        assert m["messageItem"] is not None, f"[{label}] message item missing"
        assert m["messageItem"]["animationName"] == "none", f"[{label}] message reveal not disabled"
        assert m["viewProbe"]["animationName"] == "none", f"[{label}] view reveal not disabled"
        assert m["statusProbe"]["animationName"] == "none", f"[{label}] status pulse not disabled"
        for value in (m["formStyle"]["transitionDuration"], m["appButton"]["transitionDuration"]):
            parts = {part.strip() for part in value.split(",")}
            assert parts <= {"0s"}, f"[{label}] reduced-motion transition remains: {value}"
    else:
        assert m["messageItem"] is not None, f"[{label}] message item missing"
        assert "sw-reveal" in m["messageItem"]["animationName"], f"[{label}] message reveal missing"
        assert "sw-reveal" in m["viewProbe"]["animationName"], f"[{label}] view reveal missing"
        assert "sw-status-pulse" in m["statusProbe"]["animationName"], f"[{label}] status pulse missing"
        assert "0.18s" in m["formStyle"]["transitionDuration"], f"[{label}] composer transition missing"


def screenshot(page, name: str) -> None:
    SCREENSHOTS.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(SCREENSHOTS / name), animations="disabled", caret="hide")


def capture_case(
    browser,
    name: str,
    profile_key: str,
    theme: str,
    expected_lang: str = "en",
    locale: str = "en-US",
    reduced: bool = False,
    lang: str | None = None,
    state: str = "normal",
) -> None:
    profile = PROFILES[profile_key]
    context, page, errors, foreign = open_case(browser, profile, theme, locale, reduced)
    try:
        goto_fixture(page, profile, theme, "chat", state, lang)
        m = metrics(page)
        assert_common(m, theme, expected_lang, reduced, name)
        assert not errors and not foreign, f"[{name}] browser errors: {errors}; external: {foreign}"
        screenshot(page, f"{name}.png")
        assert_clean(errors, foreign, name)
    finally:
        context.close()


def check_captures(browser, failures: list[str]) -> None:
    cases = (
        ("desktop-1440x900-light-chat", "desktop", "light"),
        ("desktop-1440x900-dark-chat", "desktop", "dark"),
        ("mobile-390x844-light-chat", "mobile", "light"),
        ("mobile-390x844-dark-chat", "mobile", "dark"),
    )
    for name, profile, theme in cases:
        try:
            capture_case(browser, name, profile, theme)
        except Exception as exc:
            failures.append(f"[{name}] {exc}")


def check_reduced_motion(browser, failures: list[str]) -> None:
    for name, profile, theme in (
        ("desktop-1440x900-light-chat-reduced-motion", "desktop", "light"),
        ("mobile-390x844-dark-chat-reduced-motion", "mobile", "dark"),
    ):
        try:
            capture_case(browser, name, profile, theme, reduced=True)
        except Exception as exc:
            failures.append(f"[{name}] {exc}")


def focus_info(page) -> dict:
    return page.evaluate(
        """() => {
          const el = document.activeElement;
          if (!el) return { tag: '', text: '', focusVisible: false };
          const s = getComputedStyle(el);
          return {
            tag: el.tagName,
            text: (el.innerText || '').trim(),
            focusVisible: el.matches(':focus-visible'),
            outlineStyle: s.outlineStyle,
            outlineWidth: s.outlineWidth,
            outlineColor: s.outlineColor,
          };
        }"""
    )


def check_focus(browser, failures: list[str]) -> None:
    label = "desktop-focus"
    context, page, errors, foreign = open_case(browser, PROFILES["desktop"], "light")
    try:
        goto_fixture(page, PROFILES["desktop"], "light", "chat", "normal")
        found = None
        for _ in range(12):
            page.keyboard.press("Tab")
            info = focus_info(page)
            if info["tag"] == "BUTTON" and "Chat" in info["text"]:
                found = info
                break
        assert found is not None, f"[{label}] Chat button not reached by Tab"
        assert found["focusVisible"], f"[{label}] keyboard focus is not :focus-visible"
        assert found["outlineStyle"] == "solid", f"[{label}] focus outline is not solid"
        assert found["outlineWidth"] == "2px", f"[{label}] focus outline width"
        assert found["outlineColor"] == TOKENS["light"]["ringRgb"], f"[{label}] focus ring token"
        screenshot(page, "desktop-1440x900-light-chat-focus.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()

    label = "mobile-composer-focus"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "light")
    try:
        goto_fixture(page, PROFILES["mobile"], "light", "chat", "normal")
        focused = None
        for _ in range(10):
            page.keyboard.press("Tab")
            info = focus_info(page)
            if info["tag"] == "TEXTAREA":
                focused = info
                break
        assert focused is not None, f"[{label}] composer textarea not reached by Tab"
        page.wait_for_timeout(250)
        form = page.evaluate(
            """() => {
              const form = document.querySelector('form');
              const s = getComputedStyle(form);
              return {
                focusWithin: form.matches(':focus-within'),
                outlineStyle: s.outlineStyle,
                outlineWidth: s.outlineWidth,
                outlineColor: s.outlineColor,
                borderColor: s.borderColor,
              };
            }"""
        )
        assert form["focusWithin"], f"[{label}] form is not :focus-within"
        assert form["outlineStyle"] == "solid", f"[{label}] composer focus outline"
        assert form["outlineWidth"] == "2px", f"[{label}] composer focus outline width"
        assert form["outlineColor"] == TOKENS["light"]["ringRgb"], f"[{label}] composer focus ring"
        assert form["borderColor"] == TOKENS["light"]["ringRgb"], f"[{label}] composer focus border"
        screenshot(page, "mobile-390x844-light-chat-focus.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_superellipse_fallback(browser, failures: list[str]) -> None:
    label = "superellipse-fallback"
    context, page, errors, foreign = open_case(browser, PROFILES["desktop"], "light")
    try:
        goto_fixture(page, PROFILES["desktop"], "light", "chat", "normal")
        m = metrics(page)
        assert m["supportsRule"], f"[{label}] @supports squircle rule missing"
        fallback_expected = m["supports"]
        page.add_style_tag(
            content=(
                ".shape-small,.shape-control,.shape-input,.shape-message,"
                ".shape-card,.shape-surface,.shape-dialog,.shape-sheet"
                "{corner-shape:round;}"
            )
        )
        after = page.evaluate(
            """() => {
              const read = (selector) => {
                const el = document.querySelector(selector);
                const s = getComputedStyle(el);
                return { cornerShape: s.cornerShape, borderRadius: s.borderRadius };
              };
              const probe = (className) => {
                const el = document.createElement('div');
                el.className = className;
                el.style.position = 'absolute';
                el.style.visibility = 'hidden';
                document.body.appendChild(el);
                const s = getComputedStyle(el);
                const out = { cornerShape: s.cornerShape, borderRadius: s.borderRadius };
                el.remove();
                return out;
              };
              return {
                button: read('[data-navigation] button'),
                form: read('form'),
                message: probe('shape-message'),
                dialog: probe('shape-dialog'),
                sheet: probe('shape-sheet'),
              };
            }"""
        )
        assert after["button"]["borderRadius"] == "12px", f"[{label}] button radius lost in fallback"
        assert after["form"]["borderRadius"] == "14px", f"[{label}] composer radius lost in fallback"
        assert after["message"]["borderRadius"] == "18px", f"[{label}] message radius lost in fallback"
        assert after["dialog"]["borderRadius"] == "28px", f"[{label}] dialog radius lost in fallback"
        assert after["sheet"]["borderRadius"] == "32px", f"[{label}] sheet radius lost in fallback"
        if fallback_expected:
            for item in after.values():
                assert "superellipse(2)" not in item["cornerShape"], (
                    f"[{label}] round override did not change squircle: {item['cornerShape']}"
                )
        screenshot(page, "desktop-1440x900-light-chat-fallback-shape.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_i18n(browser, failures: list[str]) -> None:
    label = "i18n-english-default"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "light", "en-US")
    try:
        goto_fixture(page, PROFILES["mobile"], "light", "chat", "normal")
        m = metrics(page)
        assert_common(m, "light", "en", False, label)
        assert m["title"] == "SW-0006 Mobile UX and WebView Spike", f"[{label}] title"
        assert page.get_by_role("heading", level=1).inner_text() == "Chat", f"[{label}] heading"
        textarea = page.get_by_role("textbox", name="Message")
        assert textarea.get_attribute("placeholder") == "Message Sereinwhile", f"[{label}] placeholder"
        textarea.fill("Hello")
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        statuses = page.get_by_role("status").all_inner_texts()
        assert any("5-character" in text for text in statuses), f"[{label}] submit status: {statuses}"
        assert textarea.input_value() == "", f"[{label}] draft not cleared"
        assert page.evaluate("document.activeElement === document.querySelector('textarea')"), (
            f"[{label}] focus did not return to composer"
        )
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()

    label = "i18n-zh-browser-auto"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "dark", "zh-CN")
    try:
        goto_fixture(page, PROFILES["mobile"], "dark", "chat", "normal")
        m = metrics(page)
        assert_common(m, "dark", "zh-CN", False, label)
        assert m["title"] == "SW-0006 移动端 UX 与 WebView 验证", f"[{label}] title"
        assert page.get_by_role("heading", level=1).inner_text() == "对话", f"[{label}] heading"
        textarea = page.get_by_role("textbox", name="消息")
        assert textarea.get_attribute("placeholder") == "给 Sereinwhile 发消息", f"[{label}] placeholder"
        assert page.get_by_text("总结当前待处理的审批。").first.is_visible(), f"[{label}] fixture copy"
        assert page.get_by_text("本地夹具").first.is_visible(), f"[{label}] fixture label"
        textarea.fill("你好")
        page.keyboard.press("Enter")
        page.wait_for_timeout(150)
        statuses = page.get_by_role("status").all_inner_texts()
        assert any("2 字符的草稿未发送" in text for text in statuses), f"[{label}] submit status: {statuses}"
        screenshot(page, "mobile-390x844-dark-chat-zh-CN-browser.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()

    label = "i18n-zh-query-override"
    context, page, errors, foreign = open_case(browser, PROFILES["desktop"], "light", "en-US")
    try:
        goto_fixture(page, PROFILES["desktop"], "light", "chat", "normal", "zh-CN")
        m = metrics(page)
        assert_common(m, "light", "zh-CN", False, label)
        assert page.get_by_role("heading", level=2, name="对话").is_visible(), f"[{label}] heading"
        assert page.get_by_role("textbox", name="消息").get_attribute("placeholder") == "给 Sereinwhile 发消息"
        screenshot(page, "desktop-1440x900-light-chat-zh-CN-override.png")
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()

    label = "i18n-en-query-override"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "light", "zh-CN")
    try:
        goto_fixture(page, PROFILES["mobile"], "light", "chat", "normal", "en")
        m = metrics(page)
        assert_common(m, "light", "en", False, label)
        assert page.get_by_role("heading", level=1).inner_text() == "Chat", f"[{label}] heading"
        assert page.get_by_role("textbox", name="Message").get_attribute("placeholder") == "Message Sereinwhile"
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()

    label = "i18n-unknown-query-falls-back"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "light", "en-US")
    try:
        goto_fixture(page, PROFILES["mobile"], "light", "chat", "normal", "fr")
        m = metrics(page)
        assert m["lang"] == "en", f"[{label}] unknown override should fall back to browser"
        assert page.get_by_role("heading", level=1).inner_text() == "Chat", f"[{label}] heading"
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def check_overflow(browser, failures: list[str]) -> None:
    profiles = ("mobile-narrow", "desktop-compact")
    for profile_key in profiles:
        profile = PROFILES[profile_key]
        for theme in ("light", "dark"):
            for lang in (None, "zh-CN"):
                label = f"overflow-{profile_key}-{theme}-{lang or 'en'}"
                context, page, errors, foreign = open_case(browser, profile, theme, "en-US")
                try:
                    goto_fixture(page, profile, theme, "chat", "long", lang)
                    m = metrics(page)
                    assert m["documentWidth"] <= m["documentClientWidth"] + TOLERANCE, (
                        f"[{label}] document overflows horizontally"
                    )
                    region = m["messageRegion"]
                    assert region is not None, f"[{label}] message region missing"
                    assert region["scrollWidth"] <= region["clientWidth"] + TOLERANCE, (
                        f"[{label}] message region overflows horizontally"
                    )
                    form = m["form"]
                    assert form is not None, f"[{label}] composer missing"
                    assert form["left"] >= -TOLERANCE and form["right"] <= m["viewport"]["width"] + TOLERANCE, (
                        f"[{label}] composer leaves the viewport horizontally"
                    )
                    assert form["bottom"] <= m["viewport"]["height"] + TOLERANCE, (
                        f"[{label}] composer leaves the viewport vertically"
                    )
                    assert m["shell"]["height"] <= m["viewport"]["height"] + TOLERANCE, (
                        f"[{label}] shell exceeds viewport"
                    )
                    assert_clean(errors, foreign, label)
                except Exception as exc:
                    failures.append(f"[{label}] {exc}")
                finally:
                    context.close()

    label = "touch-target-mobile"
    context, page, errors, foreign = open_case(browser, PROFILES["mobile"], "light", "en-US")
    try:
        goto_fixture(page, PROFILES["mobile"], "light", "chat", "normal")
        back = page.get_by_role("button", name="Back to Home")
        box = back.bounding_box()
        assert box is not None and box["width"] + 0.5 >= 44 and box["height"] + 0.5 >= 44, (
            f"[{label}] back button is {box}"
        )
        goto_fixture(page, PROFILES["mobile"], "light", "home", "normal")
        buttons = page.locator('[data-navigation="mobile"]').get_by_role("button")
        assert buttons.count() == 4, f"[{label}] expected four mobile nav buttons"
        for index in range(buttons.count()):
            box = buttons.nth(index).bounding_box()
            assert box is not None and box["width"] + 0.5 >= 44 and box["height"] + 0.5 >= 44, (
                f"[{label}] nav target {index} is {box}"
            )
        assert_clean(errors, foreign, label)
    except Exception as exc:
        failures.append(f"[{label}] {exc}")
    finally:
        context.close()


def main() -> int:
    failures: list[str] = []
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="chrome", headless=True)
            try:
                check_captures(browser, failures)
                check_reduced_motion(browser, failures)
                check_focus(browser, failures)
                check_superellipse_fallback(browser, failures)
                check_i18n(browser, failures)
                check_overflow(browser, failures)
            finally:
                browser.close()
    except PlaywrightError as exc:
        print(f"FAIL could not run headless Chrome: {exc}", file=sys.stderr)
        return 2
    print(
        f"SW-0060 browser verification: {len(failures)} failures; screenshots in {SCREENSHOTS}"
    )
    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
