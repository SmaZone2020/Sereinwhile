import { ChatPanel } from "./ChatPanel";
import type { FixtureState, ShellView, Theme } from "./fixtures";
import { NavigationButton, navigationItems } from "./navigation";
import {
  DesktopInspector,
  DiscoverySection,
  HomeSection,
  MoreSection,
} from "./sections";
import { locale } from "./i18n";

interface DesktopShellProps {
  view: ShellView;
  state: FixtureState;
  theme: Theme;
  onViewChange: (view: ShellView) => void;
}

export function DesktopShell({
  view,
  state,
  theme,
  onViewChange,
}: DesktopShellProps) {
  return (
    <div className="app-shell workstation-shell flex flex-col bg-background text-foreground" data-shell="desktop">
      <header className="workstation-header flex h-12 shrink-0 items-center justify-between gap-4 border-b border-border px-4">
        <div className="flex min-w-0 items-baseline gap-2">
          <h1 className="truncate font-heading text-lg">{locale.appName}</h1>
          <span className="shrink-0 text-xs text-muted-foreground">
            {locale.fixture}
          </span>
        </div>
      </header>

      <div className="flex min-h-0 flex-1">
        <nav
          aria-label={locale.primaryNavigation}
          data-navigation="desktop"
          className="workstation-sidebar flex w-60 shrink-0 flex-col gap-1 border-r border-border p-2"
        >
          {navigationItems.map((item) => (
            <NavigationButton
              key={item.view}
              view={item.view}
              label={item.label}
              active={view === item.view}
              layout="rail"
              onSelect={onViewChange}
            />
          ))}
        </nav>

        <main className="flex min-h-0 min-w-0 flex-1 flex-col">
          <div className="flex min-h-0 flex-1">
            <section className="flex min-h-0 min-w-0 flex-1 flex-col">
              <header className="shrink-0 border-b border-border px-5 py-3">
                <h2 className="font-heading text-2xl">{locale.views[view]}</h2>
              </header>
              {view === "chat" ? (
                <ChatPanel state={state} variant="desktop" />
              ) : (
                <div className="scroll-region view-reveal flex-1 px-5 py-4">
                  {view === "home" ? <HomeSection /> : null}
                  {view === "discovery" ? <DiscoverySection /> : null}
                  {view === "more" ? <MoreSection theme={theme} /> : null}
                </div>
              )}
            </section>
            <DesktopInspector state={state} />
          </div>
        </main>
      </div>

      <footer className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground">
        {locale.desktop.status}
      </footer>
    </div>
  );
}
