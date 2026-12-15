import { useCallback, useEffect, useRef, useState } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Switch } from "@/components/motion/switch";
import {
  getAgentAutonomy,
  getCognition,
  getManagementStats,
  updateAgentAutonomy,
  type AgentAutonomy,
  type AutonomySettings,
  type ChatAgent,
  type CognitiveStatus,
  type LoopConfigItem,
  type OperationsStats,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";

const ERROR_TABLE = locale.cognition.errors as unknown as Record<string, string>;
const LOOP_ERROR_TABLE: Record<string, string> = {
  ...ERROR_TABLE,
  StoreFailure: locale.cognition.loopsError,
};
const AUTONOMY_ERROR_TABLE: Record<string, string> = ERROR_TABLE;

interface CognitionViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

type AutonomyKey = keyof AutonomySettings;

const AUTONOMY_KEYS: ReadonlyArray<AutonomyKey> = [
  "dreaming",
  "cognitive",
  "modelCognition",
  "radar",
  "worldWatch",
  "toolCalling",
  "memoryExtraction",
];

function actionLabel(action: string): string {
  const table = locale.cognition.actions as Record<string, string>;
  return table[action] ?? action;
}

function loopValue(item: LoopConfigItem): string {
  if (!item.enabled) {
    return locale.cognition.loopOff;
  }
  return item.intervalSeconds != null
    ? `${locale.cognition.loopOn} (${locale.cognition.loopInterval.replace(
        "{seconds}",
        String(item.intervalSeconds),
      )})`
    : locale.cognition.loopOn;
}

function autonomyLabel(key: AutonomyKey): string {
  return locale.cognition.autonomy.labels[key];
}

function autonomyDescription(key: AutonomyKey): string {
  return locale.cognition.autonomy.descriptions[key];
}

function sameSettings(left: AutonomySettings, right: AutonomySettings): boolean {
  return AUTONOMY_KEYS.every((key) => left[key] === right[key]);
}

export function CognitionView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: CognitionViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="cognition"
      title={locale.cognition.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <CognitionPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function CognitionPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;
  const [statusState, setStatusState] = useState<"loading" | "ready" | "error">("loading");
  const [status, setStatus] = useState<CognitiveStatus | null>(null);
  const [statusError, setStatusError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [loopsState, setLoopsState] = useState<"loading" | "ready" | "error">("loading");
  const [stats, setStats] = useState<OperationsStats | null>(null);
  const [loopsError, setLoopsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [autonomyState, setAutonomyState] = useState<"loading" | "ready" | "error">("loading");
  const [autonomy, setAutonomy] = useState<AgentAutonomy | null>(null);
  const [draft, setDraft] = useState<AutonomySettings | null>(null);
  const [autonomyError, setAutonomyError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<{
    message: string;
    code: string;
  } | null>(null);
  const [saveNotice, setSaveNotice] = useState<string | null>(null);

  const statusEpoch = useRef(0);
  const loopsEpoch = useRef(0);
  const autonomyEpoch = useRef(0);

  const loadStatus = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++statusEpoch.current;
      setStatusState("loading");
      setStatusError(null);
      try {
        const loaded = await getCognition(agentId, signal);
        if (epoch !== statusEpoch.current || signal?.aborted) {
          return;
        }
        setStatus(loaded);
        setStatusState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== statusEpoch.current
        ) {
          return;
        }
        setStatusState("error");
        setStatusError({
          message: errorMessageFor(error, ERROR_TABLE, locale.cognition.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadLoops = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++loopsEpoch.current;
      setLoopsState("loading");
      setLoopsError(null);
      try {
        const loaded = await getManagementStats(signal);
        if (epoch !== loopsEpoch.current || signal?.aborted) {
          return;
        }
        setStats(loaded);
        setLoopsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== loopsEpoch.current
        ) {
          return;
        }
        setLoopsState("error");
        setLoopsError({
          message: errorMessageFor(error, LOOP_ERROR_TABLE, locale.cognition.loopsError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [],
  );

  const loadAutonomy = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++autonomyEpoch.current;
      setAutonomyState("loading");
      setAutonomyError(null);
      setSaveError(null);
      try {
        const loaded = await getAgentAutonomy(agentId, signal);
        if (epoch !== autonomyEpoch.current || signal?.aborted) {
          return;
        }
        setAutonomy(loaded);
        setDraft(loaded.settings);
        setAutonomyState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== autonomyEpoch.current
        ) {
          return;
        }
        setAutonomyState("error");
        setAutonomyError({
          message: errorMessageFor(error, AUTONOMY_ERROR_TABLE, locale.cognition.autonomy.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadStatus(controller.signal);
    void loadLoops(controller.signal);
    void loadAutonomy(controller.signal);
    return () => {
      statusEpoch.current += 1;
      loopsEpoch.current += 1;
      autonomyEpoch.current += 1;
      controller.abort();
    };
  }, [loadStatus, loadLoops, loadAutonomy]);

  const refreshing =
    statusState === "loading" || loopsState === "loading" || autonomyState === "loading";

  const refreshAll = () => {
    if (refreshing) {
      return;
    }
    setSaveNotice(null);
    void loadStatus();
    void loadLoops();
    void loadAutonomy();
  };

  const toggle = (key: AutonomyKey, checked: boolean) => {
    setDraft((current) => (current === null ? current : { ...current, [key]: checked }));
    setSaveError(null);
    setSaveNotice(null);
  };

  const saveAutonomy = async () => {
    if (autonomy === null || draft === null || saving) {
      return;
    }
    setSaving(true);
    setSaveError(null);
    setSaveNotice(null);
    try {
      const updated = await updateAgentAutonomy(agentId, {
        expectedVersion: autonomy.version,
        settings: draft,
      });
      setAutonomy(updated);
      setDraft(updated.settings);
      setSaveNotice(locale.cognition.autonomy.saved);
    } catch (error) {
      if (isAbortError(error)) {
        return;
      }
      setSaveError({
        code: errorCode(error),
        message: errorMessageFor(error, AUTONOMY_ERROR_TABLE, locale.cognition.autonomy.saveErrorFallback),
      });
    } finally {
      setSaving(false);
    }
  };

  const committed = status?.committed ?? null;
  const dirty = autonomy !== null && draft !== null && !sameSettings(autonomy.settings, draft);
  const loopRows = stats
    ? [
        {
          key: "dreaming",
          label: locale.cognition.loopDreaming,
          item: stats.loops.dreaming,
        },
        {
          key: "cognitive",
          label: locale.cognition.loopCognitive,
          item: stats.loops.cognitive,
        },
        {
          key: "radar",
          label: locale.cognition.loopRadar,
          item: stats.loops.radar,
        },
        {
          key: "worldWatch",
          label: locale.cognition.loopWorldWatch,
          item: stats.loops.worldWatch,
        },
      ]
    : [];

  const prerequisites = autonomy?.modelCognitionPrerequisites ?? null;
  const prerequisiteRows = prerequisites
    ? [
        {
          key: "provider",
          label: locale.cognition.autonomy.prerequisites.providerRoute,
          ready: prerequisites.providerRouteReady,
        },
        {
          key: "grant",
          label: locale.cognition.autonomy.prerequisites.modelGrant,
          ready: prerequisites.modelGrantActive,
        },
        {
          key: "budget",
          label: locale.cognition.autonomy.prerequisites.budgetAllocation,
          ready: prerequisites.budgetAllocated,
        },
      ]
    : [];

  const autonomyCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-cognition="autonomy"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.cognition.autonomy.title}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {autonomyState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-autonomy="loading"
          >
            {locale.cognition.autonomy.loading}
          </p>
        ) : null}
        {autonomyState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-autonomy="error"
            data-error-kind={autonomyError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {autonomyError?.message ?? locale.cognition.autonomy.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadAutonomy();
              }}
              data-autonomy-action="retry-load"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {autonomyState === "ready" && autonomy !== null && draft !== null ? (
          <>
            <p
              className="text-break text-sm text-muted-foreground"
              data-autonomy="default-off-note"
            >
              {locale.cognition.autonomy.defaultOffNote}
            </p>
            {autonomy.status !== "Available" ? (
              <p
                role="status"
                className={
                  autonomy.status === "Revoked"
                    ? "text-break border-l-2 border-destructive pl-3 text-sm text-destructive"
                    : "text-break border-l-2 border-warning pl-3 text-sm text-warning"
                }
                data-autonomy="agent-status"
                data-agent-status={autonomy.status}
              >
                {autonomy.status === "Revoked"
                  ? locale.cognition.autonomy.statusRevoked
                  : locale.cognition.autonomy.statusPaused}
              </p>
            ) : null}

            <div className="flex flex-col gap-3" data-autonomy="controls">
              {AUTONOMY_KEYS.map((key) => (
                <div
                  key={key}
                  className="flex min-w-0 flex-col gap-1.5 border-b border-border/70 pb-3 last:border-b-0 last:pb-0"
                  data-autonomy-control={key}
                  data-autonomy-checked={String(draft[key])}
                >
                  <Switch
                    checked={draft[key]}
                    disabled={saving}
                    onCheckedChange={(checked) => toggle(key, checked)}
                    label={autonomyLabel(key)}
                  />
                  <p className="text-break text-sm text-muted-foreground">
                    {autonomyDescription(key)}
                  </p>
                </div>
              ))}
              {draft.toolCalling && !draft.modelCognition ? (
                <p
                  role="status"
                  className="text-break border-l-2 border-warning pl-3 text-sm text-warning"
                  data-autonomy="tool-calling-prerequisite"
                >
                  {locale.cognition.errors.ModelCognitionRequired}
                </p>
              ) : null}
            </div>

            <section
              className="flex flex-col gap-2 border-t border-border pt-4"
              data-autonomy="prerequisites"
              data-ready={String(prerequisites?.ready ?? false)}
            >
              <h3 className="font-heading text-base">
                {locale.cognition.autonomy.prerequisites.title}
              </h3>
              <ul className="flex flex-col gap-1.5">
                {prerequisiteRows.map((row) => (
                  <li
                    key={row.key}
                    className="flex items-center justify-between gap-3 text-sm"
                    data-prerequisite={row.key}
                    data-ready={String(row.ready)}
                  >
                    <span className="min-w-0 text-break">{row.label}</span>
                    <span
                      className={
                        row.ready
                          ? "shrink-0 text-xs text-success"
                          : "shrink-0 text-xs text-destructive"
                      }
                    >
                      {row.ready
                        ? locale.cognition.autonomy.prerequisites.ready
                        : locale.cognition.autonomy.prerequisites.missing}
                    </span>
                  </li>
                ))}
              </ul>
              {prerequisites?.providerRouteReady === false ? (
                <p
                  className="text-break text-xs text-warning"
                  data-autonomy="provider-pending"
                >
                  {locale.cognition.autonomy.prerequisites.providerPending}
                </p>
              ) : null}
              {prerequisites?.ready === false ? (
                <p className="text-break text-xs text-muted-foreground">
                  {locale.cognition.autonomy.prerequisites.guidance}
                </p>
              ) : null}
            </section>

            <div className="flex flex-wrap items-center gap-3 border-t border-border pt-4">
              <Button
                type="button"
                variant="primary"
                size="md"
                disabled={!dirty || saving}
                onClick={() => {
                  void saveAutonomy();
                }}
                className="shape-control h-11"
                data-autonomy-action="save"
              >
                {saving ? locale.cognition.autonomy.saving : locale.cognition.autonomy.save}
              </Button>
              <span
                className="text-break text-xs text-muted-foreground"
                data-autonomy="version"
              >
                {locale.cognition.autonomy.version.replace(
                  "{version}",
                  String(autonomy.version),
                )}
                {autonomy.updatedAt != null && autonomy.updatedAt.length > 0
                  ? ` · ${formatDateTime(autonomy.updatedAt)}`
                  : ""}
              </span>
              {dirty && !saving ? (
                <span
                  className="text-break text-xs text-warning"
                  data-autonomy="dirty"
                >
                  {locale.cognition.autonomy.unsaved}
                </span>
              ) : null}
            </div>
            {saveNotice !== null ? (
              <p
                role="status"
                className="text-break text-sm text-success"
                data-autonomy="notice"
              >
                {saveNotice}
              </p>
            ) : null}
            {saveError !== null ? (
              <p
                role="alert"
                className="text-break text-sm text-destructive"
                data-autonomy="save-error"
                data-error-code={saveError.code}
              >
                {saveError.message}
              </p>
            ) : null}
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  const statusCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-cognition="status"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.cognition.statusTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {statusState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-cognition="loading">
            {locale.cognition.loading}
          </p>
        ) : null}
        {statusState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-cognition="error"
            data-error-kind={statusError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {statusError?.message ?? locale.cognition.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadStatus();
              }}
              data-cognition-action="retry-status"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {statusState === "ready" && status !== null ? (
          <>
            <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-3 sm:grid-cols-2">
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-xs text-muted-foreground">
                  {locale.cognition.versionLabel}
                </dt>
                <dd className="text-sm" data-cognition="version">
                  {status.version}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-xs text-muted-foreground">
                  {locale.cognition.focusLabel}
                </dt>
                <dd className="text-break text-sm" data-cognition="focus">
                  {status.focus != null && status.focus.length > 0
                    ? status.focus
                    : locale.cognition.focusNone}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-xs text-muted-foreground">
                  {locale.cognition.pendingReflectionsLabel}
                </dt>
                <dd className="text-sm" data-cognition="pending-reflections">
                  {status.pendingReflections}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-xs text-muted-foreground">
                  {locale.cognition.updatedLabel}
                </dt>
                <dd className="text-break text-sm" data-cognition="updated-at">
                  {formatDateTime(status.updatedAt)}
                </dd>
              </div>
            </dl>

            <section
              className="flex flex-col gap-2 border-t border-border pt-4"
              data-cognition="committed"
            >
              <h3 className="font-heading text-base">
                {locale.cognition.committedTitle}
              </h3>
              {committed === null ? (
                <p
                  className="text-sm text-muted-foreground"
                  data-cognition="committed-empty"
                >
                  {locale.cognition.committedEmpty}
                </p>
              ) : (
                <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-3 sm:grid-cols-2">
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedActionLabel}
                    </dt>
                    <dd className="text-sm" data-cognition="committed-action">
                      {actionLabel(committed.action)}
                    </dd>
                  </div>
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedScopeLabel}
                    </dt>
                    <dd className="text-break text-sm" data-cognition="committed-scope">
                      {committed.scope}
                    </dd>
                  </div>
                  <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedOutcomeLabel}
                    </dt>
                    <dd className="text-break text-sm" data-cognition="committed-outcome">
                      {committed.expectedOutcome}
                    </dd>
                  </div>
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedTimeLabel}
                    </dt>
                    <dd className="text-break text-sm" data-cognition="committed-time">
                      {formatDateTime(committed.committedAt)}
                    </dd>
                  </div>
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedVersionLabel}
                    </dt>
                    <dd className="text-sm" data-cognition="committed-version">
                      {committed.version}
                    </dd>
                  </div>
                  <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                    <dt className="text-xs text-muted-foreground">
                      {locale.cognition.committedProposalLabel}
                    </dt>
                    <dd
                      className="text-break font-mono text-xs"
                      data-cognition="committed-proposal"
                    >
                      {committed.proposalId}
                    </dd>
                  </div>
                </dl>
              )}
            </section>
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  const loopsCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-cognition="loops"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.cognition.loopsTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {loopsState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-cognition="loops-loading">
            {locale.cognition.loadingLoops}
          </p>
        ) : null}
        {loopsState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-cognition="loops-error"
            data-error-kind={loopsError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {loopsError?.message ?? locale.cognition.loopsError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadLoops();
              }}
              data-cognition-action="retry-loops"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {loopsState === "ready" ? (
          <>
            <ul className="flex flex-col gap-2" data-cognition="loops-list">
              {loopRows.map((row) => (
                <li
                  key={row.key}
                  className="flex items-center justify-between gap-3 border-b border-border/70 pb-2 last:border-b-0 last:pb-0"
                  data-loop={row.key}
                  data-loop-enabled={String(row.item.enabled)}
                >
                  <span className="min-w-0 text-sm">{row.label}</span>
                  <span className="shrink-0 text-sm text-muted-foreground">
                    {loopValue(row.item)}
                  </span>
                </li>
              ))}
            </ul>
            <p
              className="text-break text-xs text-muted-foreground"
              data-cognition="loops-note"
            >
              {locale.cognition.loopReadOnlyNote}
            </p>
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  return (
    <div className="flex min-w-0 flex-col gap-4" data-cognition="view">
      <div className="flex justify-end">
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={refreshing || saving}
          onClick={refreshAll}
          className="shape-control control-outline h-11"
          data-cognition="refresh"
        >
          {refreshing ? locale.cognition.refreshing : locale.cognition.refresh}
        </Button>
      </div>
      {autonomyCard}
      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_380px]">
        {statusCard}
        {loopsCard}
      </div>
    </div>
  );
}
