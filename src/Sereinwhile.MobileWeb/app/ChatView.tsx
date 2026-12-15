import {
  type ChangeEvent,
  useEffect,
  useRef,
  useState,
} from "react";
import {
  ArrowChevronDown,
  Paperclip,
  Sliders,
  Xmark,
} from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { PromptInput } from "@/components/agents/prompt-input";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/motion/dropdown-menu";
import { cn } from "@/lib/utils";
import {
  ApiRequestError,
  fetchMessageImage,
  type ChatCapabilities,
  type ChatMessage,
  type ChatTurn,
  type Conversation,
  type MessageImage,
  type SendImageInput,
} from "./api";
import type { LoadState, StreamPhase, StreamState } from "./useChatWorkspace";
import type { SendOptions } from "./useChatWorkspace";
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

function isAbortError(error: unknown): boolean {
  return error instanceof DOMException
    ? error.name === "AbortError"
    : error instanceof Error && error.name === "AbortError";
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

function effortLabel(effort: string): string {
  const values = locale.real.effort.values as Record<string, string>;
  return values[effort] ?? effort;
}

function formatMegabytes(bytes: number): string {
  return String(Number((bytes / 1_000_000).toFixed(1)));
}

function readFileAsDataUrl(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      if (typeof reader.result === "string") {
        resolve(reader.result);
      } else {
        reject(new Error("Unexpected file reader result."));
      }
    };
    reader.onerror = () => reject(reader.error ?? new Error("File read failed."));
    reader.readAsDataURL(file);
  });
}

