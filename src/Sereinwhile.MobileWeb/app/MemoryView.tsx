import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import {
  ApiRequestError,
  acceptMemoryCandidate,
  deleteMemory,
  deleteMemoryCandidate,
  excludeMemory,
  listMemoryCandidates,
  recallMemory,
  rejectMemoryCandidate,
  rememberMemory,
  supersedeMemory,
  type ChatAgent,
  type MemoryCandidate,
  type MemoryFact,
  type MemoryHit,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel } from "./useConfirmationKeys";

const ERROR_TABLE = locale.memory.errors as unknown as Record<string, string>;
const EXTRACTION = locale.memory.extraction;
const EXTRACTION_ERROR_TABLE = EXTRACTION.errors as unknown as Record<string, string>;
const DEFAULT_LIMIT = "12";

interface RecallFilters {
  query: string;
  subject: string;
  predicate: string;
  limit: string;
}

const DEFAULT_FILTERS: RecallFilters = {
  query: "",
  subject: "",
  predicate: "",
  limit: DEFAULT_LIMIT,
};

type ConfirmKind = "exclude" | "supersede" | "delete";

interface Confirmation {
  memoryId: string;
  kind: ConfirmKind;
}

interface MemoryWriteForm {
  subject: string;
  predicate: string;
  value: string;
  sourceKind: string;
  sourceReference: string;
  confidence: string;
  validUntil: string;
}

type WriteField = keyof MemoryWriteForm;
type RecallField = keyof RecallFilters;

const INITIAL_WRITE_FORM: MemoryWriteForm = {
  subject: "",
  predicate: "",
  value: "",
  sourceKind: "owner",
  sourceReference: "owner-ui",
  confidence: "0.9",
  validUntil: "",
};

interface MemoryViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

function memoryStatusLabel(status: string): string {
  if (status === "Active") {
    return locale.memory.statusActive;
  }
  if (status === "Superseded") {
    return locale.memory.statusSuperseded;
  }
  if (status === "Deleted") {
    return locale.memory.statusDeleted;
  }
  return status;
}

function localDateTimeInput(date: Date): string {
  const offset = date.getTimezoneOffset();
  const local = new Date(date.getTime() - offset * 60_000);
  return local.toISOString().slice(0, 16);
}

