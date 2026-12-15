import { useEffect, useRef } from "react";
import { Button } from "@/components/motion/button";
import { PromptInput } from "@/components/agents/prompt-input";
import { cn } from "@/lib/utils";
import type { ChatMessage, ChatTurn, Conversation } from "./api";
import type { LoadState, StreamPhase, StreamState } from "./useChatWorkspace";
import { locale } from "./i18n";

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

function MessageSources({ message }: { message: ChatMessage }) {
  if (message.sources.length === 0) {
    return null;
  }
  return (
    <ul
      className="mt-2 flex flex-wrap gap-x-3 gap-y-1"
      data-source-count={message.sources.length}
    >
      {message.sources.map((source) => (
        <li key={source.url} data-source-url={source.url}>
          <a
            href={source.url}
            target="_blank"
            rel="noreferrer"
            className="text-xs text-muted-foreground underline decoration-border underline-offset-4 transition-colors hover:text-foreground"
            title={source.snippet ?? source.title}
          >
            {source.title}
          </a>
          <span className="sr-only">{source.url}</span>
        </li>
      ))}
    </ul>
  );
}

function MessageItem({
  message,
  agentName,
}: {
  message: ChatMessage;
  agentName: string;
}) {
  const assistant = message.role === "assistant";
  if (!assistant) {
    return (
      <li className="message-reveal flex justify-end" data-message-role={message.role}>
        <div className="shape-message max-w-[min(85%,42rem)] bg-muted px-4 py-2.5">
          <p className="whitespace-pre-wrap text-[15px] leading-7 text-break">
            {message.content}
          </p>
        </div>
      </li>
    );
  }

  return (
    <li
      className="message-reveal flex gap-3"
      data-message-role={message.role}
    >
      <span
        aria-hidden="true"
        className="shape-control mt-0.5 flex size-7 shrink-0 items-center justify-center bg-muted text-[11px] font-medium text-muted-foreground"
      >
        {agentName.slice(0, 1).toUpperCase()}
      </span>
      <div className="min-w-0 max-w-[min(85%,48rem)]">
        <p className="mb-1 text-xs font-medium text-muted-foreground">
          {agentName}
        </p>
        <p className="whitespace-pre-wrap text-[15px] leading-7 text-break">
          {message.content}
        </p>
        <MessageSources message={message} />
      </div>
    </li>
  );
}

interface ChatViewProps {
  variant: "mobile" | "desktop";
  agentName: string;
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
  agentName,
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
  const failure = stream.failure;

  useEffect(() => {
    const node = logRef.current;
    if (node === null) {
      return;
    }
    node.scrollTop = node.scrollHeight;
  }, [messages.length, pendingUser, stream.text, stream.phase]);

  if (conversationState === "loading") {
    return (
      <section aria-label={locale.real.conversation} className="view-reveal flex min-h-0 flex-1 flex-col">
        <p role="status" className="px-4 py-4 text-sm text-muted-foreground">
          {locale.real.loadingConversation}
        </p>
      </section>
    );
  }

  if (conversationState === "error") {
    return (
      <section aria-label={locale.real.conversation} className="view-reveal flex min-h-0 flex-1 flex-col">
        <div role="alert" className="px-4 py-4">
          <p className="text-sm text-muted-foreground">
            {conversationError ?? locale.real.conversationError}
          </p>
        </div>
      </section>
    );
  }

  if (conversation === null) {
    return (
      <section aria-label={locale.real.conversation} className="view-reveal flex min-h-0 flex-1 flex-col">
        <p className="px-4 py-4 text-sm text-muted-foreground">
          {locale.real.selectConversation}
        </p>
      </section>
    );
  }

  return (
    <section
      aria-label={locale.real.conversation}
      className="view-reveal flex min-h-0 flex-1 flex-col"
      data-chat="conversation"
      data-agent-id={conversation.agentId}
      data-conversation-id={conversation.conversationId}
    >
      <div
        ref={logRef}
        role="log"
        aria-label={locale.real.logLabel}
        aria-live="polite"
        className="scroll-region flex-1 px-4 sm:px-6"
        data-chat="messages"
      >
        <div className="mx-auto flex min-h-full w-full max-w-3xl flex-col gap-6 py-8">
          {messages.length === 0 && pendingUser === null && !streamingAssistant ? (
            <div className="flex flex-1 flex-col items-center justify-center pb-16 text-center" data-chat="empty">
              <h2 className="font-heading text-3xl tracking-tight">
                {locale.real.emptyConversation}
              </h2>
              <p className="mt-2 text-sm text-muted-foreground">
                {agentName}
              </p>
            </div>
          ) : (
            <ol className="flex flex-col gap-6">
              {messages.map((message) => (
                <MessageItem
                  key={message.messageId}
                  message={message}
                  agentName={agentName}
                />
              ))}
              {pendingUser !== null &&
              !messages.some((message) => message.messageId === pendingUser.messageId) ? (
                <MessageItem message={pendingUser} agentName={agentName} />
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
                  agentName={agentName}
                />
              ) : null}
            </ol>
          )}

          {busy && !streamingAssistant ? (
            <div className="flex items-center gap-2 text-sm text-muted-foreground" aria-hidden="true">
              <span className="status-pulse size-1.5 rounded-full bg-muted-foreground" />
              <span className="status-pulse size-1.5 rounded-full bg-muted-foreground" />
              <span className="status-pulse size-1.5 rounded-full bg-muted-foreground" />
            </div>
          ) : null}
        </div>
      </div>

      {activity !== null ? (
        <p
          role="status"
          className="sr-only"
          data-chat="activity"
          data-phase={stream.phase}
        >
          {activity}
        </p>
      ) : null}

      {failure !== null ? (
        <div role="alert" className="view-reveal mx-auto w-full max-w-3xl px-4 pb-2 sm:px-6" data-chat="failure">
          <p className="text-sm text-destructive">
            {failureText(failure.code, failure.message)}
          </p>
          {canRetry ? (
            <Button
              type="button"
              variant="secondary"
              size="lg"
              className="shape-control control-outline mt-2 h-8 px-3 text-xs"
              onClick={onRetry}
            >
              {locale.real.retry}
            </Button>
          ) : null}
        </div>
      ) : null}

      <div
        className={cn(
          "shrink-0 px-3 pt-2 sm:px-6",
          variant === "mobile" ? "pb-[max(0.75rem,var(--safe-bottom))]" : "pb-5",
        )}
      >
        <div className="mx-auto w-full max-w-3xl">
          <PromptInput
            key={draftKey}
            aria-label={locale.real.messageLabel}
            className="shape-input composer-surface"
            defaultValue={restoredDraft}
            minRows={1}
            maxRows={variant === "mobile" ? 6 : 10}
            loading={busy}
            labels={locale.real.prompt}
            onStop={onStop}
            onSubmit={onSend}
          />
        </div>
      </div>
    </section>
  );
}