function MessageImageView({
  conversationId,
  messageId,
  image,
}: {
  conversationId: string;
  messageId: string;
  image: MessageImage;
}) {
  const previewUrl = image.previewUrl;
  const [state, setState] = useState<"loading" | "ready" | "error">(
    previewUrl ? "ready" : "loading",
  );
  const [url, setUrl] = useState<string | null>(previewUrl ?? null);
  const [errorCode, setErrorCode] = useState<string | null>(null);

  useEffect(() => {
    if (previewUrl) {
      setUrl(previewUrl);
      setState("ready");
      setErrorCode(null);
      return undefined;
    }
    const controller = new AbortController();
    let objectUrl: string | null = null;
    setState("loading");
    setUrl(null);
    setErrorCode(null);
    fetchMessageImage(conversationId, messageId, image.imageId, controller.signal)
      .then((blob) => {
        if (controller.signal.aborted) {
          return;
        }
        objectUrl = URL.createObjectURL(blob);
        setUrl(objectUrl);
        setState("ready");
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }
        setErrorCode(error instanceof ApiRequestError ? error.code : "Unexpected");
        setState("error");
      });
    return () => {
      controller.abort();
      if (objectUrl !== null) {
        URL.revokeObjectURL(objectUrl);
      }
    };
  }, [conversationId, messageId, image.imageId, previewUrl]);

  if (state === "ready" && url !== null) {
    return (
      <img
        src={url}
        alt={locale.real.images.attachedAlt.replace("{type}", image.mediaType)}
        className="shape-small block h-auto max-h-64 min-h-16 w-auto max-w-full justify-self-start bg-background object-contain"
        data-message-image={image.imageId}
        data-image-state="ready"
      />
    );
  }

  if (state === "error") {
    return (
      <span
        role="img"
        aria-label={locale.real.images.unavailable}
        className="shape-small flex min-h-16 items-center px-3 text-xs text-muted-foreground"
        data-message-image={image.imageId}
        data-image-state="error"
        data-image-error={errorCode ?? "Unexpected"}
      >
        {locale.real.images.unavailable}
      </span>
    );
  }

  return (
    <span
      role="status"
      className="shape-small flex min-h-16 items-center px-3 text-xs text-muted-foreground"
      data-message-image={image.imageId}
      data-image-state="loading"
    >
      {locale.real.images.loading}
    </span>
  );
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
  conversationId,
}: {
  message: ChatMessage;
  agentName: string;
  conversationId: string;
}) {
  const assistant = message.role === "assistant";
  const images = message.images ?? [];
  if (!assistant) {
    return (
      <li className="message-reveal flex justify-end" data-message-role={message.role}>
        <div className="shape-message min-w-0 max-w-[min(85%,42rem)] bg-muted px-4 py-2.5">
          {images.length > 0 ? (
            <div
              className={cn(
                "mb-2 grid gap-1.5",
                images.length > 1 && "grid-cols-2",
              )}
              data-message-images={images.length}
            >
              {images.map((image) => (
                <MessageImageView
                  key={image.imageId}
                  conversationId={conversationId}
                  messageId={message.messageId}
                  image={image}
                />
              ))}
            </div>
          ) : null}
          {message.content.length > 0 ? (
            <p className="whitespace-pre-wrap text-[15px] leading-7 text-break">
              {message.content}
            </p>
          ) : null}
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

function EffortSelector({
  options,
  value,
  disabled,
  mobile,
  onChange,
}: {
  options: string[];
  value: string | null;
  disabled: boolean;
  mobile: boolean;
  onChange: (value: string) => void;
}) {
  if (options.length === 0 || value === null) {
    return null;
  }
  const label = effortLabel(value);
  return (
    <DropdownMenu>
      <DropdownMenuTrigger disabled={disabled}>
        <Button
          type="button"
          variant="ghost"
          size="sm"
          disabled={disabled}
          aria-label={locale.real.effort.triggerLabel.replace("{effort}", label)}
          className={cn(
            "shape-control shrink-0 gap-1 text-xs text-muted-foreground",
            mobile ? "min-h-11 px-3" : "h-8 px-2",
          )}
          data-chat="effort-trigger"
          data-effort={value}
        >
          <Sliders aria-hidden="true" className="size-3.5 shrink-0" />
          <span className="truncate">{label}</span>
          <ArrowChevronDown aria-hidden="true" className="size-3 shrink-0" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent
        side="top"
        align="start"
        sideOffset={8}
        className="shape-card w-40"
      >
        <DropdownMenuLabel>{locale.real.effort.menuLabel}</DropdownMenuLabel>
        <DropdownMenuRadioGroup
          value={value}
          onValueChange={onChange}
          className="flex flex-col gap-0.5"
        >
          {options.map((option) => (
            <DropdownMenuRadioItem
              key={option}
              value={option}
              closeOnSelect
              textValue={effortLabel(option)}
            >
              <span className="min-w-0 truncate">{effortLabel(option)}</span>
            </DropdownMenuRadioItem>
          ))}
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

interface AttachedImage {
  localId: string;
  name: string;
  mediaType: string;
  base64Data: string;
  dataUrl: string;
  byteLength: number;
}

interface ChatViewProps {
  variant: "mobile" | "desktop";
  mobileBottomInset?: "safe" | "nav";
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
  capabilities: ChatCapabilities | null;
  onSend: (text: string, options?: SendOptions) => void;
  onStop: () => void;
  onRetry: () => void;
}

export function ChatView({
  variant,
  mobileBottomInset = "safe",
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
  capabilities,
  onSend,
  onStop,
  onRetry,
}: ChatViewProps) {
  const logRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const [attachments, setAttachments] = useState<AttachedImage[]>([]);
  const [imageError, setImageError] = useState<string | null>(null);
  const [readingImages, setReadingImages] = useState(false);
  const [effort, setEffort] = useState<string | null>(null);
  const messages = conversation?.messages ?? [];
  const streamingAssistant =
    (stream.phase === "authorized" || stream.phase === "streaming") &&
    stream.text.length > 0;
  const busy = isBusy(stream.phase);
  const activity = activityText(stream.phase);
  const failure = stream.failure;
  const effortOptions = capabilities?.effortOptions ?? [];
  const imageInputEnabled = capabilities?.imageInputEnabled === true;

  useEffect(() => {
    if (capabilities === null) {
      setEffort(null);
      return;
    }
    const options = capabilities.effortOptions;
    if (options.length === 0) {
      setEffort(null);
      return;
    }
    setEffort((current) => {
      if (current !== null && options.includes(current)) {
        return current;
      }
      const preferred = capabilities.defaultReasoningEffort;
      if (preferred !== null && options.includes(preferred)) {
        return preferred;
      }
      return options[0];
    });
  }, [capabilities]);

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

  const removeAttachment = (localId: string) => {
    setAttachments((current) => current.filter((item) => item.localId !== localId));
    setImageError(null);
  };

  const handleFilesSelected = async (event: ChangeEvent<HTMLInputElement>) => {
    const input = event.currentTarget;
    const files = Array.from(input.files ?? []);
    input.value = "";
    const caps = capabilities;
    if (caps === null || !caps.imageInputEnabled || files.length === 0) {
      return;
    }

    setImageError(null);
    setReadingImages(true);
    let nextError: string | null = null;
    const accepted: AttachedImage[] = [];
    let count = attachments.length;
    try {
      for (const file of files) {
        const mediaType = file.type.trim().toLowerCase();
        if (!caps.allowedImageMediaTypes.includes(mediaType)) {
          nextError ??= locale.real.images.unsupportedType.replace(
            "{type}",
            file.type || locale.real.images.unknownType,
          );
          continue;
        }
        if (file.size <= 0 || file.size > caps.maxImageBytes) {
          nextError ??= locale.real.images.tooLarge.replace(
            "{maxMb}",
            formatMegabytes(caps.maxImageBytes),
          );
          continue;
        }
        if (count >= caps.maxImagesPerMessage) {
          nextError ??= locale.real.images.tooMany.replace(
            "{max}",
            String(caps.maxImagesPerMessage),
          );
          continue;
        }
        try {
          const dataUrl = await readFileAsDataUrl(file);
          const separator = dataUrl.indexOf(",");
          const base64Data = separator >= 0 ? dataUrl.slice(separator + 1) : "";
          if (separator < 0 || base64Data.length === 0) {
            nextError ??= locale.real.images.readFailed;
            continue;
          }
          accepted.push({
            localId: crypto.randomUUID(),
            name: file.name || mediaType,
            mediaType,
            base64Data,
            dataUrl,
            byteLength: file.size,
          });
          count += 1;
        } catch {
          nextError ??= locale.real.images.readFailed;
        }
      }
    } finally {
      setReadingImages(false);
    }
    if (accepted.length > 0) {
      setAttachments((current) =>
        [...current, ...accepted].slice(0, caps.maxImagesPerMessage),
      );
    }
    if (nextError !== null) {
      setImageError(nextError);
    }
  };

  const handleSubmit = (text: string) => {
    const images: SendImageInput[] = attachments.map((item) => ({
      mediaType: item.mediaType,
      base64Data: item.base64Data,
    }));
    const selectedEffort = effortOptions.length > 0 ? effort : null;
    onSend(text, {
      images: images.length > 0 ? images : undefined,
      reasoningEffort: selectedEffort,
    });
    setAttachments([]);
    setImageError(null);
  };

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
        aria-busy={busy}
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
                  conversationId={conversation.conversationId}
                />
              ))}
              {pendingUser !== null &&
              !messages.some((message) => message.messageId === pendingUser.messageId) ? (
                <MessageItem
                  message={pendingUser}
                  agentName={agentName}
                  conversationId={conversation.conversationId}
                />
              ) : null}
              {streamingAssistant ? (
                <MessageItem
                  message={{
                    messageId: "streaming",
                    role: "assistant",
                    content: stream.text,
                    createdAt: "",
                    sources: stream.sources,
                    images: [],
                  }}
                  agentName={agentName}
                  conversationId={conversation.conversationId}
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
              className="shape-control control-outline mt-2 h-11 px-3 text-xs"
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
          variant === "mobile"
            ? mobileBottomInset === "nav"
              ? "pb-3"
              : "pb-[max(0.75rem,var(--safe-bottom))]"
            : "pb-5",
        )}
      >
        <div className="mx-auto w-full max-w-3xl">
          {attachments.length > 0 || imageError !== null ? (
            <div className="mb-2 flex flex-col gap-2">
              {attachments.length > 0 ? (
                <ul
                  aria-label={locale.real.images.attachedLabel}
                  className="flex flex-wrap gap-2"
                  data-chat="attachments"
                >
                  {attachments.map((attachment) => (
                    <li
                      key={attachment.localId}
                      className="shape-small flex min-w-0 items-center gap-2 border border-border bg-muted p-1.5 pr-1"
                      data-attachment-id={attachment.localId}
                    >
                      <img
                        src={attachment.dataUrl}
                        alt={locale.real.images.previewAlt.replace("{name}", attachment.name)}
                        className="shape-small size-10 shrink-0 object-cover"
                      />
                      <span className="max-w-32 truncate text-xs text-muted-foreground">
                        {attachment.name}
                      </span>
                      <Button
                        type="button"
                        variant="ghost"
                        size="icon"
                        aria-label={locale.real.images.remove.replace("{name}", attachment.name)}
                        className={cn(
                          "shape-control shrink-0",
                          variant === "mobile" ? "size-11" : "size-8",
                        )}
                        onClick={() => removeAttachment(attachment.localId)}
                      >
                        <Xmark aria-hidden="true" className="size-3.5" />
                      </Button>
                    </li>
                  ))}
                </ul>
              ) : null}
              {imageError !== null ? (
                <p
                  role="alert"
                  className="text-xs text-destructive"
                  data-chat="image-error"
                >
                  {imageError}
                </p>
              ) : null}
            </div>
          ) : null}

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
            onSubmit={handleSubmit}
            leadingAction={
              imageInputEnabled || effortOptions.length > 0 ? (
                <>
                  {imageInputEnabled ? (
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon"
                      aria-label={locale.real.images.attach}
                      className={cn(
                        "shape-control shrink-0 text-muted-foreground",
                        variant === "mobile" ? "size-11" : "size-8",
                      )}
                      disabled={busy || readingImages}
                      onClick={() => fileInputRef.current?.click()}
                      data-chat="attach-image"
                    >
                      <Paperclip aria-hidden="true" className="size-4" />
                    </Button>
                  ) : null}
                  <EffortSelector
                    options={effortOptions}
                    value={effort}
                    disabled={busy}
                    mobile={variant === "mobile"}
                    onChange={setEffort}
                  />
                </>
              ) : undefined
            }
          />
          {imageInputEnabled ? (
            <input
              ref={fileInputRef}
              type="file"
              className="hidden"
              accept={(capabilities?.allowedImageMediaTypes ?? []).join(",")}
              multiple
              aria-hidden="true"
              tabIndex={-1}
              onChange={(event) => {
                void handleFilesSelected(event);
              }}
              data-chat="image-input"
            />
          ) : null}
        </div>
      </div>
    </section>
  );
}
