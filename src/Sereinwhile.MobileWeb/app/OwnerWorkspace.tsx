import { useCallback, useEffect, useState } from "react";
import { ArrowRightFromSquare } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import type { AuthSession, SetupStatus } from "./api";
import { CognitionView } from "./CognitionView";
import { ControlCenter } from "./ControlCenter";
import { errorMessageFor } from "./errors";
import { EvolutionView } from "./EvolutionView";
import { locale } from "./i18n";
import { InboxView } from "./InboxView";
import { MemoryView } from "./MemoryView";
import { MindView } from "./MindView";
import { PluginsView } from "./PluginsView";
import { PromptStudioView } from "./PromptStudioView";
import { RadarView } from "./RadarView";
import {
  DesktopNavButtons,
  MobileBottomNav,
  MobileSectionMenu,
  SidebarLogout,
  type OwnerSection,
} from "./OwnerNav";
import { type OwnerScopeData } from "./OwnerScopedShell";
import { ProfileView } from "./ProfileView";
import type { ChatLayout } from "./RealChatApp";
import { TasksView } from "./TasksView";
import { ToolsView } from "./ToolsView";
import { RealDesktopShell } from "./RealDesktopShell";
import { RealMobileShell, type MobileView } from "./RealMobileShell";
import { SkillStudioView } from "./SkillStudioView";
import { useChatWorkspace } from "./useChatWorkspace";
import { WorldView } from "./WorldView";
import { WorkspaceView } from "./WorkspaceView";

interface OwnerWorkspaceProps {
  layout: ChatLayout;
  theme: "light" | "dark";
  status: SetupStatus;
  auth: AuthSession;
  onLogout: () => Promise<void>;
  onRefreshStatus: () => Promise<void>;
}

function providerGuidanceText(status: SetupStatus): string {
  const guidance = (
    locale.setup.provider.guidance as unknown as Record<string, string>
  )[status.provider.guidanceKey];
  return guidance ?? locale.setup.provider.guidance.provider_not_configured;
}

