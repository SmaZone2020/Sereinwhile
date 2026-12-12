import { ChatView } from "./ChatView";
import { AgentRoster, ConversationList } from "./WorkspaceLists";
import { SessionInspector } from "./SessionInspector";
import type { useChatWorkspace } from "./useChatWorkspace";
import locale from "../locale.en.json";

type Workspace = ReturnType<typeof useChatWorkspace>;

export function RealDesktopShell({ workspace }: { workspace: Workspace }) {
  const activeAgent = workspace.activeAgent;
  const conversation = workspace.conversation;
  const selected = workspace.selectedConversationId !== null;

  return (
    <div
      className="app-shell flex flex-col bg-background text-foreground"
      data-shell="desktop"
      data-mode="chat"
    >
      <header className="flex h-12 shrink-0 items-center justify-between gap-4 border-b border-border px-4">
        <div className="flex min-w-0 items-baseline gap-2">
          <h1 className="truncate font-heading text-lg">{locale.appName}</h1>
          <span className="shrink-0 text-xs text-muted-foreground">
            {locale.real.localShort}
          </span>
        </div>
        <span className="shrink-0 text-xs text-muted-foreground">
          {activeAgent === null
            ? locale.real.noAgentSelected
            : `${activeAgent.provider} · ${activeAgent.model}`}
        </span>
      </header>

      <div className="flex min-h-0 flex-1">
        <nav
          aria-label={locale.primaryNavigation}
          className="flex w-72 shrink-0 flex-col border-r border-border"
          data-navigation="desktop"
        >
          <section className="shrink-0 border-b border-border p-2">
            <h2 className="px-1 pb-1 font-heading text-lg">
              {locale.real.agents}
            </h2>
            <div className="scroll-region max-h-64">
              <AgentRoster
                agents={workspace.agents}
                state={workspace.agentsState}
                error={workspace.agentsError}
                selectedAgentId={workspace.selectedAgentId}
                onSelect={workspace.selectAgent}
              />
            </div>
          </section>
          <section className="flex min-h-0 flex-1 flex-col border-b border-border p-2">
            <h2 className="px-1 pb-1 font-heading text-lg">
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
        </nav>

        <main className="flex min-h-0 min-w-0 flex-1 flex-col">
          <header className="shrink-0 border-b border-border px-5 py-3">
            <h2 className="truncate font-heading text-2xl">
              {conversation?.title ??
                activeAgent?.name ??
                locale.real.selectAgent}
            </h2>
            {activeAgent !== null ? (
              <p className="mt-0.5 text-xs text-muted-foreground">
                {activeAgent.status} · {activeAgent.provider} · {activeAgent.model}
              </p>
            ) : null}
          </header>
          {selected ? (
            <ChatView
              variant="desktop"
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
          ) : (
            <div className="scroll-region flex-1 px-5 py-4" data-chat="placeholder">
              <p className="text-sm text-muted-foreground">
                {workspace.activeAgent === null
                  ? locale.real.selectAgent
                  : locale.real.noConversationSelected}
              </p>
            </div>
          )}
        </main>

        <SessionInspector
          agent={activeAgent}
          budget={workspace.budget}
          conversation={conversation}
          stream={workspace.stream}
        />
      </div>

      <footer className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground">
        {locale.real.footer}
      </footer>
    </div>
  );
}
