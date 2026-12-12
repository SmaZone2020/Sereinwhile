import { ArrowLeft, Comment, Ellipsis } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { ChatView } from "./ChatView";
import { AgentRoster, ConversationList } from "./WorkspaceLists";
import type { useChatWorkspace } from "./useChatWorkspace";
import locale from "../locale.en.json";

type Workspace = ReturnType<typeof useChatWorkspace>;

export type MobileView = "roster" | "conversations" | "chat" | "host";

interface RealMobileShellProps {
  workspace: Workspace;
  view: MobileView;
  onViewChange: (view: MobileView) => void;
}

function HostView({ workspace }: { workspace: Workspace }) {
  return (
    <div className="scroll-region flex-1 px-4 py-4" data-host="panel">
      <dl className="border-t border-border">
        <div className="border-b border-border py-3">
          <dt className="text-xs text-muted-foreground">{locale.real.hostMode}</dt>
          <dd className="mt-1 text-sm font-medium">{locale.real.localHost}</dd>
        </div>
        <div className="border-b border-border py-3">
          <dt className="text-xs text-muted-foreground">
            {locale.real.authentication}
          </dt>
          <dd className="mt-1 text-sm text-muted-foreground">
            {locale.real.authenticationValue}
          </dd>
        </div>
        <div className="border-b border-border py-3">
          <dt className="text-xs text-muted-foreground">{locale.real.agents}</dt>
          <dd className="mt-1 text-sm font-medium">
            {locale.real.agentCount.replace(
              "{count}",
              String(workspace.agents.length),
            )}
          </dd>
        </div>
        <div className="py-3">
          <dt className="text-xs text-muted-foreground">{locale.real.budget}</dt>
          <dd className="mt-1 text-sm font-medium">
            {workspace.budget === null
              ? locale.real.notAvailable
              : locale.real.budgetLine
                  .replace(
                    "{available}",
                    String(workspace.budget.availableUnits),
                  )
                  .replace("{limit}", String(workspace.budget.limitUnits))}
          </dd>
        </div>
      </dl>
    </div>
  );
}

export function RealMobileShell({
  workspace,
  view,
  onViewChange,
}: RealMobileShellProps) {
  const activeAgent = workspace.activeAgent;
  const conversation = workspace.conversation;
  const title =
    view === "roster"
      ? locale.real.agents
      : view === "conversations"
        ? activeAgent?.name ?? locale.real.conversations
        : view === "chat"
          ? conversation?.title ?? locale.real.chat
          : locale.real.host;

  const backTarget: MobileView | null =
    view === "chat"
      ? "conversations"
      : view === "conversations"
        ? "roster"
        : null;

  return (
    <div
      className="app-shell flex flex-col bg-background pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell="mobile"
      data-mode="chat"
      data-mobile-view={view}
    >
      <header className="shrink-0 border-b border-border px-4 pb-3 pt-[max(0.75rem,var(--safe-top))]">
        <div className="flex min-w-0 items-center gap-2">
          {backTarget !== null ? (
            <Button
              type="button"
              variant="ghost"
              size="lg"
              aria-label={
                backTarget === "roster"
                  ? locale.real.backToAgents
                  : locale.real.backToConversations
              }
              className="size-11 shrink-0 px-0"
              onClick={() => onViewChange(backTarget)}
            >
              <ArrowLeft aria-hidden="true" className="size-5" />
            </Button>
          ) : null}
          <h1 className="min-w-0 flex-1 truncate font-heading text-[22px] leading-7">
            {title}
          </h1>
          <span className="shrink-0 text-xs text-muted-foreground">
            {locale.real.localShort}
          </span>
        </div>
      </header>

      <main className="flex min-h-0 flex-1 flex-col">
        {view === "roster" ? (
          <div className="scroll-region flex-1 px-2 py-2">
            <AgentRoster
              agents={workspace.agents}
              state={workspace.agentsState}
              error={workspace.agentsError}
              selectedAgentId={workspace.selectedAgentId}
              onSelect={(agentId) => {
                workspace.selectAgent(agentId);
                onViewChange("conversations");
              }}
            />
          </div>
        ) : null}

        {view === "conversations" ? (
          <div className="flex min-h-0 flex-1 flex-col">
            {activeAgent !== null ? (
              <p className="shrink-0 px-4 pt-3 text-xs text-muted-foreground">
                {activeAgent.status} · {activeAgent.provider} · {activeAgent.model}
              </p>
            ) : null}
            <ConversationList
              conversations={workspace.conversations}
              state={workspace.conversationsState}
              error={workspace.conversationsError}
              selectedConversationId={workspace.selectedConversationId}
              creating={workspace.creating}
              onSelect={(conversationId) => {
                workspace.selectConversation(conversationId);
                onViewChange("chat");
              }}
              onCreate={() => {
                void workspace.createConversation().then((created) => {
                  if (created) {
                    onViewChange("chat");
                  }
                });
              }}
            />
          </div>
        ) : null}

        {view === "chat" ? (
          workspace.selectedConversationId === null ? (
            <p className="px-4 py-4 text-sm text-muted-foreground">
              {locale.real.selectConversation}
            </p>
          ) : (
            <ChatView
              variant="mobile"
              conversation={conversation}
              conversationState={workspace.conversationState}
              conversationError={workspace.conversationError}
              pendingUser={workspace.pendingUser}
              stream={workspace.stream}
              restoredDraft={workspace.restoredDraft}
              draftKey={workspace.draftKey}
              lastTurn={conversation?.lastTurn}
              canRetry={workspace.lastSentText !== null}
              onSend={(text) => {
                void workspace.send(text);
              }}
              onStop={workspace.stop}
              onRetry={workspace.retry}
            />
          )
        ) : null}

        {view === "host" ? <HostView workspace={workspace} /> : null}
      </main>

      {view === "roster" || view === "host" ? (
        <nav
          aria-label={locale.primaryNavigation}
          className="shrink-0 border-t border-border px-2 pb-[max(0.5rem,var(--safe-bottom))] pt-2"
          data-navigation="mobile"
        >
          <div className="flex gap-1">
            <Button
              type="button"
              variant={view === "roster" ? "primary" : "ghost"}
              size="lg"
              aria-current={view === "roster" ? "page" : undefined}
              onClick={() => onViewChange("roster")}
              className="h-14 min-w-0 flex-1 flex-col gap-0.5 px-1 text-xs"
            >
              <Comment aria-hidden="true" className="size-5 shrink-0" />
              <span className="truncate">{locale.real.agents}</span>
            </Button>
            <Button
              type="button"
              variant={view === "host" ? "primary" : "ghost"}
              size="lg"
              aria-current={view === "host" ? "page" : undefined}
              onClick={() => onViewChange("host")}
              className="h-14 min-w-0 flex-1 flex-col gap-0.5 px-1 text-xs"
            >
              <Ellipsis aria-hidden="true" className="size-5 shrink-0" />
              <span className="truncate">{locale.real.host}</span>
            </Button>
          </div>
        </nav>
      ) : null}
    </div>
  );
}
