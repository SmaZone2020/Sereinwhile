import { Button } from "@/components/motion/button";
import { ChatPanel } from "./ChatPanel";
import type { FixtureState, ShellView, Theme } from "./fixtures";
import {
  BackIcon,
  NavigationButton,
  navigationItems,
} from "./navigation";
import {
  DiscoverySection,
  HomeSection,
  MoreSection,
} from "./sections";
import { locale } from "./i18n";

interface MobileShellProps {
  view: ShellView;
  state: FixtureState;
  theme: Theme;
  onViewChange: (view: ShellView) => void;
}

export function MobileShell({
  view,
  state,
  theme,
  onViewChange,
}: MobileShellProps) {
  return (
    <div className="app-shell workstation-shell flex flex-col bg-background pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground" data-shell="mobile">
      <header className="workstation-header shrink-0 border-b border-border px-4 pb-3 pt-[max(0.75rem,var(--safe-top))]">
        <div className="flex min-w-0 items-center gap-2">
          {view === "chat" ? (
            <Button
              type="button"
              variant="ghost"
              size="lg"
              aria-label={locale.backToHome}
              className="shape-control size-11 shrink-0 px-0"
              onClick={() => onViewChange("home")}
            >
              <BackIcon className="size-5" />
            </Button>
          ) : null}
          <h1 className="min-w-0 flex-1 truncate font-heading text-[22px] leading-7">
            {locale.views[view]}
          </h1>
          <span className="shrink-0 text-xs text-muted-foreground">
            {locale.fixture}
          </span>
        </div>
      </header>

      <main className="flex min-h-0 flex-1 flex-col">
        {view === "chat" ? (
          <ChatPanel state={state} variant="mobile" />
        ) : (
          <div className="scroll-region view-reveal flex-1 px-4 py-4">
            {view === "home" ? <HomeSection /> : null}
            {view === "discovery" ? <DiscoverySection /> : null}
            {view === "more" ? <MoreSection theme={theme} /> : null}
          </div>
        )}
      </main>

      {view === "chat" ? null : (
        <nav
          aria-label={locale.primaryNavigation}
          data-navigation="mobile"
          className="workstation-sidebar shrink-0 border-t border-border px-2 pb-[max(0.5rem,var(--safe-bottom))] pt-2"
        >
          <div className="flex gap-1">
            {navigationItems.map((item) => (
              <NavigationButton
                key={item.view}
                view={item.view}
                label={item.label}
                active={view === item.view}
                layout="bar"
                onSelect={onViewChange}
              />
            ))}
          </div>
        </nav>
      )}
    </div>
  );
}
