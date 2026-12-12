import { Button } from "@/components/motion/button";
import { cn } from "@/lib/utils";
import type { ChatAgent, ConversationSummary } from "./api";
import type { LoadState } from "./useChatWorkspace";
import { failureText } from "./ChatView";
import locale from "../locale.en.json";

interface RosterProps {
  agents: ChatAgent[];
  state: LoadState;
  error: string | null;
  selectedAgentId: string | null;
  onSelect: (agentId: string) => void;
}

export function AgentRoster({
  agents,
  state,
  error,
  selectedAgentId,
  onSelect,
}: RosterProps) {
  if (state === "loading") {
    return (
      <p role="status" className="px-3 py-3 text-sm text-muted-foreground">
        {locale.real.loadingAgents}
      </p>
    );
  }

  if (state === "error") {
    return (
      <div role="alert" className="px-3 py-3">
        <p className="text-sm font-medium">{locale.real.rosterError}</p>
        <p className="mt-1 text-sm text-muted-foreground text-break">
          {error ?? locale.real.errorCodes.StoreFailure}
        </p>
      </div>
    );
  }

  if (agents.length === 0) {
    return (
      <div className="px-3 py-3" data-roster="empty">
        <p className="text-sm font-medium">{locale.real.noAgents}</p>
        <p className="mt-1 text-sm text-muted-foreground">
          {locale.real.noAgentsHelp}
        </p>
      </div>
    );
  }

  return (
    <ul className="flex flex-col gap-1" data-roster="list">
      {agents.map((agent) => {
        const active = agent.agentId === selectedAgentId;
        return (
          <li key={agent.agentId}>
            <Button
              type="button"
              variant={active ? "primary" : "ghost"}
              size="lg"
              aria-current={active ? "true" : undefined}
              onClick={() => onSelect(agent.agentId)}
              className="h-auto min-h-11 w-full justify-start px-3 py-2 text-left"
              data-agent-id={agent.agentId}
            >
              <span className="flex min-w-0 flex-1 flex-col items-start gap-0.5">
                <span className="w-full truncate text-sm">{agent.name}</span>
                <span
                  className={cn(
                    "w-full truncate text-xs",
                    active ? "text-primary-foreground/80" : "text-muted-foreground",
                  )}
                >
                  {agent.status} · {agent.provider} · {agent.model}
                </span>
              </span>
            </Button>
          </li>
        );
      })}
    </ul>
  );
}

interface ConversationListProps {
  conversations: ConversationSummary[];
  state: LoadState;
  error: string | null;
  selectedConversationId: string | null;
  creating: boolean;
  onSelect: (conversationId: string) => void;
  onCreate: () => void;
}

export function ConversationList({
  conversations,
  state,
  error,
  selectedConversationId,
  creating,
  onSelect,
  onCreate,
}: ConversationListProps) {
  return (
    <div className="flex min-h-0 flex-1 flex-col" data-conversations="panel">
      <div className="shrink-0 px-3 pb-2">
        <Button
          type="button"
          variant="secondary"
          size="lg"
          className="h-11 w-full justify-center px-3"
          onClick={onCreate}
          disabled={creating}
        >
          {creating ? locale.real.creatingConversation : locale.real.newConversation}
        </Button>
      </div>

      {state === "loading" ? (
        <p role="status" className="px-3 py-3 text-sm text-muted-foreground">
          {locale.real.loadingConversations}
        </p>
      ) : null}

      {state === "error" ? (
        <div role="alert" className="px-3 py-3">
          <p className="text-sm font-medium">{locale.real.conversationsError}</p>
          <p className="mt-1 text-sm text-muted-foreground text-break">
            {error ?? locale.real.errorCodes.StoreFailure}
          </p>
        </div>
      ) : null}

      {state === "ready" && conversations.length === 0 ? (
        <div className="px-3 py-3" data-conversations="empty">
          <p className="text-sm font-medium">{locale.real.noConversations}</p>
          <p className="mt-1 text-sm text-muted-foreground">
            {locale.real.noConversationsHelp}
          </p>
        </div>
      ) : null}

      {conversations.length > 0 ? (
        <ul className="scroll-region flex flex-col gap-1 px-2 pb-2" data-conversations="list">
          {conversations.map((conversation) => {
            const active = conversation.conversationId === selectedConversationId;
            const status =
              conversation.lastTurnStatus === "Failed" ||
              conversation.lastTurnStatus === "Cancelled"
                ? failureText(
                    conversation.lastTurnError,
                    locale.real.activity.interrupted,
                  )
                : null;
            return (
              <li key={conversation.conversationId}>
                <Button
                  type="button"
                  variant={active ? "primary" : "ghost"}
                  size="lg"
                  aria-current={active ? "true" : undefined}
                  onClick={() => onSelect(conversation.conversationId)}
                  className="h-auto min-h-11 w-full justify-start px-3 py-2 text-left"
                  data-conversation-id={conversation.conversationId}
                >
                  <span className="flex min-w-0 flex-1 flex-col items-start gap-0.5">
                    <span className="w-full truncate text-sm">
                      {conversation.title}
                    </span>
                    <span
                      className={cn(
                        "w-full truncate text-xs",
                        active ? "text-primary-foreground/80" : "text-muted-foreground",
                      )}
                    >
                      {conversation.messageCount === 1
                        ? locale.real.messageSingular
                        : locale.real.messagePlural.replace(
                            "{count}",
                            String(conversation.messageCount),
                          )}
                      {status === null ? "" : ` · ${status}`}
                    </span>
                  </span>
                </Button>
              </li>
            );
          })}
        </ul>
      ) : null}
    </div>
  );
}
