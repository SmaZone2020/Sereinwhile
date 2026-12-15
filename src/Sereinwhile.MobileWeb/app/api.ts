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

export const UNAUTHORIZED_EVENT = "sereinwhile:unauthorized";

export class ApiRequestError extends Error {
  readonly status: number;
  readonly code: string;
  readonly retryAfterSeconds: number | null;

  constructor(
    status: number,
    code: string,
    message: string,
    retryAfterSeconds: number | null = null,
  ) {
    super(message);
    this.name = "ApiRequestError";
    this.status = status;
    this.code = code;
    this.retryAfterSeconds = retryAfterSeconds;
  }
}

function requestFailedText(status: number): string {
  return locale.real.fallback.requestFailedStatus.replace(
    "{status}",
    String(status),
  );
}

function retryAfterFrom(response: Response): number | null {
  const header = response.headers.get("retry-after");
  if (header === null || !/^\d+$/.test(header.trim())) {
    return null;
  }
  return Number(header.trim());
}

async function readError(response: Response): Promise<ApiRequestError> {
  const retryAfterSeconds = retryAfterFrom(response);
  try {
    const body = (await response.json()) as { error?: string; message?: string };
    return new ApiRequestError(
      response.status,
      body.error ?? "HttpError",
      body.message ?? requestFailedText(response.status),
      retryAfterSeconds,
    );
  } catch {
    return new ApiRequestError(
      response.status,
      "HttpError",
      requestFailedText(response.status),
      retryAfterSeconds,
    );
  }
}

interface RequestOptions {
  notifyUnauthorized?: boolean;
}

async function requestJson<T>(
  path: string,
  init?: RequestInit,
  options?: RequestOptions,
): Promise<T> {
  const response = await fetch(path, {
    credentials: "same-origin",
    ...init,
    headers: {
      accept: "application/json",
      ...(init?.body === undefined ? {} : { "content-type": "application/json" }),
      ...init?.headers,
    },
  });
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401 && options?.notifyUnauthorized !== false) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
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
    { signal, credentials: "same-origin", headers: { accept: "image/*" } },
  );
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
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
      credentials: "same-origin",
      headers: {
        accept: "text/event-stream",
        "content-type": "application/json",
      },
      body: JSON.stringify(body),
      signal,
    },
  );
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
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

export interface ProviderReadiness {
  configured: boolean;
  routeValid: boolean;
  secretAvailable: boolean;
  ready: boolean;
  provider?: string | null;
  model?: string | null;
  guidanceKey: string;
  guidance: string;
}

export interface SetupStatus {
  setupRequired: boolean;
  ownerConfigured: boolean;
  existingWorkspace: boolean;
  existingAgents: boolean;
  authMode: string;
  provider: ProviderReadiness;
}

export interface AuthSession {
  authenticated: boolean;
  authMode: string;
  authMethod?: string | null;
  ownerConfigured: boolean;
  setupRequired: boolean;
}

export interface FirstAgent {
  agentId: string;
  name: string;
  status: string;
  provider: string;
  model: string;
  budgetLimitUnits: number;
  grants: AgentGrant[];
}

export interface ManagementGrant {
  grantId: string;
  capability: string;
  operation: string;
  purpose: string;
  scope: string;
  approvalMode: string;
  expiresAt: string;
  revoked: boolean;
}

export interface ManagementBudgetAllocation {
  category: string;
  limitUnits: number;
}

export interface ManagementAgent {
  agentId: string;
  name: string;
  status: string;
  version: number;
  policyVersion: number;
  provider: string;
  model: string;
  createdAt: string;
  updatedAt: string;
  grants: ManagementGrant[];
  budgets: ManagementBudgetAllocation[];
  budget?: Budget | null;
  wasIdempotent?: boolean | null;
}

export interface ManagementAuditEvent {
  auditId: string;
  agentId?: string | null;
  occurredAt: string;
  category: string;
  action: string;
  targetKind?: string | null;
  targetId?: string | null;
  resourcePrefix?: string | null;
  toolClass?: string | null;
  outcome: string;
  errorCode?: string | null;
}

export interface ManagementAuditList {
  events: ManagementAuditEvent[];
  nextCursor?: string | null;
}

export interface LoopConfigItem {
  enabled: boolean;
  intervalSeconds?: number | null;
}

export interface OperationsStats {
  outbox: {
    pending: number;
    processed: number;
    receipts: number;
    effects: number;
  };
  inbox: {
    total: number;
    queued: number;
    deferred: number;
    delivered: number;
    read: number;
    suppressed: number;
  };
  cognition: {
    agents: number;
    events: number;
    commits: number;
  };
  loops: {
    dreaming: LoopConfigItem;
    cognitive: LoopConfigItem;
    radar: LoopConfigItem;
    worldWatch: LoopConfigItem;
  };
}

export async function getSetupStatus(signal?: AbortSignal): Promise<SetupStatus> {
  return requestJson<SetupStatus>("/api/setup/status", { signal });
}

export async function completeSetup(
  setupCode: string,
  credential: string,
  signal?: AbortSignal,
): Promise<AuthSession> {
  return requestJson<AuthSession>(
    "/api/setup/complete",
    {
      method: "POST",
      body: JSON.stringify({ setupCode, credential }),
      signal,
    },
    { notifyUnauthorized: false },
  );
}

export async function login(
  credential: string,
  signal?: AbortSignal,
): Promise<AuthSession> {
  return requestJson<AuthSession>(
    "/api/auth/login",
    {
      method: "POST",
      body: JSON.stringify({ credential }),
      signal,
    },
    { notifyUnauthorized: false },
  );
}

export async function getAuthMe(signal?: AbortSignal): Promise<AuthSession> {
  return requestJson<AuthSession>(
    "/api/auth/me",
    { signal },
    { notifyUnauthorized: false },
  );
}

export async function logout(): Promise<void> {
  const response = await fetch("/api/auth/logout", {
    method: "POST",
    credentials: "same-origin",
    headers: { accept: "application/json" },
  });
  if (!response.ok) {
    throw await readError(response);
  }
}

export async function createFirstAgent(
  name: string,
  budgetLimitUnits: number,
  signal?: AbortSignal,
): Promise<FirstAgent> {
  return requestJson<FirstAgent>(
    "/api/setup/agent",
    {
      method: "POST",
      body: JSON.stringify({ name, budgetLimitUnits }),
      signal,
    },
    { notifyUnauthorized: false },
  );
}

export async function listManagementAgents(
  signal?: AbortSignal,
): Promise<ManagementAgent[]> {
  const body = await requestJson<{ agents: ManagementAgent[] }>(
    "/api/management/agents",
    { signal },
  );
  return body.agents;
}

export async function getManagementAgent(
  agentId: string,
  signal?: AbortSignal,
): Promise<ManagementAgent> {
  return requestJson<ManagementAgent>(
    `/api/management/agents/${encodeURIComponent(agentId)}`,
    { signal },
  );
}

export async function createManagementAgent(
  input: { commandId: string; name: string; budgetLimitUnits: number },
  signal?: AbortSignal,
): Promise<ManagementAgent> {
  return requestJson<ManagementAgent>("/api/management/agents", {
    method: "POST",
    body: JSON.stringify(input),
    signal,
  });
}

