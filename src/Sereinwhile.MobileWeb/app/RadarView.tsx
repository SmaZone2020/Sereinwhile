import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardAction,
  CardContent,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import {
  ApiRequestError,
  createRadarTopic,
  listRadarDiscoveries,
  listRadarSources,
  listRadarTopics,
  setRadarOptIn,
  updateRadarTopic,
  type ChatAgent,
  type RadarDiscovery,
  type RadarSource,
  type RadarTopic,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { localDateTimeInput } from "./scopeValidation";

const ERROR_TABLE = locale.radar.errors as unknown as Record<string, string>;

interface RadarViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface TopicForm {
  question: string;
  sourceClasses: string;
  sourceIds: string;
  searchTerms: string;
  maxSources: string;
  maxDiscoveries: string;
  deadline: string;
  minConfidence: string;
  expiresAt: string;
}

type TopicField = keyof TopicForm;

interface ParsedTopicFields {
  question: string;
  allowedSourceClasses: string[];
  allowedSourceIds: string[];
  searchTerms: string[];
  maxSources: number;
  maxDiscoveries: number;
  deadline: string;
  minConfidence: number;
  expiresAt?: string;
}

function defaultDeadline(): string {
  return localDateTimeInput(new Date(Date.now() + 24 * 60 * 60 * 1000));
}

function initialForm(): TopicForm {
  return {
    question: "",
    sourceClasses: "web-feed",
    sourceIds: "",
    searchTerms: "",
    maxSources: "4",
    maxDiscoveries: "20",
    deadline: defaultDeadline(),
    minConfidence: "0.5",
    expiresAt: "",
  };
}

function formFromTopic(topic: RadarTopic): TopicForm {
  return {
    question: topic.question,
    sourceClasses: topic.allowedSourceClasses.join(", "),
    sourceIds: topic.allowedSourceIds.join(", "),
    searchTerms: topic.searchTerms.join(", "),
    maxSources: String(topic.maxSources),
    maxDiscoveries: String(topic.maxDiscoveries),
    deadline: localDateTimeInput(new Date(topic.deadline)),
    minConfidence: String(topic.minConfidence),
    expiresAt:
      topic.expiresAt != null ? localDateTimeInput(new Date(topic.expiresAt)) : "",
  };
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
}

function validateTopicForm(form: TopicForm): {
  errors: Partial<Record<TopicField, string>>;
  values?: ParsedTopicFields;
} {
  const question = form.question.trim();
  const sourceClasses = splitList(form.sourceClasses);
  const sourceIds = splitList(form.sourceIds);
  const searchTerms = splitList(form.searchTerms);
  const maxSources = /^\d+$/.test(form.maxSources.trim())
    ? Number(form.maxSources.trim())
    : Number.NaN;
  const maxDiscoveries = /^\d+$/.test(form.maxDiscoveries.trim())
    ? Number(form.maxDiscoveries.trim())
    : Number.NaN;
  const minConfidenceText = form.minConfidence.trim();
  const minConfidence =
    minConfidenceText.length > 0 ? Number(minConfidenceText) : Number.NaN;
  const errors: Partial<Record<TopicField, string>> = {};

  if (question.length === 0 || question.length > 2_000) {
    errors.question = locale.radar.questionRequired;
  }
  if (
    sourceClasses.length === 0 ||
    sourceClasses.length > 16 ||
    sourceClasses.some((value) => value.length > 128)
  ) {
    errors.sourceClasses = locale.radar.sourceClassesInvalid;
  }
  if (
    sourceIds.length > 32 ||
    sourceIds.some(
      (value) => value.length > 128 || !/^[A-Za-z0-9._-]+$/.test(value),
    )
  ) {
    errors.sourceIds = locale.radar.sourceIdsInvalid;
  }
  if (
    searchTerms.length > 16 ||
    searchTerms.some(
      (value) =>
        value.length > 64 ||
        Array.from(value).some((character) => character.charCodeAt(0) < 32),
    )
  ) {
    errors.searchTerms = locale.radar.searchTermsInvalid;
  }
  if (!Number.isInteger(maxSources) || maxSources < 1 || maxSources > 32) {
    errors.maxSources = locale.radar.maxSourcesInvalid;
  }
  if (
    !Number.isInteger(maxDiscoveries) ||
    maxDiscoveries < 1 ||
    maxDiscoveries > 200
  ) {
    errors.maxDiscoveries = locale.radar.maxDiscoveriesInvalid;
  }
  const deadlineDate = new Date(form.deadline);
  if (
    form.deadline.length === 0 ||
    Number.isNaN(deadlineDate.getTime()) ||
    deadlineDate.getTime() <= Date.now()
  ) {
    errors.deadline = locale.radar.deadlineInvalid;
  }
  if (
    minConfidenceText.length === 0 ||
    !Number.isFinite(minConfidence) ||
    minConfidence < 0 ||
    minConfidence > 1
  ) {
    errors.minConfidence = locale.radar.minConfidenceInvalid;
  }
  let expiresAtIso: string | undefined;
  if (form.expiresAt.length > 0) {
    const expiresDate = new Date(form.expiresAt);
    if (
      Number.isNaN(expiresDate.getTime()) ||
      expiresDate.getTime() <= Date.now()
    ) {
      errors.expiresAt = locale.radar.expiresInvalid;
    } else {
      expiresAtIso = expiresDate.toISOString();
    }
  }

  if (Object.keys(errors).length > 0) {
    return { errors };
  }

  return {
    errors,
    values: {
      question,
      allowedSourceClasses: sourceClasses,
      allowedSourceIds: sourceIds,
      searchTerms,
      maxSources,
      maxDiscoveries,
      deadline: deadlineDate.toISOString(),
      minConfidence,
      ...(expiresAtIso !== undefined ? { expiresAt: expiresAtIso } : {}),
    },
  };
}

function isExpired(topic: RadarTopic): boolean {
  const now = Date.now();
  const deadline = new Date(topic.deadline).getTime();
  const expiresAt =
    topic.expiresAt != null ? new Date(topic.expiresAt).getTime() : null;
  return (
    (Number.isFinite(deadline) && deadline <= now) ||
    (expiresAt !== null && Number.isFinite(expiresAt) && expiresAt <= now)
  );
}

function topicStatusLabel(topic: RadarTopic): string {
  if (isExpired(topic)) {
    return locale.radar.topicStatusExpired;
  }
  return topic.optedIn
    ? locale.radar.topicStatusOptedIn
    : locale.radar.topicStatusPaused;
}

function isSafeHttpsUrl(value: string): boolean {
  try {
    const parsed = new URL(value);
    return (
      parsed.protocol === "https:" &&
      parsed.username.length === 0 &&
      parsed.password.length === 0
    );
  } catch {
    return false;
  }
}

export function RadarView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: RadarViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="radar"
      title={locale.radar.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <RadarPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function RadarPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;

  const [topicsState, setTopicsState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [topics, setTopics] = useState<RadarTopic[]>([]);
  const [topicsError, setTopicsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [selectedTopicId, setSelectedTopicId] = useState<string | null>(null);
  const [topicsNotice, setTopicsNotice] = useState<string | null>(null);
  const [optInBusyId, setOptInBusyId] = useState<string | null>(null);
  const [optInError, setOptInError] = useState<{
    topicId: string;
    message: string;
  } | null>(null);

  const [discoveriesState, setDiscoveriesState] = useState<
    "idle" | "loading" | "ready" | "error"
  >("idle");
  const [discoveries, setDiscoveries] = useState<RadarDiscovery[]>([]);
  const [discoveriesError, setDiscoveriesError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);

  const [sources, setSources] = useState<RadarSource[]>([]);
  const [sourcesState, setSourcesState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [sourcesError, setSourcesError] = useState<string | null>(null);

  const [form, setForm] = useState<TopicForm>(initialForm);
  const [optedIn, setOptedIn] = useState(false);
  const [formErrors, setFormErrors] = useState<Partial<Record<TopicField, string>>>(
    {},
  );
  const [formError, setFormError] = useState<string | null>(null);
  const [formNotice, setFormNotice] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [editingTopicId, setEditingTopicId] = useState<string | null>(null);
  const [editForm, setEditForm] = useState<TopicForm | null>(null);
  const [editOptedIn, setEditOptedIn] = useState(false);
  const [editErrors, setEditErrors] = useState<Partial<Record<TopicField, string>>>(
    {},
  );
  const [editError, setEditError] = useState<{
    topicId: string;
    code: string;
    message: string;
  } | null>(null);
  const [editBusyId, setEditBusyId] = useState<string | null>(null);

  const topicsEpoch = useRef(0);
  const discoveriesEpoch = useRef(0);
  const sourcesEpoch = useRef(0);
  const questionRef = useRef<HTMLInputElement | null>(null);
  const sourceClassesRef = useRef<HTMLInputElement | null>(null);
  const sourceIdsRef = useRef<HTMLInputElement | null>(null);
  const searchTermsRef = useRef<HTMLInputElement | null>(null);
  const maxSourcesRef = useRef<HTMLInputElement | null>(null);
  const maxDiscoveriesRef = useRef<HTMLInputElement | null>(null);
  const deadlineRef = useRef<HTMLInputElement | null>(null);
  const minConfidenceRef = useRef<HTMLInputElement | null>(null);
  const expiresAtRef = useRef<HTMLInputElement | null>(null);

  const loadSources = useCallback(
    async (signal?: AbortSignal) => {
      const epoch = ++sourcesEpoch.current;
      setSourcesState("loading");
      setSourcesError(null);
      try {
        const loaded = await listRadarSources(agentId, signal);
        if (epoch !== sourcesEpoch.current || signal?.aborted) {
          return;
        }
        setSources(loaded);
        setSourcesState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== sourcesEpoch.current
        ) {
          return;
        }
        setSourcesState("error");
        setSourcesError(
          errorMessageFor(error, ERROR_TABLE, locale.radar.sourcesLoadError),
        );
      }
    },
    [agentId],
  );

  const loadTopics = useCallback(
    async (signal?: AbortSignal, preferredTopicId?: string) => {
      const epoch = ++topicsEpoch.current;
      setTopicsState("loading");
      setTopicsError(null);
      try {
        const loaded = await listRadarTopics(agentId, signal);
        if (epoch !== topicsEpoch.current || signal?.aborted) {
          return;
        }
        setTopics(loaded);
        setTopicsState("ready");
        setSelectedTopicId((current) => {
          const preferred =
            preferredTopicId !== undefined ? preferredTopicId : current;
          if (
            preferred !== null &&
            loaded.some((topic) => topic.topicId === preferred)
          ) {
            return preferred;
          }
          return loaded[0]?.topicId ?? null;
        });
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== topicsEpoch.current
        ) {
          return;
        }
        setTopicsState("error");
        setTopicsError({
          message: errorMessageFor(error, ERROR_TABLE, locale.radar.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadDiscoveries = useCallback(
    async (topicId: string, signal?: AbortSignal) => {
      const epoch = ++discoveriesEpoch.current;
      setDiscoveriesState("loading");
      setDiscoveriesError(null);
      try {
        const loaded = await listRadarDiscoveries(agentId, topicId, signal);
        if (epoch !== discoveriesEpoch.current || signal?.aborted) {
          return;
        }
        setDiscoveries(loaded);
        setDiscoveriesState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== discoveriesEpoch.current
        ) {
          return;
        }
        setDiscoveriesState("error");
        setDiscoveriesError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.radar.discoveriesLoadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadTopics(controller.signal);
    void loadSources(controller.signal);
    return () => {
      topicsEpoch.current += 1;
      sourcesEpoch.current += 1;
      controller.abort();
    };
  }, [loadTopics, loadSources]);

  useEffect(() => {
    if (selectedTopicId === null) {
      discoveriesEpoch.current += 1;
      setDiscoveries([]);
      setDiscoveriesError(null);
      setDiscoveriesState("idle");
      return;
    }
    const controller = new AbortController();
    void loadDiscoveries(selectedTopicId, controller.signal);
    return () => {
      discoveriesEpoch.current += 1;
      controller.abort();
    };
  }, [selectedTopicId, loadDiscoveries]);

  const setField = (field: TopicField, value: string) => {
    setForm((current) => ({ ...current, [field]: value }));
    setFormErrors((current) => ({ ...current, [field]: undefined }));
    setFormError(null);
    setFormNotice(null);
  };

  const submitCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) {
      return;
    }
    const { errors, values } = validateTopicForm(form);
    setFormErrors(errors);
    setFormError(null);
    setFormNotice(null);
    if (values === undefined) {
      if (errors.question !== undefined) {
        questionRef.current?.focus();
      } else if (errors.sourceClasses !== undefined) {
        sourceClassesRef.current?.focus();
      } else if (errors.sourceIds !== undefined) {
        sourceIdsRef.current?.focus();
      } else if (errors.searchTerms !== undefined) {
        searchTermsRef.current?.focus();
      } else if (errors.maxSources !== undefined) {
        maxSourcesRef.current?.focus();
      } else if (errors.maxDiscoveries !== undefined) {
        maxDiscoveriesRef.current?.focus();
      } else if (errors.deadline !== undefined) {
        deadlineRef.current?.focus();
      } else if (errors.minConfidence !== undefined) {
        minConfidenceRef.current?.focus();
      } else if (errors.expiresAt !== undefined) {
        expiresAtRef.current?.focus();
      }
      return;
    }

    setFormBusy(true);
    try {
      const created = await createRadarTopic(agentId, {
        ...values,
        optedIn,
      });
      setForm(initialForm());
      setOptedIn(false);
      setFormNotice(locale.radar.createdNotice);
      setTopicsNotice(null);
      await loadTopics(undefined, created.topicId);
    } catch (error) {
      setFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const toggleOptIn = async (topic: RadarTopic) => {
    if (optInBusyId !== null) {
      return;
    }
    const next = !topic.optedIn;
    setOptInBusyId(topic.topicId);
    setOptInError(null);
    setTopicsNotice(null);
    try {
      const updated = await setRadarOptIn(
        agentId,
        topic.topicId,
        next,
        topic.version,
      );
      setTopics((current) =>
        current.map((entry) =>
          entry.topicId === updated.topicId ? updated : entry,
        ),
      );
      setTopicsNotice(
        next ? locale.radar.optedInNotice : locale.radar.pausedNotice,
      );
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        error.code === "NotFound"
      ) {
        void loadTopics(undefined, selectedTopicId ?? undefined);
      }
      setOptInError({
        topicId: topic.topicId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setOptInBusyId(null);
    }
  };

  const startEdit = (topic: RadarTopic) => {
    setEditingTopicId(topic.topicId);
    setEditForm(formFromTopic(topic));
    setEditOptedIn(topic.optedIn);
    setEditErrors({});
    setEditError(null);
    setTopicsNotice(null);
  };

  const cancelEdit = () => {
    setEditingTopicId(null);
    setEditForm(null);
    setEditErrors({});
    setEditError(null);
  };

  const setEditField = (field: TopicField, value: string) => {
    setEditForm((current) =>
      current === null ? current : { ...current, [field]: value },
    );
    setEditErrors((current) => ({ ...current, [field]: undefined }));
    setEditError(null);
  };

  const submitEdit = async (
    event: FormEvent<HTMLFormElement>,
    topic: RadarTopic,
  ) => {
    event.preventDefault();
    if (editBusyId !== null || editForm === null) {
      return;
    }
    const { errors, values } = validateTopicForm(editForm);
    setEditErrors(errors);
    setEditError(null);
    if (values === undefined) {
      return;
    }
    setEditBusyId(topic.topicId);
    try {
      const updated = await updateRadarTopic(agentId, topic.topicId, {
        ...values,
        expectedVersion: topic.version,
        optedIn: editOptedIn,
      });
      setTopics((current) =>
        current.map((entry) =>
          entry.topicId === updated.topicId ? updated : entry,
        ),
      );
      cancelEdit();
      setTopicsNotice(locale.radar.updatedNotice);
    } catch (error) {
      setEditError({
        topicId: topic.topicId,
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setEditBusyId(null);
    }
  };

  const selectedTopic =
    topics.find((topic) => topic.topicId === selectedTopicId) ?? null;

  const refreshTopics = () => {
    if (topicsState === "loading") {
      return;
    }
    setTopicsNotice(null);
    void loadTopics(undefined, selectedTopicId ?? undefined);
  };

  return (
    <div
      className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]"
      data-radar="view"
    >
      <div className="flex min-w-0 flex-col gap-4">
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-radar="topics-card"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.radar.topicsTitle}
            </CardTitle>
            <CardAction>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={topicsState === "loading"}
                onClick={refreshTopics}
                className="shape-control control-outline h-11"
                data-radar="refresh-topics"
              >
                {topicsState === "loading"
                  ? locale.radar.refreshing
                  : locale.radar.refresh}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            {topicsNotice !== null ? (
              <p role="status" className="text-sm text-success" data-radar="topics-notice">
                {topicsNotice}
              </p>
            ) : null}

            <section
              className="flex flex-col gap-2 border-b border-border/70 pb-4"
              data-radar="sources"
              data-sources-state={sourcesState}
            >
              <h3 className="font-heading text-base">
                {locale.radar.sourcesTitle}
              </h3>
              {sourcesState === "loading" ? (
                <p
                  role="status"
                  className="text-xs text-muted-foreground"
                  data-radar="sources-loading"
                >
                  {locale.radar.sourcesLoading}
                </p>
              ) : null}
              {sourcesState === "error" ? (
                <div
                  role="alert"
                  className="flex flex-col items-start gap-2 border-l-2 border-warning pl-3"
                  data-radar="sources-error"
                >
                  <p className="text-xs text-warning">
                    {sourcesError ?? locale.radar.sourcesLoadError}
                  </p>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    className="shape-control control-outline h-11"
                    onClick={() => {
                      void loadSources();
                    }}
                    data-radar-action="retry-sources"
                  >
                    {locale.boot.retry}
                  </Button>
                </div>
              ) : null}
              {sourcesState === "ready" && sources.length === 0 ? (
                <p
                  className="text-break text-xs text-muted-foreground"
                  data-radar="sources-empty"
                >
                  {locale.radar.sourcesEmpty}
                </p>
              ) : null}
              {sourcesState === "ready" && sources.length > 0 ? (
                <>
                  <p
                    className="text-xs text-muted-foreground"
                    data-radar="sources-summary"
                  >
                    {locale.radar.sourcesSummary.replace(
                      "{count}",
                      String(sources.length),
                    )}
                  </p>
                  <ul className="flex flex-col gap-1" data-radar="sources-list">
                    {sources.map((source) => (
                      <li
                        key={source.sourceId}
                        className="text-break text-xs"
                        data-radar-source={source.sourceId}
                      >
                        <span className="font-medium">{source.sourceId}</span>
                        <span className="text-muted-foreground">
                          {" "}
                          · {source.sourceClass} · {source.host}
                        </span>
                      </li>
                    ))}
                  </ul>
                </>
              ) : null}
              <p
                className="text-break text-xs text-muted-foreground"
                data-radar="no-network-note"
              >
                {locale.radar.noNetworkNote}
              </p>
            </section>

            {topicsState === "loading" ? (
              <p
                role="status"
                className="text-sm text-muted-foreground"
                data-radar="topics-loading"
              >
                {locale.radar.loading}
              </p>
            ) : null}

            {topicsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                data-radar="topics-error"
                data-error-kind={topicsError?.offline ? "network" : "http"}
              >
                <p className="text-sm text-destructive">
                  {topicsError?.message ?? locale.radar.loadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={refreshTopics}
                  data-radar-action="retry-topics"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}

            {topicsState === "ready" && topics.length === 0 ? (
              <div className="flex flex-col gap-1 py-1" data-radar="topics-empty">
                <p className="text-sm font-medium">{locale.radar.emptyTitle}</p>
                <p className="text-sm text-muted-foreground">
                  {locale.radar.emptyBody}
                </p>
              </div>
            ) : null}

            {topicsState === "ready" && topics.length > 0 ? (
              <ul className="flex flex-col gap-3" data-radar="topics">
                {topics.map((topic) => {
                  const expired = isExpired(topic);
                  const selected = topic.topicId === selectedTopicId;
                  const busy = optInBusyId === topic.topicId;
                  const actionError =
                    optInError?.topicId === topic.topicId
                      ? optInError.message
                      : null;
                  return (
                    <li
                      key={topic.topicId}
                      className="flex flex-col gap-3 border-b border-border/70 pb-4 last:border-b-0 last:pb-0"
                      data-radar-topic
                      data-topic-id={topic.topicId}
                      data-opted-in={String(topic.optedIn)}
                      data-expired={String(expired)}
                    >
                      <div className="flex min-w-0 flex-col gap-1.5">
                        <span
                          className="text-break text-sm font-medium"
                          data-radar="topic-question"
                        >
                          {topic.question}
                        </span>
                        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                          <span data-radar="topic-status">
                            {topicStatusLabel(topic)}
                          </span>
                          <span data-radar="topic-classes">
                            {locale.radar.allowedClassesLabel}:{" "}
                            {topic.allowedSourceClasses.join(", ")}
                          </span>
                          <span data-radar="topic-version">
                            {locale.radar.versionValue.replace(
                              "{version}",
                              String(topic.version),
                            )}
                          </span>
                        </div>
                        <p className="text-break text-xs text-muted-foreground" data-radar="topic-sources">
                          {locale.radar.allowedSourcesLabel}:{" "}
                          {topic.allowedSourceIds.length > 0
                            ? topic.allowedSourceIds.join(", ")
                            : locale.radar.sourcesAny}
                        </p>
                        <p className="text-break text-xs text-muted-foreground" data-radar="topic-search-terms">
                          {locale.radar.savedSourcesLabel}:{" "}
                          {topic.searchTerms.length > 0
                            ? topic.searchTerms.join(", ")
                            : locale.radar.searchTermsNone}
                        </p>
                      </div>

                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.radar.optInLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-radar="opt-in-state"
                          >
                            {topic.optedIn
                              ? locale.radar.optInOn
                              : locale.radar.optInOff}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.radar.lastExploredLabel}
                          </dt>
                          <dd className="text-break" data-radar="last-explored">
                            {topic.lastExploredAt != null
                              ? formatDateTime(topic.lastExploredAt)
                              : locale.radar.lastExploredNever}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.radar.budgetSummary
                              .replace("{sources}", String(topic.maxSources))
                              .replace(
                                "{discoveries}",
                                String(topic.maxDiscoveries),
                              )}
                          </dt>
                          <dd className="text-break flex flex-wrap gap-x-3 gap-y-1">
                            <span data-radar="deadline">
                              {locale.radar.deadlineValue.replace(
                                "{date}",
                                formatDateTime(topic.deadline),
                              )}
                            </span>
                            {topic.expiresAt != null ? (
                              <span data-radar="expires-at">
                                {locale.radar.expiresValue.replace(
                                  "{date}",
                                  formatDateTime(topic.expiresAt),
                                )}
                              </span>
                            ) : null}
                            <span data-radar="min-confidence">
                              {locale.radar.minConfidenceValue.replace(
                                "{value}",
                                topic.minConfidence.toFixed(2),
                              )}
                            </span>
                          </dd>
                        </div>
                      </dl>

                      <p
                        className={
                          expired
                            ? "text-break text-xs text-warning"
                            : "text-break text-xs text-muted-foreground"
                        }
                        data-radar="opt-in-note"
                      >
                        {expired
                          ? locale.radar.optInExpiredNote
                          : topic.optedIn
                            ? locale.radar.optInOnNote
                            : locale.radar.optInOffNote}
                      </p>

                      {actionError !== null ? (
                        <p
                          role="alert"
                          className="text-sm text-destructive"
                          data-radar="topic-error"
                        >
                          {actionError}
                        </p>
                      ) : null}

                      <div className="flex flex-wrap gap-2">
                        <Button
                          type="button"
                          variant={selected ? "primary" : "secondary"}
                          size="md"
                          aria-pressed={selected}
                          onClick={() => {
                            setSelectedTopicId(topic.topicId);
                            setTopicsNotice(null);
                          }}
                          className="shape-control control-outline h-11"
                          data-radar-action="select-topic"
                          data-topic-id={topic.topicId}
                        >
                          {locale.radar.selectTopic}
                        </Button>
                        <Button
                          type="button"
                          variant={topic.optedIn ? "secondary" : "primary"}
                          size="md"
                          disabled={busy || (!topic.optedIn && expired)}
                          onClick={() => {
                            void toggleOptIn(topic);
                          }}
                          className="shape-control control-outline h-11"
                          data-radar-action="toggle-opt-in"
                          data-topic-id={topic.topicId}
                          data-next-opted-in={String(!topic.optedIn)}
                        >
                          {busy
                            ? locale.radar.refreshing
                            : topic.optedIn
                              ? locale.radar.optInToggleOff
                              : locale.radar.optInToggleOn}
                        </Button>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={editBusyId !== null}
                          onClick={() => startEdit(topic)}
                          className="shape-control control-outline h-11"
                          data-radar-action="edit-topic"
                          data-topic-id={topic.topicId}
                        >
                          {editingTopicId === topic.topicId
                            ? locale.radar.editingTopic
                            : locale.radar.editTopic}
                        </Button>
                      </div>

                      {editingTopicId === topic.topicId && editForm !== null ? (
                        <form
                          onSubmit={(event) => {
                            void submitEdit(event, topic);
                          }}
                          noValidate
                          className="flex flex-col gap-3 border-l-2 border-border pl-3"
                          data-radar="edit-form"
                          data-topic-id={topic.topicId}
                        >
                          <h3 className="font-heading text-base">
                            {locale.radar.editTitle}
                          </h3>
                          <Input
                            label={locale.radar.questionLabel}
                            value={editForm.question}
                            onChange={(value) => setEditField("question", value)}
                            error={editErrors.question}
                            reserveErrorLine
                            disabled={editBusyId === topic.topicId}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-radar-edit-field="question"
                          />
                          <Input
                            label={locale.radar.sourceClassesLabel}
                            value={editForm.sourceClasses}
                            onChange={(value) =>
                              setEditField("sourceClasses", value)
                            }
                            error={editErrors.sourceClasses}
                            reserveErrorLine
                            disabled={editBusyId === topic.topicId}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-radar-edit-field="source-classes"
                          />
                          <Input
                            label={locale.radar.allowedSourceIdsLabel}
                            value={editForm.sourceIds}
                            onChange={(value) => setEditField("sourceIds", value)}
                            error={editErrors.sourceIds}
                            reserveErrorLine
                            disabled={editBusyId === topic.topicId}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-radar-edit-field="source-ids"
                          />
                          <Input
                            label={locale.radar.searchTermsLabel}
                            value={editForm.searchTerms}
                            onChange={(value) =>
                              setEditField("searchTerms", value)
                            }
                            error={editErrors.searchTerms}
                            reserveErrorLine
                            disabled={editBusyId === topic.topicId}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-radar-edit-field="search-terms"
                          />
                          <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                            <Input
                              label={locale.radar.maxSourcesLabel}
                              value={editForm.maxSources}
                              onChange={(value) =>
                                setEditField("maxSources", value)
                              }
                              error={editErrors.maxSources}
                              reserveErrorLine
                              disabled={editBusyId === topic.topicId}
                              inputMode="numeric"
                              autoComplete="off"
                              classNames={inputClassNames}
                              data-radar-edit-field="max-sources"
                            />
                            <Input
                              label={locale.radar.maxDiscoveriesLabel}
                              value={editForm.maxDiscoveries}
                              onChange={(value) =>
                                setEditField("maxDiscoveries", value)
                              }
                              error={editErrors.maxDiscoveries}
                              reserveErrorLine
                              disabled={editBusyId === topic.topicId}
                              inputMode="numeric"
                              autoComplete="off"
                              classNames={inputClassNames}
                              data-radar-edit-field="max-discoveries"
                            />
                          </div>
                          <Input
                            type="datetime-local"
                            label={locale.radar.deadlineLabel}
                            value={editForm.deadline}
                            onChange={(value) =>
                              setEditField("deadline", value)
                            }
                            error={editErrors.deadline}
                            reserveErrorLine
                            disabled={editBusyId === topic.topicId}
                            classNames={inputClassNames}
                            data-radar-edit-field="deadline"
                          />
                          <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                            <Input
                              label={locale.radar.minConfidenceLabel}
                              value={editForm.minConfidence}
                              onChange={(value) =>
                                setEditField("minConfidence", value)
                              }
                              error={editErrors.minConfidence}
                              reserveErrorLine
                              disabled={editBusyId === topic.topicId}
                              inputMode="decimal"
                              autoComplete="off"
                              classNames={inputClassNames}
                              data-radar-edit-field="min-confidence"
                            />
                            <Input
                              type="datetime-local"
                              label={locale.radar.expiresAtLabel}
                              value={editForm.expiresAt}
                              onChange={(value) =>
                                setEditField("expiresAt", value)
                              }
                              error={editErrors.expiresAt}
                              reserveErrorLine
                              disabled={editBusyId === topic.topicId}
                              classNames={inputClassNames}
                              data-radar-edit-field="expires-at"
                            />
                          </div>
                          <div className="flex flex-col gap-1.5">
                            <Button
                              type="button"
                              variant={editOptedIn ? "primary" : "secondary"}
                              size="md"
                              aria-pressed={editOptedIn}
                              disabled={editBusyId === topic.topicId}
                              onClick={() => setEditOptedIn((current) => !current)}
                              className="shape-control control-outline h-11 w-full sm:w-auto"
                              data-radar-action="edit-opt-in"
                            >
                              {editOptedIn
                                ? locale.radar.optInToggleOff
                                : locale.radar.optInToggleOn}
                            </Button>
                            <p className="text-break text-xs text-muted-foreground">
                              {editOptedIn
                                ? locale.radar.optInOnNote
                                : locale.radar.optInOffNote}
                            </p>
                          </div>
                          {editError?.topicId === topic.topicId ? (
                            <p
                              role="alert"
                              className="text-break text-sm text-destructive"
                              data-radar="edit-error"
                              data-error-code={editError.code}
                            >
                              {editError.message}
                            </p>
                          ) : null}
                          <div className="flex flex-wrap gap-2">
                            <Button
                              type="submit"
                              variant="primary"
                              size="md"
                              disabled={editBusyId === topic.topicId}
                              className="shape-control h-11"
                              data-radar-action="save-edit"
                            >
                              {editBusyId === topic.topicId
                                ? locale.radar.savingEdit
                                : locale.radar.saveEdit}
                            </Button>
                            <Button
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={editBusyId === topic.topicId}
                              onClick={cancelEdit}
                              className="shape-control control-outline h-11"
                              data-radar-action="cancel-edit"
                            >
                              {locale.radar.cancelEdit}
                            </Button>
                          </div>
                        </form>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : null}
          </CardContent>
        </Card>

        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-radar="discoveries-card"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.radar.discoveriesTitle}
            </CardTitle>
            <CardAction>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={
                  selectedTopicId === null || discoveriesState === "loading"
                }
                onClick={() => {
                  if (selectedTopicId !== null) {
                    void loadDiscoveries(selectedTopicId);
                  }
                }}
                className="shape-control control-outline h-11"
                data-radar="refresh-discoveries"
              >
                {discoveriesState === "loading"
                  ? locale.radar.refreshingDiscoveries
                  : locale.radar.refreshDiscoveries}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            {selectedTopic === null ? (
              <p className="text-sm text-muted-foreground" data-radar="no-topic">
                {locale.radar.noTopicSelected}
              </p>
            ) : (
              <>
                <div className="flex min-w-0 flex-col gap-1">
                  <span className="text-xs text-muted-foreground">
                    {locale.radar.selectedTopicLabel}
                  </span>
                  <span
                    className="text-break text-sm font-medium"
                    data-radar="selected-topic"
                    data-topic-id={selectedTopic.topicId}
                  >
                    {selectedTopic.question}
                  </span>
                </div>

                {discoveriesState === "loading" ? (
                  <p
                    role="status"
                    className="text-sm text-muted-foreground"
                    data-radar="discoveries-loading"
                  >
                    {locale.radar.discoveriesLoading}
                  </p>
                ) : null}

                {discoveriesState === "error" ? (
                  <div
                    role="alert"
                    className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                    data-radar="discoveries-error"
                    data-error-kind={
                      discoveriesError?.offline ? "network" : "http"
                    }
                  >
                    <p className="text-sm text-destructive">
                      {discoveriesError?.message ??
                        locale.radar.discoveriesLoadError}
                    </p>
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      className="shape-control control-outline h-11"
                      onClick={() => {
                        void loadDiscoveries(selectedTopic.topicId);
                      }}
                      data-radar-action="retry-discoveries"
                    >
                      {locale.boot.retry}
                    </Button>
                  </div>
                ) : null}

                {discoveriesState === "ready" &&
                discoveries.length === 0 ? (
                  <div
                    className="flex flex-col gap-1 py-1"
                    data-radar="discoveries-empty"
                  >
                    <p className="text-sm font-medium">
                      {locale.radar.discoveriesEmptyTitle}
                    </p>
                    <p className="text-sm text-muted-foreground">
                      {locale.radar.discoveriesEmptyBody}
                    </p>
                  </div>
                ) : null}

                {discoveriesState === "ready" && discoveries.length > 0 ? (
                  <div className="flex flex-col gap-2">
                    <p
                      role="status"
                      className="text-xs text-muted-foreground"
                      data-radar="discoveries-summary"
                    >
                      {locale.radar.discoveriesSummary.replace(
                        "{count}",
                        String(discoveries.length),
                      )}
                    </p>
                    <ul className="flex flex-col" data-radar="discoveries">
                      {discoveries.map((discovery) => {
                        const safeUrl = isSafeHttpsUrl(discovery.url);
                        return (
                          <li
                            key={discovery.discoveryId}
                            className="flex flex-col gap-2 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                            data-radar-discovery
                            data-discovery-id={discovery.discoveryId}
                          >
                            <span
                              className="text-break text-sm font-medium"
                              data-radar-discovery-field="title"
                            >
                              {discovery.title}
                            </span>
                            <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                              <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                                <dt className="text-muted-foreground">
                                  {locale.radar.urlLabel}
                                </dt>
                                <dd
                                  className="text-break"
                                  data-radar-discovery-field="url"
                                >
                                  {safeUrl ? (
                                    <a
                                      href={discovery.url}
                                      target="_blank"
                                      rel="noopener noreferrer nofollow"
                                      className="underline decoration-border underline-offset-4 transition-colors hover:text-foreground"
                                    >
                                      {discovery.url}
                                    </a>
                                  ) : (
                                    <>
                                      <span>{discovery.url}</span>
                                      <span className="block text-warning">
                                        {locale.radar.unsafeUrl}
                                      </span>
                                    </>
                                  )}
                                </dd>
                              </div>
                              <div className="flex min-w-0 flex-col gap-0.5">
                                <dt className="text-muted-foreground">
                                  {locale.radar.confidenceLabel}
                                </dt>
                                <dd data-radar-discovery-field="confidence">
                                  {discovery.confidence.toFixed(2)}
                                </dd>
                              </div>
                              <div className="flex min-w-0 flex-col gap-0.5">
                                <dt className="text-muted-foreground">
                                  {locale.radar.sourceClassLabel}
                                </dt>
                                <dd
                                  className="text-break"
                                  data-radar-discovery-field="source-class"
                                >
                                  {discovery.sourceClass}
                                </dd>
                              </div>
                              <div className="flex min-w-0 flex-col gap-0.5">
                                <dt className="text-muted-foreground">
                                  {locale.radar.publishedLabel}
                                </dt>
                                <dd
                                  className="text-break"
                                  data-radar-discovery-field="published"
                                >
                                  {formatDateTime(discovery.publishedAt)}
                                </dd>
                              </div>
                              <div className="flex min-w-0 flex-col gap-0.5">
                                <dt className="text-muted-foreground">
                                  {locale.radar.observedLabel}
                                </dt>
                                <dd
                                  className="text-break"
                                  data-radar-discovery-field="observed"
                                >
                                  {formatDateTime(discovery.observedAt)}
                                </dd>
                              </div>
                              <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                                <dt className="text-muted-foreground">
                                  {locale.radar.hashLabel}
                                </dt>
                                <dd
                                  className="text-break font-mono"
                                  data-radar-discovery-field="hash"
                                >
                                  {discovery.contentHash}
                                </dd>
                              </div>
                            </dl>
                          </li>
                        );
                      })}
                    </ul>
                  </div>
                ) : null}
              </>
            )}
          </CardContent>
        </Card>
      </div>

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-radar="create"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.radar.createTitle}
          </CardTitle>
        </CardHeader>
        <form onSubmit={submitCreate} noValidate>
          <CardContent className="flex flex-col gap-3">
            <Input
              ref={questionRef}
              label={locale.radar.questionLabel}
              placeholder={locale.radar.questionPlaceholder}
              value={form.question}
              onChange={(value) => setField("question", value)}
              error={formErrors.question}
              reserveErrorLine
              disabled={formBusy}
              maxLength={2_000}
              autoComplete="off"
              classNames={inputClassNames}
              data-radar-field="question"
            />
            <Input
              ref={sourceClassesRef}
              label={locale.radar.sourceClassesLabel}
              value={form.sourceClasses}
              onChange={(value) => setField("sourceClasses", value)}
              error={formErrors.sourceClasses}
              reserveErrorLine
              disabled={formBusy}
              autoComplete="off"
              classNames={inputClassNames}
              data-radar-field="source-classes"
            />
            <p className="px-1 text-xs text-muted-foreground">
              {locale.radar.sourceClassesHint}
            </p>
            <Input
              ref={sourceIdsRef}
              label={locale.radar.allowedSourceIdsLabel}
              value={form.sourceIds}
              onChange={(value) => setField("sourceIds", value)}
              error={formErrors.sourceIds}
              reserveErrorLine
              disabled={formBusy}
              autoComplete="off"
              classNames={inputClassNames}
              data-radar-field="source-ids"
            />
            <p className="px-1 text-xs text-muted-foreground">
              {locale.radar.allowedSourceIdsHint}
            </p>
            <Input
              ref={searchTermsRef}
              label={locale.radar.searchTermsLabel}
              value={form.searchTerms}
              onChange={(value) => setField("searchTerms", value)}
              error={formErrors.searchTerms}
              reserveErrorLine
              disabled={formBusy}
              autoComplete="off"
              classNames={inputClassNames}
              data-radar-field="search-terms"
            />
            <p className="px-1 text-xs text-muted-foreground">
              {locale.radar.searchTermsHint}
            </p>
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <Input
                ref={maxSourcesRef}
                label={locale.radar.maxSourcesLabel}
                value={form.maxSources}
                onChange={(value) => setField("maxSources", value)}
                error={formErrors.maxSources}
                reserveErrorLine
                disabled={formBusy}
                inputMode="numeric"
                autoComplete="off"
                classNames={inputClassNames}
                data-radar-field="max-sources"
              />
              <Input
                ref={maxDiscoveriesRef}
                label={locale.radar.maxDiscoveriesLabel}
                value={form.maxDiscoveries}
                onChange={(value) => setField("maxDiscoveries", value)}
                error={formErrors.maxDiscoveries}
                reserveErrorLine
                disabled={formBusy}
                inputMode="numeric"
                autoComplete="off"
                classNames={inputClassNames}
                data-radar-field="max-discoveries"
              />
            </div>
            <Input
              ref={deadlineRef}
              type="datetime-local"
              label={locale.radar.deadlineLabel}
              value={form.deadline}
              onChange={(value) => setField("deadline", value)}
              error={formErrors.deadline}
              reserveErrorLine
              disabled={formBusy}
              classNames={inputClassNames}
              data-radar-field="deadline"
            />
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <Input
                ref={minConfidenceRef}
                label={locale.radar.minConfidenceLabel}
                value={form.minConfidence}
                onChange={(value) => setField("minConfidence", value)}
                error={formErrors.minConfidence}
                reserveErrorLine
                disabled={formBusy}
                inputMode="decimal"
                autoComplete="off"
                classNames={inputClassNames}
                data-radar-field="min-confidence"
              />
              <Input
                ref={expiresAtRef}
                type="datetime-local"
                label={locale.radar.expiresAtLabel}
                value={form.expiresAt}
                onChange={(value) => setField("expiresAt", value)}
                error={formErrors.expiresAt}
                reserveErrorLine
                disabled={formBusy}
                classNames={inputClassNames}
                data-radar-field="expires-at"
              />
            </div>

            <div className="flex flex-col gap-2">
              <Button
                type="button"
                variant={optedIn ? "primary" : "secondary"}
                size="md"
                aria-pressed={optedIn}
                disabled={formBusy}
                onClick={() => setOptedIn((current) => !current)}
                className="shape-control control-outline h-11 w-full sm:w-auto"
                data-radar-action="create-opt-in"
              >
                {optedIn
                  ? locale.radar.optInToggleOff
                  : locale.radar.optInToggleOn}
              </Button>
              <p
                className="text-break text-xs text-muted-foreground"
                data-radar="create-opt-in-note"
              >
                {optedIn
                  ? locale.radar.optInOnNote
                  : locale.radar.optInDefaultNote}
              </p>
              <p
                className="text-break text-xs text-muted-foreground"
                data-radar="create-no-network-note"
              >
                {locale.radar.createOptInNote}
              </p>
            </div>

            {formError !== null ? (
              <div
                role="alert"
                className="border-l-2 border-destructive pl-3"
                data-radar="form-error"
              >
                <p className="text-sm text-destructive">{formError}</p>
              </div>
            ) : null}
            {formNotice !== null ? (
              <p role="status" className="text-sm text-success" data-radar="form-notice">
                {formNotice}
              </p>
            ) : null}
          </CardContent>
          <CardFooter className="justify-end">
            <Button
              type="submit"
              variant="primary"
              size="md"
              disabled={formBusy}
              className="shape-control h-11 w-full sm:w-auto"
              data-radar-action="create"
            >
              {formBusy ? locale.radar.creating : locale.radar.create}
            </Button>
          </CardFooter>
        </form>
      </Card>
    </div>
  );
}
