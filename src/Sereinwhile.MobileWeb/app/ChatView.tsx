import { useEffect, useRef } from "react";
import { Button } from "@/components/motion/button";
import { PromptInput } from "@/components/agents/prompt-input";
import { cn } from "@/lib/utils";
import type {
  ChatMessage,
  ChatTurn,
  Conversation,
} from "./api";
import type {
  LoadState,
  StreamPhase,
  StreamState,
} from "./useChatWorkspace";
import locale from "../locale.en.json";

const errorCodes = locale.real.errorCodes as Record<string, string>;

const busyPhases: readonly StreamPhase[] = [
  "sending",
  "accepted",
  "authorized",
  "streaming",
  "stopping",
];

export function isBusy(phase: StreamPhase): boolean {
  return busyPhases.includes(phase);
}

export function failureText(code: string | null | undefined, fallback: string): string {
  if (code === null || code === undefined) {
    return fallback;
  }
  return errorCodes[code] ?? locale.real.errorCodes.Unexpected;
}

function activityText(phase: StreamPhase): string | null {
  switch (phase) {
    case "sending":
      return locale.real.activity.sending;
    case "accepted":
      return locale.real.activity.accepted;
    case "authorized":
      return locale.real.activity.authorized;
    case "streaming":
      return locale.real.activity.streaming;
    case "stopping":
      return locale.real.activity.stopping;
    case "completed":
      return locale.real.activity.completed;
    case "cancelled":
      return locale.real.activity.cancelled;
    default:
      return null;
  }
}

function usageLine(
  input: number | null | undefined,
  output: number | null | undefined,
  units: number | null | undefined,
): string | null {
  if (
    input === null ||
    input === undefined ||
    output === null ||
    output === undefined ||
    units === null ||
    units === undefined
  ) {
    return null;
  }
  return locale.real.usageLine
    .replace("{input}", String(input))
    .replace("{output}", String(output))
    .replace("{units}", String(units));
}

function MessageSources({ message }: { message: ChatMessage }) {
  if (message.sources.length === 0) {
    return null;
  }
  return (
    <div className="mt-3 border-t border-border pt-2" data-source-count={message.sources.length}>
      <p className="text-xs font-medium text-muted-foreground">
        {locale.real.sources}
      </p>
      <ul className="mt-1 flex flex-col gap-2">
        {message.sources.map((source) => (
          <li key={source.url} data-source-url={source.url}>
            <p className="text-sm font-medium text-break">{source.title}</p>
            <p className="text-xs text-muted-foreground text-break">
              {source.url}
            </p>
            {source.snippet ? (
              <p className="mt-1 text-xs text-muted-foreground text-break">
                {source.snippet}
              </p>
            ) : null}
          </li>
        ))}
      </ul>
    </div>
  );
}

function MessageItem({ message }: { message: ChatMessage }) {
  const assistant = message.role === "assistant";
  return (
    <li
      className="border-b border-border py-3 first:pt-0 last:border-b-0"
      data-message-role={message.role}
    >
      <p className="text-xs text-muted-foreground">
        {assistant ? locale.real.assistant : locale.real.you}
      </p>
      <p className="mt-1 whitespace-pre-wrap text-sm leading-6 text-break">
        {message.content}
      </p>
      <MessageSources message={message} />
    </li>
  );
}

interface ChatViewProps {
  variant: "mobile" | "desktop";
  conversation: Conversation | null;
  conversationState: LoadState;
  conversationError: string | null;
  pendingUser: ChatMessage | null;
  stream: StreamState;
  restoredDraft: string | undefined;
  draftKey: number;
  lastTurn: ChatTurn | null | undefined;
  canRetry: boolean;
  onSend: (text: string) => void;
  onStop: () => void;
  onRetry: () => void;
}

