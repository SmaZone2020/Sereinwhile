import { useCallback, useEffect, useRef, useState } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import {
  ApiRequestError,
  listInbox,
  markInboxRead,
  type ChatAgent,
  type InboxItem,
} from "./api";
import { CommunicationPanel } from "./CommunicationPanel";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";

const ERROR_TABLE = locale.inbox.errors as unknown as Record<string, string>;

interface InboxViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

function kindLabel(kind: string): string {
  const table = locale.inbox.kinds as Record<string, string>;
  return table[kind] ?? kind;
}

function statusLabel(status: string): string {
  const table = locale.inbox.statuses as Record<string, string>;
  return table[status] ?? status;
}

export function InboxView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: InboxViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="inbox"
      title={locale.inbox.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <div
            key={agent.agentId}
            className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]"
          >
            <InboxPanel agent={agent} layout={layout} />
            <CommunicationPanel agent={agent} layout={layout} />
          </div>
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function InboxPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [items, setItems] = useState<InboxItem[]>([]);
  const [loadError, setLoadError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [readingId, setReadingId] = useState<string | null>(null);
  const [itemError, setItemError] = useState<{
    messageId: string;
    message: string;
  } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const epoch = useRef(0);

  const loadInbox = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const current = ++epoch.current;
      setState("loading");
      setLoadError(null);
      setItemError(null);
      try {
        const loaded = await listInbox(agentId, signal);
        if (current !== epoch.current || signal?.aborted) {
          return;
        }
        setItems(loaded);
        setState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          current !== epoch.current
        ) {
          return;
        }
        setState("error");
        setLoadError({
          message: errorMessageFor(error, ERROR_TABLE, locale.inbox.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadInbox(controller.signal);
    return () => {
      epoch.current += 1;
      controller.abort();
    };
  }, [loadInbox]);

  const refresh = () => {
    if (state === "loading") {
      return;
    }
    setNotice(null);
    void loadInbox();
  };

  const markRead = async (item: InboxItem) => {
    if (readingId !== null || item.status !== "Delivered") {
      return;
    }
    setReadingId(item.messageId);
    setItemError(null);
    setNotice(null);
    try {
      const updated = await markInboxRead(agentId, item.messageId);
      setItems((current) =>
        current.map((entry) =>
          entry.messageId === updated.messageId ? updated : entry,
        ),
      );
      setNotice(locale.inbox.markedReadNotice);
    } catch (error) {
      setItemError({
        messageId: item.messageId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
      if (
        error instanceof ApiRequestError &&
        (error.code === "NotFound" || error.code === "NotDelivered")
      ) {
        void loadInbox();
      }
    } finally {
      setReadingId(null);
    }
  };

  return (
    <div className="flex min-w-0 flex-col gap-4" data-inbox="view">
      <div className="flex justify-end">
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={state === "loading"}
          onClick={refresh}
          className="shape-control control-outline h-11"
          data-inbox="refresh"
        >
          {state === "loading" ? locale.inbox.refreshing : locale.inbox.refresh}
        </Button>
      </div>

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-inbox="panel"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.inbox.title}
          </CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          {notice !== null ? (
            <p role="status" className="text-sm text-success" data-inbox="notice">
              {notice}
            </p>
          ) : null}

          {state === "loading" ? (
            <p
              role="status"
              className="text-sm text-muted-foreground"
              data-inbox="loading"
            >
              {locale.inbox.loading}
            </p>
          ) : null}

          {state === "error" ? (
            <div
              role="alert"
              className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
              data-inbox="error"
              data-error-kind={loadError?.offline ? "network" : "http"}
            >
              <p className="text-sm text-destructive">
                {loadError?.message ?? locale.inbox.loadError}
              </p>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="shape-control control-outline h-11"
                onClick={refresh}
                data-inbox-action="retry"
              >
                {locale.boot.retry}
              </Button>
            </div>
          ) : null}

          {state === "ready" && items.length === 0 ? (
            <div className="flex flex-col gap-1 py-1" data-inbox="empty">
              <p className="text-sm font-medium">{locale.inbox.emptyTitle}</p>
              <p className="text-sm text-muted-foreground">
                {locale.inbox.emptyBody}
              </p>
            </div>
          ) : null}

          {state === "ready" && items.length > 0 ? (
            <ul className="flex flex-col" data-inbox="list">
              {items.map((item) => {
                const busy = readingId === item.messageId;
                const error =
                  itemError?.messageId === item.messageId
                    ? itemError.message
                    : null;
                const receipt = item.receipt ?? null;
                return (
                  <li
                    key={item.messageId}
                    className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                    data-inbox="item"
                    data-message-id={item.messageId}
                    data-inbox-status={item.status}
                    data-inbox-kind={item.kind}
                  >
                    <div className="flex min-w-0 flex-col gap-1.5">
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                        <span data-inbox="kind">{kindLabel(item.kind)}</span>
                        <span data-inbox="status">
                          {statusLabel(item.status)}
                        </span>
                        {item.topic != null && item.topic.length > 0 ? (
                          <span className="text-break" data-inbox="topic">
                            {item.topic}
                          </span>
                        ) : null}
                      </div>
                      <span
                        className="text-break text-sm font-medium"
                        data-inbox="title"
                      >
                        {item.title}
                      </span>
                      <p
                        className="text-break text-sm text-muted-foreground"
                        data-inbox="body"
                      >
                        {item.body}
                      </p>
                    </div>

                    <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.inbox.evidenceLabel}
                        </dt>
                        <dd className="text-break" data-inbox="evidence">
                          {item.evidenceRefs.length > 0
                            ? item.evidenceRefs.join(", ")
                            : locale.inbox.evidenceNone}
                        </dd>
                      </div>
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.inbox.createdLabel}
                        </dt>
                        <dd className="text-break" data-inbox="created">
                          {formatDateTime(item.createdAt)}
                        </dd>
                      </div>
                      {item.expiresAt != null ? (
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.inbox.expiresLabel}
                          </dt>
                          <dd className="text-break" data-inbox="expires">
                            {formatDateTime(item.expiresAt)}
                          </dd>
                        </div>
                      ) : null}
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.inbox.updatedLabel}
                        </dt>
                        <dd className="text-break" data-inbox="updated">
                          {formatDateTime(item.updatedAt)}
                        </dd>
                      </div>
                      {item.reason != null && item.reason.length > 0 ? (
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.inbox.reasonLabel}
                          </dt>
                          <dd className="text-break" data-inbox="reason">
                            {item.reason}
                          </dd>
                        </div>
                      ) : null}
                      <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                        <dt className="text-muted-foreground">
                          {locale.inbox.receiptLabel}
                        </dt>
                        {receipt === null ? (
                          <dd
                            className="text-break text-muted-foreground"
                            data-inbox="receipt"
                          >
                            {locale.inbox.receiptNone}
                          </dd>
                        ) : (
                          <dd className="text-break" data-inbox="receipt">
                            <span className="block">
                              {locale.inbox.receiptMeta
                                .replace("{channel}", receipt.channel)
                                .replace("{policyVersion}", receipt.policyVersion)
                                .replace(
                                  "{status}",
                                  statusLabel(receipt.status),
                                )}
                            </span>
                            <span className="block text-muted-foreground">
                              {locale.inbox.receiptDetail
                                .replace(
                                  "{attempts}",
                                  String(receipt.attempts),
                                )
                                .replace("{at}", formatDateTime(receipt.at))
                                .replace(
                                  "{reason}",
                                  receipt.reason != null &&
                                    receipt.reason.length > 0
                                    ? locale.inbox.receiptReason.replace(
                                        "{reason}",
                                        receipt.reason,
                                      )
                                    : "",
                                )}
                            </span>
                          </dd>
                        )}
                      </div>
                    </dl>

                    {error !== null ? (
                      <p
                        role="alert"
                        className="text-sm text-destructive"
                        data-inbox="item-error"
                      >
                        {error}
                      </p>
                    ) : null}

                    {item.status === "Delivered" ? (
                      <div>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={readingId !== null}
                          onClick={() => {
                            void markRead(item);
                          }}
                          className="shape-control control-outline h-11"
                          data-inbox-action="mark-read"
                          data-message-id={item.messageId}
                        >
                          {busy
                            ? locale.inbox.markingRead
                            : locale.inbox.markRead}
                        </Button>
                      </div>
                    ) : null}
                  </li>
                );
              })}
            </ul>
          ) : null}
        </CardContent>
      </Card>
    </div>
  );
}
