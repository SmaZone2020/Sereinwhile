import { locale } from "./i18n";

export interface SourceReference {
  title: string;
  url: string;
  snippet?: string | null;
}

export interface MessageImage {
  imageId: string;
  mediaType: string;
  byteLength: number;
  /** Client-only data URL used to preview an optimistic turn before acceptance. */
  previewUrl?: string;
}

export interface ChatMessage {
  messageId: string;
  role: "user" | "assistant";
  content: string;
  createdAt: string;
  sources: SourceReference[];
  images: MessageImage[];
}

export interface ChatTurn {
  turnId: string;
  status: string;
  error: string;
  reservationRetained: boolean;
  reservationId?: string | null;
  inputTokens?: number | null;
  outputTokens?: number | null;
  actualUnits?: number | null;
}

export interface Conversation {
  conversationId: string;
  agentId: string;
  title: string;
  createdAt: string;
  updatedAt: string;
  messages: ChatMessage[];
  lastTurn?: ChatTurn | null;
}

export interface ConversationSummary {
  conversationId: string;
  agentId: string;
  title: string;
  createdAt: string;
  updatedAt: string;
  messageCount: number;
  lastTurnStatus?: string | null;
  lastTurnError?: string | null;
}

export interface AgentGrant {
  capability: string;
  operation: string;
  expiresAt: string;
  revoked: boolean;
}

export interface ChatAgent {
  agentId: string;
  name: string;
  status: string;
  provider: string;
  model: string;
  grants: AgentGrant[];
}

export interface Budget {
  category: string;
  limitUnits: number;
  settledActualUnits: number;
  reservedUnits: number;
  availableUnits: number;
  version: number;
}

export interface Usage {
  inputTokens: number;
  outputTokens: number;
  totalTokens: number;
}

export interface ChatCapabilities {
  imageInputEnabled: boolean;
  maxImagesPerMessage: number;
  maxImageBytes: number;
  allowedImageMediaTypes: string[];
  defaultReasoningEffort: string | null;
  effortOptions: string[];
}

export interface SendImageInput {
  mediaType: string;
  base64Data: string;
}

export interface ChatFailure {
  code: string;
  message: string;
  userMessagePersisted: boolean;
  reservationId?: string | null;
  reservationRetained: boolean;
  agentError?: string | null;
  policyError?: string | null;
  providerError?: string | null;
}

export type ChatEvent =
  | { type: "accepted"; userMessage: ChatMessage }
  | { type: "started"; reservationId: string; grantId: string; reservedUnits: number }
  | { type: "delta"; text: string }
  | { type: "source"; source: SourceReference }
  | {
      type: "completed";
      message: ChatMessage;
      usage: Usage;
      actualUnits: number;
      releasedUnits: number;
    }
  | { type: "failed"; failure: ChatFailure };

export class ApiRequestError extends Error {
  readonly status: number;
  readonly code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.name = "ApiRequestError";
    this.status = status;
    this.code = code;
  }
}

function requestFailedText(status: number): string {
  return locale.real.fallback.requestFailedStatus.replace(
    "{status}",
    String(status),
  );
}

async function readError(response: Response): Promise<ApiRequestError> {
  try {
    const body = (await response.json()) as { error?: string; message?: string };
    return new ApiRequestError(
      response.status,
      body.error ?? "HttpError",
      body.message ?? requestFailedText(response.status),
    );
  } catch {
    return new ApiRequestError(
      response.status,
      "HttpError",
      requestFailedText(response.status),
    );
  }
}

async function requestJson<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    ...init,
    headers: {
      accept: "application/json",
      ...(init?.body === undefined ? {} : { "content-type": "application/json" }),
      ...init?.headers,
    },
  });
  if (!response.ok) {
    throw await readError(response);
  }
  return (await response.json()) as T;
}

export async function listAgents(signal?: AbortSignal): Promise<ChatAgent[]> {
  const body = await requestJson<{ agents: ChatAgent[] }>("/api/roster", { signal });
  return body.agents;
}

export async function getChatCapabilities(
  signal?: AbortSignal,
): Promise<ChatCapabilities> {
  return requestJson<ChatCapabilities>("/api/chat/capabilities", { signal });
}

export async function fetchMessageImage(
  conversationId: string,
  messageId: string,
  imageId: string,
  signal?: AbortSignal,
): Promise<Blob> {
  const response = await fetch(
    `/api/conversations/${encodeURIComponent(conversationId)}/messages/${encodeURIComponent(messageId)}/images/${encodeURIComponent(imageId)}`,
    { signal, headers: { accept: "image/*" } },
  );
  if (!response.ok) {
    throw await readError(response);
  }
  return response.blob();
}

export async function listConversations(
  agentId: string,
  signal?: AbortSignal,
): Promise<ConversationSummary[]> {
  return requestJson<ConversationSummary[]>(
    `/api/agents/${encodeURIComponent(agentId)}/conversations`,
    { signal },
  );
}

export async function getConversation(
  conversationId: string,
  signal?: AbortSignal,
): Promise<Conversation> {
  return requestJson<Conversation>(
    `/api/conversations/${encodeURIComponent(conversationId)}`,
    { signal },
  );
}

export async function createConversation(
  agentId: string,
  title?: string,
  signal?: AbortSignal,
): Promise<Conversation> {
  return requestJson<Conversation>(
    `/api/agents/${encodeURIComponent(agentId)}/conversations`,
    {
      method: "POST",
      body: JSON.stringify({
        conversationId: crypto.randomUUID(),
        title: title ?? null,
      }),
      signal,
    },
  );
}

export async function getBudget(
  agentId: string,
  signal?: AbortSignal,
): Promise<Budget | null> {
  const body = await requestJson<{ budget: Budget | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/budget`,
    { signal },
  );
  return body.budget ?? null;
}

export interface SendMessageBody {
  messageId: string;
  text: string;
  idempotencyKey: string;
  images?: SendImageInput[];
  reasoningEffort?: string;
}

export async function streamMessage(
  conversationId: string,
  body: SendMessageBody,
  signal: AbortSignal,
  onEvent: (event: ChatEvent) => void,
): Promise<void> {
  const response = await fetch(
    `/api/conversations/${encodeURIComponent(conversationId)}/messages`,
    {
      method: "POST",
      headers: {
        accept: "text/event-stream",
        "content-type": "application/json",
      },
      body: JSON.stringify(body),
      signal,
    },
  );
  if (!response.ok) {
    throw await readError(response);
  }
  if (response.body === null) {
    throw new ApiRequestError(
      502,
      "StreamUnavailable",
      locale.real.fallback.streamingUnavailable,
    );
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  try {
    for (;;) {
      const { value, done } = await reader.read();
      if (done) {
        break;
      }
      buffer = (buffer + decoder.decode(value, { stream: true })).replace(
        /\r\n/g,
        "\n",
      );
      let boundary = buffer.indexOf("\n\n");
      while (boundary >= 0) {
        const frame = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        dispatchFrame(frame, onEvent);
        boundary = buffer.indexOf("\n\n");
      }
    }
    buffer += decoder.decode();
    if (buffer.trim().length > 0) {
      dispatchFrame(buffer, onEvent);
    }
  } finally {
    reader.releaseLock();
  }
}

function dispatchFrame(frame: string, onEvent: (event: ChatEvent) => void): void {
  const data = frame
    .split("\n")
    .filter((line) => line.startsWith("data:"))
    .map((line) => line.slice(5).trimStart())
    .join("\n");
  if (data.length === 0) {
    return;
  }
  onEvent(JSON.parse(data) as ChatEvent);
}
