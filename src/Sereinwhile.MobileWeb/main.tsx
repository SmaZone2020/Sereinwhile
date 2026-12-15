import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { AppRoot } from "./app/AppRoot";
import type { ChatLayout } from "./app/RealChatApp";
import { FixtureApp } from "./app/FixtureApp";
import {
  fixtureStates,
  shellViews,
  type FixtureState,
  type ShellView,
  type Theme,
} from "./app/fixtures";
import { language, locale } from "./app/i18n";
import { installRightDragGuard } from "./app/rightDragGuard";
import "./style.css";

installRightDragGuard();

const parameters = new URLSearchParams(window.location.search);
const layouts = ["mobile", "desktop"] as const;
const themes = ["light", "dark"] as const;
const modes = ["chat", "fixture"] as const;

function readChoice<T extends string>(
  allowed: readonly T[],
  value: string | null,
  fallback: T,
): T {
  return value !== null && (allowed as readonly string[]).includes(value)
    ? (value as T)
    : fallback;
}

const initialMode = readChoice(
  modes,
  parameters.get("mode"),
  "chat",
) as "chat" | "fixture";
const layoutParameter = parameters.get("layout");
const hasExplicitLayout =
  layoutParameter === "mobile" || layoutParameter === "desktop";
const initialLayout = readChoice<ChatLayout>(
  layouts,
  layoutParameter,
  window.matchMedia("(max-width: 767px)").matches ? "mobile" : "desktop",
);
const initialTheme = readChoice<Theme>(
  themes,
  parameters.get("theme"),
  window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light",
);
const initialView = readChoice<ShellView>(
  shellViews,
  parameters.get("view"),
  "home",
);
const initialState = readChoice<FixtureState>(
  fixtureStates,
  parameters.get("state"),
  "normal",
);

document.documentElement.classList.toggle("dark", initialTheme === "dark");
document.documentElement.style.colorScheme = initialTheme;
document.documentElement.lang = language;
document.documentElement.dataset.locale = language;
document.title =
  initialMode === "fixture" ? locale.documentTitle : locale.real.documentTitle;

function App() {
  const [mode] = useState(initialMode);
  const [theme] = useState(initialTheme);
  const [layout, setLayout] = useState<ChatLayout>(initialLayout);

  useEffect(() => {
    document.documentElement.dataset.layout = layout;
    document.documentElement.dataset.theme = theme;
  }, [layout, theme]);

  useEffect(() => {
    if (hasExplicitLayout) {
      return undefined;
    }
    const query = window.matchMedia("(max-width: 767px)");
    const apply = () => setLayout(query.matches ? "mobile" : "desktop");
    apply();
    query.addEventListener("change", apply);
    return () => query.removeEventListener("change", apply);
  }, []);

  if (mode === "fixture") {
    return (
      <FixtureApp
        layout={layout}
        theme={theme}
        initialView={initialView}
        initialState={initialState}
      />
    );
  }

  return <AppRoot layout={layout} theme={theme} />;
}

const rootElement = document.getElementById("root");

if (rootElement === null) {
  throw new Error("The root element is missing.");
}

createRoot(rootElement).render(<App />);
