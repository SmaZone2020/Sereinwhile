import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ArrowLeft, ArrowRotateRight, Plus } from "@gravity-ui/icons";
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
import { cn } from "@/lib/utils";
import {
  ApiRequestError,
  changeManagementAgentStatus,
  configureManagementAgentModel,
  createManagementAgent,
  getManagementAudit,
  getManagementStats,
  listManagementAgents,
  type ManagementAgent,
  type ManagementAuditEvent,
  type OperationsStats,
  type SetupStatus,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import {
  DesktopNavButtons,
  MobileBottomNav,
  MobileSectionMenu,
  SidebarLogout,
  type OwnerSection,
} from "./OwnerNav";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

type LoadState = "loading" | "ready" | "error";

interface ControlCenterProps {
  layout: ChatLayout;
  status: SetupStatus;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
  onAgentsChanged: () => void;
}

const controlCharacters = /[\u0000-\u001F\u007F]/;
const ERROR_TABLE = locale.control.errors as unknown as Record<string, string>;

function statusLabel(status: string): string {
  const table = locale.control.statuses as Record<string, string>;
  return table[status] ?? status;
}

function statusDotClass(status: string): string {
  if (status === "Available") {
    return "bg-success";
  }
  if (status === "Paused") {
    return "bg-warning";
  }
  return "bg-muted-foreground/40";
}

function actionLabel(action: string): string {
  return (locale.control.actions as Record<string, string>)[action] ?? action;
}

function outcomeLabel(outcome: string): string {
  return (locale.control.outcomes as Record<string, string>)[outcome] ?? outcome;
}

function categoryLabel(category: string): string {
  return (locale.control.categories as Record<string, string>)[category] ?? category;
}

function providerGuidanceText(status: SetupStatus): string {
  const guidance = (
    locale.setup.provider.guidance as unknown as Record<string, string>
  )[status.provider.guidanceKey];
  return guidance ?? locale.setup.provider.guidance.provider_not_configured;
}

function newCommandId(): string {
  return `ui-${crypto.randomUUID()}`;
}

export function ControlCenter({
  layout,
  status,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
  onAgentsChanged,
}: ControlCenterProps) {
  const providerReady = status.provider.ready;
  const [agentsState, setAgentsState] = useState<LoadState>("loading");
  const [agents, setAgents] = useState<ManagementAgent[]>([]);
  const [agentsError, setAgentsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [auditState, setAuditState] = useState<LoadState>("loading");
  const [audit, setAudit] = useState<ManagementAuditEvent[]>([]);
  const [auditError, setAuditError] = useState<string | null>(null);
  const [statsState, setStatsState] = useState<LoadState>("loading");
  const [stats, setStats] = useState<OperationsStats | null>(null);
  const [statsError, setStatsError] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [mobileDetail, setMobileDetail] = useState(false);
  const [reloadKey, setReloadKey] = useState(0);
  const [notice, setNotice] = useState<string | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [formCommandId, setFormCommandId] = useState(newCommandId);
  const [formName, setFormName] = useState("Lvy Ma");
  const [formBudget, setFormBudget] = useState("100000");
  const [formNameError, setFormNameError] = useState<string | undefined>(
    undefined,
  );
  const [formBudgetError, setFormBudgetError] = useState<string | undefined>(
    undefined,
  );
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [detailBusy, setDetailBusy] = useState<
    "pause" | "resume" | "revoke" | "model" | null
  >(null);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [detailNotice, setDetailNotice] = useState<string | null>(null);
  const [revokeConfirm, setRevokeConfirm] = useState(false);

  const nameRef = useRef<HTMLInputElement | null>(null);
  const budgetRef = useRef<HTMLInputElement | null>(null);
  const revokeCancelRef = useRef<HTMLButtonElement | null>(null);
  const statusRetryRef = useRef<{
    key: string;
    commandId: string;
  } | null>(null);
  const modelRetryRef = useRef<{
    key: string;
    commandId: string;
  } | null>(null);

  const loadAgents = useCallback(async (signal?: AbortSignal) => {
    setAgentsState("loading");
    setAgentsError(null);
    try {
      const loaded = await listManagementAgents(signal);
      if (signal?.aborted) {
        return;
      }
      setAgents(loaded);
      setAgentsState("ready");
      setSelectedId((current) => {
        if (current !== null && loaded.some((agent) => agent.agentId === current)) {
          return current;
        }
        return loaded[0]?.agentId ?? null;
      });
    } catch (error) {
      if (isAbortError(error) || signal?.aborted) {
        return;
      }
      setAgentsState("error");
      setAgentsError({
        message: errorMessageFor(error, ERROR_TABLE, locale.control.loadError),
        offline: errorCode(error) === "Network",
      });
    }
  }, []);

  const loadAudit = useCallback(async (signal?: AbortSignal) => {
    setAuditState("loading");
    setAuditError(null);
    try {
      const loaded = await getManagementAudit(20, signal);
      if (signal?.aborted) {
        return;
      }
      setAudit(loaded.events);
      setAuditState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted) {
        return;
      }
      setAuditState("error");
      setAuditError(errorMessageFor(error, ERROR_TABLE, locale.control.auditError));
    }
  }, []);

  const loadStats = useCallback(async (signal?: AbortSignal) => {
    setStatsState("loading");
    setStatsError(null);
    try {
      const loaded = await getManagementStats(signal);
      if (signal?.aborted) {
        return;
      }
      setStats(loaded);
      setStatsState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted) {
        return;
      }
      setStatsState("error");
      setStatsError(errorMessageFor(error, ERROR_TABLE, locale.control.statsError));
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void loadAgents(controller.signal);
    void loadAudit(controller.signal);
    void loadStats(controller.signal);
    return () => controller.abort();
  }, [reloadKey, loadAgents, loadAudit, loadStats]);

  useEffect(() => {
    if (!providerReady && formOpen) {
      setFormOpen(false);
      setFormError(null);
    }
  }, [formOpen, providerReady]);

  const refresh = () => {
    setReloadKey((key) => key + 1);
  };

  useFocusWhenOpen(revokeConfirm, revokeCancelRef);
  useEscapeToCancel(revokeConfirm, () => {
    if (detailBusy === null) {
      setRevokeConfirm(false);
    }
  });

  const selectedAgent =
    agents.find((agent) => agent.agentId === selectedId) ?? null;
  const showDetail = layout === "desktop" ? selectedAgent !== null : mobileDetail && selectedAgent !== null;

  const selectAgent = (agent: ManagementAgent) => {
    setSelectedId(agent.agentId);
    setDetailError(null);
    setDetailNotice(null);
    setRevokeConfirm(false);
    if (layout === "mobile") {
      setMobileDetail(true);
    }
  };

  const openCreateForm = () => {
    if (!providerReady) {
      return;
    }
    setFormCommandId(newCommandId());
    setFormName("Lvy Ma");
    setFormBudget("100000");
    setFormNameError(undefined);
    setFormBudgetError(undefined);
    setFormError(null);
    setFormOpen(true);
  };

  const closeCreateForm = () => {
    if (formBusy) {
      return;
    }
    setFormOpen(false);
    setFormError(null);
  };

  const submitCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy || !providerReady) {
      return;
    }
    const trimmedName = formName.trim();
    const nextNameError =
      trimmedName.length === 0
        ? ERROR_TABLE.nameRequired
        : trimmedName.length > 128 || controlCharacters.test(trimmedName)
          ? ERROR_TABLE.nameInvalid
          : undefined;
    const budgetText = formBudget.trim();
    const budgetValue = /^\d+$/.test(budgetText) ? Number(budgetText) : Number.NaN;
    const nextBudgetError =
      Number.isSafeInteger(budgetValue) &&
      budgetValue >= 0 &&
      budgetValue <= 1_000_000_000_000
        ? undefined
        : ERROR_TABLE.budgetInvalid;
    setFormNameError(nextNameError);
    setFormBudgetError(nextBudgetError);
    setFormError(null);
    if (nextNameError !== undefined) {
      nameRef.current?.focus();
      return;
    }
    if (nextBudgetError !== undefined) {
      budgetRef.current?.focus();
      return;
    }

    setFormBusy(true);
    try {
      const created = await createManagementAgent({
        commandId: formCommandId,
        name: trimmedName,
        budgetLimitUnits: budgetValue,
      });
      setAgents((current) => [
        ...current.filter((agent) => agent.agentId !== created.agentId),
        created,
      ]);
      setSelectedId(created.agentId);
      setFormOpen(false);
      setFormCommandId(newCommandId());
      setNotice(
        created.wasIdempotent
          ? locale.control.createdReplay
          : locale.control.created,
      );
      if (layout === "mobile") {
        setMobileDetail(true);
      }
      onAgentsChanged();
      void loadAudit();
      void loadStats();
    } catch (error) {
      if (error instanceof ApiRequestError) {
        setFormCommandId(newCommandId());
      }
      setFormError(
        errorMessageFor(error, ERROR_TABLE, locale.control.errors.Unknown),
      );
    } finally {
      setFormBusy(false);
    }
  };

  const mutateStatus = async (
    agent: ManagementAgent,
    action: "pause" | "resume" | "revoke",
  ) => {
    if (detailBusy !== null) {
      return;
    }
    const key = `${agent.agentId}:${action}:${agent.version}`;
    const retry =
      statusRetryRef.current?.key === key ? statusRetryRef.current : null;
    const commandId = retry?.commandId ?? newCommandId();
    statusRetryRef.current = { key, commandId };
    setDetailBusy(action);
    setDetailError(null);
    setDetailNotice(null);
    try {
      const updated = await changeManagementAgentStatus(agent.agentId, action, {
        commandId,
        expectedVersion: agent.version,
      });
      statusRetryRef.current = null;
      setAgents((current) =>
        current.map((item) => (item.agentId === updated.agentId ? updated : item)),
      );
      setRevokeConfirm(false);
      onAgentsChanged();
      void loadAudit();
      void loadStats();
    } catch (error) {
      if (error instanceof ApiRequestError) {
        statusRetryRef.current = null;
      }
      setDetailError(
        errorMessageFor(error, ERROR_TABLE, locale.control.errors.Unknown),
      );
    } finally {
      setDetailBusy(null);
    }
  };

  const applyHostRoute = async (agent: ManagementAgent) => {
    if (detailBusy !== null || !providerReady) {
      return;
    }
    const key = `${agent.agentId}:model:${agent.version}`;
    const retry = modelRetryRef.current?.key === key ? modelRetryRef.current : null;
    const commandId = retry?.commandId ?? newCommandId();
    modelRetryRef.current = { key, commandId };
    setDetailBusy("model");
    setDetailError(null);
    setDetailNotice(null);
    try {
      const updated = await configureManagementAgentModel(agent.agentId, {
        commandId,
        expectedVersion: agent.version,
      });
      modelRetryRef.current = null;
      setAgents((current) =>
        current.map((item) => (item.agentId === updated.agentId ? updated : item)),
      );
      setDetailNotice(locale.control.routeApplied);
      onAgentsChanged();
      void loadAudit();
      void loadStats();
    } catch (error) {
      if (error instanceof ApiRequestError) {
        modelRetryRef.current = null;
      }
      setDetailError(
        errorMessageFor(error, ERROR_TABLE, locale.control.errors.Unknown),
      );
    } finally {
      setDetailBusy(null);
    }
  };

  const agentsCard = (
    <Card
      size="compact"
      className="shape-card border-border bg-card"
      data-control="agents"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.control.agents}
        </CardTitle>
        <CardAction>
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={!providerReady || agentsState === "loading"}
            onClick={openCreateForm}
            className="shape-control control-outline h-11 gap-1.5"
            data-control="new-agent"
          >
            <Plus aria-hidden="true" className="size-4" />
            {locale.control.newAgent}
          </Button>
        </CardAction>
      </CardHeader>
      <CardContent>
        {agentsState === "loading" ? (
          <p role="status" className="py-2 text-sm text-muted-foreground" data-control="loading">
            {locale.control.loading}
          </p>
        ) : null}
        {agentsState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-control="error"
            data-error-kind={agentsError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {agentsError?.message ?? locale.control.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={refresh}
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {agentsState === "ready" && agents.length === 0 ? (
          <div className="flex flex-col gap-1 py-2" data-control="empty">
            <p className="text-sm font-medium">{locale.control.emptyTitle}</p>
            <p className="text-sm text-muted-foreground">
              {locale.control.emptyBody}
            </p>
          </div>
        ) : null}
        {agentsState === "ready" && agents.length > 0 ? (
          <ul className="flex flex-col" data-control="agent-list">
            {agents.map((agent) => {
              const active = agent.agentId === selectedId;
              return (
                <li key={agent.agentId}>
                  <Button
                    type="button"
                    variant="ghost"
                    size="lg"
                    aria-current={active ? "true" : undefined}
                    onClick={() => selectAgent(agent)}
                    className={cn(
                      "shape-control h-12 w-full justify-start gap-2.5 px-2 py-0 text-left font-normal",
                      active && "bg-muted",
                    )}
                    data-control="agent-row"
                    data-agent-id={agent.agentId}
                    data-agent-status={agent.status}
                    data-agent-version={agent.version}
                  >
                    <span
                      aria-hidden="true"
                      className={cn(
                        "size-1.5 shrink-0 rounded-full",
                        statusDotClass(agent.status),
                      )}
                    />
                    <span className="flex min-w-0 flex-1 flex-col">
                      <span className="truncate text-sm">{agent.name}</span>
                      <span className="truncate text-xs text-muted-foreground">
                        {agent.provider} / {agent.model}
                      </span>
                    </span>
                    <span className="shrink-0 text-xs text-muted-foreground">
                      {statusLabel(agent.status)}
                    </span>
                  </Button>
                </li>
              );
            })}
          </ul>
        ) : null}
      </CardContent>
    </Card>
  );

  const createCard = formOpen ? (
    <Card
      size="compact"
      className="view-reveal shape-card border-border bg-card"
      data-control="create-form"
    >
      <form className="flex flex-col gap-5" onSubmit={submitCreate} noValidate>
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.control.createTitle}
          </CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <Input
            ref={nameRef}
            label={locale.control.nameLabel}
            value={formName}
            onChange={(value) => {
              setFormName(value);
              setFormNameError(undefined);
              setFormError(null);
            }}
            error={formNameError}
            reserveErrorLine
            disabled={formBusy}
            maxLength={128}
            autoComplete="off"
            classNames={inputClassNames}
            data-control-field="agent-name"
          />
          <Input
            ref={budgetRef}
            label={locale.control.budgetLabel}
            value={formBudget}
            onChange={(value) => {
              setFormBudget(value);
              setFormBudgetError(undefined);
              setFormError(null);
            }}
            error={formBudgetError}
            reserveErrorLine
            disabled={formBusy}
            inputMode="numeric"
            autoComplete="off"
            classNames={inputClassNames}
            data-control-field="agent-budget"
          />
          <div className="flex flex-col gap-1 px-1 text-sm">
            <span className="text-muted-foreground">
              {locale.control.modelLabel}
            </span>
            <span className="text-break" data-control="form-model">
              {providerReady &&
              status.provider.provider &&
              status.provider.model
                ? locale.control.modelValue
                    .replace("{provider}", status.provider.provider)
                    .replace("{model}", status.provider.model)
                : locale.control.modelNotConfigured}
            </span>
          </div>
          <p className="text-break px-1 text-sm text-muted-foreground">
            {locale.control.grantNote}
          </p>
          {formError !== null ? (
            <div
              role="alert"
              className="border-l-2 border-destructive pl-3"
              data-control="form-error"
            >
              <p className="text-sm text-destructive">{formError}</p>
            </div>
          ) : null}
        </CardContent>
        <CardFooter className="flex-col-reverse items-stretch sm:flex-row sm:items-center sm:justify-end">
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={formBusy}
            onClick={closeCreateForm}
            className="shape-control control-outline h-11 w-full sm:w-auto"
          >
            {locale.control.cancel}
          </Button>
          <Button
            type="submit"
            variant="primary"
            size="md"
            disabled={formBusy || !providerReady}
            className="shape-control h-11 w-full sm:w-auto"
            data-control="create-submit"
          >
            {formBusy ? locale.control.creating : locale.control.create}
          </Button>
        </CardFooter>
      </form>
    </Card>
  ) : null;

  const detailCard =
    selectedAgent !== null ? (
      <Card
        size="compact"
        className="view-reveal shape-card border-border bg-card"
        data-control="detail"
        data-agent-id={selectedAgent.agentId}
        data-agent-status={selectedAgent.status}
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {selectedAgent.name}
          </CardTitle>
          <CardAction>
            <span className="flex items-center gap-1.5 text-sm text-muted-foreground">
              <span
                aria-hidden="true"
                className={cn(
                  "size-1.5 rounded-full",
                  statusDotClass(selectedAgent.status),
                )}
              />
              <span data-control="detail-status">
                {statusLabel(selectedAgent.status)}
              </span>
            </span>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-5">
          <dl className="grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-2">
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.status}
              </dt>
              <dd className="text-sm">{statusLabel(selectedAgent.status)}</dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.version}
              </dt>
              <dd className="text-sm" data-control="detail-version">
                {selectedAgent.version}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.provider}
              </dt>
              <dd className="text-sm text-break">{selectedAgent.provider}</dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.model}
              </dt>
              <dd className="text-sm text-break" data-control="detail-model">
                {selectedAgent.model}
              </dd>
            </div>
          </dl>

          <section
            className="flex flex-col gap-1 border-t border-border pt-4"
            data-control="agent-budget"
          >
            <h3 className="font-heading text-base">{locale.control.budget}</h3>
            {selectedAgent.budget ? (
              <>
                <p className="text-sm">
                  {locale.control.budgetAvailable
                    .replace(
                      "{available}",
                      String(selectedAgent.budget.availableUnits),
                    )
                    .replace("{limit}", String(selectedAgent.budget.limitUnits))}
                </p>
                <p className="text-xs text-muted-foreground">
                  {locale.control.budgetDetail
                    .replace(
                      "{settled}",
                      String(selectedAgent.budget.settledActualUnits),
                    )
                    .replace(
                      "{reserved}",
                      String(selectedAgent.budget.reservedUnits),
                    )}
                </p>
              </>
            ) : null}
            {selectedAgent.budgets.map((allocation) => (
              <p
                key={allocation.category}
                className="text-xs text-muted-foreground"
                data-control="budget-allocation"
              >
                {locale.control.budgetAllocation.replace(
                  "{limit}",
                  String(allocation.limitUnits),
                )}
              </p>
            ))}
          </section>

          <section
            className="flex flex-col gap-2 border-t border-border pt-4"
            data-control="agent-grants"
          >
            <h3 className="font-heading text-base">{locale.control.grants}</h3>
            {selectedAgent.grants.length === 0 ? (
              <p className="text-sm text-muted-foreground">
                {locale.control.noGrants}
              </p>
            ) : (
              <ul className="flex flex-col gap-2">
                {selectedAgent.grants.map((grant) => (
                  <li
                    key={grant.grantId}
                    className="flex flex-col gap-0.5 border-l-2 border-border pl-3"
                    data-control="grant"
                    data-grant-revoked={String(grant.revoked)}
                  >
                    <span className="text-break text-sm font-medium">
                      {locale.control.grantItem
                        .replace("{capability}", grant.capability)
                        .replace("{operation}", grant.operation)
                        .replace("{scope}", grant.scope)}
                    </span>
                    <span className="text-break text-xs text-muted-foreground">
                      {locale.control.grantMeta
                        .replace("{approvalMode}", grant.approvalMode)
                        .replace("{date}", formatDateTime(grant.expiresAt))
                        .replace(
                          "{revoked}",
                          grant.revoked ? locale.control.grantRevoked : "",
                        )}
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="flex flex-col gap-2 border-t border-border pt-4">
            <h3 className="font-heading text-base">
              {locale.control.modelRouteTitle}
            </h3>
            <p className="text-break text-sm text-muted-foreground">
              {locale.control.modelRouteNote}
            </p>
            <p className="text-break text-sm">
              {selectedAgent.provider} / {selectedAgent.model}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={
                !providerReady ||
                detailBusy !== null ||
                selectedAgent.status === "Revoked"
              }
              onClick={() => {
                void applyHostRoute(selectedAgent);
              }}
              className="shape-control control-outline h-11 self-start"
              data-control-action="apply-route"
            >
              {detailBusy === "model"
                ? locale.control.applyingHostRoute
                : locale.control.applyHostRoute}
            </Button>
          </section>

          {detailError !== null ? (
            <div
              role="alert"
              className="border-l-2 border-destructive pl-3"
              data-control="detail-error"
            >
              <p className="text-sm text-destructive">{detailError}</p>
            </div>
          ) : null}
          {detailNotice !== null ? (
            <p role="status" className="text-sm text-success" data-control="detail-notice">
              {detailNotice}
            </p>
          ) : null}

          <section className="flex flex-wrap gap-2 border-t border-border pt-4">
            {selectedAgent.status === "Available" ? (
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={detailBusy !== null}
                onClick={() => {
                  void mutateStatus(selectedAgent, "pause");
                }}
                className="shape-control control-outline h-11"
                data-control-action="pause"
              >
                {detailBusy === "pause"
                  ? locale.control.pausing
                  : locale.control.pause}
              </Button>
            ) : null}
            {selectedAgent.status === "Paused" ? (
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={detailBusy !== null}
                onClick={() => {
                  void mutateStatus(selectedAgent, "resume");
                }}
                className="shape-control control-outline h-11"
                data-control-action="resume"
              >
                {detailBusy === "resume"
                  ? locale.control.resuming
                  : locale.control.resume}
              </Button>
            ) : null}
            {selectedAgent.status !== "Revoked" ? (
              <Button
                type="button"
                variant="outline"
                size="md"
                disabled={detailBusy !== null}
                onClick={() => {
                  setRevokeConfirm(true);
                  setDetailError(null);
                }}
                className="shape-control h-11 text-destructive"
                data-control-action="revoke"
              >
                {locale.control.revoke}
              </Button>
            ) : null}
          </section>

          {revokeConfirm && selectedAgent.status !== "Revoked" ? (
            <section
              role="group"
              aria-label={locale.control.revokeTitle.replace(
                "{name}",
                selectedAgent.name,
              )}
              className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
              data-control="revoke-confirm"
            >
              <h3 className="font-heading text-base text-destructive">
                {locale.control.revokeTitle.replace(
                  "{name}",
                  selectedAgent.name,
                )}
              </h3>
              <p className="text-sm text-muted-foreground">
                {locale.control.revokeWarning}
              </p>
              <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                <Button
                  ref={revokeCancelRef}
                  type="button"
                  variant="secondary"
                  size="md"
                  disabled={detailBusy !== null}
                  onClick={() => setRevokeConfirm(false)}
                  className="shape-control control-outline h-11"
                  data-control-action="revoke-cancel"
                >
                  {locale.control.revokeCancel}
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="md"
                  disabled={detailBusy !== null}
                  onClick={() => {
                    void mutateStatus(selectedAgent, "revoke");
                  }}
                  className="shape-control h-11 text-destructive"
                  data-control-action="revoke-confirm"
                >
                  {detailBusy === "revoke"
                    ? locale.control.revoking
                    : locale.control.revokeConfirm}
                </Button>
              </div>
            </section>
          ) : null}
        </CardContent>
      </Card>
    ) : null;

  const auditCard = (
    <Card
      size="compact"
      className="shape-card border-border bg-card"
      data-control="audit"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.control.auditTitle}
        </CardTitle>
      </CardHeader>
      <CardContent>
        {auditState === "loading" ? (
          <p role="status" className="py-2 text-sm text-muted-foreground">
            {locale.control.loadingAudit}
          </p>
        ) : null}
        {auditState === "error" ? (
          <div role="alert" className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3">
            <p className="text-sm text-destructive">
              {auditError ?? locale.control.auditError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadAudit();
              }}
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {auditState === "ready" && audit.length === 0 ? (
          <p className="py-2 text-sm text-muted-foreground">
            {locale.control.auditEmpty}
          </p>
        ) : null}
        {auditState === "ready" && audit.length > 0 ? (
          <ol className="flex flex-col">
            {audit.map((event) => {
              const agentName =
                event.agentId === null || event.agentId === undefined
                  ? null
                  : agents.find((agent) => agent.agentId === event.agentId)
                      ?.name ?? null;
              return (
                <li
                  key={event.auditId}
                  className="flex flex-col gap-0.5 border-b border-border/70 py-2 first:pt-0 last:border-b-0"
                  data-control="audit-event"
                  data-audit-action={event.action}
                  data-audit-outcome={event.outcome}
                >
                  <div className="flex items-baseline justify-between gap-2">
                    <span className="min-w-0 truncate text-sm">
                      {actionLabel(event.action)}
                    </span>
                    <time
                      className="shrink-0 text-xs text-muted-foreground"
                      dateTime={event.occurredAt}
                    >
                      {formatDateTime(event.occurredAt)}
                    </time>
                  </div>
                  <span className="text-break text-xs text-muted-foreground">
                    {categoryLabel(event.category)} · {outcomeLabel(event.outcome)}
                    {agentName !== null ? ` · ${agentName}` : ""}
                    {event.errorCode ? ` · ${event.errorCode}` : ""}
                  </span>
                </li>
              );
            })}
          </ol>
        ) : null}
      </CardContent>
    </Card>
  );

  const loopRows = stats
    ? [
        {
          label: locale.control.loopDreaming,
          item: stats.loops.dreaming,
        },
        {
          label: locale.control.loopCognitive,
          item: stats.loops.cognitive,
        },
        { label: locale.control.loopRadar, item: stats.loops.radar },
        {
          label: locale.control.loopWorldWatch,
          item: stats.loops.worldWatch,
        },
      ]
    : [];

  const statsCard = (
    <Card
      size="compact"
      className="shape-card border-border bg-card"
      data-control="stats"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.control.statsTitle}
        </CardTitle>
      </CardHeader>
      <CardContent>
        {statsState === "loading" ? (
          <p role="status" className="py-2 text-sm text-muted-foreground">
            {locale.control.loadingStats}
          </p>
        ) : null}
        {statsState === "error" ? (
          <div role="alert" className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3">
            <p className="text-sm text-destructive">
              {statsError ?? locale.control.statsError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadStats();
              }}
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {statsState === "ready" && stats !== null ? (
          <dl className="flex flex-col gap-3">
            <div className="flex flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.outbox}
              </dt>
              <dd className="text-sm" data-control="stats-outbox">
                {locale.control.outboxValue
                  .replace("{pending}", String(stats.outbox.pending))
                  .replace("{processed}", String(stats.outbox.processed))}
              </dd>
            </div>
            <div className="flex flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.inbox}
              </dt>
              <dd className="text-sm" data-control="stats-inbox">
                {locale.control.inboxValue
                  .replace("{total}", String(stats.inbox.total))
                  .replace("{queued}", String(stats.inbox.queued))
                  .replace("{read}", String(stats.inbox.read))}
              </dd>
            </div>
            <div className="flex flex-col gap-0.5">
              <dt className="text-xs text-muted-foreground">
                {locale.control.cognition}
              </dt>
              <dd className="text-sm" data-control="stats-cognition">
                {locale.control.cognitionValue
                  .replace("{agents}", String(stats.cognition.agents))
                  .replace("{events}", String(stats.cognition.events))
                  .replace("{commits}", String(stats.cognition.commits))}
              </dd>
            </div>
            <div className="flex flex-col gap-1" data-control="stats-loops">
              <dt className="text-xs text-muted-foreground">
                {locale.control.loops}
              </dt>
              <dd>
                <ul className="flex flex-col gap-0.5 text-sm">
                  {loopRows.map((row) => (
                    <li key={row.label} className="flex justify-between gap-3">
                      <span className="text-muted-foreground">{row.label}</span>
                      <span>
                        {row.item.enabled
                          ? `${locale.control.loopOn}${
                              row.item.intervalSeconds != null
                                ? ` (${row.item.intervalSeconds}s)`
                                : ""
                            }`
                          : locale.control.loopOff}
                      </span>
                    </li>
                  ))}
                </ul>
                <p className="mt-2 text-xs text-muted-foreground">
                  {locale.control.loopOffNote}
                </p>
              </dd>
            </div>
          </dl>
        ) : null}
      </CardContent>
    </Card>
  );

  const noticeBlock =
    notice !== null ? (
      <p role="status" className="text-sm text-success" data-control="notice">
        {notice}
      </p>
    ) : null;

  const pendingBlock = !providerReady ? (
    <div
      role="status"
      className="flex flex-col gap-1 border-l-2 border-warning pl-3"
      data-control="provider-pending"
    >
      <p className="text-sm text-warning">{locale.control.providerPending}</p>
      <p className="text-break text-xs text-muted-foreground">
        {providerGuidanceText(status)}
      </p>
    </div>
  ) : null;

  const desktopContent = (
    <div className="flex flex-col gap-5">
      {noticeBlock}
      {pendingBlock}
      <div className="grid min-w-0 gap-5 xl:grid-cols-[minmax(0,1fr)_340px]">
        <div className="flex min-w-0 flex-col gap-5">
          {agentsCard}
          {createCard}
          {selectedAgent !== null ? (
            detailCard
          ) : agentsState === "ready" ? (
            <p className="px-1 text-sm text-muted-foreground">
              {locale.control.selectAgent}
            </p>
          ) : null}
        </div>
        <div className="flex min-w-0 flex-col gap-5">
          {auditCard}
          {statsCard}
        </div>
      </div>
    </div>
  );

  const mobileContent = showDetail ? (
    <div className="flex flex-col gap-4">
      {noticeBlock}
      {detailCard}
    </div>
  ) : (
    <div className="flex flex-col gap-4">
      {noticeBlock}
      {pendingBlock}
      {agentsCard}
      {createCard}
      {auditCard}
      {statsCard}
    </div>
  );

  if (layout === "desktop") {
    return (
      <div
        className="app-shell workstation-shell flex bg-background text-foreground"
        data-shell="desktop"
        data-mode="control"
      >
        <aside
          aria-label={locale.primaryNavigation}
          className="workstation-sidebar flex w-[264px] shrink-0 flex-col border-r border-border/70"
          data-navigation="desktop"
        >
          <div className="workstation-header flex h-14 shrink-0 items-center px-4">
            <span className="font-heading text-lg tracking-tight">
              {locale.appName}
            </span>
          </div>
          <div className="flex min-h-0 flex-1 flex-col px-2 pt-2">
            <DesktopNavButtons
              section="control"
              onNavigate={onNavigate}
            />
          </div>
          <SidebarLogout
            onLogout={onLogout}
            busy={logoutBusy}
            error={logoutError}
          />
        </aside>
        <main className="flex min-h-0 min-w-0 flex-1 flex-col">
          <header className="workstation-header flex h-14 shrink-0 items-center gap-3 border-b border-border/70 px-6">
            <h1 className="min-w-0 flex-1 truncate font-heading text-xl">
              {locale.control.title}
            </h1>
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={agentsState === "loading"}
              onClick={refresh}
              className="shape-control control-outline h-11 gap-2"
              data-control="refresh"
            >
              <ArrowRotateRight aria-hidden="true" className="size-4" />
              {agentsState === "loading"
                ? locale.control.refreshing
                : locale.control.refresh}
            </Button>
          </header>
          <div className="scroll-region flex-1 px-6 py-5">{desktopContent}</div>
        </main>
      </div>
    );
  }

  return (
    <div
      className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell="mobile"
      data-mode="control"
    >
      <header className="workstation-header flex h-14 shrink-0 items-center gap-2 border-b border-border/70 px-3 pt-[var(--safe-top)]">
        {showDetail ? (
          <Button
            type="button"
            variant="ghost"
            size="lg"
            aria-label={locale.control.backToAgents}
            className="shape-control size-11 shrink-0 px-0"
            onClick={() => {
              setMobileDetail(false);
              setDetailError(null);
              setDetailNotice(null);
              setRevokeConfirm(false);
            }}
            data-control="back"
          >
            <ArrowLeft aria-hidden="true" className="size-5" />
          </Button>
        ) : null}
        <h1 className="min-w-0 flex-1 truncate font-heading text-lg">
          {showDetail && selectedAgent !== null
            ? selectedAgent.name
            : locale.control.title}
        </h1>
        {!showDetail ? (
          <Button
            type="button"
            variant="ghost"
            size="lg"
            aria-label={locale.control.refresh}
            disabled={agentsState === "loading"}
            onClick={refresh}
            className="shape-control size-11 shrink-0 px-0"
            data-control="refresh"
          >
            <ArrowRotateRight aria-hidden="true" className="size-5" />
          </Button>
        ) : null}
        <MobileSectionMenu section="control" onNavigate={onNavigate} />
      </header>
      <main className="scroll-region flex-1 px-3 py-4">{mobileContent}</main>
      <MobileBottomNav section="control" onNavigate={onNavigate} />
    </div>
  );
}
