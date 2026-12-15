import type { ReactNode } from "react";
import { ArrowChevronDown } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/motion/card";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/motion/dropdown-menu";
import type { ChatAgent } from "./api";
import { agentStatusLabel, locale } from "./i18n";
import {
  DesktopNavButtons,
  MobileBottomNav,
  MobileSectionMenu,
  SidebarLogout,
  type OwnerSection,
} from "./OwnerNav";
import type { ChatLayout } from "./RealChatApp";
import type { LoadState } from "./useChatWorkspace";

export interface OwnerScopeData {
  agents: ChatAgent[];
  agentsState: LoadState;
  agentsError: string | null;
  selectedAgentId: string | null;
  onSelectAgent: (agentId: string) => void;
  onReloadAgents: () => void;
  onNavigate: (section: OwnerSection) => void;
}

interface OwnerScopedShellProps {
  layout: ChatLayout;
  section:
    | "memory"
    | "profile"
    | "cognition"
    | "tasks"
    | "tools"
    | "inbox"
    | "radar"
    | "world"
    | "evolution"
    | "mind"
    | "prompts"
    | "plugins"
    | "skills"
    | "workspace";
  title: string;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
  children: ReactNode;
}

export function OwnerScopedShell({
  layout,
  section,
  title,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
  children,
}: OwnerScopedShellProps) {
  if (layout === "desktop") {
    return (
      <div
        className="app-shell workstation-shell flex bg-background text-foreground"
        data-shell="desktop"
        data-mode={section}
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
          <div className="flex min-h-0 flex-1 flex-col overflow-y-auto px-2 pt-2">
            <DesktopNavButtons section={section} onNavigate={onNavigate} />
          </div>
          <SidebarLogout onLogout={onLogout} busy={logoutBusy} error={logoutError} />
        </aside>
        <main className="flex min-h-0 min-w-0 flex-1 flex-col">
          <header className="workstation-header flex h-14 shrink-0 items-center gap-3 border-b border-border/70 px-6">
            <h1 className="min-w-0 flex-1 truncate font-heading text-xl">
              {title}
            </h1>
          </header>
          <div className="scroll-region flex-1 px-6 py-5">
            <div className="view-reveal min-w-0">{children}</div>
          </div>
        </main>
      </div>
    );
  }

  return (
    <div
      className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell="mobile"
      data-mode={section}
    >
      <header className="workstation-header flex h-14 shrink-0 items-center gap-2 border-b border-border/70 px-3 pt-[var(--safe-top)]">
        <h1 className="min-w-0 flex-1 truncate font-heading text-lg">{title}</h1>
        <MobileSectionMenu section={section} onNavigate={onNavigate} />
      </header>
      <main className="scroll-region flex-1 px-3 py-4">
        <div className="view-reveal min-w-0">{children}</div>
      </main>
      <MobileBottomNav section={section} onNavigate={onNavigate} />
    </div>
  );
}

function AgentSelector({
  agents,
  activeAgent,
  onSelectAgent,
}: {
  agents: ChatAgent[];
  activeAgent: ChatAgent;
  onSelectAgent: (agentId: string) => void;
}) {
  return (
    <div
      className="flex flex-wrap items-center gap-2"
      data-agent-scope="selector"
    >
      <span className="text-xs text-muted-foreground">
        {locale.scoped.agentLabel}
      </span>
      <DropdownMenu>
        <DropdownMenuTrigger>
          <Button
            type="button"
            variant="secondary"
            size="md"
            aria-label={`${locale.scoped.agentLabel}: ${activeAgent.name}`}
            className="shape-control control-outline h-11 max-w-full gap-2"
            data-agent-selector="trigger"
          >
            <span className="min-w-0 max-w-[220px] truncate">
              {activeAgent.name}
            </span>
            <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent
          side="bottom"
          align="start"
          sideOffset={6}
          className="shape-card w-64 max-w-[calc(100vw-2rem)]"
        >
          <DropdownMenuLabel>{locale.scoped.agentMenuLabel}</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={activeAgent.agentId}
            onValueChange={onSelectAgent}
            className="flex flex-col gap-0.5"
          >
            {agents.map((agent) => (
              <DropdownMenuRadioItem
                key={agent.agentId}
                value={agent.agentId}
                closeOnSelect
                textValue={agent.name}
              >
                <span className="min-w-0 flex-1 truncate">{agent.name}</span>
                <span className="shrink-0 text-xs text-muted-foreground">
                  {agentStatusLabel(agent.status)}
                </span>
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuContent>
      </DropdownMenu>
    </div>
  );
}

export function AgentScopeGate({
  scope,
  children,
}: {
  scope: OwnerScopeData;
  children: (agent: ChatAgent) => ReactNode;
}) {
  if (scope.agentsState === "loading") {
    return (
      <p role="status" className="text-sm text-muted-foreground" data-scope="loading">
        {locale.scoped.loadingAgents}
      </p>
    );
  }

  if (scope.agentsState === "error") {
    return (
      <div
        role="alert"
        className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
        data-scope="error"
      >
        <p className="text-sm text-destructive">
          {scope.agentsError ?? locale.scoped.rosterError}
        </p>
        <Button
          type="button"
          variant="secondary"
          size="sm"
          className="shape-control control-outline h-11"
          onClick={scope.onReloadAgents}
        >
          {locale.scoped.retry}
        </Button>
      </div>
    );
  }

  const activeAgent =
    scope.agents.find((agent) => agent.agentId === scope.selectedAgentId) ??
    scope.agents[0] ??
    null;
  if (activeAgent === null) {
    return (
      <Card
        size="compact"
        className="shape-card border-border bg-card"
        data-scope="empty"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.scoped.noAgentsTitle}
          </CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col items-start gap-3">
          <p className="text-sm text-muted-foreground">
            {locale.scoped.noAgentsBody}
          </p>
          <Button
            type="button"
            variant="primary"
            size="md"
            className="shape-control h-11"
            onClick={() => scope.onNavigate("control")}
          >
            {locale.scoped.openControlCenter}
          </Button>
        </CardContent>
      </Card>
    );
  }

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <AgentSelector
        agents={scope.agents}
        activeAgent={activeAgent}
        onSelectAgent={scope.onSelectAgent}
      />
      {children(activeAgent)}
    </div>
  );
}
