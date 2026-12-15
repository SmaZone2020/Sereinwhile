import { ChatView } from "./ChatView";
import { AgentRoster, ConversationList } from "./WorkspaceLists";
import type { useChatWorkspace } from "./useChatWorkspace";
import { locale } from "./i18n";
import { DesktopNavButtons, SidebarLogout } from "./OwnerNav";

type Workspace = ReturnType<typeof useChatWorkspace>;

export interface DesktopOwnerChrome {
  onOpenControlCenter: () => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

export function RealDesktopShell({
  workspace,
  owner,
}: {
  workspace: Workspace;
  owner?: DesktopOwnerChrome;
}) {
  const activeAgent = workspace.activeAgent;
  const conversation = workspace.conversation;
  const selected = workspace.selectedConversationId !== null;
  const agentName = activeAgent?.name ?? locale.appName;
  const title =
    conversation?.title ??
    (activeAgent === null ? locale.appName : activeAgent.name);

  return (
    <div
      className="app-shell workstation-shell flex bg-background text-foreground"
      data-shell="desktop"
      data-mode="chat"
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

        {owner !== undefined ? (
          <div className="shrink-0 px-2 pb-2 pt-1">
            <DesktopNavButtons
              section="chat"
              onNavigate={(next) => {
                if (next === "control") {
                  owner.onOpenControlCenter();
                }
              }}
            />
          </div>
        ) : null}

        <div className="scroll-region flex min-h-0 flex-1 flex-col px-2 pb-3">
          <section className="shrink-0">
            <h2 className="px-2 pb-1 text-[11px] font-medium uppercase tracking-wider text-muted-foreground">
              {locale.real.agents}
            </h2>
            <AgentRoster
              agents={workspace.agents}
              state={workspace.agentsState}
              error={workspace.agentsError}
              selectedAgentId={workspace.selectedAgentId}
              onSelect={workspace.selectAgent}
            />
          </section>

          <section className="mt-4 flex min-h-0 flex-1 flex-col">
            <h2 className="px-2 pb-1 text-[11px] font-medium uppercase tracking-wider text-muted-foreground">
              {locale.real.conversations}
            </h2>
            <ConversationList
              conversations={workspace.conversations}
              state={workspace.conversationsState}
              error={workspace.conversationsError}
              selectedConversationId={workspace.selectedConversationId}
              creating={workspace.creating}
              onSelect={workspace.selectConversation}
              onCreate={() => {
                void workspace.createConversation();
              }}
            />
          </section>
        </div>

        {owner !== undefined ? (
          <SidebarLogout
            onLogout={owner.onLogout}
            busy={owner.logoutBusy}
            error={owner.logoutError}
          />
        ) : null}
      </aside>

      <main className="flex min-h-0 min-w-0 flex-1 flex-col">
        <header className="workstation-header flex h-14 shrink-0 items-center gap-3 border-b border-border/70 px-6">
          <h1 className="min-w-0 flex-1 truncate font-heading text-xl">
            {title}
          </h1>
        </header>

        {selected ? (
          <ChatView
            variant="desktop"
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
        ) : (
          <div
            className="view-reveal flex flex-1 flex-col items-center justify-center px-6 pb-24 text-center"
            data-chat="placeholder"
          >
            <h2 className="font-heading text-3xl tracking-tight">
              {activeAgent === null
                ? locale.real.selectAgent
                : locale.real.emptyConversation}
            </h2>
            {activeAgent !== null ? (
              <p className="mt-2 text-sm text-muted-foreground">
                {activeAgent.name}
              </p>
            ) : null}
          </div>
        )}
      </main>
    </div>
  );
}