export function ChatView({
  variant,
  conversation,
  conversationState,
  conversationError,
  pendingUser,
  stream,
  restoredDraft,
  draftKey,
  lastTurn,
  canRetry,
  onSend,
  onStop,
  onRetry,
}: ChatViewProps) {
  const logRef = useRef<HTMLDivElement | null>(null);
  const messages = conversation?.messages ?? [];
  const streamingAssistant =
    (stream.phase === "authorized" || stream.phase === "streaming") &&
    stream.text.length > 0;
  const busy = isBusy(stream.phase);
  const activity = activityText(stream.phase);
  const lastTurnUsage = lastTurn
    ? usageLine(lastTurn.inputTokens, lastTurn.outputTokens, lastTurn.actualUnits)
    : null;
  const liveUsage = stream.usage
    ? usageLine(
        stream.usage.inputTokens,
        stream.usage.outputTokens,
        lastTurn?.actualUnits,
      )
    : null;

  useEffect(() => {
    const node = logRef.current;
    if (node === null) {
      return;
    }
    node.scrollTop = node.scrollHeight;
  }, [messages.length, pendingUser, stream.text, stream.phase]);

  if (conversationState === "loading") {
    return (
      <section aria-label={locale.real.conversation} className="flex min-h-0 flex-1 flex-col">
        <p role="status" className="px-4 py-4 text-sm text-muted-foreground">
          {locale.real.loadingConversation}
        </p>
      </section>
    );
  }

  if (conversationState === "error") {
    return (
      <section aria-label={locale.real.conversation} className="flex min-h-0 flex-1 flex-col">
        <div role="alert" className="px-4 py-4">
          <p className="text-sm font-medium">{locale.real.conversationError}</p>
          <p className="mt-1 text-sm text-muted-foreground text-break">
            {conversationError ?? locale.real.errorCodes.StoreFailure}
          </p>
        </div>
      </section>
    );
  }

  if (conversation === null) {
    return (
      <section aria-label={locale.real.conversation} className="flex min-h-0 flex-1 flex-col">
        <p className="px-4 py-4 text-sm text-muted-foreground">
          {locale.real.selectConversation}
        </p>
      </section>
    );
  }

  const failure = stream.failure;
  const showFailureNote =
    lastTurn !== null &&
    lastTurn !== undefined &&
    (lastTurn.status === "Failed" || lastTurn.status === "Cancelled") &&
    stream.phase !== "failed";

  return (
    <section
      aria-label={locale.real.conversation}
      className="flex min-h-0 flex-1 flex-col"
      data-chat="conversation"
      data-agent-id={conversation.agentId}
      data-conversation-id={conversation.conversationId}
    >
      <div
        ref={logRef}
        role="log"
        aria-label={locale.real.logLabel}
        aria-live="polite"
        className={cn("scroll-region flex-1 px-4", variant === "desktop" ? "py-5" : "py-3")}
        data-chat="messages"
      >
        <div className={cn("flex flex-col gap-4", variant === "desktop" && "max-w-[78ch]")}>
          {messages.length === 0 && pendingUser === null && !streamingAssistant ? (
            <div className="pt-2" data-chat="empty">
              <p className="text-sm font-medium">{locale.real.emptyConversation}</p>
              <p className="mt-1 text-sm text-muted-foreground">
                {locale.real.emptyConversationHelp}
              </p>
            </div>
          ) : (
            <ol className="flex flex-col">
              {messages.map((message) => (
                <MessageItem key={message.messageId} message={message} />
              ))}
              {pendingUser !== null &&
              !messages.some((message) => message.messageId === pendingUser.messageId) ? (
                <MessageItem message={pendingUser} />
              ) : null}
              {streamingAssistant ? (
                <MessageItem
                  message={{
                    messageId: "streaming",
                    role: "assistant",
                    content: stream.text,
                    createdAt: "",
                    sources: stream.sources,
                  }}
                />
              ) : null}
            </ol>
          )}
        </div>
      </div>

      {showFailureNote ? (
        <p
          className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground"
          data-chat="last-turn"
        >
          {failureText(lastTurn?.error, locale.real.activity.interrupted)}
        </p>
      ) : null}

      {failure !== null ? (
        <div role="alert" className="shrink-0 border-t border-border px-4 py-3" data-chat="failure">
          <p className="text-sm font-medium">{failureText(failure.code, failure.message)}</p>
          {failure.reservationRetained ? (
            <p className="mt-1 text-xs text-muted-foreground">
              {locale.real.reservationRetained}
            </p>
          ) : null}
          {restoredDraft !== undefined ? (
            <p className="mt-1 text-xs text-muted-foreground">
              {locale.real.restoredDraft}
            </p>
          ) : null}
          {canRetry ? (
            <Button
              type="button"
              variant="secondary"
              size="lg"
              className="mt-2 h-11 px-4"
              onClick={onRetry}
            >
              {locale.real.retry}
            </Button>
          ) : null}
        </div>
      ) : null}

      {activity !== null ? (
        <p
          role="status"
          className="shrink-0 border-t border-border px-4 py-2 text-sm text-muted-foreground"
          data-chat="activity"
          data-phase={stream.phase}
        >
          {activity}
        </p>
      ) : null}

      {liveUsage !== null ? (
        <p
          className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground"
          data-chat="usage"
        >
          {liveUsage}
        </p>
      ) : lastTurnUsage !== null ? (
        <p
          className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground"
          data-chat="usage"
        >
          {lastTurnUsage}
        </p>
      ) : null}

      <div
        className={cn(
          "shrink-0 border-t border-border px-3 pt-3",
          variant === "mobile" ? "pb-[max(0.75rem,var(--safe-bottom))]" : "pb-4",
        )}
      >
        <PromptInput
          key={draftKey}
          aria-label={locale.real.messageLabel}
          defaultValue={restoredDraft}
          minRows={2}
          maxRows={variant === "mobile" ? 6 : 8}
          loading={busy}
          labels={locale.real.prompt}
          onStop={onStop}
          onSubmit={onSend}
        />
        <p className="mt-1 px-1 text-xs text-muted-foreground">
          {locale.real.composerHint}
        </p>
      </div>
    </section>
  );
}
