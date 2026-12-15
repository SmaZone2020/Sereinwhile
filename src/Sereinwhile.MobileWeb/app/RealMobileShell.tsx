import { ArrowLeft } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { ChatView } from "./ChatView";
import { AgentRoster, ConversationList } from "./WorkspaceLists";
import type { useChatWorkspace } from "./useChatWorkspace";
import { locale } from "./i18n";
import { MobileBottomNav, MobileSectionMenu, type OwnerSection } from "./OwnerNav";

type Workspace = ReturnType<typeof useChatWorkspace>;

export type MobileView = "roster" | "conversations" | "chat";

export interface MobileOwnerChrome {
  onNavigate: (section: OwnerSection) => void;
}

interface RealMobileShellProps {
  workspace: Workspace;
  view: MobileView;
  onViewChange: (view: MobileView) => void;
  owner?: MobileOwnerChrome;
}

export function RealMobileShell({
  workspace,
  view,
  onViewChange,
  owner,
}: RealMobileShellProps) {
  const activeAgent = workspace.activeAgent;
  const conversation = workspace.conversation;
  const agentName = activeAgent?.name ?? locale.appName;
  const title =
    view === "roster"
      ? locale.real.agents
      : view === "conversations"
        ? activeAgent?.name ?? locale.real.conversations
        : conversation?.title ?? locale.real.chat;

  const backTarget: MobileView | null =
    view === "chat"
      ? "conversations"
      : view === "conversations"
        ? "roster"
        : null;

  return (
    <div
      className="app-shell workstation-shell flex flex-col bg-background pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell="mobile"
      data-mode="chat"
      data-mobile-view={view}
    >
      <header className="workstation-header flex h-14 shrink-0 items-center gap-2 border-b border-border/70 px-3 pt-[var(--safe-top)]">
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
            className="shape-control size-11 shrink-0 px-0"
            onClick={() => onViewChange(backTarget)}
          >
            <ArrowLeft aria-hidden="true" className="size-5" />
          </Button>
        ) : (
          <span className="w-1 shrink-0" />
        )}
        <h1 className="min-w-0 flex-1 truncate font-heading text-lg">
          {title}
        </h1>
        {owner !== undefined ? (
          <MobileSectionMenu section="chat" onNavigate={owner.onNavigate} />
        ) : null}
      </header>

      <main className="flex min-h-0 flex-1 flex-col">
        {view === "roster" ? (
          <div className="scroll-region view-reveal flex-1 px-2 py-3">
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
          <div className="view-reveal flex min-h-0 flex-1 flex-col px-2 py-3">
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
            <p className="view-reveal px-4 py-4 text-sm text-muted-foreground">
              {locale.real.selectConversation}
            </p>
          ) : (
            <ChatView
              variant="mobile"
              mobileBottomInset={owner !== undefined ? "nav" : "safe"}
              agentName={agentName}
              conversation={conversation}
              conversationState={workspace.conversationState}
              conversationError={workspace.conversationError}
              pendingUser={workspace.pendingUser}
              stream={workspace.stream}
              restoredDraft={workspace.restoredDraft}
              draftKey={workspace.draftKey}
              lastTurn={conversation?.lastTurn}
              canRetry={workspace.lastSentText !== null}
              capabilities={workspace.capabilities}
              onSend={(text, options) => {
                void workspace.send(text, options);
              }}
              onStop={workspace.stop}
              onRetry={workspace.retry}
            />
          )
        ) : null}
      </main>

      {owner !== undefined ? (
        <MobileBottomNav section="chat" onNavigate={owner.onNavigate} />
      ) : null}
    </div>
  );
}
