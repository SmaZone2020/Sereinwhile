import { Plus } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { cn } from "@/lib/utils";
import type { ChatAgent, ConversationSummary } from "./api";
import type { LoadState } from "./useChatWorkspace";
import { agentStatusLabel, locale } from "./i18n";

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
      <p role="status" className="px-2 py-2 text-xs text-muted-foreground">
        {locale.real.loadingAgents}
      </p>
    );
  }

  if (state === "error") {
    return (
      <div role="alert" className="px-2 py-2">
        <p className="text-xs text-muted-foreground">
          {error ?? locale.real.rosterError}
        </p>
      </div>
    );
  }

  if (agents.length === 0) {
    return (
      <div className="px-2 py-2" data-roster="empty">
        <p className="text-xs text-muted-foreground">{locale.real.noAgents}</p>
      </div>
    );
  }

  return (
    <ul className="flex flex-col gap-0.5" data-roster="list">
      {agents.map((agent) => {
        const active = agent.agentId === selectedAgentId;
        return (
          <li key={agent.agentId}>
            <Button
              type="button"
              variant="ghost"
              size="lg"
              aria-current={active ? "true" : undefined}
              onClick={() => onSelect(agent.agentId)}
              className={cn(
                "shape-control h-11 w-full justify-start gap-2 px-2 py-0 text-left font-normal md:h-9",
                active && "bg-muted",
              )}
              data-agent-id={agent.agentId}
            >
              <span
                aria-hidden="true"
                className={cn(
                  "size-1.5 shrink-0 rounded-full",
                  agent.status === "Available"
                    ? "bg-success"
                    : agent.status === "Paused"
                      ? "bg-warning"
                      : "bg-muted-foreground/40",
                )}
              />
              <span className="truncate text-sm">{agent.name}</span>
              <span className="sr-only">{agentStatusLabel(agent.status)}</span>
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
      <div className="shrink-0 px-1 pb-2">
        <Button
          type="button"
          variant="secondary"
          size="lg"
          className="shape-control control-outline h-11 w-full justify-start gap-2 px-2 font-normal md:h-9"
          onClick={onCreate}
          disabled={creating}
        >
          <Plus aria-hidden="true" className="size-4" />
          {creating ? locale.real.creatingConversation : locale.real.newConversation}
        </Button>
      </div>

      {state === "loading" ? (
        <p role="status" className="px-2 py-2 text-xs text-muted-foreground">
          {locale.real.loadingConversations}
        </p>
      ) : null}

      {state === "error" ? (
        <div role="alert" className="px-2 py-2">
          <p className="text-xs text-muted-foreground">
            {error ?? locale.real.conversationsError}
          </p>
        </div>
      ) : null}

      {state === "ready" && conversations.length === 0 ? (
        <div className="px-2 py-2" data-conversations="empty">
          <p className="text-xs text-muted-foreground">
            {locale.real.noConversations}
          </p>
        </div>
      ) : null}

      {conversations.length > 0 ? (
        <ul
          className="scroll-region flex min-h-0 flex-col gap-0.5 px-1 pb-2"
          data-conversations="list"
        >
          {conversations.map((conversation) => {
            const active = conversation.conversationId === selectedConversationId;
            return (
              <li key={conversation.conversationId}>
                <Button
                  type="button"
                  variant="ghost"
                  size="lg"
                  aria-label={locale.real.conversationChatLabel.replace(
                    "{title}",
                    conversation.title,
                  )}
                  aria-current={active ? "true" : undefined}
                  onClick={() => onSelect(conversation.conversationId)}
                  className={cn(
                    "shape-control h-11 w-full justify-start px-2 py-0 text-left font-normal md:h-9",
                    active && "bg-muted",
                  )}
                  data-conversation-id={conversation.conversationId}
                >
                  <span className="w-full truncate text-sm">
                    {conversation.title}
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
