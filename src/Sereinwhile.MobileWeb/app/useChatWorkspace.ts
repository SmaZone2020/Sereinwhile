import { useCallback, useEffect, useRef, useState } from "react";
import {
  ApiRequestError,
  type Budget,
  type ChatAgent,
  type ChatCapabilities,
  type ChatFailure,
  type ChatMessage,
  type Conversation,
  type ConversationSummary,
  type SendImageInput,
  type SourceReference,
  type Usage,
  createConversation as createConversationRequest,
  getBudget,
  getChatCapabilities,
  getConversation,
  listAgents,
  listConversations,
  streamMessage,
} from "./api";
import { locale } from "./i18n";

export type LoadState = "loading" | "ready" | "error";

export type StreamPhase =
  | "idle"
  | "sending"
  | "accepted"
  | "authorized"
  | "streaming"
  | "stopping"
  | "completed"
  | "cancelled"
  | "failed";

export interface StreamState {
  phase: StreamPhase;
  text: string;
  sources: SourceReference[];
  usage: Usage | null;
  failure: ChatFailure | null;
}

const initialStream: StreamState = {
  phase: "idle",
  text: "",
  sources: [],
  usage: null,
  failure: null,
};

export interface SendOptions {
  images?: SendImageInput[];
  reasoningEffort?: string | null;
}

function decodedByteLength(base64Data: string): number {
  const padding = base64Data.endsWith("==")
    ? 2
    : base64Data.endsWith("=")
      ? 1
      : 0;
  return Math.floor((base64Data.length * 3) / 4) - padding;
}

function isAbortError(error: unknown): boolean {
  return error instanceof DOMException
    ? error.name === "AbortError"
    : error instanceof Error && error.name === "AbortError";
}

function failureFrom(error: unknown): ChatFailure {
  if (error instanceof ApiRequestError) {
    return {
      code: error.code,
      message: error.message,
      userMessagePersisted: false,
      reservationRetained: false,
    };
  }
  return {
    code: "Unexpected",
    message: locale.real.fallback.requestFailed,
    userMessagePersisted: false,
    reservationRetained: false,
  };
}