export function OwnerWorkspace({
  layout,
  theme,
  status,
  auth,
  onLogout,
  onRefreshStatus,
}: OwnerWorkspaceProps) {
  const [section, setSection] = useState<OwnerSection>("chat");
  const [refreshKey, setRefreshKey] = useState(0);
  const [mobileView, setMobileView] = useState<MobileView>("roster");
  const [logoutBusy, setLogoutBusy] = useState(false);
  const [logoutError, setLogoutError] = useState<string | null>(null);
  const [rechecking, setRechecking] = useState(false);
  const workspace = useChatWorkspace(layout === "desktop", refreshKey);

  const navigate = useCallback(
    (next: OwnerSection) => {
      if (layout === "desktop" && next === "account") {
        return;
      }
      setSection(next);
    },
    [layout],
  );

  useEffect(() => {
    document.documentElement.dataset.layout = layout;
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.mode = section;
    document.documentElement.dataset.mobileView = mobileView;
  }, [layout, theme, section, mobileView]);

  const reloadAgents = useCallback(() => {
    setRefreshKey((key) => key + 1);
  }, []);

  const handleSignOut = useCallback(async () => {
    if (logoutBusy) {
      return;
    }
    setLogoutBusy(true);
    setLogoutError(null);
    try {
      await onLogout();
    } catch (error) {
      setLogoutError(
        errorMessageFor(
          error,
          locale.auth.errors as unknown as Record<string, string>,
          locale.auth.logoutError,
        ),
      );
    } finally {
      setLogoutBusy(false);
    }
  }, [logoutBusy, onLogout]);

  const handleAgentsChanged = useCallback(() => {
    setRefreshKey((key) => key + 1);
    void onRefreshStatus();
  }, [onRefreshStatus]);

  const recheckProvider = async () => {
    if (rechecking) {
      return;
    }
    setRechecking(true);
    try {
      await onRefreshStatus();
      setRefreshKey((key) => key + 1);
    } finally {
      setRechecking(false);
    }
  };

  if (section === "control") {
    return (
      <ControlCenter
        layout={layout}
        status={status}
        onNavigate={navigate}
        onLogout={() => {
          void handleSignOut();
        }}
        logoutBusy={logoutBusy}
        logoutError={logoutError}
        onAgentsChanged={handleAgentsChanged}
      />
    );
  }

  if (
    section === "tasks" ||
    section === "tools" ||
    section === "inbox" ||
    section === "memory" ||
    section === "profile" ||
    section === "cognition" ||
    section === "radar" ||
    section === "world" ||
    section === "evolution" ||
    section === "mind" ||
    section === "prompts" ||
    section === "plugins" ||
    section === "skills" ||
    section === "workspace"
  ) {
    const scope: OwnerScopeData = {
      agents: workspace.agents,
      agentsState: workspace.agentsState,
      agentsError: workspace.agentsError,
      selectedAgentId: workspace.selectedAgentId,
      onSelectAgent: workspace.selectAgent,
      onReloadAgents: reloadAgents,
      onNavigate: navigate,
    };
    const common = {
      layout,
      scope,
      onNavigate: navigate,
      onLogout: () => {
        void handleSignOut();
      },
      logoutBusy,
      logoutError,
    };
    if (section === "tasks") {
      return <TasksView {...common} />;
    }
    if (section === "tools") {
      return <ToolsView {...common} />;
    }
    if (section === "inbox") {
      return <InboxView {...common} />;
    }
    if (section === "memory") {
      return <MemoryView {...common} />;
    }
    if (section === "profile") {
      return <ProfileView {...common} />;
    }
    if (section === "cognition") {
      return <CognitionView {...common} />;
    }
    if (section === "radar") {
      return <RadarView {...common} />;
    }
    if (section === "world") {
      return <WorldView {...common} />;
    }
    if (section === "mind") {
      return <MindView {...common} />;
    }
    if (section === "prompts") {
      return <PromptStudioView {...common} />;
    }
    if (section === "plugins") {
      return <PluginsView {...common} />;
    }
    if (section === "skills") {
      return <SkillStudioView {...common} />;
    }
    if (section === "workspace") {
      return <WorkspaceView {...common} />;
    }
    return <EvolutionView {...common} />;
  }

  if (section === "account" && layout === "mobile") {
    return (
      <div
        className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
        data-shell="mobile"
        data-mode="account"
      >
        <header className="workstation-header flex h-14 shrink-0 items-center gap-2 border-b border-border/70 px-3 pt-[var(--safe-top)]">
          <h1 className="min-w-0 flex-1 truncate font-heading text-lg">
            {locale.auth.accountTitle}
          </h1>
          <MobileSectionMenu section="account" onNavigate={navigate} />
        </header>
        <main className="scroll-region flex-1 px-3 py-4">
          <Card size="compact" className="shape-surface border-border bg-card">
            <CardHeader>
              <CardTitle as="h2" className="font-heading text-lg">
                {locale.auth.sessionLabel}
              </CardTitle>
            </CardHeader>
            <CardContent className="flex flex-col gap-4">
              <p className="text-sm text-muted-foreground">
                {auth.authMethod === "access-token"
                  ? locale.auth.accessTokenBody
                  : locale.auth.accountBody}
              </p>
              {logoutError !== null ? (
                <p role="alert" className="text-sm text-destructive">
                  {logoutError}
                </p>
              ) : null}
              <Button
                type="button"
                variant="secondary"
                size="lg"
                disabled={logoutBusy}
                onClick={() => {
                  void handleSignOut();
                }}
                className="shape-control control-outline h-11 w-full justify-start gap-2 px-3 font-normal"
                data-auth="logout"
              >
                <ArrowRightFromSquare aria-hidden="true" className="size-4 shrink-0" />
                {logoutBusy ? locale.auth.loggingOut : locale.auth.logout}
              </Button>
            </CardContent>
          </Card>
        </main>
        <MobileBottomNav section="account" onNavigate={navigate} />
      </div>
    );
  }

  const providerReady = status.provider.ready;
  const hasAgents =
    workspace.agentsState === "ready"
      ? workspace.agents.length > 0
      : status.existingAgents;

  if (!providerReady || !hasAgents) {
    const pending = !providerReady;
    const title = pending
      ? locale.shell.providerPendingTitle
      : locale.shell.noAgentsTitle;
    const body = pending
      ? locale.shell.providerPendingBody
      : locale.shell.noAgentsBody;
    const guidanceCard = (
      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="view-reveal shape-surface border-border bg-card"
        data-guidance={pending ? "provider-pending" : "no-agents"}
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-xl">
            {title}
          </CardTitle>
          <CardDescription>{body}</CardDescription>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          {pending ? (
            <>
              <p className="text-break text-sm text-muted-foreground">
                {providerGuidanceText(status)}
              </p>
              <p className="text-break font-mono text-xs leading-5 text-muted-foreground">
                {locale.setup.provider.env}
              </p>
            </>
          ) : null}
        </CardContent>
        <CardFooter className="flex-col-reverse items-stretch sm:flex-row sm:items-center sm:justify-end">
          {pending ? (
            <Button
              type="button"
              variant="secondary"
              size="lg"
              disabled={rechecking}
              onClick={() => {
                void recheckProvider();
              }}
              className="shape-control control-outline w-full sm:w-auto"
              data-guidance-action="recheck-provider"
            >
              {rechecking
                ? locale.shell.recheckingProvider
                : locale.shell.recheckProvider}
            </Button>
          ) : null}
          <Button
            type="button"
            variant="primary"
            size="lg"
            onClick={() => navigate("control")}
            className="shape-control w-full sm:w-auto"
            data-guidance-action="open-control"
          >
            {locale.shell.openControlCenter}
          </Button>
        </CardFooter>
      </Card>
    );

    if (layout === "desktop") {
      return (
        <div
          className="app-shell workstation-shell flex bg-background text-foreground"
          data-shell="desktop"
          data-mode="guidance"
        >
          <aside
            aria-label={locale.primaryNavigation}
            className="workstation-sidebar flex w-[264px] shrink-0 flex-col border-r border-border/70"
            data-navigation="desktop"
          >
            <div className="workstation-header flex h-14 shrink-0 items-center px-4">
              <span className="font-heading text-lg tracking-tight">
                {locale.appName}
              </span>
            </div>
            <div className="flex min-h-0 flex-1 flex-col px-2 pt-2">
              <DesktopNavButtons section="chat" onNavigate={navigate} />
            </div>
            <SidebarLogout
              onLogout={() => {
                void handleSignOut();
              }}
              busy={logoutBusy}
              error={logoutError}
            />
          </aside>
          <main className="flex min-h-0 min-w-0 flex-1 flex-col">
            <header className="workstation-header flex h-14 shrink-0 items-center border-b border-border/70 px-6">
              <h1 className="min-w-0 flex-1 truncate font-heading text-xl">
                {locale.real.chat}
              </h1>
            </header>
            <div className="scroll-region flex-1 px-6 py-6">
              <div className="max-w-[720px]">{guidanceCard}</div>
            </div>
          </main>
        </div>
      );
    }

    return (
      <div
        className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
        data-shell="mobile"
        data-mode="guidance"
      >
        <header className="workstation-header flex h-14 shrink-0 items-center gap-2 border-b border-border/70 px-3 pt-[var(--safe-top)]">
          <h1 className="min-w-0 flex-1 truncate font-heading text-lg">
            {locale.real.chat}
          </h1>
          <MobileSectionMenu section="chat" onNavigate={navigate} />
        </header>
        <main className="scroll-region flex-1 px-3 py-4">{guidanceCard}</main>
        <MobileBottomNav section="chat" onNavigate={navigate} />
      </div>
    );
  }

  if (layout === "desktop") {
    return (
      <RealDesktopShell
        workspace={workspace}
        owner={{
          onNavigate: navigate,
          onLogout: () => {
            void handleSignOut();
          },
          logoutBusy,
          logoutError,
        }}
      />
    );
  }

  return (
    <RealMobileShell
      workspace={workspace}
      view={mobileView}
      onViewChange={setMobileView}
      owner={{ onNavigate: navigate }}
    />
  );
}
