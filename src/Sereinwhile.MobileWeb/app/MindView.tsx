import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ArrowChevronDown } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/motion/dropdown-menu";
import { Input } from "@/components/motion/input";
import {
  ApiRequestError,
  addJournalEntry,
  getMind,
  listMindJournal,
  updateMind,
  type ChatAgent,
  type JournalEntry,
  type JournalQuery,
  type MindState,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";

const ERROR_TABLE = locale.mind.errors as unknown as Record<string, string>;
const JOURNAL_KINDS = ["Note", "Reflection", "Observation", "Decision"] as const;
const JOURNAL_VISIBILITIES = ["Private", "Shared"] as const;
type JournalKind = (typeof JOURNAL_KINDS)[number];
type JournalVisibility = (typeof JOURNAL_VISIBILITIES)[number];

interface MindViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface JournalFilters {
  kind: "" | JournalKind;
  source: string;
  evidence: string;
  visibility: "" | JournalVisibility;
  from: string;
  to: string;
}

const EMPTY_FILTERS: JournalFilters = {
  kind: "",
  source: "",
  evidence: "",
  visibility: "",
  from: "",
  to: "",
};

function toIso(value: string): string | undefined {
  if (!value) {
    return undefined;
  }
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? undefined : date.toISOString();
}

function toQuery(filters: JournalFilters): JournalQuery {
  return {
    kind: filters.kind || undefined,
    source: filters.source.trim() || undefined,
    evidence: filters.evidence.trim() || undefined,
    visibility: filters.visibility || undefined,
    from: toIso(filters.from),
    to: toIso(filters.to),
    limit: 50,
  };
}

function kindLabel(kind: string): string {
  const table = locale.mind.kinds as unknown as Record<string, string>;
  return table[kind] ?? kind;
}

function visibilityLabel(visibility: string): string {
  const table = locale.mind.visibilities as unknown as Record<string, string>;
  return table[visibility] ?? visibility;
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
}

export function MindView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: MindViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="mind"
      title={locale.mind.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => <MindPanel key={agent.agentId} agent={agent} layout={layout} />}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function MindPanel({ agent, layout }: { agent: ChatAgent; layout: ChatLayout }) {
  const agentId = agent.agentId;
  const [mindState, setMindState] = useState<"loading" | "ready" | "error">("loading");
  const [mind, setMind] = useState<MindState | null>(null);
  const [mindError, setMindError] = useState<{ message: string; offline: boolean } | null>(null);
  const [keyInput, setKeyInput] = useState("");
  const [valueInput, setValueInput] = useState("");
  const [mindBusy, setMindBusy] = useState(false);
  const [mindSaveError, setMindSaveError] = useState<{ message: string; code: string } | null>(null);
  const [mindNotice, setMindNotice] = useState<string | null>(null);

  const [journalState, setJournalState] = useState<"loading" | "ready" | "error">("loading");
  const [entries, setEntries] = useState<JournalEntry[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [journalError, setJournalError] = useState<{ message: string; offline: boolean } | null>(null);
  const [filters, setFilters] = useState<JournalFilters>(EMPTY_FILTERS);
  const [appliedQuery, setAppliedQuery] = useState<JournalQuery>({ limit: 50 });
  const [moreBusy, setMoreBusy] = useState(false);
  const [journalNotice, setJournalNotice] = useState<string | null>(null);
  const [journalFormError, setJournalFormError] = useState<string | null>(null);
  const [journalBusy, setJournalBusy] = useState(false);
  const [journalKind, setJournalKind] = useState<JournalKind>("Note");
  const [journalVisibility, setJournalVisibility] = useState<JournalVisibility>("Private");
  const [journalSource, setJournalSource] = useState("owner");
  const [journalContent, setJournalContent] = useState("");
  const [journalTags, setJournalTags] = useState("");
  const [journalEvidence, setJournalEvidence] = useState("");

  const mindEpoch = useRef(0);
  const journalEpoch = useRef(0);

  const loadMind = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++mindEpoch.current;
    setMindState("loading");
    setMindError(null);
    try {
      const loaded = await getMind(agentId, signal);
      if (epoch !== mindEpoch.current || signal?.aborted) return;
      setMind(loaded);
      setMindState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== mindEpoch.current) return;
      setMindState("error");
      setMindError({ message: errorMessageFor(error, ERROR_TABLE, locale.mind.loadError), offline: errorCode(error) === "Network" });
    }
  }, [agentId]);

  const loadJournal = useCallback(async (query: JournalQuery, signal?: AbortSignal) => {
    const epoch = ++journalEpoch.current;
    setJournalState("loading");
    setJournalError(null);
    try {
      const page = await listMindJournal(agentId, query, signal);
      if (epoch !== journalEpoch.current || signal?.aborted) return;
      setEntries(page.entries);
      setNextCursor(page.nextCursor ?? null);
      setJournalState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== journalEpoch.current) return;
      setJournalState("error");
      setJournalError({ message: errorMessageFor(error, ERROR_TABLE, locale.mind.journalLoadError), offline: errorCode(error) === "Network" });
    }
  }, [agentId]);

  useEffect(() => {
    const controller = new AbortController();
    void loadMind(controller.signal);
    void loadJournal(appliedQuery, controller.signal);
    return () => controller.abort();
  }, [loadMind, loadJournal, appliedQuery]);

  const refreshAll = () => {
    void loadMind();
    void loadJournal(appliedQuery);
  };

  const applyFilters = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setJournalNotice(null);
    setAppliedQuery(toQuery(filters));
  };

  const clearFilters = () => {
    setFilters(EMPTY_FILTERS);
    setAppliedQuery({ limit: 50 });
  };

  const loadMore = async () => {
    if (!nextCursor || moreBusy) return;
    const epoch = journalEpoch.current;
    setMoreBusy(true);
    try {
      const page = await listMindJournal(agentId, { ...appliedQuery, cursor: nextCursor });
      if (epoch !== journalEpoch.current) return;
      setEntries((current) => [...current, ...page.entries]);
      setNextCursor(page.nextCursor ?? null);
    } catch (error) {
      if (isAbortError(error)) return;
      setJournalError({ message: errorMessageFor(error, ERROR_TABLE, locale.mind.journalLoadError), offline: errorCode(error) === "Network" });
    } finally {
      setMoreBusy(false);
    }
  };

  const saveMind = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (mindBusy || mind === null) return;
    const key = keyInput.trim();
    if (key.length === 0 || key.length > 128 || /[\u0000-\u001f\u007f]/.test(key)) {
      setMindSaveError({ message: locale.mind.valueKeyRequired, code: "InvalidRequest" });
      return;
    }
    if (valueInput.trim().length === 0 || valueInput.length > 4096) {
      setMindSaveError({ message: locale.mind.valueRequired, code: "InvalidRequest" });
      return;
    }
    setMindBusy(true);
    setMindSaveError(null);
    setMindNotice(null);
    try {
      const updated = await updateMind(agentId, {
        expectedVersion: mind.version,
        values: { ...mind.values, [key]: valueInput },
      });
      setMind(updated);
      setKeyInput("");
      setValueInput("");
      setMindNotice(locale.mind.savedNotice);
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setMindSaveError({ message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown), code });
      if (error instanceof ApiRequestError && error.code === "VersionConflict") {
        void loadMind();
      }
    } finally {
      setMindBusy(false);
    }
  };

  const submitJournal = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (journalBusy) return;
    const content = journalContent;
    if (content.trim().length === 0 || content.length > 8000) {
      setJournalFormError(locale.mind.journalContentRequired);
      return;
    }
    const source = journalSource.trim();
    if (source.length === 0 || source.length > 64 || !/^[A-Za-z0-9._-]+$/.test(source)) {
      setJournalFormError(locale.mind.journalSourceInvalid);
      return;
    }
    setJournalBusy(true);
    setJournalFormError(null);
    setJournalNotice(null);
    try {
      await addJournalEntry(agentId, {
        kind: journalKind,
        source,
        content,
        tags: splitList(journalTags),
        evidenceRefs: splitList(journalEvidence),
        visibility: journalVisibility,
      });
      setJournalContent("");
      setJournalTags("");
      setJournalEvidence("");
      setJournalNotice(locale.mind.journalSavedNotice);
      await loadJournal(appliedQuery);
    } catch (error) {
      setJournalFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setJournalBusy(false);
    }
  };

  const values = mind ? Object.entries(mind.values) : [];

  return (
    <div className="flex min-w-0 flex-col gap-4" data-mind="view">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-xs text-muted-foreground">
          {mind ? locale.mind.versionLabel.replace("{version}", String(mind.version)) : ""}
        </p>
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={mindState === "loading" && journalState === "loading"}
          onClick={refreshAll}
          className="shape-control control-outline h-11"
          data-mind="refresh"
        >
          {mindState === "loading" || journalState === "loading" ? locale.mind.refreshing : locale.mind.refresh}
        </Button>
      </div>

      {mindNotice !== null ? (
        <p role="status" className="text-sm text-success" data-mind="notice">{mindNotice}</p>
      ) : null}

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-mind="status-card"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.mind.statusTitle}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          {mindState === "loading" ? (
            <p role="status" className="text-sm text-muted-foreground" data-mind="loading">{locale.mind.loading}</p>
          ) : null}
          {mindState === "error" ? (
            <div role="alert" className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3" data-mind="error">
              <p className="text-sm text-destructive">{mindError?.message ?? locale.mind.loadError}</p>
              {mindError?.offline ? <p className="text-xs text-muted-foreground">{locale.mind.offline}</p> : null}
              <Button type="button" variant="secondary" size="sm" className="shape-control control-outline h-11" onClick={() => void loadMind()}>
                {locale.mind.refresh}
              </Button>
            </div>
          ) : null}
          {mindState === "ready" && mind !== null ? (
            <>
              <dl className="grid grid-cols-1 gap-1 text-xs sm:grid-cols-2">
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">{locale.mind.updatedLabel}</dt>
                  <dd className="text-break" data-mind="updated">
                    {mind.updatedAt ? formatDateTime(mind.updatedAt) : locale.mind.updatedNever}
                  </dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">{locale.mind.versionLabel.replace("{version}", "")}</dt>
                  <dd className="font-mono" data-mind="version">{mind.version}</dd>
                </div>
              </dl>
              <h3 className="font-heading text-base">{locale.mind.valuesTitle}</h3>
              {values.length === 0 ? (
                <p className="text-sm text-muted-foreground" data-mind="values-empty">{locale.mind.valuesEmpty}</p>
              ) : (
                <dl className="flex flex-col gap-2" data-mind="values">
                  {values.map(([key, value]) => (
                    <div key={key} className="flex min-w-0 flex-col gap-0.5 border-t border-border/70 pt-2 text-xs">
                      <dt className="text-break font-medium">{key}</dt>
                      <dd className="text-break whitespace-pre-wrap" data-mind-value={key}>{value}</dd>
                    </div>
                  ))}
                </dl>
              )}
              <form onSubmit={saveMind} noValidate className="flex flex-col gap-3 border-t border-border/70 pt-4" data-mind="form">
                <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                  <Input
                    label={locale.mind.keyLabel}
                    type="text"
                    value={keyInput}
                    onChange={(value) => setKeyInput(value)}
                    className="w-full"
                    classNames={inputClassNames}
                    disabled={mindBusy}
                    data-mind-field="key"
                  />
                  <Input
                    label={locale.mind.valueLabel}
                    type="text"
                    value={valueInput}
                    onChange={(value) => setValueInput(value)}
                    className="w-full"
                    classNames={inputClassNames}
                    disabled={mindBusy}
                    data-mind-field="value"
                  />
                </div>
                {mindSaveError !== null ? (
                  <p role="alert" className="text-sm text-destructive" data-mind="save-error" data-error-code={mindSaveError.code}>
                    {mindSaveError.message}
                  </p>
                ) : null}
                <div>
                  <Button
                    type="submit"
                    variant="primary"
                    size="md"
                    disabled={mindBusy}
                    className="shape-control h-11"
                    data-mind-action="save"
                  >
                    {mindBusy ? locale.mind.saving : locale.mind.save}
                  </Button>
                </div>
              </form>
            </>
          ) : null}
        </CardContent>
      </Card>

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-journal="card"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.mind.journalTitle}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <form onSubmit={applyFilters} className="flex flex-col gap-3 border-b border-border/70 pb-4" data-journal="filters">
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <div className="flex flex-col gap-1.5">
                <span className="px-1 text-sm font-medium">{locale.mind.filterKindLabel}</span>
                <DropdownMenu>
                  <DropdownMenuTrigger>
                    <Button
                      type="button"
                      variant="secondary"
                      size="md"
                      className="shape-control control-outline h-11 w-full justify-between gap-2"
                      data-journal-filter="kind"
                    >
                      <span className="truncate">{filters.kind ? kindLabel(filters.kind) : locale.mind.filterAll}</span>
                      <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent side="bottom" align="start" className="shape-card w-56 max-w-[calc(100vw-2rem)]">
                    <DropdownMenuLabel>{locale.mind.filterKindLabel}</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={filters.kind}
                      onValueChange={(value) => setFilters((current) => ({ ...current, kind: value as "" | JournalKind }))}
                    >
                      <DropdownMenuRadioItem value="" closeOnSelect textValue={locale.mind.filterAll}>
                        <span className="min-w-0 flex-1 truncate">{locale.mind.filterAll}</span>
                      </DropdownMenuRadioItem>
                      {JOURNAL_KINDS.map((kind) => (
                        <DropdownMenuRadioItem key={kind} value={kind} closeOnSelect textValue={kindLabel(kind)}>
                          <span className="min-w-0 flex-1 truncate">{kindLabel(kind)}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
              <div className="flex flex-col gap-1.5">
                <span className="px-1 text-sm font-medium">{locale.mind.filterVisibilityLabel}</span>
                <DropdownMenu>
                  <DropdownMenuTrigger>
                    <Button
                      type="button"
                      variant="secondary"
                      size="md"
                      className="shape-control control-outline h-11 w-full justify-between gap-2"
                      data-journal-filter="visibility"
                    >
                      <span className="truncate">{filters.visibility ? visibilityLabel(filters.visibility) : locale.mind.filterAll}</span>
                      <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent side="bottom" align="start" className="shape-card w-56 max-w-[calc(100vw-2rem)]">
                    <DropdownMenuLabel>{locale.mind.filterVisibilityLabel}</DropdownMenuLabel>
                    <DropdownMenuRadioGroup
                      value={filters.visibility}
                      onValueChange={(value) => setFilters((current) => ({ ...current, visibility: value as "" | JournalVisibility }))}
                    >
                      <DropdownMenuRadioItem value="" closeOnSelect textValue={locale.mind.filterAll}>
                        <span className="min-w-0 flex-1 truncate">{locale.mind.filterAll}</span>
                      </DropdownMenuRadioItem>
                      {JOURNAL_VISIBILITIES.map((visibility) => (
                        <DropdownMenuRadioItem key={visibility} value={visibility} closeOnSelect textValue={visibilityLabel(visibility)}>
                          <span className="min-w-0 flex-1 truncate">{visibilityLabel(visibility)}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
              <Input label={locale.mind.filterSourceLabel} type="text" value={filters.source} onChange={(value) => setFilters((current) => ({ ...current, source: value }))} className="w-full" classNames={inputClassNames} data-journal-filter="source" />
              <Input label={locale.mind.filterEvidenceLabel} type="text" value={filters.evidence} onChange={(value) => setFilters((current) => ({ ...current, evidence: value }))} className="w-full" classNames={inputClassNames} data-journal-filter="evidence" />
              <Input label={locale.mind.filterFromLabel} type="datetime-local" value={filters.from} onChange={(value) => setFilters((current) => ({ ...current, from: value }))} className="w-full" classNames={inputClassNames} data-journal-filter="from" />
              <Input label={locale.mind.filterToLabel} type="datetime-local" value={filters.to} onChange={(value) => setFilters((current) => ({ ...current, to: value }))} className="w-full" classNames={inputClassNames} data-journal-filter="to" />
            </div>
            <div className="flex flex-wrap gap-2">
              <Button type="submit" variant="secondary" size="md" className="shape-control control-outline h-11" data-journal-filter-action="apply">
                {locale.mind.filterApply}
              </Button>
              <Button type="button" variant="ghost" size="md" className="shape-control h-11" onClick={clearFilters} data-journal-filter-action="clear">
                {locale.mind.filterClear}
              </Button>
            </div>
          </form>

          {journalNotice !== null ? (
            <p role="status" className="text-sm text-success" data-journal="notice">{journalNotice}</p>
          ) : null}
          {journalState === "loading" ? (
            <p role="status" className="text-sm text-muted-foreground" data-journal="loading">{locale.mind.journalLoading}</p>
          ) : null}
          {journalState === "error" ? (
            <div role="alert" className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3" data-journal="error">
              <p className="text-sm text-destructive">{journalError?.message ?? locale.mind.journalLoadError}</p>
              {journalError?.offline ? <p className="text-xs text-muted-foreground">{locale.mind.offline}</p> : null}
              <Button type="button" variant="secondary" size="sm" className="shape-control control-outline h-11" onClick={() => void loadJournal(appliedQuery)}>
                {locale.mind.refresh}
              </Button>
            </div>
          ) : null}
          {journalState === "ready" && entries.length === 0 ? (
            <div className="flex flex-col gap-1" data-journal="empty">
              <p className="text-sm font-medium">{locale.mind.journalEmptyTitle}</p>
              <p className="text-sm text-muted-foreground">{locale.mind.journalEmptyBody}</p>
            </div>
          ) : null}
          {entries.length > 0 ? (
            <div className="flex flex-col gap-3" data-journal="list">
              {entries.map((entry) => (
                <article key={entry.entryId} className="flex min-w-0 flex-col gap-1 border-t border-border/70 pt-3" data-journal="entry" data-journal-entry-id={entry.entryId}>
                  <p className="text-xs text-muted-foreground">
                    {locale.mind.meta
                      .replace("{kind}", kindLabel(entry.kind))
                      .replace("{source}", entry.source)
                      .replace("{date}", formatDateTime(entry.createdAt))
                      .replace("{visibility}", visibilityLabel(entry.visibility))}
                  </p>
                  <p className="text-break whitespace-pre-wrap text-sm" data-journal-field="content">{entry.content}</p>
                  <p className="text-break text-xs text-muted-foreground" data-journal-field="tags">
                    {entry.tags.length > 0 ? entry.tags.join(", ") : locale.mind.tagsNone}
                  </p>
                  <p className="text-break text-xs text-muted-foreground" data-journal-field="evidence">
                    {entry.evidenceRefs.length > 0 ? entry.evidenceRefs.join(", ") : locale.mind.evidenceNone}
                  </p>
                </article>
              ))}
            </div>
          ) : null}
          {nextCursor !== null && journalState === "ready" ? (
            <div>
              <Button type="button" variant="secondary" size="md" disabled={moreBusy} onClick={() => void loadMore()} className="shape-control control-outline h-11" data-journal-action="load-more">
                {moreBusy ? locale.mind.loadingMore : locale.mind.loadMore}
              </Button>
            </div>
          ) : null}

          <form onSubmit={submitJournal} noValidate className="flex flex-col gap-3 border-t border-border/70 pt-4" data-journal="form">
            <h3 className="font-heading text-base">{locale.mind.journalSubmit}</h3>
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <div className="flex flex-col gap-1.5">
                <span className="px-1 text-sm font-medium">{locale.mind.journalKindLabel}</span>
                <DropdownMenu>
                  <DropdownMenuTrigger>
                    <Button type="button" variant="secondary" size="md" className="shape-control control-outline h-11 w-full justify-between gap-2" data-journal-kind="trigger">
                      <span className="truncate">{kindLabel(journalKind)}</span>
                      <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent side="bottom" align="start" className="shape-card w-56 max-w-[calc(100vw-2rem)]">
                    <DropdownMenuLabel>{locale.mind.journalKindLabel}</DropdownMenuLabel>
                    <DropdownMenuRadioGroup value={journalKind} onValueChange={(value) => setJournalKind(value as JournalKind)}>
                      {JOURNAL_KINDS.map((kind) => (
                        <DropdownMenuRadioItem key={kind} value={kind} closeOnSelect textValue={kindLabel(kind)}>
                          <span className="min-w-0 flex-1 truncate">{kindLabel(kind)}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
              <div className="flex flex-col gap-1.5">
                <span className="px-1 text-sm font-medium">{locale.mind.journalVisibilityLabel}</span>
                <DropdownMenu>
                  <DropdownMenuTrigger>
                    <Button type="button" variant="secondary" size="md" className="shape-control control-outline h-11 w-full justify-between gap-2" data-journal-visibility="trigger">
                      <span className="truncate">{visibilityLabel(journalVisibility)}</span>
                      <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent side="bottom" align="start" className="shape-card w-56 max-w-[calc(100vw-2rem)]">
                    <DropdownMenuLabel>{locale.mind.journalVisibilityLabel}</DropdownMenuLabel>
                    <DropdownMenuRadioGroup value={journalVisibility} onValueChange={(value) => setJournalVisibility(value as JournalVisibility)}>
                      {JOURNAL_VISIBILITIES.map((visibility) => (
                        <DropdownMenuRadioItem key={visibility} value={visibility} closeOnSelect textValue={visibilityLabel(visibility)}>
                          <span className="min-w-0 flex-1 truncate">{visibilityLabel(visibility)}</span>
                        </DropdownMenuRadioItem>
                      ))}
                    </DropdownMenuRadioGroup>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
              <Input label={locale.mind.journalSourceLabel} type="text" value={journalSource} onChange={(value) => setJournalSource(value)} className="w-full" classNames={inputClassNames} disabled={journalBusy} data-journal-field="source" />
              <Input label={locale.mind.journalTagsLabel} type="text" value={journalTags} onChange={(value) => setJournalTags(value)} className="w-full" classNames={inputClassNames} disabled={journalBusy} data-journal-field="tags" />
              <Input label={locale.mind.journalContentLabel} type="text" value={journalContent} onChange={(value) => setJournalContent(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={journalBusy} data-journal-field="content" />
              <Input label={locale.mind.journalEvidenceLabel} type="text" value={journalEvidence} onChange={(value) => setJournalEvidence(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={journalBusy} data-journal-field="evidence" />
            </div>
            {journalFormError !== null ? (
              <p role="alert" className="text-sm text-destructive" data-journal="form-error">{journalFormError}</p>
            ) : null}
            <div>
              <Button type="submit" variant="primary" size="md" disabled={journalBusy} className="shape-control h-11" data-journal-action="submit">
                {journalBusy ? locale.mind.journalSubmitting : locale.mind.journalSubmit}
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
    </div>
  );
}
