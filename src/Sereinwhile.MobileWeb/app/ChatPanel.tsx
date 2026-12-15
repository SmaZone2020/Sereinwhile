import { useState } from "react";
import { Button } from "@/components/motion/button";
import { PromptInput } from "@/components/agents/prompt-input";
import { cn } from "@/lib/utils";
import type { FixtureState } from "./fixtures";
import { fixtureImageDataUrl, longDraft, messagesFor } from "./fixtures";
import { locale } from "./i18n";

interface ChatPanelProps {
  state: FixtureState;
  variant: "mobile" | "desktop";
}

function formatSubmitted(count: number): string {
  return locale.chat.submitted.replace("{count}", String(count));
}

export function ChatPanel({ state, variant }: ChatPanelProps) {
  const [loading, setLoading] = useState(state === "loading");
  const [errorVisible, setErrorVisible] = useState(state === "error");
  const [notice, setNotice] = useState<string | null>(null);
  const messages = messagesFor(state);

  return (
    <section
      aria-label={locale.views.chat}
      className="view-reveal flex min-h-0 flex-1 flex-col"
      data-chat-panel="fixture"
    >
      <div
        role="log"
        aria-label={locale.chat.logLabel}
        aria-live="polite"
        className={cn(
          "scroll-region flex-1 px-4",
          variant === "desktop" ? "py-5" : "py-3",
        )}
      >
        <div
          className={cn(
            "flex flex-col gap-4",
            variant === "desktop" && "max-w-[72ch]",
          )}
        >
          {messages.length === 0 ? (
            <div className="pt-2">
              <p className="text-sm font-medium">{locale.chat.empty}</p>
              <p className="mt-1 text-sm text-muted-foreground">
                {locale.chat.emptyHelp}
              </p>
            </div>
          ) : (
            <ol className="flex flex-col">
              {messages.map((message, index) => (
                <li
                  key={message.id}
                  className="message-reveal border-b border-border py-3 first:pt-0 last:border-b-0"
                >
                  <p className="text-xs text-muted-foreground">
                    {message.role === "user" ? locale.you : locale.appName}
                  </p>
                  {state === "images" && message.role === "user" && index === 0 ? (
                    <img
                      src={fixtureImageDataUrl}
                      alt={locale.fixture}
                      className="shape-small mt-2 block h-auto max-h-40 w-auto max-w-full border border-border"
                      data-fixture-image="true"
                    />
                  ) : null}
                  <p className="mt-1 text-sm leading-6 text-break">
                    {message.body}
                  </p>
                </li>
              ))}
            </ol>
          )}
        </div>
      </div>

      {errorVisible ? (
        <div
          role="alert"
          className="shrink-0 border-t border-border px-4 py-3"
        >
          <div className="border-l-2 border-destructive pl-3">
            <p className="text-sm font-medium">{locale.chat.errorTitle}</p>
            <p className="mt-1 text-sm text-muted-foreground">
              {locale.chat.errorBody}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="lg"
              className="shape-control control-outline mt-2 h-11 px-4"
              onClick={() => {
                setErrorVisible(false);
                setNotice(locale.chat.retried);
              }}
            >
              {locale.chat.retry}
            </Button>
          </div>
        </div>
      ) : null}

      {loading ? (
        <p
          role="status"
          className="shrink-0 border-t border-border px-4 py-2 text-sm text-muted-foreground"
        >
          {locale.chat.loading}
        </p>
      ) : null}

      {notice ? (
        <p
          role="status"
          className="shrink-0 border-t border-border px-4 py-2 text-xs text-muted-foreground"
        >
          {notice}
        </p>
      ) : null}

      <div
        className={cn(
          "shrink-0 border-t border-border px-3 pt-3",
          variant === "mobile"
            ? "pb-[max(0.75rem,var(--safe-bottom))]"
            : "pb-4",
        )}
      >
        <PromptInput
          aria-label={locale.prompt.label}
          defaultValue={state === "long" ? longDraft : undefined}
          className="shape-input composer-surface"
          minRows={2}
          maxRows={variant === "mobile" ? 6 : 8}
          loading={loading}
          labels={locale.prompt}
          onStop={() => {
            setLoading(false);
            setNotice(locale.chat.stopped);
          }}
          onSubmit={(prompt) => {
            setNotice(formatSubmitted(prompt.length));
          }}
        />
      </div>
    </section>
  );
}
