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