export async function configureManagementAgentModel(
  agentId: string,
  input: { commandId: string; expectedVersion: number },
  signal?: AbortSignal,
): Promise<ManagementAgent> {
  return requestJson<ManagementAgent>(
    `/api/management/agents/${encodeURIComponent(agentId)}/model`,
    {
      method: "PUT",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export async function changeManagementAgentStatus(
  agentId: string,
  action: "pause" | "resume" | "revoke",
  input: { commandId: string; expectedVersion: number },
  signal?: AbortSignal,
): Promise<ManagementAgent> {
  return requestJson<ManagementAgent>(
    `/api/management/agents/${encodeURIComponent(agentId)}/${action}`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export async function getManagementAudit(
  limit = 20,
  signal?: AbortSignal,
): Promise<ManagementAuditList> {
  return requestJson<ManagementAuditList>(
    `/api/management/audit?limit=${encodeURIComponent(String(limit))}`,
    { signal },
  );
}

export async function getManagementStats(
  signal?: AbortSignal,
): Promise<OperationsStats> {
  return requestJson<OperationsStats>("/api/management/stats", { signal });
}

async function requestEmpty(
  path: string,
  init: RequestInit & { body?: string },
  signal?: AbortSignal,
): Promise<void> {
  const response = await fetch(path, {
    credentials: "same-origin",
    ...init,
    signal,
    headers: {
      accept: "application/json",
      ...(init.body === undefined ? {} : { "content-type": "application/json" }),
      ...init.headers,
    },
  });
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
  }
}

export interface MemorySource {
  sourceId: string;
  kind: string;
  reference: string;
  observedAt: string;
  confidence: number;
}

export interface MemoryFact {
  memoryId: string;
  subject: string;
  predicate: string;
  value: string;
  validFrom: string;
  validUntil?: string | null;
  source: MemorySource;
  status: string;
  excludedUntil?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
  derivedFrom: string[];
}

export interface MemoryHit {
  fact: MemoryFact;
  score: number;
  matchedTerms: string[];
}

export interface MemoryRecall {
  hits: MemoryHit[];
  considered: number;
}

export interface MemoryWrite {
  fact?: MemoryFact | null;
  conflict?: MemoryFact | null;
}

export interface RememberMemoryInput {
  subject: string;
  predicate: string;
  value: string;
  validUntil?: string;
  sourceId: string;
  sourceKind: string;
  sourceReference: string;
  confidence: number;
}

export type RememberMemoryResult =
  | { kind: "saved"; fact: MemoryFact }
  | { kind: "conflict"; conflict: MemoryFact | null; fact: MemoryFact | null };

export interface MemoryRecallQuery {
  query?: string;
  subject?: string;
  predicate?: string;
  limit?: number;
}

export async function recallMemory(
  agentId: string,
  query: MemoryRecallQuery,
  signal?: AbortSignal,
): Promise<MemoryRecall> {
  const parameters = new URLSearchParams();
  if (query.query?.trim()) {
    parameters.set("query", query.query.trim());
  }
  if (query.subject?.trim()) {
    parameters.set("subject", query.subject.trim());
  }
  if (query.predicate?.trim()) {
    parameters.set("predicate", query.predicate.trim());
  }
  if (query.limit !== undefined) {
    parameters.set("limit", String(query.limit));
  }
  const suffix = parameters.size > 0 ? `?${parameters.toString()}` : "";
  return requestJson<MemoryRecall>(
    `/api/agents/${encodeURIComponent(agentId)}/memory${suffix}`,
    { signal },
  );
}

export async function rememberMemory(
  agentId: string,
  input: RememberMemoryInput,
  signal?: AbortSignal,
): Promise<RememberMemoryResult> {
  const response = await fetch(
    `/api/agents/${encodeURIComponent(agentId)}/memory`,
    {
      method: "POST",
      credentials: "same-origin",
      headers: {
        accept: "application/json",
        "content-type": "application/json",
      },
      body: JSON.stringify(input),
      signal,
    },
  );
  if (response.status === 409) {
    const text = await response.text();
    let parsed: unknown = null;
    try {
      parsed = JSON.parse(text);
    } catch {
      parsed = null;
    }
    if (
      parsed !== null &&
      typeof parsed === "object" &&
      !("error" in parsed) &&
      ("fact" in parsed || "conflict" in parsed)
    ) {
      const body = parsed as MemoryWrite;
      return {
        kind: "conflict",
        conflict: body.conflict ?? null,
        fact: body.fact ?? null,
      };
    }
    const errorBody = parsed as { error?: string; message?: string } | null;
    throw new ApiRequestError(
      409,
      errorBody?.error ?? "HttpError",
      errorBody?.message ?? requestFailedText(409),
      retryAfterFrom(response),
    );
  }
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
  }
  const body = (await response.json()) as MemoryWrite;
  if (!body.fact) {
    throw new ApiRequestError(502, "Unexpected", locale.real.fallback.requestFailed);
  }
  return { kind: "saved", fact: body.fact };
}

export async function excludeMemory(
  agentId: string,
  memoryId: string,
  until: string,
  signal?: AbortSignal,
): Promise<void> {
  await requestEmpty(
    `/api/agents/${encodeURIComponent(agentId)}/memory/${encodeURIComponent(memoryId)}/exclude`,
    { method: "POST", body: JSON.stringify({ until }) },
    signal,
  );
}

export async function supersedeMemory(
  agentId: string,
  memoryId: string,
  signal?: AbortSignal,
): Promise<void> {
  await requestEmpty(
    `/api/agents/${encodeURIComponent(agentId)}/memory/${encodeURIComponent(memoryId)}/supersede`,
    { method: "POST" },
    signal,
  );
}

export async function deleteMemory(
  agentId: string,
  memoryId: string,
  signal?: AbortSignal,
): Promise<void> {
  await requestEmpty(
    `/api/agents/${encodeURIComponent(agentId)}/memory/${encodeURIComponent(memoryId)}/delete`,
    { method: "POST" },
    signal,
  );
}

export interface MemoryCandidate {
  candidateId: string;
  cycleId: string;
  subject: string;
  predicate: string;
  value: string;
  confidence: number;
  status: string;
  sourceConversationId: string;
  sourceUserMessageId: string;
  sourceAssistantMessageId: string;
  modelProvider: string;
  modelId: string;
  createdAt: string;
  reviewedAt?: string | null;
  reviewedBy?: string | null;
  committedMemoryId?: string | null;
}

export async function listMemoryCandidates(
  agentId: string,
  status: "Pending" | "Accepted" | "Rejected" | "All" = "Pending",
  limit = 50,
  signal?: AbortSignal,
): Promise<MemoryCandidate[]> {
  const parameters = new URLSearchParams();
  if (status !== "Pending") {
    parameters.set("status", status);
  }
  if (limit !== 50) {
    parameters.set("limit", String(limit));
  }
  const suffix = parameters.size > 0 ? `?${parameters.toString()}` : "";
  const body = await requestJson<{ candidates: MemoryCandidate[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/memory/candidates${suffix}`,
    { signal },
  );
  return body.candidates ?? [];
}

export async function acceptMemoryCandidate(
  agentId: string,
  candidateId: string,
  signal?: AbortSignal,
): Promise<MemoryCandidate> {
  return requestJson<MemoryCandidate>(
    `/api/agents/${encodeURIComponent(agentId)}/memory/candidates/${encodeURIComponent(candidateId)}/accept`,
    { method: "POST", signal },
  );
}

export async function rejectMemoryCandidate(
  agentId: string,
  candidateId: string,
  signal?: AbortSignal,
): Promise<MemoryCandidate> {
  return requestJson<MemoryCandidate>(
    `/api/agents/${encodeURIComponent(agentId)}/memory/candidates/${encodeURIComponent(candidateId)}/reject`,
    { method: "POST", signal },
  );
}

export async function deleteMemoryCandidate(
  agentId: string,
  candidateId: string,
  signal?: AbortSignal,
): Promise<void> {
  await requestEmpty(
    `/api/agents/${encodeURIComponent(agentId)}/memory/candidates/${encodeURIComponent(candidateId)}`,
    { method: "DELETE" },
    signal,
  );
}

export interface Persona {
  personaId: string;
  name: string;
  tone: string;
  instructions: string[];
  requestedPermissions: string[];
  activatedAt: string;
  version: number;
}

export interface SetPersonaInput {
  personaId?: string;
  name: string;
  tone: string;
  instructions: string[];
  requestedPermissions: string[];
}

export async function getPersona(
  agentId: string,
  signal?: AbortSignal,
): Promise<Persona | null> {
  const body = await requestJson<{ persona?: Persona | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/profile/persona`,
    { signal },
  );
  return body.persona ?? null;
}

export async function setPersona(
  agentId: string,
  input: SetPersonaInput,
  signal?: AbortSignal,
): Promise<Persona> {
  return requestJson<Persona>(
    `/api/agents/${encodeURIComponent(agentId)}/profile/persona`,
    {
      method: "PUT",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export interface ProfileFact {
  key: string;
  value: string;
  source: string;
  updatedAt: string;
  version: number;
}

export async function listProfileFacts(
  agentId: string,
  signal?: AbortSignal,
): Promise<ProfileFact[]> {
  const body = await requestJson<{ facts: ProfileFact[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/profile/facts`,
    { signal },
  );
  return body.facts ?? [];
}

export async function setProfileFact(
  agentId: string,
  key: string,
  input: { value: string; source: string },
  signal?: AbortSignal,
): Promise<ProfileFact> {
  return requestJson<ProfileFact>(
    `/api/agents/${encodeURIComponent(agentId)}/profile/facts/${encodeURIComponent(key)}`,
    {
      method: "PUT",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export interface CognitiveCommit {
  proposalId: string;
  action: string;
  scope: string;
  expectedOutcome: string;
  version: number;
  committedAt: string;
}

export interface CognitiveStatus {
  version: number;
  focus?: string | null;
  pendingReflections: number;
  updatedAt: string;
  committed?: CognitiveCommit | null;
}

export async function getCognition(
  agentId: string,
  signal?: AbortSignal,
): Promise<CognitiveStatus> {
  return requestJson<CognitiveStatus>(
    `/api/agents/${encodeURIComponent(agentId)}/cognition`,
    { signal },
  );
}

export interface AutonomySettings {
  dreaming: boolean;
  cognitive: boolean;
  modelCognition: boolean;
  radar: boolean;
  worldWatch: boolean;
  toolCalling: boolean;
  memoryExtraction: boolean;
}

export interface ModelCognitionPrerequisites {
  providerRouteReady: boolean;
  modelGrantActive: boolean;
  budgetAllocated: boolean;
  ready: boolean;
}

export interface AgentAutonomy {
  agentId: string;
  status: string;
  version: number;
  settings: AutonomySettings;
  updatedAt?: string | null;
  modelCognitionPrerequisites: ModelCognitionPrerequisites;
}

export async function getAgentAutonomy(
  agentId: string,
  signal?: AbortSignal,
): Promise<AgentAutonomy> {
  return requestJson<AgentAutonomy>(
    `/api/agents/${encodeURIComponent(agentId)}/autonomy`,
    { signal },
  );
}

export async function updateAgentAutonomy(
  agentId: string,
  input: { expectedVersion: number; settings: AutonomySettings },
  signal?: AbortSignal,
): Promise<AgentAutonomy> {
  return requestJson<AgentAutonomy>(
    `/api/agents/${encodeURIComponent(agentId)}/autonomy`,
    {
      method: "PUT",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export interface TaskStep {
  stepId: string;
  description: string;
}

export interface TaskCheckpoint {
  stepId: string;
  output: string;
  at: string;
}

export interface ToolScope {
  toolName: string;
  resource: string;
  class: string;
}

export interface ToolApproval {
  approvalId: string;
  taskId: string;
  scope: ToolScope;
  reason: string;
  createdAt: string;
  expiresAt: string;
  state: string;
  decidedBy?: string | null;
  decidedAt?: string | null;
}

export interface TaskDetail {
  taskId: string;
  title: string;
  state: string;
  steps: TaskStep[];
  nextStepIndex: number;
  checkpoints: TaskCheckpoint[];
  deadline: string;
  maxCheckpoints: number;
  approvals: ToolApproval[];
  version: number;
  updatedAt: string;
  expired: boolean;
}

export interface TaskMutationResponse {
  task?: {
    taskId: string;
    state: string;
    nextStepIndex: number;
    checkpoints: TaskCheckpoint[];
    updatedAt: string;
  } | null;
  approval?: ToolApproval | null;
}

export async function listTasks(
  agentId: string,
  signal?: AbortSignal,
): Promise<TaskDetail[]> {
  const body = await requestJson<{ tasks: TaskDetail[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks`,
    { signal },
  );
  return body.tasks ?? [];
}

export async function getTaskDetail(
  agentId: string,
  taskId: string,
  signal?: AbortSignal,
): Promise<TaskDetail> {
  const body = await requestJson<{ task?: TaskDetail | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}`,
    { signal },
  );
  if (!body.task) {
    throw new ApiRequestError(404, "NotFound", locale.tasks.errors.NotFound);
  }
  return body.task;
}

export interface CreateTaskInput {
  title: string;
  steps: TaskStep[];
  deadline: string;
  maxCheckpoints: number;
}

export async function createTask(
  agentId: string,
  input: CreateTaskInput,
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export async function startTask(
  agentId: string,
  taskId: string,
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/start`,
    { method: "POST", signal },
  );
}

export async function cancelTask(
  agentId: string,
  taskId: string,
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/cancel`,
    { method: "POST", signal },
  );
}

export async function checkpointTask(
  agentId: string,
  taskId: string,
  input: { stepId: string; output: string },
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/checkpoint`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export interface RequestToolApprovalInput {
  toolName: string;
  resource: string;
  class: string;
  reason: string;
  lifetimeSeconds?: number;
}

export async function requestToolApproval(
  agentId: string,
  taskId: string,
  input: RequestToolApprovalInput,
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/approvals`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export async function decideToolApproval(
  agentId: string,
  taskId: string,
  approvalId: string,
  decision: "Approved" | "Rejected" | "Revoked",
  signal?: AbortSignal,
): Promise<TaskMutationResponse> {
  return requestJson<TaskMutationResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/approvals/${encodeURIComponent(approvalId)}/decision`,
    {
      method: "POST",
      body: JSON.stringify({ decision }),
      signal,
    },
  );
}

export interface ToolGrant {
  grantId: string;
  toolName: string;
  resourcePrefix: string;
  class: string;
  issuedAt: string;
  expiresAt: string;
  revokedAt?: string | null;
  version: number;
}

export async function listToolGrants(
  agentId: string,
  signal?: AbortSignal,
): Promise<ToolGrant[]> {
  const body = await requestJson<{ grants: ToolGrant[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/tool-grants`,
    { signal },
  );
  return body.grants ?? [];
}

export interface IssueToolGrantInput {
  toolName: string;
  resourcePrefix: string;
  class: string;
  expiresAt?: string;
  expiresInSeconds?: number;
}

export async function issueToolGrant(
  agentId: string,
  input: IssueToolGrantInput,
  signal?: AbortSignal,
): Promise<ToolGrant> {
  const body = await requestJson<{ grant?: ToolGrant | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/tool-grants`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
  if (!body.grant) {
    throw new ApiRequestError(502, "Unexpected", locale.tools.errors.Unknown);
  }
  return body.grant;
}

export async function revokeToolGrant(
  agentId: string,
  grantId: string,
  signal?: AbortSignal,
): Promise<ToolGrant> {
  const body = await requestJson<{ grant?: ToolGrant | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/tool-grants/${encodeURIComponent(grantId)}/revoke`,
    { method: "POST", signal },
  );
  if (!body.grant) {
    throw new ApiRequestError(502, "Unexpected", locale.tools.errors.Unknown);
  }
  return body.grant;
}

export interface McpToolDescriptor {
  toolName: string;
  serverId: string;
  rawName: string;
}

export interface SkillSummary {
  name: string;
  description: string;
  sha256: string;
  hasScripts: boolean;
}

export interface SkillDetail extends SkillSummary {
  body: string;
}

export interface ToolCatalog {
  mcpTools: McpToolDescriptor[];
  skills: SkillSummary[];
}

export async function getToolCatalog(
  signal?: AbortSignal,
): Promise<ToolCatalog> {
  const body = await requestJson<ToolCatalog>("/api/tools", { signal });
  return {
    mcpTools: body.mcpTools ?? [],
    skills: body.skills ?? [],
  };
}

export async function getSkillDetail(
  name: string,
  signal?: AbortSignal,
): Promise<SkillDetail> {
  return requestJson<SkillDetail>(
    `/api/skills/${encodeURIComponent(name)}`,
    { signal },
  );
}

export interface ToolExecutionContent {
  type: string;
  text?: string | null;
}

export interface ToolExecution {
  toolName: string;
  isError: boolean;
  content: ToolExecutionContent[];
}

export interface ExecuteTaskToolInput {
  toolName: string;
  resource: string;
  class: string;
  approvalId?: string;
  arguments?: Record<string, unknown>;
}

export async function executeTaskTool(
  agentId: string,
  taskId: string,
  input: ExecuteTaskToolInput,
  signal?: AbortSignal,
): Promise<ToolExecution> {
  return requestJson<ToolExecution>(
    `/api/agents/${encodeURIComponent(agentId)}/tasks/${encodeURIComponent(taskId)}/tools/execute`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
}

export interface InboxReceipt {
  channel: string;
  policyVersion: string;
  status: string;
  at: string;
  attempts: number;
  reason?: string | null;
}

export interface InboxItem {
  messageId: string;
  kind: string;
  title: string;
  body: string;
  evidenceRefs: string[];
  topic?: string | null;
  createdAt: string;
  expiresAt?: string | null;
  status: string;
  reason?: string | null;
  updatedAt: string;
  receipt?: InboxReceipt | null;
}

export async function listInbox(
  agentId: string,
  signal?: AbortSignal,
): Promise<InboxItem[]> {
  const body = await requestJson<{ items: InboxItem[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/inbox`,
    { signal },
  );
  return body.items ?? [];
}

export async function markInboxRead(
  agentId: string,
  messageId: string,
  signal?: AbortSignal,
): Promise<InboxItem> {
  return requestJson<InboxItem>(
    `/api/agents/${encodeURIComponent(agentId)}/inbox/${encodeURIComponent(messageId)}/read`,
    { method: "POST", signal },
  );
}

export interface RadarTopic {
  topicId: string;
  question: string;
  allowedSourceClasses: string[];
  allowedSourceIds: string[];
  searchTerms: string[];
  maxSources: number;
  maxDiscoveries: number;
  deadline: string;
  minConfidence: number;
  optedIn: boolean;
  expiresAt?: string | null;
  lastExploredAt?: string | null;
  version: number;
}

export interface RadarSource {
  sourceId: string;
  sourceClass: string;
  host: string;
}

export interface RadarDiscovery {
  discoveryId: string;
  topicId: string;
  url: string;
  title: string;
  contentHash: string;
  publishedAt: string;
  observedAt: string;
  confidence: number;
  sourceClass: string;
}

export interface CreateRadarTopicInput {
  topicId?: string;
  question: string;
  allowedSourceClasses: string[];
  allowedSourceIds?: string[];
  searchTerms?: string[];
  maxSources: number;
  maxDiscoveries: number;
  deadline: string;
  minConfidence?: number;
  optedIn: boolean;
  expiresAt?: string;
}

export interface UpdateRadarTopicInput extends CreateRadarTopicInput {
  expectedVersion: number;
}

export async function listRadarSources(
  agentId: string,
  signal?: AbortSignal,
): Promise<RadarSource[]> {
  const body = await requestJson<{ sources: RadarSource[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/sources`,
    { signal },
  );
  return body.sources ?? [];
}

export async function updateRadarTopic(
  agentId: string,
  topicId: string,
  input: UpdateRadarTopicInput,
  signal?: AbortSignal,
): Promise<RadarTopic> {
  const body = await requestJson<{ topic?: RadarTopic | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/topics/${encodeURIComponent(topicId)}`,
    {
      method: "PUT",
      body: JSON.stringify(input),
      signal,
    },
  );
  if (!body.topic) {
    throw new ApiRequestError(502, "Unexpected", locale.radar.errors.Unknown);
  }
  return body.topic;
}

export async function listRadarTopics(
  agentId: string,
  signal?: AbortSignal,
): Promise<RadarTopic[]> {
  const body = await requestJson<{ topics: RadarTopic[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/topics`,
    { signal },
  );
  return body.topics ?? [];
}

export async function createRadarTopic(
  agentId: string,
  input: CreateRadarTopicInput,
  signal?: AbortSignal,
): Promise<RadarTopic> {
  const body = await requestJson<{ topic?: RadarTopic | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/topics`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
  if (!body.topic) {
    throw new ApiRequestError(502, "Unexpected", locale.radar.errors.Unknown);
  }
  return body.topic;
}

export async function setRadarOptIn(
  agentId: string,
  topicId: string,
  optedIn: boolean,
  expectedVersion?: number,
  signal?: AbortSignal,
): Promise<RadarTopic> {
  const body = await requestJson<{ topic?: RadarTopic | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/topics/${encodeURIComponent(topicId)}/opted-in`,
    {
      method: "POST",
      body: JSON.stringify(
        expectedVersion === undefined
          ? { optedIn }
          : { optedIn, expectedVersion },
      ),
      signal,
    },
  );
  if (!body.topic) {
    throw new ApiRequestError(502, "Unexpected", locale.radar.errors.Unknown);
  }
  return body.topic;
}

export async function listRadarDiscoveries(
  agentId: string,
  topicId: string,
  signal?: AbortSignal,
): Promise<RadarDiscovery[]> {
  const body = await requestJson<{ discoveries: RadarDiscovery[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/radar/discoveries?topicId=${encodeURIComponent(topicId)}`,
    { signal },
  );
  return body.discoveries ?? [];
}

export interface WorldSource {
  kind: string;
  reference: string;
  contentHash: string;
  observedAt: string;
}

export interface WorldClaim {
  claimId: string;
  projectId: string;
  subject: string;
  predicate: string;
  value: string;
  validFrom: string;
  validUntil?: string | null;
  source: WorldSource;
  status: string;
  derivedFrom: string[];
  version: number;
  createdAt: string;
}

export interface RememberWorldClaimInput {
  claimId?: string;
  projectId: string;
  subject: string;
  predicate: string;
  value: string;
  validFrom?: string;
  validUntil?: string;
  sourceKind: string;
  sourceReference: string;
  sourceHash: string;
  sourceObservedAt?: string;
  derivedFrom?: string[];
}

export type RememberWorldClaimResult =
  | { kind: "saved"; claim: WorldClaim }
  | { kind: "conflict"; conflict: WorldClaim }
  | { kind: "duplicate"; existing: WorldClaim };

export async function listWorldProjects(
  agentId: string,
  signal?: AbortSignal,
): Promise<string[]> {
  const body = await requestJson<{ projects: string[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/world/projects`,
    { signal },
  );
  return body.projects ?? [];
}

export async function recallWorldClaims(
  agentId: string,
  query: {
    projectId: string;
    subject?: string;
    predicate?: string;
    at?: string;
  },
  signal?: AbortSignal,
): Promise<WorldClaim[]> {
  const parameters = new URLSearchParams();
  parameters.set("projectId", query.projectId);
  if (query.subject?.trim()) {
    parameters.set("subject", query.subject.trim());
  }
  if (query.predicate?.trim()) {
    parameters.set("predicate", query.predicate.trim());
  }
  if (query.at?.trim()) {
    parameters.set("at", query.at.trim());
  }
  const body = await requestJson<{ claims: WorldClaim[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/world/claims?${parameters.toString()}`,
    { signal },
  );
  return body.claims ?? [];
}

export async function rememberWorldClaim(
  agentId: string,
  input: RememberWorldClaimInput,
  signal?: AbortSignal,
): Promise<RememberWorldClaimResult> {
  const response = await fetch(
    `/api/agents/${encodeURIComponent(agentId)}/world/claims`,
    {
      method: "POST",
      credentials: "same-origin",
      headers: {
        accept: "application/json",
        "content-type": "application/json",
      },
      body: JSON.stringify(input),
      signal,
    },
  );
  if (response.status === 409) {
    const text = await response.text();
    let parsed: unknown = null;
    try {
      parsed = JSON.parse(text);
    } catch {
      parsed = null;
    }
    if (
      parsed !== null &&
      typeof parsed === "object" &&
      !("error" in parsed)
    ) {
      const body = parsed as { claim?: WorldClaim | null; conflict?: WorldClaim | null };
      if (body.conflict) {
        return { kind: "conflict", conflict: body.conflict };
      }
      if (body.claim) {
        return { kind: "duplicate", existing: body.claim };
      }
    }
    const errorBody = parsed as { error?: string; message?: string } | null;
    throw new ApiRequestError(
      409,
      errorBody?.error ?? "HttpError",
      errorBody?.message ?? requestFailedText(409),
      retryAfterFrom(response),
    );
  }
  if (!response.ok) {
    const error = await readError(response);
    if (response.status === 401) {
      window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
    }
    throw error;
  }
  const body = (await response.json()) as { claim?: WorldClaim | null };
  if (!body.claim) {
    throw new ApiRequestError(502, "Unexpected", locale.world.errors.Unknown);
  }
  return { kind: "saved", claim: body.claim };
}

export async function getWorldClaim(
  agentId: string,
  claimId: string,
  projectId: string,
  signal?: AbortSignal,
): Promise<WorldClaim> {
  const body = await requestJson<WorldClaim>(
    `/api/agents/${encodeURIComponent(agentId)}/world/claims/${encodeURIComponent(claimId)}?projectId=${encodeURIComponent(projectId)}`,
    { signal },
  );
  return body;
}

export async function supersedeWorldClaim(
  agentId: string,
  claimId: string,
  projectId: string,
  signal?: AbortSignal,
): Promise<WorldClaim> {
  const body = await requestJson<{ claim?: WorldClaim | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/world/claims/${encodeURIComponent(claimId)}/supersede`,
    {
      method: "POST",
      body: JSON.stringify({ projectId }),
      signal,
    },
  );
  if (!body.claim) {
    throw new ApiRequestError(502, "Unexpected", locale.world.errors.Unknown);
  }
  return body.claim;
}

export async function deleteWorldClaim(
  agentId: string,
  claimId: string,
  projectId: string,
  signal?: AbortSignal,
): Promise<void> {
  await requestEmpty(
    `/api/agents/${encodeURIComponent(agentId)}/world/claims/${encodeURIComponent(claimId)}/delete`,
    { method: "POST", body: JSON.stringify({ projectId }) },
    signal,
  );
}

export interface EvolutionProposal {
  proposalId: string;
  kind: string;
  title: string;
  rationale: string;
  sourceHash: string;
  state: string;
  reviewer?: string | null;
  updatedAt: string;
  version: number;
}

export interface LabExperiment {
  experimentId: string;
  proposalId: string;
  hypothesis: string;
  metrics: string;
  state: string;
  updatedAt: string;
}

export interface EvolutionResponse {
  proposal?: EvolutionProposal | null;
  experiment?: LabExperiment | null;
}

export async function listEvolutionProposals(
  agentId: string,
  signal?: AbortSignal,
): Promise<EvolutionProposal[]> {
  const body = await requestJson<{ proposals: EvolutionProposal[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals`,
    { signal },
  );
  return body.proposals ?? [];
}

export async function getEvolutionProposal(
  agentId: string,
  proposalId: string,
  signal?: AbortSignal,
): Promise<EvolutionProposal> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals/${encodeURIComponent(proposalId)}`,
    { signal },
  );
  if (!body.proposal) {
    throw new ApiRequestError(404, "NotFound", locale.evolution.errors.NotFound);
  }
  return body.proposal;
}

export async function createEvolutionProposal(
  agentId: string,
  input: { proposalId?: string; kind: string; title: string; rationale: string; sourceHash: string },
  signal?: AbortSignal,
): Promise<EvolutionProposal> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
  if (!body.proposal) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.proposal;
}

export async function reviewEvolutionProposal(
  agentId: string,
  proposalId: string,
  approve: boolean,
  signal?: AbortSignal,
): Promise<EvolutionProposal> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals/${encodeURIComponent(proposalId)}/review`,
    {
      method: "POST",
      body: JSON.stringify({ approve }),
      signal,
    },
  );
  if (!body.proposal) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.proposal;
}

export async function revokeEvolutionProposal(
  agentId: string,
  proposalId: string,
  signal?: AbortSignal,
): Promise<EvolutionProposal> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals/${encodeURIComponent(proposalId)}/revoke`,
    { method: "POST", signal },
  );
  if (!body.proposal) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.proposal;
}

export async function startLabExperiment(
  agentId: string,
  proposalId: string,
  input: { experimentId?: string; hypothesis: string },
  signal?: AbortSignal,
): Promise<LabExperiment> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/proposals/${encodeURIComponent(proposalId)}/experiments`,
    {
      method: "POST",
      body: JSON.stringify(input),
      signal,
    },
  );
  if (!body.experiment) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.experiment;
}

export async function listLabExperiments(
  agentId: string,
  signal?: AbortSignal,
): Promise<LabExperiment[]> {
  const body = await requestJson<{ experiments: LabExperiment[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/experiments`,
    { signal },
  );
  return body.experiments ?? [];
}

export async function getLabExperiment(
  agentId: string,
  experimentId: string,
  signal?: AbortSignal,
): Promise<LabExperiment> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/experiments/${encodeURIComponent(experimentId)}`,
    { signal },
  );
  if (!body.experiment) {
    throw new ApiRequestError(404, "NotFound", locale.evolution.errors.NotFound);
  }
  return body.experiment;
}

export async function completeLabExperiment(
  agentId: string,
  experimentId: string,
  metrics: string,
  signal?: AbortSignal,
): Promise<LabExperiment> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/experiments/${encodeURIComponent(experimentId)}/complete`,
    {
      method: "POST",
      body: JSON.stringify({ metrics }),
      signal,
    },
  );
  if (!body.experiment) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.experiment;
}

export async function abortLabExperiment(
  agentId: string,
  experimentId: string,
  signal?: AbortSignal,
): Promise<LabExperiment> {
  const body = await requestJson<EvolutionResponse>(
    `/api/agents/${encodeURIComponent(agentId)}/evolution/experiments/${encodeURIComponent(experimentId)}/abort`,
    { method: "POST", signal },
  );
  if (!body.experiment) {
    throw new ApiRequestError(502, "Unexpected", locale.evolution.errors.Unknown);
  }
  return body.experiment;
}

export interface PluginRecord {
  pluginId: string;
  version: string;
  name: string;
  description: string;
  publisher: string;
  protocolVersion: string;
  capabilities: string[];
  permissions: string[];
  entrypoint?: string | null;
  license: string;
  manifestHash: string;
  status: string;
  revision: number;
  reviewedAt?: string | null;
  reviewedBy?: string | null;
  createdAt: string;
  updatedAt: string;
  runtimeExecution: string;
  codeLoaded: boolean;
}

export interface RegisterPluginInput {
  pluginId: string;
  version: string;
  name: string;
  description: string;
  publisher: string;
  protocolVersion: string;
  capabilities: string[];
  permissions: string[];
  entrypoint?: string | null;
  license: string;
}

export async function listPlugins(signal?: AbortSignal): Promise<PluginRecord[]> {
  const body = await requestJson<{ plugins: PluginRecord[] }>("/api/plugins?limit=100", { signal });
  return body.plugins ?? [];
}

export async function registerPlugin(input: RegisterPluginInput, signal?: AbortSignal): Promise<PluginRecord> {
  const body = await requestJson<{ plugin?: PluginRecord | null }>("/api/plugins", {
    method: "POST",
    body: JSON.stringify(input),
    signal,
  });
  if (!body.plugin) {
    throw new ApiRequestError(502, "Unexpected", locale.plugins.errors.Unknown);
  }
  return body.plugin;
}

export async function reviewPlugin(pluginId: string, version: string, approve: boolean, signal?: AbortSignal): Promise<PluginRecord> {
  const body = await requestJson<{ plugin?: PluginRecord | null }>(
    `/api/plugins/${encodeURIComponent(pluginId)}/${encodeURIComponent(version)}/review`,
    { method: "POST", body: JSON.stringify({ approve }), signal },
  );
  if (!body.plugin) {
    throw new ApiRequestError(502, "Unexpected", locale.plugins.errors.Unknown);
  }
  return body.plugin;
}

export async function changePluginState(
  pluginId: string,
  version: string,
  action: "enable" | "disable" | "revoke",
  signal?: AbortSignal,
): Promise<PluginRecord> {
  const body = await requestJson<{ plugin?: PluginRecord | null }>(
    `/api/plugins/${encodeURIComponent(pluginId)}/${encodeURIComponent(version)}/${action}`,
    { method: "POST", signal },
  );
  if (!body.plugin) {
    throw new ApiRequestError(502, "Unexpected", locale.plugins.errors.Unknown);
  }
  return body.plugin;
}

export interface MindState {
  agentId: string;
  version: number;
  values: Record<string, string>;
  updatedAt?: string | null;
}

export async function getMind(agentId: string, signal?: AbortSignal): Promise<MindState> {
  return requestJson<MindState>(`/api/agents/${encodeURIComponent(agentId)}/mind`, { signal });
}

export async function updateMind(
  agentId: string,
  input: { expectedVersion: number; values: Record<string, string> },
  signal?: AbortSignal,
): Promise<MindState> {
  return requestJson<MindState>(`/api/agents/${encodeURIComponent(agentId)}/mind`, {
    method: "PUT",
    body: JSON.stringify(input),
    signal,
  });
}

export interface JournalEntry {
  entryId: string;
  kind: string;
  source: string;
  content: string;
  tags: string[];
  evidenceRefs: string[];
  visibility: string;
  createdAt: string;
}

export interface JournalList {
  entries: JournalEntry[];
  nextCursor?: string | null;
}

export interface JournalQuery {
  kind?: string;
  source?: string;
  evidence?: string;
  visibility?: string;
  from?: string;
  to?: string;
  cursor?: string;
  limit?: number;
}

export async function listMindJournal(agentId: string, query: JournalQuery = {}, signal?: AbortSignal): Promise<JournalList> {
  const parameters = new URLSearchParams();
  if (query.kind) parameters.set("kind", query.kind);
  if (query.source) parameters.set("source", query.source);
  if (query.evidence) parameters.set("evidence", query.evidence);
  if (query.visibility) parameters.set("visibility", query.visibility);
  if (query.from) parameters.set("from", query.from);
  if (query.to) parameters.set("to", query.to);
  if (query.cursor) parameters.set("cursor", query.cursor);
  if (query.limit !== undefined) parameters.set("limit", String(query.limit));
  const suffix = parameters.size > 0 ? `?${parameters.toString()}` : "";
  const body = await requestJson<JournalList>(`/api/agents/${encodeURIComponent(agentId)}/mind/journal${suffix}`, { signal });
  return { entries: body.entries ?? [], nextCursor: body.nextCursor ?? null };
}

export async function addJournalEntry(
  agentId: string,
  input: {
    entryId?: string;
    kind: string;
    source: string;
    content: string;
    tags: string[];
    evidenceRefs: string[];
    visibility: string;
  },
  signal?: AbortSignal,
): Promise<JournalEntry> {
  return requestJson<JournalEntry>(`/api/agents/${encodeURIComponent(agentId)}/mind/journal`, {
    method: "POST",
    body: JSON.stringify(input),
    signal,
  });
}

export interface PromptTemplate {
  id: string;
  version: string;
  text: string;
  variables: string[];
}

export interface PromptVersionSummary {
  promptId: string;
  name: string;
  version: number;
  contentHash: string;
  status: string;
  createdBy: string;
  reviewedBy?: string | null;
  createdAt: string;
  reviewedAt?: string | null;
  activatedAt?: string | null;
}

export interface PromptVersion extends PromptVersionSummary {
  content: string;
}

export interface PromptDiffLine {
  kind: string;
  text: string;
}

export interface PromptDiff {
  name: string;
  fromVersion: number;
  toVersion: number;
  lines: PromptDiffLine[];
}

export async function listPromptTemplates(agentId: string, signal?: AbortSignal): Promise<PromptTemplate[]> {
  const body = await requestJson<{ templates: PromptTemplate[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/templates`,
    { signal },
  );
  return body.templates ?? [];
}

export async function listPromptVersions(agentId: string, name?: string, signal?: AbortSignal): Promise<PromptVersionSummary[]> {
  const suffix = name ? `?name=${encodeURIComponent(name)}` : "";
  const body = await requestJson<{ versions: PromptVersionSummary[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts${suffix}`,
    { signal },
  );
  return body.versions ?? [];
}

export async function getPromptVersion(agentId: string, name: string, version: number, signal?: AbortSignal): Promise<PromptVersion> {
  const body = await requestJson<{ version?: PromptVersion | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/versions/${version}`,
    { signal },
  );
  if (!body.version) {
    throw new ApiRequestError(404, "NotFound", locale.prompts.errors.NotFound);
  }
  return body.version;
}

export async function createPromptVersion(agentId: string, name: string, content: string, signal?: AbortSignal): Promise<PromptVersion> {
  const body = await requestJson<{ version?: PromptVersion | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/versions`,
    { method: "POST", body: JSON.stringify({ content }), signal },
  );
  if (!body.version) {
    throw new ApiRequestError(502, "Unexpected", locale.prompts.errors.Unknown);
  }
  return body.version;
}

export async function reviewPromptVersion(agentId: string, name: string, version: number, signal?: AbortSignal): Promise<PromptVersion> {
  const body = await requestJson<{ version?: PromptVersion | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/versions/${version}/review`,
    { method: "POST", signal },
  );
  if (!body.version) {
    throw new ApiRequestError(502, "Unexpected", locale.prompts.errors.Unknown);
  }
  return body.version;
}

export async function activatePromptVersion(agentId: string, name: string, version: number, signal?: AbortSignal): Promise<PromptVersion> {
  const body = await requestJson<{ version?: PromptVersion | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/versions/${version}/activate`,
    { method: "POST", signal },
  );
  if (!body.version) {
    throw new ApiRequestError(502, "Unexpected", locale.prompts.errors.Unknown);
  }
  return body.version;
}

export async function rollbackPrompt(agentId: string, name: string, targetVersion: number, signal?: AbortSignal): Promise<PromptVersion> {
  const body = await requestJson<{ version?: PromptVersion | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/rollback`,
    { method: "POST", body: JSON.stringify({ targetVersion }), signal },
  );
  if (!body.version) {
    throw new ApiRequestError(502, "Unexpected", locale.prompts.errors.Unknown);
  }
  return body.version;
}

export async function diffPromptVersions(agentId: string, name: string, fromVersion: number, toVersion: number, signal?: AbortSignal): Promise<PromptDiff> {
  return requestJson<PromptDiff>(
    `/api/agents/${encodeURIComponent(agentId)}/prompts/${encodeURIComponent(name)}/diff?fromVersion=${fromVersion}&toVersion=${toVersion}`,
    { signal },
  );
}

export interface StudioSkillSummary {
  name: string;
  version: number;
  description: string;
  contentHash: string;
  declaredCapabilities: string[];
  license: string;
  source: string;
  status: string;
  createdBy: string;
  reviewedBy?: string | null;
  createdAt: string;
  reviewedAt?: string | null;
  activatedAt?: string | null;
  updatedAt: string;
  textOnly: boolean;
  canGrantCapabilities: boolean;
}

export interface StudioSkillDetail extends StudioSkillSummary {
  content: string;
}

export interface RegisterStudioSkillInput {
  name: string;
  description: string;
  content: string;
  license?: string;
  source?: string;
  declaredCapabilities?: string[];
}

export async function listStudioSkills(agentId: string, name?: string, signal?: AbortSignal): Promise<StudioSkillSummary[]> {
  const suffix = name ? `?name=${encodeURIComponent(name)}` : "";
  const body = await requestJson<{ skills: StudioSkillSummary[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/skills${suffix}`,
    { signal },
  );
  return body.skills ?? [];
}

export async function getStudioSkill(agentId: string, name: string, version: number, signal?: AbortSignal): Promise<StudioSkillDetail> {
  const body = await requestJson<{ skill?: StudioSkillDetail | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/skills/${encodeURIComponent(name)}/versions/${version}`,
    { signal },
  );
  if (!body.skill) {
    throw new ApiRequestError(404, "NotFound", locale.skills.errors.NotFound);
  }
  return body.skill;
}

export async function registerStudioSkill(agentId: string, input: RegisterStudioSkillInput, signal?: AbortSignal): Promise<StudioSkillDetail> {
  const body = await requestJson<{ skill?: StudioSkillDetail | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/skills`,
    { method: "POST", body: JSON.stringify(input), signal },
  );
  if (!body.skill) {
    throw new ApiRequestError(502, "Unexpected", locale.skills.errors.Unknown);
  }
  return body.skill;
}

export async function reviewStudioSkill(agentId: string, name: string, version: number, approve: boolean, signal?: AbortSignal): Promise<StudioSkillDetail> {
  const body = await requestJson<{ skill?: StudioSkillDetail | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/skills/${encodeURIComponent(name)}/versions/${version}/review`,
    { method: "POST", body: JSON.stringify({ approve }), signal },
  );
  if (!body.skill) {
    throw new ApiRequestError(502, "Unexpected", locale.skills.errors.Unknown);
  }
  return body.skill;
}

export async function changeStudioSkillState(
  agentId: string,
  name: string,
  version: number,
  action: "activate" | "disable" | "revoke",
  signal?: AbortSignal,
): Promise<StudioSkillDetail> {
  const body = await requestJson<{ skill?: StudioSkillDetail | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/skills/${encodeURIComponent(name)}/versions/${version}/${action}`,
    { method: "POST", signal },
  );
  if (!body.skill) {
    throw new ApiRequestError(502, "Unexpected", locale.skills.errors.Unknown);
  }
  return body.skill;
}

export interface LabCheck {
  id: string;
  passed: boolean;
  detail: string;
}

export interface LabEvaluation {
  runId: string;
  targetType: string;
  targetName?: string | null;
  targetVersion?: number | null;
  targetId?: string | null;
  contentHash: string;
  inputHash: string;
  checks: LabCheck[];
  passed: boolean;
  status: string;
  resultHash: string;
  evaluatorVersion: string;
  createdAt: string;
}

export interface EvaluateLabInput {
  targetType: "Prompt" | "Skill" | "Proposal" | "Inline";
  targetName?: string;
  targetVersion?: number;
  targetId?: string;
  content?: string;
  fixture?: string;
}

export async function listLabEvaluations(agentId: string, limit = 50, signal?: AbortSignal): Promise<LabEvaluation[]> {
  const body = await requestJson<{ runs: LabEvaluation[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/lab/evaluations?limit=${limit}`,
    { signal },
  );
  return body.runs ?? [];
}

export async function evaluateLab(agentId: string, input: EvaluateLabInput, signal?: AbortSignal): Promise<LabEvaluation> {
  const body = await requestJson<{ run?: LabEvaluation | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/lab/evaluations`,
    { method: "POST", body: JSON.stringify(input), signal },
  );
  if (!body.run) {
    throw new ApiRequestError(502, "Unexpected", locale.lab.errors.Unknown);
  }
  return body.run;
}

export interface CommunicationPolicy {
  version: number;
  proactiveEnabled: boolean;
  timeZone: string;
  quietStart?: string | null;
  quietEnd?: string | null;
  dailyLimit: number;
  minimumIntervalMinutes: number;
  minimumValue: number;
  allowedChannels: string[];
  mutedTopics: string[];
  supportedChannels: string[];
  updatedAt?: string | null;
}

export interface UpdateCommunicationPolicyInput {
  expectedVersion: number;
  proactiveEnabled: boolean;
  timeZone: string;
  quietStart?: string | null;
  quietEnd?: string | null;
  dailyLimit: number;
  minimumIntervalMinutes: number;
  minimumValue: number;
  allowedChannels: string[];
  mutedTopics: string[];
}

export interface CommunicationReceipt {
  messageId: string;
  channel: string;
  policyVersion: string;
  status: string;
  at: string;
  attempts: number;
  reason?: string | null;
}

export interface LocalNotification {
  notificationId: string;
  messageId: string;
  kind: string;
  title: string;
  body: string;
  evidenceRefs: string[];
  topic?: string | null;
  channel: string;
  status: string;
  createdAt: string;
  readAt?: string | null;
  receipt: CommunicationReceipt;
}

export interface CommunicationEvaluation {
  evaluationId: string;
  messageId: string;
  dedupeKey: string;
  decision: string;
  value: number;
  reason: string;
  deferUntil?: string | null;
  policyVersion: string;
  evaluatedAt: string;
  notification?: LocalNotification | null;
}

export async function getCommunicationPolicy(
  agentId: string,
  signal?: AbortSignal,
): Promise<CommunicationPolicy> {
  return requestJson<CommunicationPolicy>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/policy`,
    { signal },
  );
}

export async function updateCommunicationPolicy(
  agentId: string,
  input: UpdateCommunicationPolicyInput,
  signal?: AbortSignal,
): Promise<CommunicationPolicy> {
  return requestJson<CommunicationPolicy>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/policy`,
    { method: "PUT", body: JSON.stringify(input), signal },
  );
}

export async function listLocalNotifications(
  agentId: string,
  limit = 50,
  signal?: AbortSignal,
): Promise<LocalNotification[]> {
  const body = await requestJson<{ notifications: LocalNotification[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/notifications?limit=${limit}`,
    { signal },
  );
  return body.notifications ?? [];
}

export async function markLocalNotificationRead(
  agentId: string,
  notificationId: string,
  signal?: AbortSignal,
): Promise<LocalNotification> {
  return requestJson<LocalNotification>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/notifications/${encodeURIComponent(notificationId)}/read`,
    { method: "POST", signal },
  );
}

export async function listCommunicationEvaluations(
  agentId: string,
  limit = 20,
  signal?: AbortSignal,
): Promise<CommunicationEvaluation[]> {
  const body = await requestJson<{ evaluations: CommunicationEvaluation[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/evaluations?limit=${limit}`,
    { signal },
  );
  return body.evaluations ?? [];
}

export interface EvaluateCommunicationInput {
  messageId?: string;
  kind: string;
  title: string;
  body: string;
  evidenceRefs: string[];
  topic?: string | null;
  dedupeKey: string;
  createdAt?: string;
  expiresAt?: string;
  score: {
    relevance: number;
    novelty: number;
    importance: number;
    actionability: number;
    timeliness: number;
    confidence: number;
    interruption: number;
    redundancy: number;
  };
  channel?: string;
}

export async function evaluateCommunication(
  agentId: string,
  input: EvaluateCommunicationInput,
  signal?: AbortSignal,
): Promise<CommunicationEvaluation> {
  return requestJson<CommunicationEvaluation>(
    `/api/agents/${encodeURIComponent(agentId)}/communication/evaluate`,
    { method: "POST", body: JSON.stringify(input), signal },
  );
}

export interface WorkspaceRoot {
  workspaceId: string;
  rootPath: string;
  allowedPrefixes: string[];
  allowedOperations: string[];
  state: string;
  version: number;
  createdAt: string;
  updatedAt: string;
  revokedAt?: string | null;
}

export interface WorkspaceGrant {
  grantId: string;
  workspaceId: string;
  relativePrefixes: string[];
  operations: string[];
  issuedAt: string;
  expiresAt?: string | null;
  revokedAt?: string | null;
  version: number;
}

export interface WorkspaceCommand {
  name: string;
  allowedArguments: string[];
  maxExecutionSeconds: number;
  maxOutputBytes: number;
}

export interface WorkspaceListEntry {
  name: string;
  relativePath: string;
  kind: string;
  sizeBytes?: number | null;
}

export interface WorkspaceListResult {
  workspaceId: string;
  relativePath: string;
  truncated: boolean;
  entries: WorkspaceListEntry[];
}

export interface WorkspaceStatResult {
  workspaceId: string;
  relativePath: string;
  kind: string;
  sizeBytes?: number | null;
  sha256?: string | null;
}

export interface WorkspaceReadResult {
  workspaceId: string;
  relativePath: string;
  sizeBytes: number;
  sha256: string;
  content: string;
}

export interface WorkspaceWriteResult {
  workspaceId: string;
  relativePath: string;
  sizeBytes: number;
  sha256: string;
  created: boolean;
}

export interface WorkspaceExecuteResult {
  workspaceId: string;
  command: string;
  relativePath: string;
  exitCode?: number | null;
  stdout: string;
  stderr: string;
  timedOut: boolean;
  outputTruncated: boolean;
}

export async function listWorkspaceRoots(signal?: AbortSignal): Promise<WorkspaceRoot[]> {
  const body = await requestJson<{ roots: WorkspaceRoot[] }>("/api/workspace/roots", { signal });
  return body.roots ?? [];
}

export async function registerWorkspaceRoot(
  input: {
    workspaceId: string;
    rootPath: string;
    allowedPrefixes: string[];
    allowedOperations: string[];
  },
  signal?: AbortSignal,
): Promise<WorkspaceRoot> {
  const body = await requestJson<{ root?: WorkspaceRoot | null }>("/api/workspace/roots", {
    method: "POST",
    body: JSON.stringify(input),
    signal,
  });
  if (!body.root) {
    throw new ApiRequestError(502, "Unexpected", locale.workspace.errors.Unknown);
  }
  return body.root;
}

export async function updateWorkspaceRoot(
  workspaceId: string,
  input: {
    expectedVersion: number;
    allowedPrefixes: string[];
    allowedOperations: string[];
    state: string;
  },
  signal?: AbortSignal,
): Promise<WorkspaceRoot> {
  const body = await requestJson<{ root?: WorkspaceRoot | null }>(
    `/api/workspace/roots/${encodeURIComponent(workspaceId)}`,
    { method: "PUT", body: JSON.stringify(input), signal },
  );
  if (!body.root) {
    throw new ApiRequestError(502, "Unexpected", locale.workspace.errors.Unknown);
  }
  return body.root;
}

export async function revokeWorkspaceRoot(
  workspaceId: string,
  expectedVersion: number,
  signal?: AbortSignal,
): Promise<WorkspaceRoot> {
  const body = await requestJson<{ root?: WorkspaceRoot | null }>(
    `/api/workspace/roots/${encodeURIComponent(workspaceId)}/revoke`,
    { method: "POST", body: JSON.stringify({ expectedVersion }), signal },
  );
  if (!body.root) {
    throw new ApiRequestError(502, "Unexpected", locale.workspace.errors.Unknown);
  }
  return body.root;
}

export async function listWorkspaceGrants(
  agentId: string,
  signal?: AbortSignal,
): Promise<WorkspaceGrant[]> {
  const body = await requestJson<{ grants: WorkspaceGrant[] }>(
    `/api/agents/${encodeURIComponent(agentId)}/workspace/grants`,
    { signal },
  );
  return body.grants ?? [];
}

export async function issueWorkspaceGrant(
  agentId: string,
  input: {
    grantId?: string;
    workspaceId: string;
    relativePrefixes: string[];
    operations: string[];
    expiresAt?: string;
  },
  signal?: AbortSignal,
): Promise<WorkspaceGrant> {
  const body = await requestJson<{ grant?: WorkspaceGrant | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/workspace/grants`,
    { method: "POST", body: JSON.stringify(input), signal },
  );
  if (!body.grant) {
    throw new ApiRequestError(502, "Unexpected", locale.workspace.errors.Unknown);
  }
  return body.grant;
}

export async function revokeWorkspaceGrant(
  agentId: string,
  grantId: string,
  expectedVersion: number,
  signal?: AbortSignal,
): Promise<WorkspaceGrant> {
  const body = await requestJson<{ grant?: WorkspaceGrant | null }>(
    `/api/agents/${encodeURIComponent(agentId)}/workspace/grants/${encodeURIComponent(grantId)}/revoke`,
    { method: "POST", body: JSON.stringify({ expectedVersion }), signal },
  );
  if (!body.grant) {
    throw new ApiRequestError(502, "Unexpected", locale.workspace.errors.Unknown);
  }
  return body.grant;
}

export async function listWorkspaceCommands(signal?: AbortSignal): Promise<WorkspaceCommand[]> {
  const body = await requestJson<{ commands: WorkspaceCommand[] }>("/api/workspace/commands", { signal });
  return body.commands ?? [];
}

async function workspaceOperation<T>(
  agentId: string,
  input: Record<string, unknown>,
  signal?: AbortSignal,
): Promise<T> {
  return requestJson<T>(
    `/api/agents/${encodeURIComponent(agentId)}/workspace/operations`,
    { method: "POST", body: JSON.stringify(input), signal },
  );
}

export async function workspaceList(
  agentId: string,
  input: { grantId: string; relativePath: string },
  signal?: AbortSignal,
): Promise<WorkspaceListResult> {
  return workspaceOperation<WorkspaceListResult>(
    agentId,
    { grantId: input.grantId, operation: "List", relativePath: input.relativePath },
    signal,
  );
}

export async function workspaceStat(
  agentId: string,
  input: { grantId: string; relativePath: string },
  signal?: AbortSignal,
): Promise<WorkspaceStatResult> {
  return workspaceOperation<WorkspaceStatResult>(
    agentId,
    { grantId: input.grantId, operation: "Stat", relativePath: input.relativePath },
    signal,
  );
}

export async function workspaceRead(
  agentId: string,
  input: { grantId: string; relativePath: string },
  signal?: AbortSignal,
): Promise<WorkspaceReadResult> {
  return workspaceOperation<WorkspaceReadResult>(
    agentId,
    { grantId: input.grantId, operation: "Read", relativePath: input.relativePath },
    signal,
  );
}

export async function workspaceWrite(
  agentId: string,
  input: {
    grantId: string;
    relativePath: string;
    content: string;
    expectedSha256?: string;
    createOnly?: boolean;
  },
  signal?: AbortSignal,
): Promise<WorkspaceWriteResult> {
  return workspaceOperation<WorkspaceWriteResult>(
    agentId,
    {
      grantId: input.grantId,
      operation: "Write",
      relativePath: input.relativePath,
      content: input.content,
      ...(input.expectedSha256 ? { expectedSha256: input.expectedSha256 } : {}),
      ...(input.createOnly !== undefined ? { createOnly: input.createOnly } : {}),
    },
    signal,
  );
}

export async function workspaceExecute(
  agentId: string,
  input: {
    grantId: string;
    relativePath: string;
    command: string;
    arguments: string[];
  },
  signal?: AbortSignal,
): Promise<WorkspaceExecuteResult> {
  return workspaceOperation<WorkspaceExecuteResult>(
    agentId,
    {
      grantId: input.grantId,
      operation: "Execute",
      relativePath: input.relativePath,
      command: input.command,
      arguments: input.arguments,
    },
    signal,
  );
}
