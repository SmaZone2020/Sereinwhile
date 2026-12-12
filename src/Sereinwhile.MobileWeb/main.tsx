import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { DesktopShell } from "./app/DesktopShell";
import { MobileShell } from "./app/MobileShell";
import {
  fixtureStates,
  shellViews,
  type FixtureState,
  type ShellView,
  type Theme,
} from "./app/fixtures";
import { useViewportHeight } from "./app/useViewportHeight";
import locale from "./locale.en.json";
import "./style.css";

const parameters = new URLSearchParams(window.location.search);

function readChoice<T extends string>(
  allowed: readonly T[],
  value: string | null,
  fallback: T,
): T {
  return value !== null && (allowed as readonly string[]).includes(value)
    ? (value as T)
    : fallback;
}

const layouts = ["mobile", "desktop"] as const;
const themes = ["light", "dark"] as const;

const initialLayout = readChoice(
  layouts,
  parameters.get("layout"),
  window.matchMedia("(max-width: 767px)").matches ? "mobile" : "desktop",
);
const initialTheme = readChoice(
  themes,
  parameters.get("theme"),
  window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light",
);
const initialView = readChoice(shellViews, parameters.get("view"), "home");
const initialState = readChoice(fixtureStates, parameters.get("state"), "normal");

document.documentElement.classList.toggle("dark", initialTheme === "dark");
document.documentElement.style.colorScheme = initialTheme;
document.title = locale.documentTitle;

type Layout = (typeof layouts)[number];

function App() {
  const [layout] = useState<Layout>(initialLayout);
  const [theme] = useState<Theme>(initialTheme);
  const [view, setView] = useState<ShellView>(initialView);
  const state: FixtureState = initialState;

  useViewportHeight();

  useEffect(() => {
    document.documentElement.dataset.layout = layout;
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.view = view;
    document.documentElement.dataset.fixtureState = state;
  }, [layout, state, theme, view]);

  if (layout === "mobile") {
    return (
      <MobileShell
        view={view}
        state={state}
        theme={theme}
        onViewChange={setView}
      />
    );
  }

  return (
    <DesktopShell
      view={view}
      state={state}
      theme={theme}
      onViewChange={setView}
    />
  );
}

const rootElement = document.getElementById("root");

if (rootElement === null) {
  throw new Error("The root element is missing.");
}

createRoot(rootElement).render(<App />);