export function MemoryView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: MemoryViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="memory"
      title={locale.memory.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <MemoryPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function MemoryPanel({ agent, layout }: { agent: ChatAgent; layout: ChatLayout }) {
  const agentId = agent.agentId;
  const [filters, setFilters] = useState<RecallFilters>(DEFAULT_FILTERS);
  const [appliedFilters, setAppliedFilters] = useState<RecallFilters>(DEFAULT_FILTERS);
  const [filterErrors, setFilterErrors] = useState<Partial<Record<RecallField, string>>>({});
  const [recallState, setRecallState] = useState<"loading" | "ready" | "error">("loading");
  const [hits, setHits] = useState<MemoryHit[]>([]);
  const [considered, setConsidered] = useState(0);
  const [recallError, setRecallError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [confirmation, setConfirmation] = useState<Confirmation | null>(null);
  const [excludeUntil, setExcludeUntil] = useState("");
  const [excludeError, setExcludeError] = useState<string | undefined>(undefined);
  const [mutationBusy, setMutationBusy] = useState<Confirmation | null>(null);
  const [mutationError, setMutationError] = useState<{
    memoryId: string;
    message: string;
  } | null>(null);

  const [form, setForm] = useState<MemoryWriteForm>(INITIAL_WRITE_FORM);
  const [writeErrors, setWriteErrors] = useState<Partial<Record<WriteField, string>>>({});
  const [writeError, setWriteError] = useState<string | null>(null);
  const [writeBusy, setWriteBusy] = useState(false);
  const [writeNotice, setWriteNotice] = useState<string | null>(null);
  const [conflict, setConflict] = useState<MemoryFact | null | undefined>(undefined);

  const [candidatesState, setCandidatesState] = useState<"loading" | "ready" | "error">("loading");
  const [candidates, setCandidates] = useState<MemoryCandidate[]>([]);
  const [candidatesError, setCandidatesError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [candidateNotice, setCandidateNotice] = useState<string | null>(null);
  const [candidateAction, setCandidateAction] = useState<{
    candidateId: string;
    kind: "accept" | "reject" | "delete";
  } | null>(null);
  const [candidateError, setCandidateError] = useState<{
    candidateId: string;
    message: string;
  } | null>(null);
  const [candidateDeleteConfirm, setCandidateDeleteConfirm] = useState<string | null>(null);

  const recallEpoch = useRef(0);
  const candidatesEpoch = useRef(0);
  const candidateCancelRef = useRef<HTMLButtonElement | null>(null);
  const queryRef = useRef<HTMLInputElement | null>(null);
  const subjectRef = useRef<HTMLInputElement | null>(null);
  const predicateRef = useRef<HTMLInputElement | null>(null);
  const limitRef = useRef<HTMLInputElement | null>(null);
  const untilRef = useRef<HTMLInputElement | null>(null);
  const cancelRef = useRef<HTMLButtonElement | null>(null);
  const writeSubjectRef = useRef<HTMLInputElement | null>(null);
  const writePredicateRef = useRef<HTMLInputElement | null>(null);
  const writeValueRef = useRef<HTMLInputElement | null>(null);
  const writeSourceKindRef = useRef<HTMLInputElement | null>(null);
  const writeSourceReferenceRef = useRef<HTMLInputElement | null>(null);
  const writeConfidenceRef = useRef<HTMLInputElement | null>(null);
  const writeValidUntilRef = useRef<HTMLInputElement | null>(null);

  const loadRecall = useCallback(
    async (
      nextFilters: RecallFilters,
      signal?: AbortSignal,
    ): Promise<void> => {
      const epoch = ++recallEpoch.current;
      setRecallState("loading");
      setRecallError(null);
      setHits([]);
      setConsidered(0);
      try {
        const result = await recallMemory(
          agentId,
          {
            query: nextFilters.query,
            subject: nextFilters.subject,
            predicate: nextFilters.predicate,
            limit: Number(nextFilters.limit.trim()),
          },
          signal,
        );
        if (epoch !== recallEpoch.current || signal?.aborted) {
          return;
        }
        setHits(result.hits);
        setConsidered(result.considered);
        setRecallState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== recallEpoch.current
        ) {
          return;
        }
        setRecallState("error");
        setRecallError({
          message: errorMessageFor(error, ERROR_TABLE, locale.memory.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadRecall(DEFAULT_FILTERS, controller.signal);
    return () => {
      recallEpoch.current += 1;
      controller.abort();
    };
  }, [loadRecall]);

  const loadCandidates = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++candidatesEpoch.current;
      setCandidatesState("loading");
      setCandidatesError(null);
      try {
        const loaded = await listMemoryCandidates(agentId, "Pending", 50, signal);
        if (epoch !== candidatesEpoch.current || signal?.aborted) {
          return;
        }
        setCandidates(loaded);
        setCandidatesState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== candidatesEpoch.current
        ) {
          return;
        }
        setCandidatesState("error");
        setCandidatesError({
          message: errorMessageFor(error, EXTRACTION_ERROR_TABLE, EXTRACTION.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadCandidates(controller.signal);
    return () => {
      candidatesEpoch.current += 1;
      controller.abort();
    };
  }, [loadCandidates]);

  useEffect(() => {
    if (confirmation === null) {
      return;
    }
    if (confirmation.kind === "exclude") {
      untilRef.current?.focus();
    } else {
      cancelRef.current?.focus();
    }
  }, [confirmation]);

  useEffect(() => {
    if (candidateDeleteConfirm !== null) {
      candidateCancelRef.current?.focus();
    }
  }, [candidateDeleteConfirm]);

  useEscapeToCancel(confirmation !== null, () => {
    if (mutationBusy === null) {
      setConfirmation(null);
      setExcludeError(undefined);
      setMutationError(null);
    }
  });
  useEscapeToCancel(candidateDeleteConfirm !== null, () => {
    if (candidateAction === null) {
      setCandidateDeleteConfirm(null);
    }
  });

  const validateFilters = (
    candidate: RecallFilters,
  ): Partial<Record<RecallField, string>> => {
    const errors: Partial<Record<RecallField, string>> = {};
    if (candidate.query.trim().length > 512) {
      errors.query = ERROR_TABLE.queryTooLong;
    }
    if (candidate.subject.trim().length > 256) {
      errors.subject = ERROR_TABLE.fieldTooLong;
    }
    if (candidate.predicate.trim().length > 256) {
      errors.predicate = ERROR_TABLE.fieldTooLong;
    }
    const limitText = candidate.limit.trim();
    const limitValue = /^\d+$/.test(limitText) ? Number(limitText) : Number.NaN;
    if (!Number.isInteger(limitValue) || limitValue < 1 || limitValue > 64) {
      errors.limit = ERROR_TABLE.limitInvalid;
    }
    return errors;
  };

  const submitSearch = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (recallState === "loading") {
      return;
    }
    const errors = validateFilters(filters);
    setFilterErrors(errors);
    setNotice(null);
    setConfirmation(null);
    if (errors.query !== undefined) {
      queryRef.current?.focus();
      return;
    }
    if (errors.subject !== undefined) {
      subjectRef.current?.focus();
      return;
    }
    if (errors.predicate !== undefined) {
      predicateRef.current?.focus();
      return;
    }
    if (errors.limit !== undefined) {
      limitRef.current?.focus();
      return;
    }
    const next = { ...filters };
    setAppliedFilters(next);
    void loadRecall(next);
  };

  const refreshRecall = () => {
    if (recallState === "loading") {
      return;
    }
    setNotice(null);
    void loadRecall(appliedFilters);
  };

  const setFilterField = (field: RecallField, value: string) => {
    setFilters((current) => ({ ...current, [field]: value }));
    setFilterErrors((current) => ({ ...current, [field]: undefined }));
    setRecallError(null);
  };

  const setWriteField = (field: WriteField, value: string) => {
    setForm((current) => ({ ...current, [field]: value }));
    setWriteErrors((current) => ({ ...current, [field]: undefined }));
    setWriteError(null);
    setConflict(undefined);
  };

  const submitRemember = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (writeBusy) {
      return;
    }
    const subject = form.subject.trim();
    const predicate = form.predicate.trim();
    const value = form.value;
    const sourceKind = form.sourceKind.trim();
    const sourceReference = form.sourceReference.trim();
    const confidenceText = form.confidence.trim();
    const confidence = Number(confidenceText);
    let validUntil: string | undefined;
    const errors: Partial<Record<WriteField, string>> = {};

    if (subject.length === 0 || subject.length > 256) {
      errors.subject = ERROR_TABLE.subjectRequired;
    }
    if (predicate.length === 0 || predicate.length > 256) {
      errors.predicate = ERROR_TABLE.predicateRequired;
    }
    if (value.trim().length === 0 || value.length > 4096) {
      errors.value = ERROR_TABLE.valueRequired;
    }
    if (sourceKind.length === 0 || sourceKind.length > 128) {
      errors.sourceKind = ERROR_TABLE.sourceKindRequired;
    }
    if (sourceReference.length === 0 || sourceReference.length > 512) {
      errors.sourceReference = ERROR_TABLE.sourceReferenceRequired;
    }
    if (
      confidenceText.length === 0 ||
      !Number.isFinite(confidence) ||
      confidence < 0 ||
      confidence > 1
    ) {
      errors.confidence = ERROR_TABLE.confidenceInvalid;
    }
    if (form.validUntil.length > 0) {
      const parsed = new Date(form.validUntil);
      if (
        Number.isNaN(parsed.getTime()) ||
        parsed.getTime() <= Date.now()
      ) {
        errors.validUntil = ERROR_TABLE.validUntilInvalid;
      } else {
        validUntil = parsed.toISOString();
      }
    }

    setWriteErrors(errors);
    setWriteError(null);
    setConflict(undefined);
    setWriteNotice(null);
    if (errors.subject !== undefined) {
      writeSubjectRef.current?.focus();
      return;
    }
    if (errors.predicate !== undefined) {
      writePredicateRef.current?.focus();
      return;
    }
    if (errors.value !== undefined) {
      writeValueRef.current?.focus();
      return;
    }
    if (errors.sourceKind !== undefined) {
      writeSourceKindRef.current?.focus();
      return;
    }
    if (errors.sourceReference !== undefined) {
      writeSourceReferenceRef.current?.focus();
      return;
    }
    if (errors.confidence !== undefined) {
      writeConfidenceRef.current?.focus();
      return;
    }
    if (errors.validUntil !== undefined) {
      writeValidUntilRef.current?.focus();
      return;
    }

    setWriteBusy(true);
    try {
      const result = await rememberMemory(agentId, {
        subject,
        predicate,
        value,
        ...(validUntil !== undefined ? { validUntil } : {}),
        sourceId: `ui-${crypto.randomUUID()}`,
        sourceKind,
        sourceReference,
        confidence,
      });
      if (result.kind === "conflict") {
        setConflict(result.conflict ?? result.fact);
        void loadRecall(appliedFilters);
        return;
      }
      setWriteNotice(locale.memory.savedNotice);
      setForm((current) => ({
        ...current,
        subject: "",
        predicate: "",
        value: "",
        validUntil: "",
      }));
      void loadRecall(appliedFilters);
    } catch (error) {
      setWriteError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setWriteBusy(false);
    }
  };

  const openConfirmation = (memoryId: string, kind: ConfirmKind) => {
    setConfirmation({ memoryId, kind });
    setExcludeUntil(kind === "exclude" ? localDateTimeInput(new Date(Date.now() + 24 * 60 * 60 * 1000)) : "");
    setExcludeError(undefined);
    setMutationError(null);
    setNotice(null);
  };

  const cancelConfirmation = () => {
    if (mutationBusy !== null) {
      return;
    }
    setConfirmation(null);
    setExcludeError(undefined);
    setMutationError(null);
  };

  const confirmMutation = async (memoryId: string) => {
    if (confirmation === null || confirmation.memoryId !== memoryId || mutationBusy !== null) {
      return;
    }
    const kind = confirmation.kind;
    let untilIso: string | null = null;
    if (kind === "exclude") {
      const parsed = new Date(excludeUntil);
      if (
        excludeUntil.length === 0 ||
        Number.isNaN(parsed.getTime()) ||
        parsed.getTime() <= Date.now()
      ) {
        setExcludeError(ERROR_TABLE.excludeUntilInvalid);
        untilRef.current?.focus();
        return;
      }
      untilIso = parsed.toISOString();
    }
    setMutationBusy({ memoryId, kind });
    setMutationError(null);
    setNotice(null);
    try {
      if (kind === "exclude" && untilIso !== null) {
        await excludeMemory(agentId, memoryId, untilIso);
        setNotice(
          locale.memory.excludedNotice.replace(
            "{until}",
            formatDateTime(untilIso),
          ),
        );
      } else if (kind === "supersede") {
        await supersedeMemory(agentId, memoryId);
        setNotice(locale.memory.supersededNotice);
      } else if (kind === "delete") {
        await deleteMemory(agentId, memoryId);
        setNotice(locale.memory.deletedNotice);
      }
      setConfirmation(null);
      setExcludeError(undefined);
      await loadRecall(appliedFilters);
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "NotFound") {
        setConfirmation(null);
        await loadRecall(appliedFilters);
      }
      setMutationError({
        memoryId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setMutationBusy(null);
    }
  };

  const refreshCandidates = () => {
    if (candidatesState === "loading") {
      return;
    }
    setCandidateNotice(null);
    void loadCandidates();
  };

  const reviewCandidate = async (
    candidateId: string,
    kind: "accept" | "reject" | "delete",
  ) => {
    if (candidateAction !== null) {
      return;
    }
    setCandidateAction({ candidateId, kind });
    setCandidateError(null);
    setCandidateNotice(null);
    try {
      if (kind === "accept") {
        await acceptMemoryCandidate(agentId, candidateId);
        setCandidateNotice(EXTRACTION.acceptedNotice);
      } else if (kind === "reject") {
        await rejectMemoryCandidate(agentId, candidateId);
        setCandidateNotice(EXTRACTION.dismissedNotice);
      } else {
        await deleteMemoryCandidate(agentId, candidateId);
        setCandidateNotice(EXTRACTION.deletedNotice);
      }

      setCandidateDeleteConfirm(null);
      await loadCandidates();
      if (kind === "accept") {
        await loadRecall(appliedFilters);
      }
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "NotFound") {
        setCandidateDeleteConfirm(null);
        await loadCandidates();
      }
      setCandidateError({
        candidateId,
        message: errorMessageFor(error, EXTRACTION_ERROR_TABLE, EXTRACTION_ERROR_TABLE.Unknown),
      });
    } finally {
      setCandidateAction(null);
    }
  };

  const validityText = (fact: MemoryFact): string => {
    const from = formatDateTime(fact.validFrom);
    const until =
      fact.validUntil != null
        ? locale.memory.validityUntil.replace(
            "{until}",
            formatDateTime(fact.validUntil),
          )
        : locale.memory.validityOpen;
    return locale.memory.validityValue
      .replace("{from}", from)
      .replace("{until}", until);
  };

  const recallCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-memory="recall"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.memory.recallTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <form
          onSubmit={submitSearch}
          noValidate
          className="flex flex-col gap-3"
          data-memory="recall-form"
        >
          <div className="grid min-w-0 gap-3 sm:grid-cols-2">
            <Input
              ref={queryRef}
              label={locale.memory.queryLabel}
              placeholder={locale.memory.queryPlaceholder}
              value={filters.query}
              onChange={(value) => setFilterField("query", value)}
              error={filterErrors.query}
              reserveErrorLine
              disabled={recallState === "loading"}
              maxLength={512}
              autoComplete="off"
              classNames={inputClassNames}
              data-memory-field="query"
            />
            <Input
              ref={limitRef}
              label={locale.memory.limitLabel}
              value={filters.limit}
              onChange={(value) => setFilterField("limit", value)}
              error={filterErrors.limit}
              reserveErrorLine
              disabled={recallState === "loading"}
              inputMode="numeric"
              autoComplete="off"
              classNames={inputClassNames}
              data-memory-field="limit"
            />
            <Input
              ref={subjectRef}
              label={locale.memory.subjectLabel}
              placeholder={locale.memory.subjectPlaceholder}
              value={filters.subject}
              onChange={(value) => setFilterField("subject", value)}
              error={filterErrors.subject}
              reserveErrorLine
              disabled={recallState === "loading"}
              maxLength={256}
              autoComplete="off"
              classNames={inputClassNames}
              data-memory-field="subject"
            />
            <Input
              ref={predicateRef}
              label={locale.memory.predicateLabel}
              placeholder={locale.memory.predicatePlaceholder}
              value={filters.predicate}
              onChange={(value) => setFilterField("predicate", value)}
              error={filterErrors.predicate}
              reserveErrorLine
              disabled={recallState === "loading"}
              maxLength={256}
              autoComplete="off"
              classNames={inputClassNames}
              data-memory-field="predicate"
            />
          </div>
          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:items-center">
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={recallState === "loading"}
              onClick={refreshRecall}
              className="shape-control control-outline h-11 w-full sm:w-auto"
              data-memory-action="refresh"
            >
              {recallState === "loading"
                ? locale.memory.refreshing
                : locale.memory.refresh}
            </Button>
            <Button
              type="submit"
              variant="primary"
              size="md"
              disabled={recallState === "loading"}
              className="shape-control h-11 w-full sm:ml-auto sm:w-auto"
              data-memory-action="search"
            >
              {recallState === "loading"
                ? locale.memory.searching
                : locale.memory.search}
            </Button>
          </div>
        </form>

        {notice !== null ? (
          <p role="status" className="text-sm text-success" data-memory="notice">
            {notice}
          </p>
        ) : null}

        {recallState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-memory="loading">
            {locale.memory.loading}
          </p>
        ) : null}

        {recallState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-memory="error"
            data-error-kind={recallError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {recallError?.message ?? locale.memory.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={refreshRecall}
              data-memory-action="retry"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}

        {recallState === "ready" && hits.length === 0 ? (
          <div className="flex flex-col gap-1 py-1" data-memory="empty">
            <p className="text-sm font-medium">{locale.memory.emptyTitle}</p>
            <p className="text-sm text-muted-foreground">
              {locale.memory.emptyBody}
            </p>
          </div>
        ) : null}

        {recallState === "ready" && hits.length > 0 ? (
          <div className="flex flex-col gap-2" data-memory="results">
            <p role="status" className="text-xs text-muted-foreground" data-memory="summary">
              {locale.memory.resultsSummary
                .replace("{count}", String(hits.length))
                .replace("{considered}", String(considered))}
            </p>
            <ul className="flex flex-col" data-memory="recall-list">
              {hits.map((hit) => {
                const fact = hit.fact;
                const activeConfirmation =
                  confirmation?.memoryId === fact.memoryId
                    ? confirmation.kind
                    : null;
                const busy =
                  mutationBusy?.memoryId === fact.memoryId
                    ? mutationBusy.kind
                    : null;
                const disabled = mutationBusy !== null;
                const factMutationError =
                  mutationError?.memoryId === fact.memoryId
                    ? mutationError.message
                    : null;
                return (
                  <li
                    key={fact.memoryId}
                    className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                    data-memory-hit
                    data-memory-id={fact.memoryId}
                    data-memory-status={fact.status}
                  >
                    <div className="flex min-w-0 flex-col gap-1.5">
                      <span
                        className="text-break text-sm font-medium"
                        data-memory="fact-value"
                      >
                        {fact.value}
                      </span>
                      <p
                        className="text-break font-mono text-xs text-muted-foreground"
                        data-memory="fact-identity"
                      >
                        {fact.subject} / {fact.predicate}
                      </p>
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                        <span data-memory="fact-status">
                          {memoryStatusLabel(fact.status)}
                        </span>
                        <span>
                          {locale.memory.versionLabel.replace(
                            "{version}",
                            String(fact.version),
                          )}
                        </span>
                      </div>
                    </div>
                    <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.sourceLabel}
                        </dt>
                        <dd className="text-break" data-memory="fact-source">
                          {locale.memory.sourceValue
                            .replace("{kind}", fact.source.kind)
                            .replace("{reference}", fact.source.reference)}
                        </dd>
                      </div>
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.sourceIdLabel}
                        </dt>
                        <dd className="text-break" data-memory="fact-source-id">
                          {fact.source.sourceId}
                        </dd>
                      </div>
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.confidenceLabel}
                        </dt>
                        <dd data-memory="fact-confidence">
                          {fact.source.confidence.toFixed(2)}
                        </dd>
                      </div>
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.observedLabel}
                        </dt>
                        <dd className="text-break">
                          {formatDateTime(fact.source.observedAt)}
                        </dd>
                      </div>
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.validityLabel}
                        </dt>
                        <dd className="text-break" data-memory="fact-validity">
                          {validityText(fact)}
                        </dd>
                      </div>
                      {fact.excludedUntil != null ? (
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.memory.excludedUntilLabel}
                          </dt>
                          <dd className="text-break">
                            {formatDateTime(fact.excludedUntil)}
                          </dd>
                        </div>
                      ) : null}
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.memory.derivedFromLabel}
                        </dt>
                        <dd className="text-break" data-memory="fact-derived">
                          {fact.derivedFrom.length > 0
                            ? fact.derivedFrom.join(", ")
                            : locale.memory.derivedFromNone}
                        </dd>
                      </div>
                    </dl>

                    {factMutationError !== null ? (
                      <p role="alert" className="text-sm text-destructive">
                        {factMutationError}
                      </p>
                    ) : null}

                    <div
                      role="group"
                      aria-label={locale.memory.actionsLabel}
                      className="flex flex-wrap gap-2"
                    >
                      <Button
                        type="button"
                        variant="secondary"
                        size="md"
                        disabled={disabled}
                        onClick={() => openConfirmation(fact.memoryId, "exclude")}
                        className="shape-control control-outline h-11"
                        data-memory-action="exclude"
                        data-memory-id={fact.memoryId}
                      >
                        {locale.memory.exclude}
                      </Button>
                      <Button
                        type="button"
                        variant="secondary"
                        size="md"
                        disabled={disabled}
                        onClick={() => openConfirmation(fact.memoryId, "supersede")}
                        className="shape-control control-outline h-11"
                        data-memory-action="supersede"
                        data-memory-id={fact.memoryId}
                      >
                        {locale.memory.supersede}
                      </Button>
                      <Button
                        type="button"
                        variant="outline"
                        size="md"
                        disabled={disabled}
                        onClick={() => openConfirmation(fact.memoryId, "delete")}
                        className="shape-control h-11 text-destructive"
                        data-memory-action="delete"
                        data-memory-id={fact.memoryId}
                      >
                        {locale.memory.delete}
                      </Button>
                    </div>

                    {activeConfirmation !== null ? (
                      <section
                        role="group"
                        aria-label={
                          activeConfirmation === "exclude"
                            ? locale.memory.excludeTitle
                            : activeConfirmation === "supersede"
                              ? locale.memory.supersedeTitle
                              : locale.memory.deleteTitle
                        }
                        className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                        data-memory="confirm"
                        data-memory-confirm={activeConfirmation}
                      >
                        <h3 className="font-heading text-base">
                          {activeConfirmation === "exclude"
                            ? locale.memory.excludeTitle
                            : activeConfirmation === "supersede"
                              ? locale.memory.supersedeTitle
                              : locale.memory.deleteTitle}
                        </h3>
                        <p className="text-sm text-muted-foreground">
                          {activeConfirmation === "exclude"
                            ? locale.memory.excludeWarning
                            : activeConfirmation === "supersede"
                              ? locale.memory.supersedeWarning
                              : locale.memory.deleteWarning}
                        </p>
                        {activeConfirmation === "exclude" ? (
                          <Input
                            ref={untilRef}
                            type="datetime-local"
                            label={locale.memory.excludeUntilLabel}
                            value={excludeUntil}
                            onChange={(value) => {
                              setExcludeUntil(value);
                              setExcludeError(undefined);
                              setMutationError(null);
                            }}
                            error={excludeError}
                            reserveErrorLine
                            disabled={busy !== null}
                            classNames={inputClassNames}
                            data-memory-field="exclude-until"
                          />
                        ) : null}
                        <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                          <Button
                            ref={activeConfirmation !== "exclude" ? cancelRef : undefined}
                            type="button"
                            variant="secondary"
                            size="md"
                            disabled={busy !== null}
                            onClick={cancelConfirmation}
                            className="shape-control control-outline h-11"
                            data-memory-action="confirm-cancel"
                          >
                            {locale.memory.confirmCancel}
                          </Button>
                          <Button
                            type="button"
                            variant="outline"
                            size="md"
                            disabled={busy !== null}
                            onClick={() => {
                              void confirmMutation(fact.memoryId);
                            }}
                            className="shape-control h-11 text-destructive"
                            data-memory-action="confirm-submit"
                          >
                            {activeConfirmation === "exclude"
                              ? busy === "exclude"
                                ? locale.memory.excluding
                                : locale.memory.excludeConfirm
                              : activeConfirmation === "supersede"
                                ? busy === "supersede"
                                  ? locale.memory.superseding
                                  : locale.memory.supersedeConfirm
                                : busy === "delete"
                                  ? locale.memory.deleting
                                  : locale.memory.deleteConfirm}
                          </Button>
                        </div>
                      </section>
                    ) : null}
                  </li>
                );
              })}
            </ul>
          </div>
        ) : null}
      </CardContent>
    </Card>
  );

  const writeCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-memory="write"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.memory.writeTitle}
        </CardTitle>
      </CardHeader>
      <form onSubmit={submitRemember} noValidate className="flex flex-col gap-4">
        <CardContent className="flex flex-col gap-3">
          <Input
            ref={writeSubjectRef}
            label={locale.memory.writeSubjectLabel}
            value={form.subject}
            onChange={(value) => setWriteField("subject", value)}
            error={writeErrors.subject}
            reserveErrorLine
            disabled={writeBusy}
            maxLength={256}
            autoComplete="off"
            classNames={inputClassNames}
            data-memory-field="write-subject"
          />
          <Input
            ref={writePredicateRef}
            label={locale.memory.writePredicateLabel}
            value={form.predicate}
            onChange={(value) => setWriteField("predicate", value)}
            error={writeErrors.predicate}
            reserveErrorLine
            disabled={writeBusy}
            maxLength={256}
            autoComplete="off"
            classNames={inputClassNames}
            data-memory-field="write-predicate"
          />
          <Input
            ref={writeValueRef}
            label={locale.memory.writeValueLabel}
            value={form.value}
            onChange={(value) => setWriteField("value", value)}
            error={writeErrors.value}
            reserveErrorLine
            disabled={writeBusy}
            maxLength={4096}
            autoComplete="off"
            classNames={inputClassNames}
            data-memory-field="write-value"
          />
          <Input
            ref={writeSourceKindRef}
            label={locale.memory.writeSourceKindLabel}
            value={form.sourceKind}
            onChange={(value) => setWriteField("sourceKind", value)}
            error={writeErrors.sourceKind}
            reserveErrorLine
            disabled={writeBusy}
            maxLength={128}
            autoComplete="off"
            classNames={inputClassNames}
            data-memory-field="write-source-kind"
          />
          <Input
            ref={writeSourceReferenceRef}
            label={locale.memory.writeSourceReferenceLabel}
            value={form.sourceReference}
            onChange={(value) => setWriteField("sourceReference", value)}
            error={writeErrors.sourceReference}
            reserveErrorLine
            disabled={writeBusy}
            maxLength={512}
            autoComplete="off"
            classNames={inputClassNames}
            data-memory-field="write-source-reference"
          />
          <div className="grid min-w-0 gap-3 sm:grid-cols-2">
            <Input
              ref={writeConfidenceRef}
              label={locale.memory.writeConfidenceLabel}
              value={form.confidence}
              onChange={(value) => setWriteField("confidence", value)}
              error={writeErrors.confidence}
              reserveErrorLine
              disabled={writeBusy}
              inputMode="decimal"
              maxLength={8}
              autoComplete="off"
              classNames={inputClassNames}
              data-memory-field="write-confidence"
            />
            <Input
              ref={writeValidUntilRef}
              type="datetime-local"
              label={locale.memory.writeValidUntilLabel}
              value={form.validUntil}
              onChange={(value) => setWriteField("validUntil", value)}
              error={writeErrors.validUntil}
              reserveErrorLine
              disabled={writeBusy}
              classNames={inputClassNames}
              data-memory-field="write-valid-until"
            />
          </div>
          {writeError !== null ? (
            <div
              role="alert"
              className="border-l-2 border-destructive pl-3"
              data-memory="write-error"
            >
              <p className="text-sm text-destructive">{writeError}</p>
            </div>
          ) : null}
          {conflict !== undefined ? (
            <div
              role="alert"
              className="flex flex-col gap-1 border-l-2 border-warning pl-3"
              data-memory="conflict"
            >
              <p className="text-sm font-medium text-warning">
                {locale.memory.conflictTitle}
              </p>
              <p className="text-break text-sm text-muted-foreground">
                {conflict !== null
                  ? locale.memory.conflictBody
                      .replace("{subject}", conflict.subject)
                      .replace("{predicate}", conflict.predicate)
                      .replace("{value}", conflict.value)
                  : locale.memory.conflictUnknown}
              </p>
              {conflict !== null ? (
                <p className="text-break text-xs text-muted-foreground">
                  {memoryStatusLabel(conflict.status)} ·{" "}
                  {validityText(conflict)}
                </p>
              ) : null}
            </div>
          ) : null}
          {writeNotice !== null ? (
            <p role="status" className="text-sm text-success" data-memory="write-notice">
              {writeNotice}
            </p>
          ) : null}
        </CardContent>
        <CardFooter className="justify-end">
          <Button
            type="submit"
            variant="primary"
            size="md"
            disabled={writeBusy}
            className="shape-control h-11 w-full sm:w-auto"
            data-memory-action="remember"
          >
            {writeBusy ? locale.memory.remembering : locale.memory.remember}
          </Button>
        </CardFooter>
      </form>
    </Card>
  );

  const reviewCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-memory-review="panel"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {EXTRACTION.title}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <p className="text-break text-sm text-muted-foreground" data-memory-review="description">
          {EXTRACTION.description}
        </p>
        <div className="flex flex-wrap items-center gap-3">
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={candidatesState === "loading" || candidateAction !== null}
            onClick={refreshCandidates}
            className="shape-control control-outline h-11"
            data-memory-review-action="refresh"
          >
            {candidatesState === "loading" ? EXTRACTION.refreshing : EXTRACTION.refresh}
          </Button>
          {candidatesState === "ready" ? (
            <span
              role="status"
              className="text-xs text-muted-foreground"
              data-memory-review="summary"
            >
              {EXTRACTION.summary.replace("{count}", String(candidates.length))}
            </span>
          ) : null}
        </div>

        {candidateNotice !== null ? (
          <p role="status" className="text-break text-sm text-success" data-memory-review="notice">
            {candidateNotice}
          </p>
        ) : null}

        {candidatesState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-memory-review="loading">
            {EXTRACTION.loading}
          </p>
        ) : null}

        {candidatesState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-memory-review="error"
            data-error-kind={candidatesError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {candidatesError?.message ?? EXTRACTION.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={refreshCandidates}
              data-memory-review-action="retry"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}

        {candidatesState === "ready" && candidates.length === 0 ? (
          <div className="flex flex-col gap-1 py-1" data-memory-review="empty">
            <p className="text-sm font-medium">{EXTRACTION.emptyTitle}</p>
            <p className="text-sm text-muted-foreground">{EXTRACTION.emptyBody}</p>
          </div>
        ) : null}

        {candidatesState === "ready" && candidates.length > 0 ? (
          <ul className="flex flex-col" data-memory-review="list">
            {candidates.map((candidate) => {
              const busy =
                candidateAction?.candidateId === candidate.candidateId
                  ? candidateAction.kind
                  : null;
              const disabled = candidateAction !== null;
              const candidateFailure =
                candidateError?.candidateId === candidate.candidateId
                  ? candidateError.message
                  : null;
              const confirmDelete = candidateDeleteConfirm === candidate.candidateId;
              return (
                <li
                  key={candidate.candidateId}
                  className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                  data-memory-review="candidate"
                  data-candidate-id={candidate.candidateId}
                  data-candidate-status={candidate.status}
                >
                  <div className="flex min-w-0 flex-col gap-1.5">
                    <span
                      className="text-break text-sm font-medium"
                      data-memory-review="candidate-value"
                    >
                      {candidate.value}
                    </span>
                    <p
                      className="text-break font-mono text-xs text-muted-foreground"
                      data-memory-review="candidate-identity"
                    >
                      {candidate.subject} / {candidate.predicate}
                    </p>
                  </div>
                  <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.confidenceLabel}</dt>
                      <dd data-memory-review="candidate-confidence">
                        {candidate.confidence.toFixed(2)}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.createdLabel}</dt>
                      <dd className="text-break" data-memory-review="candidate-created">
                        {formatDateTime(candidate.createdAt)}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.sourceLabel}</dt>
                      <dd
                        className="text-break font-mono"
                        data-memory-review="candidate-conversation"
                      >
                        {candidate.sourceConversationId}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.cycleLabel}</dt>
                      <dd className="text-break font-mono" data-memory-review="candidate-cycle">
                        {candidate.cycleId}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.userMessageLabel}</dt>
                      <dd
                        className="text-break font-mono"
                        data-memory-review="candidate-user-message"
                      >
                        {candidate.sourceUserMessageId}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">{EXTRACTION.assistantMessageLabel}</dt>
                      <dd
                        className="text-break font-mono"
                        data-memory-review="candidate-assistant-message"
                      >
                        {candidate.sourceAssistantMessageId}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                      <dt className="text-muted-foreground">{EXTRACTION.modelLabel}</dt>
                      <dd className="text-break" data-memory-review="candidate-model">
                        {candidate.modelProvider} / {candidate.modelId}
                      </dd>
                    </div>
                  </dl>

                  {candidateFailure !== null ? (
                    <p role="alert" className="text-break text-sm text-destructive">
                      {candidateFailure}
                    </p>
                  ) : null}

                  <div
                    role="group"
                    aria-label={EXTRACTION.actionsLabel}
                    className="flex flex-wrap gap-2"
                  >
                    <Button
                      type="button"
                      variant="primary"
                      size="md"
                      disabled={disabled}
                      onClick={() => {
                        void reviewCandidate(candidate.candidateId, "accept");
                      }}
                      className="shape-control h-11"
                      data-memory-review-action="accept"
                      data-candidate-id={candidate.candidateId}
                    >
                      {busy === "accept" ? EXTRACTION.accepting : EXTRACTION.accept}
                    </Button>
                    <Button
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={disabled}
                      onClick={() => {
                        void reviewCandidate(candidate.candidateId, "reject");
                      }}
                      className="shape-control control-outline h-11"
                      data-memory-review-action="dismiss"
                      data-candidate-id={candidate.candidateId}
                    >
                      {busy === "reject" ? EXTRACTION.dismissing : EXTRACTION.dismiss}
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="md"
                      disabled={disabled}
                      onClick={() => {
                        setCandidateDeleteConfirm(candidate.candidateId);
                        setCandidateError(null);
                        setCandidateNotice(null);
                      }}
                      className="shape-control h-11 text-destructive"
                      data-memory-review-action="delete"
                      data-candidate-id={candidate.candidateId}
                    >
                      {EXTRACTION.delete}
                    </Button>
                  </div>

                  {confirmDelete ? (
                    <section
                      role="group"
                      aria-label={EXTRACTION.deleteTitle}
                      className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                      data-memory-review="confirm"
                    >
                      <h3 className="font-heading text-base">{EXTRACTION.deleteTitle}</h3>
                      <p className="text-sm text-muted-foreground">
                        {EXTRACTION.deleteWarning}
                      </p>
                      <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                        <Button
                          ref={candidateCancelRef}
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={busy !== null}
                          onClick={() => {
                            setCandidateDeleteConfirm(null);
                            setCandidateError(null);
                          }}
                          className="shape-control control-outline h-11"
                          data-memory-review-action="confirm-cancel"
                        >
                          {EXTRACTION.confirmCancel}
                        </Button>
                        <Button
                          type="button"
                          variant="outline"
                          size="md"
                          disabled={busy !== null}
                          onClick={() => {
                            void reviewCandidate(candidate.candidateId, "delete");
                          }}
                          className="shape-control h-11 text-destructive"
                          data-memory-review-action="confirm-delete"
                        >
                          {busy === "delete" ? EXTRACTION.deleting : EXTRACTION.deleteConfirm}
                        </Button>
                      </div>
                    </section>
                  ) : null}
                </li>
              );
            })}
          </ul>
        ) : null}
      </CardContent>
    </Card>
  );

  return (
    <div className="flex min-w-0 flex-col gap-4" data-memory="view">
      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_380px]">
        {recallCard}
        {writeCard}
      </div>
      {reviewCard}
    </div>
  );
}
