import { useEffect, useState } from "react";
import { DesktopShell } from "./DesktopShell";
import { MobileShell } from "./MobileShell";
import type { FixtureState, ShellView, Theme } from "./fixtures";
import { useViewportHeight } from "./useViewportHeight";

interface FixtureAppProps {
  layout: "mobile" | "desktop";
  theme: Theme;
  initialView: ShellView;
  initialState: FixtureState;
}

export function FixtureApp({
  layout,
  theme,
  initialView,
  initialState,
}: FixtureAppProps) {
  const [view, setView] = useState<ShellView>(initialView);

  useViewportHeight();

  useEffect(() => {
    document.documentElement.dataset.layout = layout;
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.mode = "fixture";
    document.documentElement.dataset.view = view;
    document.documentElement.dataset.fixtureState = initialState;
  }, [initialState, layout, theme, view]);

  if (layout === "mobile") {
    return (
      <MobileShell
        view={view}
        state={initialState}
        theme={theme}
        onViewChange={setView}
      />
    );
  }

  return (
    <DesktopShell
      view={view}
      state={initialState}
      theme={theme}
      onViewChange={setView}
    />
  );
}