export function useChatWorkspace(autoSelectConversation: boolean, reloadKey = 0) {
  const [agents, setAgents] = useState<ChatAgent[]>([]);
  const [agentsState, setAgentsState] = useState<LoadState>("loading");
  const [agentsError, setAgentsError] = useState<string | null>(null);
  const [capabilities, setCapabilities] = useState<ChatCapabilities | null>(
    null,
  );
  const [selectedAgentId, setSelectedAgentId] = useState<string | null>(null);
  const [conversations, setConversations] = useState<ConversationSummary[]>([]);
  const [conversationsState, setConversationsState] =
    useState<LoadState>("ready");
  const [conversationsError, setConversationsError] = useState<string | null>(
    null,
  );
  const [selectedConversationId, setSelectedConversationId] = useState<
    string | null
  >(null);
  const [conversation, setConversation] = useState<Conversation | null>(null);
  const [conversationState, setConversationState] =
    useState<LoadState>("ready");
  const [conversationError, setConversationError] = useState<string | null>(
    null,
  );
  const [budget, setBudget] = useState<Budget | null>(null);
  const [creating, setCreating] = useState(false);
  const [stream, setStream] = useState<StreamState>(initialStream);
  const [pendingUser, setPendingUser] = useState<ChatMessage | null>(null);
  const [restoredDraft, setRestoredDraft] = useState<string | undefined>(
    undefined,
  );
  const [draftKey, setDraftKey] = useState(0);
  const [lastSent, setLastSent] = useState<{
    text: string;
    images: SendImageInput[];
    reasoningEffort: string | null;
  } | null>(null);
  const lastSentText = lastSent?.text ?? null;

  const abortRef = useRef<AbortController | null>(null);
  const selectedAgentRef = useRef<string | null>(null);
  const selectedConversationRef = useRef<string | null>(null);
  const streamRef = useRef<StreamState>(initialStream);
  const selectionEpochRef = useRef(0);

  useEffect(() => {
    selectedAgentRef.current = selectedAgentId;
  }, [selectedAgentId]);

  useEffect(() => {
    selectedConversationRef.current = selectedConversationId;
  }, [selectedConversationId]);

  useEffect(() => {
    streamRef.current = stream;
  }, [stream]);

  useEffect(() => {
    const controller = new AbortController();
    getChatCapabilities(controller.signal)
      .then((loaded) => {
        if (!controller.signal.aborted) {
          setCapabilities(loaded);
        }
      })
      .catch(() => {
        // Capabilities fail closed: hide optional controls when unavailable.
      });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    setAgentsState("loading");
    setAgentsError(null);
    listAgents(controller.signal)
      .then((loaded) => {
        setAgents(loaded);
        setAgentsState("ready");
        setSelectedAgentId((current) => {
          if (current !== null && loaded.some((agent) => agent.agentId === current)) {
            return current;
          }
          const available = loaded.find((agent) => agent.status === "Available");
          return (available ?? loaded[0])?.agentId ?? null;
        });
      })
      .catch((error: unknown) => {
        if (isAbortError(error)) {
          return;
        }
        setAgentsState("error");
        setAgentsError(
          error instanceof Error ? error.message : locale.real.fallback.rosterLoad,
        );
      });
    return () => controller.abort();
  }, [reloadKey]);

  useEffect(() => {
    if (selectedAgentId === null) {
      setConversations([]);
      setConversationsState("ready");
      setConversationsError(null);
      setBudget(null);
      return;
    }

    const controller = new AbortController();
    const epoch = selectionEpochRef.current;
    setConversationsState("loading");
    setConversationsError(null);
    setConversation(null);
    setConversationState("ready");
    setConversationError(null);
    setSelectedConversationId(null);
    selectedConversationRef.current = null;
    setPendingUser(null);
    setStream(initialStream);
    Promise.all([
      listConversations(selectedAgentId, controller.signal),
      getBudget(selectedAgentId, controller.signal).catch(() => null),
    ])
      .then(([loadedConversations, loadedBudget]) => {
        setBudget(loadedBudget);
        if (epoch !== selectionEpochRef.current) {
          setConversationsState("ready");
          return;
        }
        setConversations(loadedConversations);
        setConversationsState("ready");
        if (
          autoSelectConversation &&
          epoch === selectionEpochRef.current &&
          selectedConversationRef.current === null &&
          loadedConversations.length > 0
        ) {
          selectedConversationRef.current = loadedConversations[0].conversationId;
          setSelectedConversationId(loadedConversations[0].conversationId);
        }
      })
      .catch((error: unknown) => {
        if (isAbortError(error)) {
          return;
        }
        setConversationsState("error");
        setConversationsError(
          error instanceof Error ? error.message : locale.real.fallback.conversationsLoad,
        );
      });
    return () => controller.abort();
  }, [selectedAgentId, autoSelectConversation]);

  useEffect(() => {
    if (selectedConversationId === null) {
      setConversation(null);
      setConversationState("ready");
      setConversationError(null);
      return;
    }

    const controller = new AbortController();
    setConversationState("loading");
    setConversationError(null);
    setPendingUser(null);
    setStream(initialStream);
    getConversation(selectedConversationId, controller.signal)
      .then((loaded) => {
        if (selectedConversationRef.current !== loaded.conversationId) {
          return;
        }
        setConversation(loaded);
        setConversationState("ready");
      })
      .catch((error: unknown) => {
        if (isAbortError(error)) {
          return;
        }
        setConversationState("error");
        setConversationError(
          error instanceof Error ? error.message : locale.real.fallback.conversationLoad,
        );
      });
    return () => controller.abort();
  }, [selectedConversationId]);

  useEffect(
    () => () => {
      abortRef.current?.abort();
    },
    [],
  );

  const refreshQuietly = useCallback(async (conversationId: string | null, agentId: string | null) => {
    if (conversationId !== null && selectedConversationRef.current === conversationId) {
      try {
        const loaded = await getConversation(conversationId);
        if (selectedConversationRef.current === conversationId) {
          setConversation(loaded);
        }
      } catch {
        // The visible state remains the last confirmed response.
      }
    }
    if (agentId !== null && selectedAgentRef.current === agentId) {
      try {
        const loaded = await listConversations(agentId);
        if (selectedAgentRef.current === agentId) {
          setConversations(loaded);
        }
      } catch {
        // The visible state remains the last confirmed list.
      }
      try {
        const loadedBudget = await getBudget(agentId);
        if (selectedAgentRef.current === agentId) {
          setBudget(loadedBudget);
        }
      } catch {
        // Budget visibility is secondary to the transcript.
      }
    }
  }, []);

  const selectAgent = useCallback((agentId: string) => {
    if (agentId === selectedAgentRef.current) {
      return;
    }
    selectionEpochRef.current += 1;
    abortRef.current?.abort();
    selectedAgentRef.current = agentId;
    selectedConversationRef.current = null;
    setSelectedAgentId(agentId);
    setSelectedConversationId(null);
    setConversation(null);
    setConversations([]);
    setConversationsState("loading");
    setConversationsError(null);
    setBudget(null);
    setPendingUser(null);
    setStream(initialStream);
  }, []);

  const selectConversation = useCallback((conversationId: string) => {
    selectionEpochRef.current += 1;
    abortRef.current?.abort();
    selectedConversationRef.current = conversationId;
    setSelectedConversationId(conversationId);
    setPendingUser(null);
    setStream(initialStream);
  }, []);

  const createConversation = useCallback(async () => {
    const agentId = selectedAgentRef.current;
    if (agentId === null || creating) {
      return false;
    }
    selectionEpochRef.current += 1;
    setCreating(true);
    try {
      const created = await createConversationRequest(agentId);
      setConversation(created);
      setConversationState("ready");
      selectedConversationRef.current = created.conversationId;
      setSelectedConversationId(created.conversationId);
      setConversations((current) => {
        const next = current.filter(
          (item) => item.conversationId !== created.conversationId,
        );
        next.unshift({
          conversationId: created.conversationId,
          agentId: created.agentId,
          title: created.title,
          createdAt: created.createdAt,
          updatedAt: created.updatedAt,
          messageCount: 0,
          lastTurnStatus: null,
          lastTurnError: null,
        });
        return next;
      });
      return true;
    } catch (error) {
      setConversationsError(
        error instanceof Error ? error.message : locale.real.fallback.conversationCreate,
      );
      return false;
    } finally {
      setCreating(false);
    }
  }, [creating]);

  const stop = useCallback(() => {
    const controller = abortRef.current;
    if (controller === null) {
      return;
    }
    setStream((current) => ({ ...current, phase: "stopping" }));
    controller.abort();
  }, []);

  const send = useCallback(
    async (text: string, options?: SendOptions) => {
      const conversationId = selectedConversationRef.current;
      const agentId = selectedAgentRef.current;
      const phase = streamRef.current.phase;
      if (
        conversationId === null ||
        phase === "sending" ||
        phase === "accepted" ||
        phase === "authorized" ||
        phase === "streaming" ||
        phase === "stopping"
      ) {
        return;
      }
      const trimmed = text.trim();
      if (trimmed.length === 0) {
        return;
      }
      const images = options?.images ?? [];
      const reasoningEffort = options?.reasoningEffort ?? null;

      const controller = new AbortController();
      abortRef.current = controller;
      const messageId = crypto.randomUUID();
      const optimisticUser: ChatMessage = {
        messageId,
        role: "user",
        content: trimmed,
        createdAt: new Date().toISOString(),
        sources: [],
        images: images.map((image) => ({
          imageId: crypto.randomUUID(),
          mediaType: image.mediaType,
          byteLength: decodedByteLength(image.base64Data),
          previewUrl: `data:${image.mediaType};base64,${image.base64Data}`,
        })),
      };
      setLastSent({ text: trimmed, images, reasoningEffort });
      setPendingUser(optimisticUser);
      setRestoredDraft(undefined);
      setStream({ ...initialStream, phase: "sending" });

      let terminal = false;
      const bumpSummary = (
        delta: number,
        status: string | null,
        error: string | null,
      ) => {
        setConversations((current) =>
          current.map((item) =>
            item.conversationId === conversationId
              ? {
                  ...item,
                  messageCount: item.messageCount + delta,
                  lastTurnStatus: status,
                  lastTurnError: error,
                  updatedAt: new Date().toISOString(),
                }
              : item,
          ),
        );
      };
      const appendUserMessage = (message: ChatMessage) => {
        setConversation((current) =>
          current === null
            ? current
            : {
                ...current,
                messages: current.messages.some(
                  (item) => item.messageId === message.messageId,
                )
                  ? current.messages
                  : [...current.messages, message],
              },
        );
      };

      try {
        await streamMessage(
          conversationId,
          {
            messageId,
            text: trimmed,
            idempotencyKey: crypto.randomUUID(),
            ...(images.length > 0 ? { images } : {}),
            ...(reasoningEffort !== null ? { reasoningEffort } : {}),
          },
          controller.signal,
          (event) => {
            switch (event.type) {
              case "accepted":
                setPendingUser(null);
                appendUserMessage(event.userMessage);
                bumpSummary(1, "Pending", "None");
                setStream((current) => ({ ...current, phase: "accepted" }));
                break;
              case "started":
                setStream((current) => ({ ...current, phase: "authorized" }));
                break;
              case "delta":
                setStream((current) => ({
                  ...current,
                  phase: "streaming",
                  text: current.text + event.text,
                }));
                break;
              case "source":
                setStream((current) =>
                  current.sources.some(
                    (source) => source.url === event.source.url,
                  )
                    ? current
                    : {
                        ...current,
                        sources: [...current.sources, event.source],
                      },
                );
                break;
              case "completed":
                terminal = true;
                setPendingUser(null);
                bumpSummary(1, "Completed", "None");
                setConversation((current) =>
                  current === null
                    ? current
                    : {
                        ...current,
                        messages: current.messages.some(
                          (item) => item.messageId === event.message.messageId,
                        )
                          ? current.messages
                          : [...current.messages, event.message],
                        lastTurn: {
                          turnId: event.message.messageId,
                          status: "Completed",
                          error: "None",
                          reservationRetained: false,
                          inputTokens: event.usage.inputTokens,
                          outputTokens: event.usage.outputTokens,
                          actualUnits: event.actualUnits,
                        },
                      },
                );
                setStream({
                  phase: "completed",
                  text: "",
                  sources: event.message.sources,
                  usage: event.usage,
                  failure: null,
                });
                break;
              case "failed":
                terminal = true;
                bumpSummary(
                  0,
                  event.failure.code === "Cancelled" ? "Cancelled" : "Failed",
                  event.failure.code,
                );
                setStream({
                  phase: "failed",
                  text: "",
                  sources: [],
                  usage: null,
                  failure: event.failure,
                });
                if (!event.failure.userMessagePersisted) {
                  setPendingUser(null);
                  setRestoredDraft(trimmed);
                  setDraftKey((key) => key + 1);
                }
                break;
            }
          },
        );

        if (!terminal && !controller.signal.aborted) {
          bumpSummary(0, "Failed", "Interrupted");
          setStream({
            phase: "failed",
            text: "",
            sources: [],
            usage: null,
            failure: {
              code: "Interrupted",
              message: locale.real.fallback.streamInterrupted,
              userMessagePersisted: true,
              reservationRetained: false,
            },
          });
        }
      } catch (error) {
        if (controller.signal.aborted || isAbortError(error)) {
          bumpSummary(0, "Cancelled", "Cancelled");
          setStream({
            phase: "cancelled",
            text: "",
            sources: [],
            usage: null,
            failure: null,
          });
        } else {
          const failure = failureFrom(error);
          setStream({
            phase: "failed",
            text: "",
            sources: [],
            usage: null,
            failure,
          });
          if (!failure.userMessagePersisted) {
            setPendingUser(null);
            setRestoredDraft(trimmed);
            setDraftKey((key) => key + 1);
          }
        }
      } finally {
        abortRef.current = null;
        if (controller.signal.aborted) {
          await new Promise((resolve) => setTimeout(resolve, 300));
        }
        await refreshQuietly(conversationId, agentId);
      }
    },
    [refreshQuietly],
  );

  const retry = useCallback(() => {
    if (lastSent !== null) {
      void send(lastSent.text, {
        images: lastSent.images,
        reasoningEffort: lastSent.reasoningEffort,
      });
    }
  }, [lastSent, send]);

  const activeAgent =
    agents.find((agent) => agent.agentId === selectedAgentId) ?? null;

  return {
    agents,
    agentsState,
    agentsError,
    capabilities,
    activeAgent,
    selectedAgentId,
    selectAgent,
    conversations,
    conversationsState,
    conversationsError,
    selectedConversationId,
    selectConversation,
    conversation,
    conversationState,
    conversationError,
    createConversation,
    creating,
    budget,
    stream,
    pendingUser,
    restoredDraft,
    draftKey,
    send,
    stop,
    retry,
    lastSentText,
  };
}
