import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ArrowChevronDown, ArrowLeft, Plus } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardFooter,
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
  cancelTask,
  checkpointTask,
  createTask,
  decideToolApproval,
  executeTaskTool,
  getTaskDetail,
  getToolCatalog,
  listTasks,
  listToolGrants,
  requestToolApproval,
  startTask,
  type ChatAgent,
  type TaskDetail,
  type ToolApproval,
  type ToolCatalog,
  type ToolExecution,
  type ToolGrant,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel } from "./useConfirmationKeys";
import {
  isSafeResourcePath,
  localDateTimeInput,
  resourceWithin,
} from "./scopeValidation";

const ERROR_TABLE = locale.tasks.errors as unknown as Record<string, string>;
const TOOL_CLASSES = ["ReadOnly", "Mutating", "External"] as const;
type ToolClass = (typeof TOOL_CLASSES)[number];
type Decision = "Approved" | "Rejected" | "Revoked";
const CONFLICT_CODES = new Set([
  "InvalidState",
  "ApprovalDecided",
  "Expired",
  "ApprovalExpired",
]);

interface TasksViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface CreateStep {
  stepId: string;
  description: string;
}

interface StepErrors {
  stepId?: string;
  description?: string;
}

interface ApprovalFormErrors {
  tool?: string;
  resource?: string;
  reason?: string;
  lifetime?: string;
}

function stateLabel(state: string): string {
  const table = locale.tasks.states as Record<string, string>;
  return table[state] ?? state;
}

function toolClassLabel(value: string): string {
  const table = locale.tasks.classes as Record<string, string>;
  return table[value] ?? value;
}

function approvalStateLabel(state: string): string {
  if (state === "Pending") {
    return locale.tasks.approvalPendingState;
  }
  if (state === "Approved") {
    return locale.tasks.approvalApprovedState;
  }
  if (state === "Rejected") {
    return locale.tasks.approvalRejectedState;
  }
  if (state === "Revoked") {
    return locale.tasks.approvalRevokedState;
  }
  return state;
}

function parseArguments(
  text: string,
): { ok: true; value: Record<string, unknown> } | { ok: false } {
  const trimmed = text.trim();
  if (trimmed.length === 0) {
    return { ok: true, value: {} };
  }
  try {
    const parsed: unknown = JSON.parse(trimmed);
    if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed)) {
      return { ok: false };
    }
    if (new TextEncoder().encode(JSON.stringify(parsed)).length > 65_536) {
      return { ok: false };
    }
    return { ok: true, value: parsed as Record<string, unknown> };
  } catch {
    return { ok: false };
  }
}

export function TasksView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: TasksViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="tasks"
      title={locale.tasks.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <TasksPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function TasksPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;

  const [tasksState, setTasksState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [tasks, setTasks] = useState<TaskDetail[]>([]);
  const [tasksError, setTasksError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [selectedTaskId, setSelectedTaskId] = useState<string | null>(null);
  const [mobileDetail, setMobileDetail] = useState(false);

  const [detailState, setDetailState] = useState<
    "idle" | "loading" | "ready" | "error"
  >("idle");
  const [detail, setDetail] = useState<TaskDetail | null>(null);
  const [detailError, setDetailError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);

  const [catalogState, setCatalogState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [catalog, setCatalog] = useState<ToolCatalog>({
    mcpTools: [],
    skills: [],
  });
  const [catalogError, setCatalogError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);

  const [grantsState, setGrantsState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [grants, setGrants] = useState<ToolGrant[]>([]);
  const [grantsError, setGrantsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);

  const [actionBusy, setActionBusy] = useState<
    "start" | "cancel" | "checkpoint" | "approval" | "decision" | "execute" | null
  >(null);
  const [actionError, setActionError] = useState<{
    message: string;
    code: string;
    conflict: boolean;
  } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [cancelConfirm, setCancelConfirm] = useState(false);
  const [checkpointOutput, setCheckpointOutput] = useState("");
  const [checkpointError, setCheckpointError] = useState<string | undefined>(
    undefined,
  );

  const [approvalTool, setApprovalTool] = useState("");
  const [approvalResource, setApprovalResource] = useState("");
  const [approvalClass, setApprovalClass] = useState<ToolClass>("External");
  const [approvalReason, setApprovalReason] = useState("");
  const [approvalLifetime, setApprovalLifetime] = useState("600");
  const [approvalErrors, setApprovalErrors] = useState<ApprovalFormErrors>({});

  const [decisionConfirm, setDecisionConfirm] = useState<{
    approvalId: string;
    decision: Decision;
  } | null>(null);

  const [executionTool, setExecutionTool] = useState("");
  const [executionClass, setExecutionClass] = useState<ToolClass>("ReadOnly");
  const [executionResource, setExecutionResource] = useState("");
  const [executionArgs, setExecutionArgs] = useState("{}");
  const [executionErrors, setExecutionErrors] = useState<{
    tool?: string;
    resource?: string;
    args?: string;
  }>({});
  const [executeConfirm, setExecuteConfirm] = useState(false);
  const [executionResult, setExecutionResult] = useState<ToolExecution | null>(
    null,
  );

  const [createOpen, setCreateOpen] = useState(false);
  const [createTitle, setCreateTitle] = useState("");
  const [createDeadline, setCreateDeadline] = useState(() =>
    localDateTimeInput(new Date(Date.now() + 24 * 60 * 60 * 1000)),
  );
  const [createMaxCheckpoints, setCreateMaxCheckpoints] = useState("1");
  const [createSteps, setCreateSteps] = useState<CreateStep[]>([
    { stepId: "step-1", description: "" },
  ]);
  const [createErrors, setCreateErrors] = useState<{
    title?: string;
    deadline?: string;
    maxCheckpoints?: string;
    steps?: string;
    stepErrors: StepErrors[];
  }>({ stepErrors: [] });
  const [createError, setCreateError] = useState<string | null>(null);
  const [createBusy, setCreateBusy] = useState(false);

  const tasksEpoch = useRef(0);
  const detailEpoch = useRef(0);
  const catalogEpoch = useRef(0);
  const grantsEpoch = useRef(0);

  const createTitleRef = useRef<HTMLInputElement | null>(null);
  const createDeadlineRef = useRef<HTMLInputElement | null>(null);
  const createMaxRef = useRef<HTMLInputElement | null>(null);
  const stepIdRefs = useRef<Array<HTMLInputElement | null>>([]);
  const stepDescRefs = useRef<Array<HTMLInputElement | null>>([]);
  const checkpointRef = useRef<HTMLInputElement | null>(null);
  const approvalResourceRef = useRef<HTMLInputElement | null>(null);
  const approvalReasonRef = useRef<HTMLInputElement | null>(null);
  const approvalLifetimeRef = useRef<HTMLInputElement | null>(null);
  const executionResourceRef = useRef<HTMLInputElement | null>(null);
  const executionArgsRef = useRef<HTMLInputElement | null>(null);
  const cancelKeepRef = useRef<HTMLButtonElement | null>(null);
  const decisionCancelRef = useRef<HTMLButtonElement | null>(null);
  const executeCancelRef = useRef<HTMLButtonElement | null>(null);

  const clearMutationState = () => {
    setActionError(null);
    setNotice(null);
    setCancelConfirm(false);
    setCheckpointError(undefined);
    setApprovalErrors({});
    setDecisionConfirm(null);
    setExecutionErrors({});
    setExecuteConfirm(false);
  };

  const loadTasks = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++tasksEpoch.current;
      setTasksState("loading");
      setTasksError(null);
      try {
        const loaded = await listTasks(agentId, signal);
        if (epoch !== tasksEpoch.current || signal?.aborted) {
          return;
        }
        setTasks(loaded);
        setTasksState("ready");
        setSelectedTaskId((current) => {
          if (current !== null && loaded.some((task) => task.taskId === current)) {
            return current;
          }
          return layout === "desktop" ? loaded[0]?.taskId ?? null : null;
        });
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== tasksEpoch.current
        ) {
          return;
        }
        setTasksState("error");
        setTasksError({
          message: errorMessageFor(error, ERROR_TABLE, locale.tasks.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId, layout],
  );

  const loadDetail = useCallback(
    async (taskId: string, signal?: AbortSignal): Promise<void> => {
      const epoch = ++detailEpoch.current;
      setDetailState("loading");
      setDetailError(null);
      try {
        const loaded = await getTaskDetail(agentId, taskId, signal);
        if (epoch !== detailEpoch.current || signal?.aborted) {
          return;
        }
        setDetail(loaded);
        setDetailState("ready");
        setTasks((current) =>
          current.map((task) => (task.taskId === loaded.taskId ? loaded : task)),
        );
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== detailEpoch.current
        ) {
          return;
        }
        setDetailState("error");
        setDetailError({
          message: errorMessageFor(error, ERROR_TABLE, locale.tasks.detailError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadCatalog = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++catalogEpoch.current;
    setCatalogState("loading");
    setCatalogError(null);
    try {
      const loaded = await getToolCatalog(signal);
      if (epoch !== catalogEpoch.current || signal?.aborted) {
        return;
      }
      setCatalog(loaded);
      setCatalogState("ready");
      setApprovalTool((current) =>
        loaded.mcpTools.some((tool) => tool.toolName === current)
          ? current
          : loaded.mcpTools[0]?.toolName ?? "",
      );
      setExecutionTool((current) =>
        loaded.mcpTools.some((tool) => tool.toolName === current)
          ? current
          : loaded.mcpTools[0]?.toolName ?? "",
      );
    } catch (error) {
      if (
        isAbortError(error) ||
        signal?.aborted ||
        epoch !== catalogEpoch.current
      ) {
        return;
      }
      setCatalogState("error");
      setCatalogError({
        message: errorMessageFor(error, ERROR_TABLE, locale.tasks.loadError),
        offline: errorCode(error) === "Network",
      });
    }
  }, []);

  const loadGrants = useCallback(
    async (signal?: AbortSignal) => {
      const epoch = ++grantsEpoch.current;
      setGrantsState("loading");
      setGrantsError(null);
      try {
        const loaded = await listToolGrants(agentId, signal);
        if (epoch !== grantsEpoch.current || signal?.aborted) {
          return;
        }
        setGrants(loaded);
        setGrantsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== grantsEpoch.current
        ) {
          return;
        }
        setGrantsState("error");
        setGrantsError({
          message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadTasks(controller.signal);
    void loadCatalog(controller.signal);
    void loadGrants(controller.signal);
    return () => {
      tasksEpoch.current += 1;
      detailEpoch.current += 1;
      catalogEpoch.current += 1;
      grantsEpoch.current += 1;
      controller.abort();
    };
  }, [loadTasks, loadCatalog, loadGrants]);

  useEffect(() => {
    if (selectedTaskId === null) {
      setDetail(null);
      setDetailState("idle");
      return;
    }
    void loadDetail(selectedTaskId);
  }, [selectedTaskId, loadDetail]);

  useEffect(() => {
    if (cancelConfirm) {
      cancelKeepRef.current?.focus();
    }
  }, [cancelConfirm]);

  useEffect(() => {
    if (decisionConfirm !== null) {
      decisionCancelRef.current?.focus();
    }
  }, [decisionConfirm]);

  useEffect(() => {
    if (executeConfirm) {
      executeCancelRef.current?.focus();
    }
  }, [executeConfirm]);

  useEscapeToCancel(cancelConfirm, () => {
    if (actionBusy === null) {
      setCancelConfirm(false);
    }
  });
  useEscapeToCancel(decisionConfirm !== null, () => {
    if (actionBusy === null) {
      setDecisionConfirm(null);
    }
  });
  useEscapeToCancel(executeConfirm, () => {
    if (actionBusy === null) {
      setExecuteConfirm(false);
    }
  });

  const handleActionError = (error: unknown) => {
    const code = errorCode(error);
    setActionError({
      message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      code,
      conflict: CONFLICT_CODES.has(code),
    });
  };

  const refreshTasks = () => {
    if (tasksState === "loading") {
      return;
    }
    setNotice(null);
    setActionError(null);
    void loadTasks();
    if (selectedTaskId !== null) {
      void loadDetail(selectedTaskId);
    }
  };

  const reloadAfterMutation = async (taskId: string) => {
    await Promise.all([loadTasks(), loadDetail(taskId), loadGrants()]);
  };

  const selectTask = (taskId: string) => {
    clearMutationState();
    setSelectedTaskId(taskId);
    setMobileDetail(true);
    setExecutionResult(null);
    setCheckpointOutput("");
    setDetail(null);
    setDetailState("loading");
  };

  const openCancelConfirm = () => {
    if (actionBusy !== null) {
      return;
    }
    setCancelConfirm(true);
    setActionError(null);
    setNotice(null);
  };

  const startSelected = async () => {
    if (detail === null || actionBusy !== null) {
      return;
    }
    setActionBusy("start");
    setActionError(null);
    setNotice(null);
    setCancelConfirm(false);
    try {
      await startTask(agentId, detail.taskId);
      setNotice(locale.tasks.startedNotice);
      await reloadAfterMutation(detail.taskId);
    } catch (error) {
      handleActionError(error);
    } finally {
      setActionBusy(null);
    }
  };

  const confirmCancelTask = async () => {
    if (detail === null || actionBusy !== null) {
      return;
    }
    setActionBusy("cancel");
    setActionError(null);
    setNotice(null);
    try {
      await cancelTask(agentId, detail.taskId);
      setCancelConfirm(false);
      setNotice(locale.tasks.cancelledNotice);
      await reloadAfterMutation(detail.taskId);
    } catch (error) {
      handleActionError(error);
      setCancelConfirm(false);
    } finally {
      setActionBusy(null);
    }
  };

  const submitCheckpoint = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (detail === null || actionBusy !== null) {
      return;
    }
    const nextStep = detail.steps[detail.nextStepIndex] ?? null;
    if (nextStep === null) {
      return;
    }
    if (
      checkpointOutput.trim().length === 0 ||
      checkpointOutput.length > 4096
    ) {
      setCheckpointError(locale.tasks.checkpointOutputRequired);
      checkpointRef.current?.focus();
      return;
    }
    setCheckpointError(undefined);
    setActionBusy("checkpoint");
    setActionError(null);
    setNotice(null);
    try {
      await checkpointTask(agentId, detail.taskId, {
        stepId: nextStep.stepId,
        output: checkpointOutput,
      });
      setCheckpointOutput("");
      setNotice(locale.tasks.checkpointNotice);
      await reloadAfterMutation(detail.taskId);
    } catch (error) {
      handleActionError(error);
    } finally {
      setActionBusy(null);
    }
  };

  const submitApproval = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (detail === null || actionBusy !== null) {
      return;
    }
    const errors: ApprovalFormErrors = {};
    if (!catalog.mcpTools.some((tool) => tool.toolName === approvalTool)) {
      errors.tool = locale.tasks.approvalToolRequired;
    }
    if (!isSafeResourcePath(approvalResource)) {
      errors.resource = locale.tasks.approvalResourceInvalid;
    }
    if (
      approvalReason.trim().length === 0 ||
      approvalReason.length > 512
    ) {
      errors.reason = locale.tasks.approvalReasonRequired;
    }
    const lifetimeValue = /^\d+$/.test(approvalLifetime)
      ? Number(approvalLifetime)
      : Number.NaN;
    if (
      !Number.isInteger(lifetimeValue) ||
      lifetimeValue < 1 ||
      lifetimeValue > 3600
    ) {
      errors.lifetime = locale.tasks.approvalLifetimeInvalid;
    }
    setApprovalErrors(errors);
    setActionError(null);
    if (errors.tool !== undefined) {
      return;
    }
    if (errors.resource !== undefined) {
      approvalResourceRef.current?.focus();
      return;
    }
    if (errors.reason !== undefined) {
      approvalReasonRef.current?.focus();
      return;
    }
    if (errors.lifetime !== undefined) {
      approvalLifetimeRef.current?.focus();
      return;
    }

    setActionBusy("approval");
    setNotice(null);
    try {
      await requestToolApproval(agentId, detail.taskId, {
        toolName: approvalTool,
        resource: approvalResource,
        class: approvalClass,
        reason: approvalReason,
        lifetimeSeconds: lifetimeValue,
      });
      setApprovalReason("");
      setNotice(locale.tasks.approvalRequestedNotice);
      await reloadAfterMutation(detail.taskId);
    } catch (error) {
      handleActionError(error);
    } finally {
      setActionBusy(null);
    }
  };

  const confirmDecision = async (approval: ToolApproval) => {
    if (
      detail === null ||
      actionBusy !== null ||
      decisionConfirm === null ||
      decisionConfirm.approvalId !== approval.approvalId
    ) {
      return;
    }
    setActionBusy("decision");
    setActionError(null);
    setNotice(null);
    try {
      await decideToolApproval(
        agentId,
        detail.taskId,
        approval.approvalId,
        decisionConfirm.decision,
      );
      setDecisionConfirm(null);
      setNotice(locale.tasks.approvalDecidedNotice);
      await reloadAfterMutation(detail.taskId);
    } catch (error) {
      handleActionError(error);
      setDecisionConfirm(null);
    } finally {
      setActionBusy(null);
    }
  };

  const nextStep = detail
    ? detail.steps[detail.nextStepIndex] ?? null
    : null;
  const taskRunning =
    detail !== null && detail.state === "Running" && !detail.expired;
  const now = Date.now();
  const matchingGrant =
    grants.find(
      (grant) =>
        (grant.revokedAt == null || grant.revokedAt.length === 0) &&
        new Date(grant.expiresAt).getTime() > now &&
        grant.toolName === executionTool &&
        grant.class === executionClass &&
        isSafeResourcePath(executionResource) &&
        resourceWithin(executionResource, grant.resourcePrefix),
    ) ?? null;
  const matchingApproval =
    detail?.approvals.find(
      (approval) =>
        approval.state === "Approved" &&
        new Date(approval.expiresAt).getTime() > now &&
        approval.scope.toolName === executionTool &&
        approval.scope.resource === executionResource &&
        approval.scope.class === executionClass,
    ) ?? null;
  const catalogHasTools =
    catalogState === "ready" && catalog.mcpTools.length > 0;
  const selectedExecutionTool =
    catalog.mcpTools.find((tool) => tool.toolName === executionTool) ?? null;
  const selectedApprovalTool =
    catalog.mcpTools.find((tool) => tool.toolName === approvalTool) ?? null;
  const grantPreflightReady =
    catalogHasTools && grantsState === "ready" && matchingGrant !== null;
  const approvalPreflightReady =
    executionClass !== "External" || matchingApproval !== null;
  const executionReady =
    taskRunning &&
    catalogHasTools &&
    grantsState === "ready" &&
    grantPreflightReady &&
    approvalPreflightReady &&
    actionBusy === null;

  const openExecuteConfirm = () => {
    if (!executionReady) {
      return;
    }
    const errors: { tool?: string; resource?: string; args?: string } = {};
    if (selectedExecutionTool === null) {
      errors.tool = locale.tasks.approvalToolRequired;
    }
    if (!isSafeResourcePath(executionResource)) {
      errors.resource = locale.tasks.executionResourceInvalid;
    }
    const args = parseArguments(executionArgs);
    if (!args.ok) {
      errors.args = locale.tasks.executionArgumentsInvalid;
    }
    setExecutionErrors(errors);
    setActionError(null);
    if (errors.tool !== undefined) {
      return;
    }
    if (errors.resource !== undefined) {
      executionResourceRef.current?.focus();
      return;
    }
    if (errors.args !== undefined) {
      executionArgsRef.current?.focus();
      return;
    }
    setNotice(null);
    setExecuteConfirm(true);
  };

  const confirmExecute = async () => {
    if (detail === null || actionBusy !== null || !executeConfirm) {
      return;
    }
    const args = parseArguments(executionArgs);
    if (!args.ok || !isSafeResourcePath(executionResource)) {
      setExecuteConfirm(false);
      return;
    }
    const approvalId =
      executionClass === "External" ? matchingApproval?.approvalId : undefined;
    if (executionClass === "External" && approvalId === undefined) {
      setExecuteConfirm(false);
      return;
    }
    setActionBusy("execute");
    setActionError(null);
    setNotice(null);
    try {
      const result = await executeTaskTool(agentId, detail.taskId, {
        toolName: executionTool,
        resource: executionResource,
        class: executionClass,
        ...(approvalId !== undefined ? { approvalId } : {}),
        arguments: args.value,
      });
      setExecutionResult(result);
      setExecuteConfirm(false);
      setNotice(locale.tasks.executedNotice);
    } catch (error) {
      handleActionError(error);
      setExecuteConfirm(false);
    } finally {
      setActionBusy(null);
    }
  };

  const openCreateForm = () => {
    setCreateTitle("");
    setCreateDeadline(
      localDateTimeInput(new Date(Date.now() + 24 * 60 * 60 * 1000)),
    );
    setCreateMaxCheckpoints("1");
    setCreateSteps([{ stepId: "step-1", description: "" }]);
    setCreateErrors({ stepErrors: [] });
    setCreateError(null);
    setCreateOpen(true);
  };

  const closeCreateForm = () => {
    if (createBusy) {
      return;
    }
    setCreateOpen(false);
    setCreateError(null);
  };

  const addStep = () => {
    if (createSteps.length >= 16) {
      return;
    }
    const nextNumber = createSteps.length + 1;
    let candidate = `step-${nextNumber}`;
    let suffix = nextNumber;
    while (createSteps.some((step) => step.stepId === candidate)) {
      suffix += 1;
      candidate = `step-${suffix}`;
    }
    const nextSteps = [
      ...createSteps,
      { stepId: candidate, description: "" },
    ];
    setCreateSteps(nextSteps);
    setCreateErrors((current) => {
      const stepErrors = [...current.stepErrors];
      stepErrors[createSteps.length] = {};
      return { ...current, steps: undefined, stepErrors };
    });
    const maxValue = /^\d+$/.test(createMaxCheckpoints)
      ? Number(createMaxCheckpoints)
      : Number.NaN;
    if (!Number.isInteger(maxValue) || maxValue < nextSteps.length) {
      setCreateMaxCheckpoints(String(nextSteps.length));
      setCreateErrors((current) => ({
        ...current,
        maxCheckpoints: undefined,
      }));
    }
  };

  const removeStep = (index: number) => {
    if (createSteps.length <= 1) {
      return;
    }
    setCreateSteps((current) => current.filter((_, i) => i !== index));
    setCreateErrors((current) => ({
      ...current,
      stepErrors: current.stepErrors.filter((_, i) => i !== index),
    }));
  };

  const setStepField = (
    index: number,
    field: keyof CreateStep,
    value: string,
  ) => {
    setCreateSteps((current) =>
      current.map((step, i) =>
        i === index ? { ...step, [field]: value } : step,
      ),
    );
    setCreateErrors((current) => {
      if (current.stepErrors[index] === undefined) {
        return current;
      }
      const stepErrors = [...current.stepErrors];
      stepErrors[index] = { ...stepErrors[index], [field]: undefined };
      return { ...current, stepErrors };
    });
    setCreateError(null);
  };

  const submitCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (createBusy) {
      return;
    }
    const title = createTitle.trim();
    const nextErrors: {
      title?: string;
      deadline?: string;
      maxCheckpoints?: string;
      steps?: string;
      stepErrors: StepErrors[];
    } = { stepErrors: [] };
    if (title.length === 0 || title.length > 256) {
      nextErrors.title = locale.tasks.titleRequired;
    }
    const parsedDeadline = new Date(createDeadline);
    if (
      createDeadline.length === 0 ||
      Number.isNaN(parsedDeadline.getTime()) ||
      parsedDeadline.getTime() <= Date.now()
    ) {
      nextErrors.deadline = locale.tasks.deadlineInvalid;
    }
    if (createSteps.length === 0 || createSteps.length > 16) {
      nextErrors.steps = locale.tasks.stepsRequired;
    }
    const seenStepIds = new Set<string>();
    for (let index = 0; index < createSteps.length; index++) {
      const step = createSteps[index];
      const stepId = step.stepId.trim();
      const description = step.description.trim();
      const stepError: StepErrors = {};
      if (stepId.length === 0 || stepId.length > 128) {
        stepError.stepId = locale.tasks.stepIdRequired;
      } else if (seenStepIds.has(stepId)) {
        stepError.stepId = locale.tasks.stepIdDuplicate;
      } else {
        seenStepIds.add(stepId);
      }
      if (description.length === 0 || description.length > 512) {
        stepError.description = locale.tasks.stepDescriptionRequired;
      }
      nextErrors.stepErrors[index] = stepError;
    }
    const maxValue = /^\d+$/.test(createMaxCheckpoints)
      ? Number(createMaxCheckpoints)
      : Number.NaN;
    if (
      !Number.isInteger(maxValue) ||
      maxValue < createSteps.length ||
      maxValue > 64
    ) {
      nextErrors.maxCheckpoints = locale.tasks.maxCheckpointsInvalid.replace(
        "{min}",
        String(Math.max(1, createSteps.length)),
      );
    }
    setCreateErrors(nextErrors);
    setCreateError(null);

    if (nextErrors.title !== undefined) {
      createTitleRef.current?.focus();
      return;
    }
    if (nextErrors.deadline !== undefined) {
      createDeadlineRef.current?.focus();
      return;
    }
    if (nextErrors.maxCheckpoints !== undefined) {
      createMaxRef.current?.focus();
      return;
    }
    for (let index = 0; index < createSteps.length; index++) {
      const stepError = nextErrors.stepErrors[index];
      if (stepError?.stepId !== undefined) {
        stepIdRefs.current[index]?.focus();
        return;
      }
      if (stepError?.description !== undefined) {
        stepDescRefs.current[index]?.focus();
        return;
      }
    }

    setCreateBusy(true);
    try {
      const created = await createTask(agentId, {
        title,
        steps: createSteps.map((step) => ({
          stepId: step.stepId.trim(),
          description: step.description.trim(),
        })),
        deadline: parsedDeadline.toISOString(),
        maxCheckpoints: maxValue,
      });
      const createdId = created.task?.taskId ?? null;
      setCreateOpen(false);
      clearMutationState();
      setExecutionResult(null);
      setNotice(locale.tasks.createdNotice);
      if (createdId !== null) {
        setSelectedTaskId(createdId);
        if (layout === "mobile") {
          setMobileDetail(true);
        }
        await loadTasks();
        await loadDetail(createdId);
      } else {
        await loadTasks();
      }
    } catch (error) {
      setCreateError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setCreateBusy(false);
    }
  };

  const stateColors = (state: string): string => {
    if (state === "Running") {
      return "text-success";
    }
    if (state === "Cancelled") {
      return "text-destructive";
    }
    if (state === "Completed") {
      return "text-muted-foreground";
    }
    return "text-foreground";
  };

  const taskListCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-tasks="list"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.tasks.listTitle}
        </CardTitle>
        <div className="flex flex-wrap items-center gap-2">
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={tasksState === "loading"}
            onClick={refreshTasks}
            className="shape-control control-outline h-11"
            data-tasks="refresh"
          >
            {tasksState === "loading"
              ? locale.tasks.refreshing
              : locale.tasks.refresh}
          </Button>
          <Button
            type="button"
            variant="primary"
            size="md"
            disabled={createOpen}
            onClick={openCreateForm}
            className="shape-control h-11 gap-1.5"
            data-tasks="new"
          >
            <Plus aria-hidden="true" className="size-4" />
            {locale.tasks.newTask}
          </Button>
        </div>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {tasksState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-tasks="loading"
          >
            {locale.tasks.loading}
          </p>
        ) : null}
        {tasksState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-tasks="error"
            data-error-kind={tasksError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {tasksError?.message ?? locale.tasks.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={refreshTasks}
              data-tasks-action="retry"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {tasksState === "ready" && tasks.length === 0 ? (
          <div className="flex flex-col gap-1 py-1" data-tasks="empty">
            <p className="text-sm font-medium">{locale.tasks.emptyTitle}</p>
            <p className="text-sm text-muted-foreground">
              {locale.tasks.emptyBody}
            </p>
          </div>
        ) : null}
        {tasksState === "ready" && tasks.length > 0 ? (
          <ul className="flex flex-col gap-1" data-tasks="rows">
            {tasks.map((task) => {
              const active = task.taskId === selectedTaskId;
              return (
                <li key={task.taskId}>
                  <Button
                    type="button"
                    variant="ghost"
                    size="lg"
                    aria-current={active ? "true" : undefined}
                    onClick={() => selectTask(task.taskId)}
                    className={`shape-control h-auto min-h-12 w-full flex-col items-start justify-start gap-1 whitespace-normal px-3 py-2 text-left font-normal ${
                      active ? "bg-muted" : ""
                    }`}
                    data-tasks="row"
                    data-task-id={task.taskId}
                    data-task-state={task.state}
                    data-task-expired={String(task.expired)}
                  >
                    <span className="text-break w-full text-sm font-medium">
                      {task.title}
                    </span>
                    <span className="flex w-full flex-wrap items-center gap-x-3 gap-y-0.5 text-xs text-muted-foreground">
                      <span className={stateColors(task.state)}>
                        {stateLabel(task.state)}
                      </span>
                      {task.expired ? (
                        <span className="text-warning">{locale.tasks.expired}</span>
                      ) : null}
                      <span>{formatDateTime(task.deadline)}</span>
                      <span>
                        {task.nextStepIndex}/{task.steps.length}
                      </span>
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

  const createCard = createOpen ? (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-tasks="create"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.tasks.createTitle}
        </CardTitle>
      </CardHeader>
      <form onSubmit={submitCreate} noValidate>
        <CardContent className="flex flex-col gap-3">
          <Input
            ref={createTitleRef}
            label={locale.tasks.titleLabel}
            value={createTitle}
            onChange={(value) => {
              setCreateTitle(value);
              setCreateErrors((current) => ({
                ...current,
                title: undefined,
              }));
              setCreateError(null);
            }}
            error={createErrors.title}
            reserveErrorLine
            disabled={createBusy}
            maxLength={256}
            autoComplete="off"
            classNames={inputClassNames}
            data-tasks-field="create-title"
          />
          <div className="grid min-w-0 gap-3 sm:grid-cols-2">
            <Input
              ref={createDeadlineRef}
              type="datetime-local"
              label={locale.tasks.deadlineLabel}
              value={createDeadline}
              onChange={(value) => {
                setCreateDeadline(value);
                setCreateErrors((current) => ({
                  ...current,
                  deadline: undefined,
                }));
                setCreateError(null);
              }}
              error={createErrors.deadline}
              reserveErrorLine
              disabled={createBusy}
              classNames={inputClassNames}
              data-tasks-field="create-deadline"
            />
            <Input
              ref={createMaxRef}
              label={locale.tasks.maxCheckpointsLabel}
              value={createMaxCheckpoints}
              onChange={(value) => {
                setCreateMaxCheckpoints(value);
                setCreateErrors((current) => ({
                  ...current,
                  maxCheckpoints: undefined,
                }));
                setCreateError(null);
              }}
              error={createErrors.maxCheckpoints}
              reserveErrorLine
              disabled={createBusy}
              inputMode="numeric"
              autoComplete="off"
              classNames={inputClassNames}
              data-tasks-field="create-max-checkpoints"
            />
          </div>
          <section className="flex flex-col gap-3" data-tasks="create-steps">
            <h3 className="font-heading text-sm">{locale.tasks.stepsLabel}</h3>
            {createSteps.map((step, index) => (
              <div
                key={index}
                className="flex flex-col gap-2 border-l border-border pl-3"
                data-tasks="create-step"
                data-step-index={index}
              >
                <div className="grid min-w-0 gap-3 sm:grid-cols-[minmax(0,180px)_minmax(0,1fr)]">
                  <Input
                    ref={(element) => {
                      stepIdRefs.current[index] = element;
                    }}
                    label={locale.tasks.stepIdLabel.replace(
                      "{index}",
                      String(index + 1),
                    )}
                    value={step.stepId}
                    onChange={(value) =>
                      setStepField(index, "stepId", value)
                    }
                    error={createErrors.stepErrors[index]?.stepId}
                    reserveErrorLine
                    disabled={createBusy}
                    maxLength={128}
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-tasks-field="create-step-id"
                  />
                  <Input
                    ref={(element) => {
                      stepDescRefs.current[index] = element;
                    }}
                    label={locale.tasks.stepDescriptionLabel.replace(
                      "{index}",
                      String(index + 1),
                    )}
                    value={step.description}
                    onChange={(value) =>
                      setStepField(index, "description", value)
                    }
                    error={createErrors.stepErrors[index]?.description}
                    reserveErrorLine
                    disabled={createBusy}
                    maxLength={512}
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-tasks-field="create-step-description"
                  />
                </div>
                <div>
                  <Button
                    type="button"
                    variant="outline"
                    size="md"
                    disabled={createBusy || createSteps.length <= 1}
                    onClick={() => removeStep(index)}
                    className="shape-control h-11 text-destructive"
                    data-tasks-action="remove-step"
                    data-step-index={index}
                  >
                    {locale.tasks.removeStep.replace(
                      "{index}",
                      String(index + 1),
                    )}
                  </Button>
                </div>
              </div>
            ))}
            {createErrors.steps !== undefined ? (
              <p role="alert" className="text-xs text-destructive">
                {createErrors.steps}
              </p>
            ) : null}
            <div>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={createBusy || createSteps.length >= 16}
                onClick={addStep}
                className="shape-control control-outline h-11 gap-1.5"
                data-tasks-action="add-step"
              >
                <Plus aria-hidden="true" className="size-4" />
                {locale.tasks.addStep}
              </Button>
            </div>
          </section>
          {createError !== null ? (
            <div
              role="alert"
              className="border-l-2 border-destructive pl-3"
              data-tasks="create-error"
            >
              <p className="text-sm text-destructive">{createError}</p>
            </div>
          ) : null}
        </CardContent>
        <CardFooter className="flex-col-reverse gap-2 sm:flex-row sm:justify-end">
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={createBusy}
            onClick={closeCreateForm}
            className="shape-control control-outline h-11"
            data-tasks-action="create-cancel"
          >
            {locale.tasks.cancelForm}
          </Button>
          <Button
            type="submit"
            variant="primary"
            size="md"
            disabled={createBusy}
            className="shape-control h-11"
            data-tasks-action="create-submit"
          >
            {createBusy ? locale.tasks.creating : locale.tasks.create}
          </Button>
        </CardFooter>
      </form>
    </Card>
  ) : null;

  const detailCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-tasks="detail"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {detail?.title ?? locale.tasks.detailTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {layout === "mobile" ? (
          <div>
            <Button
              type="button"
              variant="ghost"
              size="md"
              onClick={() => setMobileDetail(false)}
              className="shape-control h-11 gap-1.5 px-2"
              data-tasks="back"
            >
              <ArrowLeft aria-hidden="true" className="size-4" />
              {locale.tasks.backToList}
            </Button>
          </div>
        ) : null}

        {detailState === "idle" ? (
          <p className="text-sm text-muted-foreground" data-tasks="select-prompt">
            {locale.tasks.selectPrompt}
          </p>
        ) : null}

        {detailState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-tasks="detail-loading"
          >
            {locale.tasks.loadingDetail}
          </p>
        ) : null}

        {detailState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-tasks="detail-error"
            data-error-kind={detailError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {detailError?.message ?? locale.tasks.detailError}
            </p>
            {selectedTaskId !== null ? (
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="shape-control control-outline h-11"
                onClick={() => {
                  void loadDetail(selectedTaskId);
                }}
                data-tasks-action="retry-detail"
              >
                {locale.boot.retry}
              </Button>
            ) : null}
          </div>
        ) : null}

        {detailState === "ready" && detail !== null ? (
          <>
            {notice !== null ? (
              <p role="status" className="text-sm text-success" data-tasks="notice">
                {notice}
              </p>
            ) : null}

            {actionError !== null ? (
              <div
                role="alert"
                className={`flex flex-col items-start gap-3 border-l-2 pl-3 ${
                  actionError.conflict
                    ? "border-warning"
                    : "border-destructive"
                }`}
                data-tasks={actionError.conflict ? "conflict" : "action-error"}
                data-error-code={actionError.code}
              >
                <p
                  className={`text-sm ${
                    actionError.conflict
                      ? "text-warning"
                      : "text-destructive"
                  }`}
                >
                  {actionError.conflict
                    ? locale.tasks.conflictTitle
                    : actionError.message}
                </p>
                {actionError.conflict ? (
                  <>
                    <p className="text-break text-sm text-muted-foreground">
                      {actionError.message}
                    </p>
                    <p className="text-break text-sm text-muted-foreground">
                      {locale.tasks.conflictBody}
                    </p>
                  </>
                ) : null}
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={refreshTasks}
                  data-tasks-action="refresh-conflict"
                >
                  {locale.tasks.refresh}
                </Button>
              </div>
            ) : null}

            {detail.expired ? (
              <p
                role="status"
                className="text-break text-sm text-warning"
                data-tasks="expired"
              >
                {locale.tasks.expiredNotice}
              </p>
            ) : null}

            <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.stateLabel}
                </dt>
                <dd
                  className={`text-sm ${stateColors(detail.state)}`}
                  data-tasks="state"
                >
                  {stateLabel(detail.state)}
                  {detail.expired ? ` · ${locale.tasks.expired}` : ""}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.nextStepLabel}
                </dt>
                <dd className="text-break text-sm" data-tasks="next-step">
                  {nextStep !== null
                    ? `${nextStep.stepId} — ${nextStep.description}`
                    : locale.tasks.nextStepNone}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.deadlineLabel}
                </dt>
                <dd className="text-break text-sm" data-tasks="deadline">
                  {formatDateTime(detail.deadline)}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.maxCheckpointsLabel}
                </dt>
                <dd className="text-sm" data-tasks="max-checkpoints">
                  {locale.tasks.maxCheckpointsValue.replace(
                    "{count}",
                    String(detail.maxCheckpoints),
                  )}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.taskIdLabel}
                </dt>
                <dd className="text-break font-mono text-xs" data-tasks="task-id">
                  {detail.taskId}
                </dd>
              </div>
              <div className="flex min-w-0 flex-col gap-0.5">
                <dt className="text-muted-foreground">
                  {locale.tasks.versionLabel.replace(
                    "{version}",
                    String(detail.version),
                  )}
                </dt>
                <dd className="text-break text-xs text-muted-foreground">
                  {formatDateTime(detail.updatedAt)}
                </dd>
              </div>
            </dl>

            <section className="flex flex-col gap-3 border-t border-border pt-4">
              <h3 className="font-heading text-base">
                {locale.tasks.stepsTitle}
              </h3>
              <ol className="flex flex-col gap-2" data-tasks="steps">
                {detail.steps.map((step, index) => {
                  const done = index < detail.nextStepIndex;
                  const current =
                    !done &&
                    detail.state === "Running" &&
                    index === detail.nextStepIndex;
                  return (
                    <li
                      key={step.stepId}
                      className="flex min-w-0 flex-col gap-0.5 border-b border-border/70 pb-2 last:border-b-0 last:pb-0"
                      data-tasks="step"
                      data-step-id={step.stepId}
                    >
                      <div className="flex flex-wrap items-baseline justify-between gap-2">
                        <span className="text-break font-mono text-xs">
                          {step.stepId}
                        </span>
                        <span className="shrink-0 text-xs text-muted-foreground">
                          {done
                            ? locale.tasks.stepDone
                            : current
                              ? locale.tasks.stepCurrent
                              : locale.tasks.stepPending}
                        </span>
                      </div>
                      <span className="text-break text-sm">
                        {step.description}
                      </span>
                    </li>
                  );
                })}
              </ol>
            </section>

            <section className="flex flex-col gap-2 border-t border-border pt-4">
              <h3 className="font-heading text-base">
                {locale.tasks.checkpointsTitle}
              </h3>
              {detail.checkpoints.length === 0 ? (
                <p className="text-sm text-muted-foreground">
                  {locale.tasks.checkpointsEmpty}
                </p>
              ) : (
                <ol className="flex flex-col gap-2" data-tasks="checkpoints">
                  {detail.checkpoints.map((checkpoint, index) => (
                    <li
                      key={`${checkpoint.stepId}-${index}`}
                      className="flex min-w-0 flex-col gap-0.5 border-b border-border/70 pb-2 last:border-b-0 last:pb-0"
                      data-tasks="checkpoint"
                      data-step-id={checkpoint.stepId}
                    >
                      <div className="flex flex-wrap items-baseline justify-between gap-2 text-xs text-muted-foreground">
                        <span className="font-mono">{checkpoint.stepId}</span>
                        <span>
                          {locale.tasks.checkpointTimeLabel.replace(
                            "{date}",
                            formatDateTime(checkpoint.at),
                          )}
                        </span>
                      </div>
                      <p className="text-break whitespace-pre-wrap text-sm">
                        {checkpoint.output}
                      </p>
                    </li>
                  ))}
                </ol>
              )}
            </section>

            <section
              className="flex flex-col gap-3 border-t border-border pt-4"
              aria-label={locale.tasks.actionsLabel}
            >
              {detail.state === "Completed" ? (
                <p className="text-sm text-muted-foreground">
                  {locale.tasks.completedNotice}
                </p>
              ) : null}
              {detail.state === "Cancelled" ? (
                <p className="text-sm text-muted-foreground">
                  {locale.tasks.cancelledStateNotice}
                </p>
              ) : null}
              <div className="flex flex-wrap gap-2">
                {detail.state === "Created" && !detail.expired ? (
                  <Button
                    type="button"
                    variant="primary"
                    size="md"
                    disabled={actionBusy !== null}
                    onClick={() => {
                      void startSelected();
                    }}
                    className="shape-control h-11"
                    data-tasks-action="start"
                  >
                    {actionBusy === "start"
                      ? locale.tasks.starting
                      : locale.tasks.start}
                  </Button>
                ) : null}
                {detail.state === "Created" || detail.state === "Running" ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="md"
                    disabled={actionBusy !== null}
                    onClick={openCancelConfirm}
                    className="shape-control h-11 text-destructive"
                    data-tasks-action="cancel"
                  >
                    {actionBusy === "cancel"
                      ? locale.tasks.cancelling
                      : locale.tasks.cancel}
                  </Button>
                ) : null}
              </div>

              {cancelConfirm && detail.state !== "Completed" && detail.state !== "Cancelled" ? (
                <section
                  role="group"
                  aria-label={locale.tasks.cancelConfirmTitle}
                  className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                  data-tasks="cancel-confirm"
                >
                  <h3 className="font-heading text-base text-destructive">
                    {locale.tasks.cancelConfirmTitle}
                  </h3>
                  <p className="text-sm text-muted-foreground">
                    {locale.tasks.cancelConfirmBody}
                  </p>
                  <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                    <Button
                      ref={cancelKeepRef}
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={actionBusy !== null}
                      onClick={() => setCancelConfirm(false)}
                      className="shape-control control-outline h-11"
                      data-tasks-action="cancel-keep"
                    >
                      {locale.tasks.cancelConfirmKeep}
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="md"
                      disabled={actionBusy !== null}
                      onClick={() => {
                        void confirmCancelTask();
                      }}
                      className="shape-control h-11 text-destructive"
                      data-tasks-action="cancel-confirm"
                    >
                      {actionBusy === "cancel"
                        ? locale.tasks.cancelling
                        : locale.tasks.cancelConfirmSubmit}
                    </Button>
                  </div>
                </section>
              ) : null}

              {detail.state === "Running" && !detail.expired && nextStep !== null ? (
                <form
                  onSubmit={submitCheckpoint}
                  noValidate
                  className="flex flex-col gap-3 border-t border-border pt-4"
                  data-tasks="checkpoint-form"
                >
                  <h3 className="font-heading text-base">
                    {locale.tasks.checkpointTitle}
                  </h3>
                  <p className="text-break text-xs text-muted-foreground">
                    {locale.tasks.checkpointNextStep
                      .replace("{stepId}", nextStep.stepId)
                      .replace("{description}", nextStep.description)}
                  </p>
                  <Input
                    ref={checkpointRef}
                    label={locale.tasks.checkpointOutputLabel}
                    value={checkpointOutput}
                    onChange={(value) => {
                      setCheckpointOutput(value);
                      setCheckpointError(undefined);
                    }}
                    error={checkpointError}
                    reserveErrorLine
                    disabled={actionBusy !== null}
                    maxLength={4096}
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-tasks-field="checkpoint-output"
                  />
                  <div className="flex justify-end">
                    <Button
                      type="submit"
                      variant="primary"
                      size="md"
                      disabled={actionBusy !== null}
                      className="shape-control h-11"
                      data-tasks-action="checkpoint-submit"
                    >
                      {actionBusy === "checkpoint"
                        ? locale.tasks.checkpointBusy
                        : locale.tasks.checkpointSubmit}
                    </Button>
                  </div>
                </form>
              ) : null}
            </section>

            <section
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-tasks="approval-request"
            >
              <h3 className="font-heading text-base">
                {locale.tasks.approvalRequestTitle}
              </h3>
              {!taskRunning ||
              (catalogState === "ready" && catalog.mcpTools.length === 0) ||
              catalogState === "error" ? (
                <p className="text-sm text-muted-foreground" data-tasks="approval-disabled">
                  {!taskRunning
                    ? locale.tasks.approvalRequiresRunning
                    : detail.expired
                      ? locale.tasks.expiredNotice
                      : catalogState === "error"
                        ? locale.tasks.executionCatalogUnavailable
                        : locale.tasks.approvalNoTools}
                </p>
              ) : null}
              <form
                onSubmit={submitApproval}
                noValidate
                className="flex flex-col gap-3"
                data-tasks="approval-form"
              >
                <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                  <div className="flex flex-col gap-2">
                    <span className="px-1 text-sm font-medium text-foreground">
                      {locale.tasks.approvalToolLabel}
                    </span>
                    <DropdownMenu>
                      <DropdownMenuTrigger>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={!taskRunning || catalog.mcpTools.length === 0 || actionBusy !== null}
                          aria-label={`${locale.tasks.approvalToolLabel}: ${
                            selectedApprovalTool?.toolName ??
                            locale.tasks.approvalToolNone
                          }`}
                          className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                          data-tasks="approval-tool-trigger"
                        >
                          <span className="min-w-0 truncate">
                            {selectedApprovalTool?.toolName ??
                              locale.tasks.approvalToolNone}
                          </span>
                          <ArrowChevronDown
                            aria-hidden="true"
                            className="size-4 shrink-0"
                          />
                        </Button>
                      </DropdownMenuTrigger>
                      <DropdownMenuContent
                        side="bottom"
                        align="start"
                        sideOffset={6}
                        className="shape-card w-64 max-w-[calc(100vw-2rem)]"
                      >
                        <DropdownMenuLabel>
                          {locale.tasks.approvalToolMenuLabel}
                        </DropdownMenuLabel>
                        <DropdownMenuRadioGroup
                          value={approvalTool}
                          onValueChange={(value) => {
                            setApprovalTool(value);
                            setApprovalErrors((current) => ({
                              ...current,
                              tool: undefined,
                            }));
                          }}
                          className="flex flex-col gap-0.5"
                        >
                          {catalog.mcpTools.map((tool) => (
                            <DropdownMenuRadioItem
                              key={tool.toolName}
                              value={tool.toolName}
                              closeOnSelect
                              textValue={tool.toolName}
                            >
                              <span className="min-w-0 flex-1 truncate font-mono text-xs">
                                {tool.toolName}
                              </span>
                            </DropdownMenuRadioItem>
                          ))}
                        </DropdownMenuRadioGroup>
                      </DropdownMenuContent>
                    </DropdownMenu>
                    {approvalErrors.tool !== undefined ? (
                      <p role="alert" className="px-1 text-xs text-destructive">
                        {approvalErrors.tool}
                      </p>
                    ) : null}
                  </div>
                  <div className="flex flex-col gap-2">
                    <span className="px-1 text-sm font-medium text-foreground">
                      {locale.tasks.approvalClassLabel}
                    </span>
                    <DropdownMenu>
                      <DropdownMenuTrigger>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={!taskRunning || actionBusy !== null}
                          aria-label={`${locale.tasks.approvalClassLabel}: ${toolClassLabel(approvalClass)}`}
                          className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                          data-tasks="approval-class-trigger"
                        >
                          <span className="min-w-0 truncate">
                            {toolClassLabel(approvalClass)}
                          </span>
                          <ArrowChevronDown
                            aria-hidden="true"
                            className="size-4 shrink-0"
                          />
                        </Button>
                      </DropdownMenuTrigger>
                      <DropdownMenuContent
                        side="bottom"
                        align="start"
                        sideOffset={6}
                        className="shape-card w-56 max-w-[calc(100vw-2rem)]"
                      >
                        <DropdownMenuLabel>
                          {locale.tasks.approvalClassMenuLabel}
                        </DropdownMenuLabel>
                        <DropdownMenuRadioGroup
                          value={approvalClass}
                          onValueChange={(value) => {
                            if (TOOL_CLASSES.includes(value as ToolClass)) {
                              setApprovalClass(value as ToolClass);
                            }
                          }}
                          className="flex flex-col gap-0.5"
                        >
                          {TOOL_CLASSES.map((item) => (
                            <DropdownMenuRadioItem
                              key={item}
                              value={item}
                              closeOnSelect
                              textValue={toolClassLabel(item)}
                            >
                              {toolClassLabel(item)}
                            </DropdownMenuRadioItem>
                          ))}
                        </DropdownMenuRadioGroup>
                      </DropdownMenuContent>
                    </DropdownMenu>
                  </div>
                </div>
                <Input
                  ref={approvalResourceRef}
                  label={locale.tasks.approvalResourceLabel}
                  placeholder={locale.tasks.approvalResourcePlaceholder}
                  value={approvalResource}
                  onChange={(value) => {
                    setApprovalResource(value);
                    setApprovalErrors((current) => ({
                      ...current,
                      resource: undefined,
                    }));
                  }}
                  error={approvalErrors.resource}
                  reserveErrorLine
                  disabled={!taskRunning || actionBusy !== null}
                  maxLength={512}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-tasks-field="approval-resource"
                />
                <div className="grid min-w-0 gap-3 sm:grid-cols-[minmax(0,1fr)_minmax(0,160px)]">
                  <Input
                    ref={approvalReasonRef}
                    label={locale.tasks.approvalReasonLabel}
                    value={approvalReason}
                    onChange={(value) => {
                      setApprovalReason(value);
                      setApprovalErrors((current) => ({
                        ...current,
                        reason: undefined,
                      }));
                    }}
                    error={approvalErrors.reason}
                    reserveErrorLine
                    disabled={!taskRunning || actionBusy !== null}
                    maxLength={512}
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-tasks-field="approval-reason"
                  />
                  <Input
                    ref={approvalLifetimeRef}
                    label={locale.tasks.approvalLifetimeLabel}
                    value={approvalLifetime}
                    onChange={(value) => {
                      setApprovalLifetime(value);
                      setApprovalErrors((current) => ({
                        ...current,
                        lifetime: undefined,
                      }));
                    }}
                    error={approvalErrors.lifetime}
                    reserveErrorLine
                    disabled={!taskRunning || actionBusy !== null}
                    inputMode="numeric"
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-tasks-field="approval-lifetime"
                  />
                </div>
                <div className="flex justify-end">
                  <Button
                    type="submit"
                    variant="secondary"
                    size="md"
                    disabled={
                      !taskRunning ||
                      catalog.mcpTools.length === 0 ||
                      actionBusy !== null
                    }
                    className="shape-control control-outline h-11"
                    data-tasks-action="approval-submit"
                  >
                    {actionBusy === "approval"
                      ? locale.tasks.approvalSubmitting
                      : locale.tasks.approvalSubmit}
                  </Button>
                </div>
              </form>
            </section>

            <section
              className="flex flex-col gap-2 border-t border-border pt-4"
              data-tasks="approvals"
            >
              <h3 className="font-heading text-base">
                {locale.tasks.approvalsTitle}
              </h3>
              {detail.approvals.length === 0 ? (
                <p className="text-sm text-muted-foreground">
                  {locale.tasks.approvalsEmpty}
                </p>
              ) : (
                <ul className="flex flex-col gap-3" data-tasks="approval-list">
                  {detail.approvals.map((approval) => {
                    const pending = approval.state === "Pending";
                    const expired =
                      pending &&
                      new Date(approval.expiresAt).getTime() <= Date.now();
                    const activeDecision =
                      decisionConfirm?.approvalId === approval.approvalId
                        ? decisionConfirm.decision
                        : null;
                    const decisionBusy =
                      actionBusy === "decision" && activeDecision !== null;
                    return (
                      <li
                        key={approval.approvalId}
                        className="flex flex-col gap-2 border-b border-border/70 pb-3 last:border-b-0 last:pb-0"
                        data-tasks="approval"
                        data-approval-id={approval.approvalId}
                        data-approval-state={approval.state}
                        data-approval-expired={String(expired)}
                      >
                        <div className="flex flex-wrap items-baseline justify-between gap-2">
                          <span className="text-break font-mono text-xs">
                            {approval.approvalId}
                          </span>
                          <span className="shrink-0 text-xs text-muted-foreground">
                            {approvalStateLabel(approval.state)}
                            {expired
                              ? ` · ${locale.tasks.approvalExpiredNotice}`
                              : ""}
                          </span>
                        </div>
                        <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalScopeTitle} ·{" "}
                              {locale.tasks.approvalToolValue}
                            </dt>
                            <dd
                              className="text-break font-mono"
                              data-tasks="approval-tool"
                            >
                              {approval.scope.toolName}
                            </dd>
                          </div>
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalResourceValue}
                            </dt>
                            <dd
                              className="text-break font-mono"
                              data-tasks="approval-resource"
                            >
                              {approval.scope.resource}
                            </dd>
                          </div>
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalClassValue}
                            </dt>
                            <dd data-tasks="approval-class">
                              {toolClassLabel(approval.scope.class)}
                            </dd>
                          </div>
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalReasonValue}
                            </dt>
                            <dd
                              className="text-break"
                              data-tasks="approval-reason"
                            >
                              {approval.reason}
                            </dd>
                          </div>
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalCreatedValue}
                            </dt>
                            <dd className="text-break">
                              {formatDateTime(approval.createdAt)}
                            </dd>
                          </div>
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.tasks.approvalExpiresValue}
                            </dt>
                            <dd className="text-break">
                              {formatDateTime(approval.expiresAt)}
                            </dd>
                          </div>
                          {approval.decidedBy != null ? (
                            <div className="flex min-w-0 flex-col gap-0.5">
                              <dt className="text-muted-foreground">
                                {locale.tasks.approvalDecidedByValue}
                              </dt>
                              <dd className="text-break">
                                {approval.decidedBy}
                              </dd>
                            </div>
                          ) : null}
                          {approval.decidedAt != null ? (
                            <div className="flex min-w-0 flex-col gap-0.5">
                              <dt className="text-muted-foreground">
                                {locale.tasks.approvalDecidedAtValue}
                              </dt>
                              <dd className="text-break">
                                {formatDateTime(approval.decidedAt)}
                              </dd>
                            </div>
                          ) : null}
                        </dl>

                        {pending && !expired ? (
                          <div className="flex flex-wrap gap-2">
                            <Button
                              type="button"
                              variant="primary"
                              size="md"
                              disabled={actionBusy !== null}
                              onClick={() => {
                                setDecisionConfirm({
                                  approvalId: approval.approvalId,
                                  decision: "Approved",
                                });
                                setActionError(null);
                                setNotice(null);
                              }}
                              className="shape-control h-11"
                              data-tasks-action="decide-approve"
                              data-approval-id={approval.approvalId}
                            >
                              {locale.tasks.approve}
                            </Button>
                            <Button
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={actionBusy !== null}
                              onClick={() => {
                                setDecisionConfirm({
                                  approvalId: approval.approvalId,
                                  decision: "Rejected",
                                });
                                setActionError(null);
                                setNotice(null);
                              }}
                              className="shape-control control-outline h-11"
                              data-tasks-action="decide-reject"
                              data-approval-id={approval.approvalId}
                            >
                              {locale.tasks.reject}
                            </Button>
                            <Button
                              type="button"
                              variant="outline"
                              size="md"
                              disabled={actionBusy !== null}
                              onClick={() => {
                                setDecisionConfirm({
                                  approvalId: approval.approvalId,
                                  decision: "Revoked",
                                });
                                setActionError(null);
                                setNotice(null);
                              }}
                              className="shape-control h-11 text-destructive"
                              data-tasks-action="decide-revoke"
                              data-approval-id={approval.approvalId}
                            >
                              {locale.tasks.revoke}
                            </Button>
                          </div>
                        ) : null}

                        {activeDecision !== null ? (
                          <section
                            role="group"
                            aria-label={
                              activeDecision === "Approved"
                                ? locale.tasks.decisionApproveTitle
                                : activeDecision === "Rejected"
                                  ? locale.tasks.decisionRejectTitle
                                  : locale.tasks.decisionRevokeTitle
                            }
                            className={`flex flex-col gap-3 border-l-2 pl-4 ${
                              activeDecision === "Approved"
                                ? "border-primary"
                                : "border-destructive"
                            }`}
                            data-tasks="decision-confirm"
                            data-decision={activeDecision}
                          >
                            <h4 className="font-heading text-sm">
                              {activeDecision === "Approved"
                                ? locale.tasks.decisionApproveTitle
                                : activeDecision === "Rejected"
                                  ? locale.tasks.decisionRejectTitle
                                  : locale.tasks.decisionRevokeTitle}
                            </h4>
                            <p className="text-break text-sm text-muted-foreground">
                              {(activeDecision === "Approved"
                                ? locale.tasks.decisionApproveBody
                                : activeDecision === "Rejected"
                                  ? locale.tasks.decisionRejectBody
                                  : locale.tasks.decisionRevokeBody
                              )
                                .replace("{tool}", approval.scope.toolName)
                                .replace("{resource}", approval.scope.resource)
                                .replace(
                                  "{class}",
                                  toolClassLabel(approval.scope.class),
                                )
                                .replace(
                                  "{expires}",
                                  formatDateTime(approval.expiresAt),
                                )}
                            </p>
                            <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                              <Button
                                ref={decisionCancelRef}
                                type="button"
                                variant="secondary"
                                size="md"
                                disabled={decisionBusy}
                                onClick={() => setDecisionConfirm(null)}
                                className="shape-control control-outline h-11"
                                data-tasks-action="decision-cancel"
                              >
                                {locale.tasks.decisionConfirmCancel}
                              </Button>
                              <Button
                                type="button"
                                variant={
                                  activeDecision === "Approved"
                                    ? "primary"
                                    : "outline"
                                }
                                size="md"
                                disabled={actionBusy !== null}
                                onClick={() => {
                                  void confirmDecision(approval);
                                }}
                                className={`shape-control h-11 ${
                                  activeDecision === "Approved"
                                    ? ""
                                    : "text-destructive"
                                }`}
                                data-tasks-action="decision-confirm"
                                data-decision={activeDecision}
                              >
                                {actionBusy === "decision"
                                  ? locale.tasks.deciding
                                  : activeDecision === "Approved"
                                    ? locale.tasks.decisionApproveConfirm
                                    : activeDecision === "Rejected"
                                      ? locale.tasks.decisionRejectConfirm
                                      : locale.tasks.decisionRevokeConfirm}
                              </Button>
                            </div>
                          </section>
                        ) : null}
                      </li>
                    );
                  })}
                </ul>
              )}
            </section>

            <section
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-tasks="execution"
            >
              <h3 className="font-heading text-base">
                {locale.tasks.executionTitle}
              </h3>
              <p className="text-break text-xs text-muted-foreground">
                {locale.tasks.executionNote}
              </p>

              {!taskRunning ? (
                <p
                  className="text-sm text-muted-foreground"
                  data-tasks="execution-disabled"
                >
                  {detail.expired
                    ? locale.tasks.executionTaskExpired
                    : locale.tasks.executionTaskNotRunning}
                </p>
              ) : null}
              {catalogState === "error" ? (
                <p role="alert" className="text-sm text-destructive">
                  {locale.tasks.executionCatalogUnavailable}
                </p>
              ) : null}
              {grantsState === "error" ? (
                <p role="alert" className="text-sm text-destructive">
                  {locale.tasks.executionGrantsUnavailable}
                </p>
              ) : null}
              {catalogState === "ready" && catalog.mcpTools.length === 0 ? (
                <p
                  className="text-sm text-muted-foreground"
                  data-tasks="execution-no-tools"
                >
                  {locale.tasks.executionNoTools}
                </p>
              ) : null}

              <div className="flex flex-col gap-3">
                <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                  <div className="flex flex-col gap-2">
                    <span className="px-1 text-sm font-medium text-foreground">
                      {locale.tasks.executionToolLabel}
                    </span>
                    <DropdownMenu>
                      <DropdownMenuTrigger>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={
                            !taskRunning ||
                            catalog.mcpTools.length === 0 ||
                            actionBusy !== null
                          }
                          aria-label={`${locale.tasks.executionToolLabel}: ${
                            selectedExecutionTool?.toolName ??
                            locale.tasks.approvalToolNone
                          }`}
                          className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                          data-tasks="execution-tool-trigger"
                        >
                          <span className="min-w-0 truncate">
                            {selectedExecutionTool?.toolName ??
                              locale.tasks.approvalToolNone}
                          </span>
                          <ArrowChevronDown
                            aria-hidden="true"
                            className="size-4 shrink-0"
                          />
                        </Button>
                      </DropdownMenuTrigger>
                      <DropdownMenuContent
                        side="bottom"
                        align="start"
                        sideOffset={6}
                        className="shape-card w-64 max-w-[calc(100vw-2rem)]"
                      >
                        <DropdownMenuLabel>
                          {locale.tasks.approvalToolMenuLabel}
                        </DropdownMenuLabel>
                        <DropdownMenuRadioGroup
                          value={executionTool}
                          onValueChange={(value) => {
                            setExecutionTool(value);
                            setExecutionErrors((current) => ({
                              ...current,
                              tool: undefined,
                            }));
                            setExecuteConfirm(false);
                          }}
                          className="flex flex-col gap-0.5"
                        >
                          {catalog.mcpTools.map((tool) => (
                            <DropdownMenuRadioItem
                              key={tool.toolName}
                              value={tool.toolName}
                              closeOnSelect
                              textValue={tool.toolName}
                            >
                              <span className="min-w-0 flex-1 truncate font-mono text-xs">
                                {tool.toolName}
                              </span>
                            </DropdownMenuRadioItem>
                          ))}
                        </DropdownMenuRadioGroup>
                      </DropdownMenuContent>
                    </DropdownMenu>
                  </div>
                  <div className="flex flex-col gap-2">
                    <span className="px-1 text-sm font-medium text-foreground">
                      {locale.tasks.executionClassLabel}
                    </span>
                    <DropdownMenu>
                      <DropdownMenuTrigger>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={!taskRunning || actionBusy !== null}
                          aria-label={`${locale.tasks.executionClassLabel}: ${toolClassLabel(executionClass)}`}
                          className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                          data-tasks="execution-class-trigger"
                        >
                          <span className="min-w-0 truncate">
                            {toolClassLabel(executionClass)}
                          </span>
                          <ArrowChevronDown
                            aria-hidden="true"
                            className="size-4 shrink-0"
                          />
                        </Button>
                      </DropdownMenuTrigger>
                      <DropdownMenuContent
                        side="bottom"
                        align="start"
                        sideOffset={6}
                        className="shape-card w-56 max-w-[calc(100vw-2rem)]"
                      >
                        <DropdownMenuLabel>
                          {locale.tasks.approvalClassMenuLabel}
                        </DropdownMenuLabel>
                        <DropdownMenuRadioGroup
                          value={executionClass}
                          onValueChange={(value) => {
                            if (TOOL_CLASSES.includes(value as ToolClass)) {
                              setExecutionClass(value as ToolClass);
                              setExecuteConfirm(false);
                            }
                          }}
                          className="flex flex-col gap-0.5"
                        >
                          {TOOL_CLASSES.map((item) => (
                            <DropdownMenuRadioItem
                              key={item}
                              value={item}
                              closeOnSelect
                              textValue={toolClassLabel(item)}
                            >
                              {toolClassLabel(item)}
                            </DropdownMenuRadioItem>
                          ))}
                        </DropdownMenuRadioGroup>
                      </DropdownMenuContent>
                    </DropdownMenu>
                  </div>
                </div>

                <Input
                  ref={executionResourceRef}
                  label={locale.tasks.executionResourceLabel}
                  placeholder={locale.tasks.approvalResourcePlaceholder}
                  value={executionResource}
                  onChange={(value) => {
                    setExecutionResource(value);
                    setExecutionErrors((current) => ({
                      ...current,
                      resource: undefined,
                    }));
                    setExecuteConfirm(false);
                  }}
                  error={executionErrors.resource}
                  reserveErrorLine
                  disabled={!taskRunning || actionBusy !== null}
                  maxLength={512}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-tasks-field="execution-resource"
                />
                <Input
                  ref={executionArgsRef}
                  label={locale.tasks.executionArgumentsLabel}
                  value={executionArgs}
                  onChange={(value) => {
                    setExecutionArgs(value);
                    setExecutionErrors((current) => ({
                      ...current,
                      args: undefined,
                    }));
                    setExecuteConfirm(false);
                  }}
                  error={executionErrors.args}
                  reserveErrorLine
                  disabled={!taskRunning || actionBusy !== null}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-tasks-field="execution-arguments"
                />

                <div
                  className="flex flex-col gap-1 border-t border-border pt-3"
                  data-tasks="preflight"
                >
                  <h4 className="font-heading text-sm">
                    {locale.tasks.executionPreflightTitle}
                  </h4>
                  <ul className="flex flex-col gap-1 text-xs">
                    <li
                      className="flex flex-wrap justify-between gap-2"
                      data-tasks-preflight="task"
                      data-preflight-ready={String(taskRunning)}
                    >
                      <span>{locale.tasks.executionPreflightTask}</span>
                      <span
                        className={
                          taskRunning ? "text-success" : "text-warning"
                        }
                      >
                        {taskRunning
                          ? locale.tasks.executionPreflightOk
                          : detail.expired
                            ? locale.tasks.expired
                            : locale.tasks.executionPreflightMissing}
                      </span>
                    </li>
                    <li
                      className="flex flex-wrap justify-between gap-2"
                      data-tasks-preflight="grant"
                      data-preflight-ready={String(grantPreflightReady)}
                    >
                      <span>{locale.tasks.executionPreflightGrant}</span>
                      <span
                        className={
                          grantPreflightReady ? "text-success" : "text-warning"
                        }
                      >
                        {grantPreflightReady
                          ? locale.tasks.executionPreflightOk
                          : grantsState === "error"
                            ? locale.tasks.executionGrantsUnavailable
                            : locale.tasks.executionGrantMissing}
                      </span>
                    </li>
                    <li
                      className="flex flex-wrap justify-between gap-2"
                      data-tasks-preflight="approval"
                      data-preflight-ready={String(approvalPreflightReady)}
                    >
                      <span>{locale.tasks.executionPreflightApproval}</span>
                      <span
                        className={
                          approvalPreflightReady
                            ? "text-success"
                            : "text-warning"
                        }
                      >
                        {executionClass !== "External"
                          ? locale.tasks.executionPreflightNotRequired
                          : matchingApproval !== null
                            ? locale.tasks.executionApprovalMatched.replace(
                                "{id}",
                                matchingApproval.approvalId,
                              )
                            : locale.tasks.executionApprovalMissing}
                      </span>
                    </li>
                  </ul>
                </div>

                <div className="flex flex-wrap items-center gap-2">
                  <Button
                    type="button"
                    variant="primary"
                    size="md"
                    disabled={!executionReady || executeConfirm}
                    onClick={openExecuteConfirm}
                    className="shape-control h-11"
                    data-tasks-action="execute-open"
                  >
                    {actionBusy === "execute"
                      ? locale.tasks.executionBusy
                      : locale.tasks.executionExecute}
                  </Button>
                </div>

                {executeConfirm ? (
                  <section
                    role="group"
                    aria-label={locale.tasks.executionConfirmTitle
                      .replace("{tool}", executionTool)
                      .replace("{resource}", executionResource)}
                    className="flex flex-col gap-3 border-l-2 border-warning pl-4"
                    data-tasks="execution-confirm"
                  >
                    <h4 className="font-heading text-sm">
                      {locale.tasks.executionConfirmTitle
                        .replace("{tool}", executionTool)
                        .replace("{resource}", executionResource)}
                    </h4>
                    <p className="text-break text-sm text-muted-foreground">
                      {locale.tasks.executionConfirmBody.replace(
                        "{class}",
                        toolClassLabel(executionClass),
                      )}
                    </p>
                    <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                      <Button
                        ref={executeCancelRef}
                        type="button"
                        variant="secondary"
                        size="md"
                        disabled={actionBusy !== null}
                        onClick={() => setExecuteConfirm(false)}
                        className="shape-control control-outline h-11"
                        data-tasks-action="execute-cancel"
                      >
                        {locale.tasks.executionConfirmCancel}
                      </Button>
                      <Button
                        type="button"
                        variant="primary"
                        size="md"
                        disabled={actionBusy !== null}
                        onClick={() => {
                          void confirmExecute();
                        }}
                        className="shape-control h-11"
                        data-tasks-action="execute-confirm"
                      >
                        {actionBusy === "execute"
                          ? locale.tasks.executionBusy
                          : locale.tasks.executionConfirmSubmit}
                      </Button>
                    </div>
                  </section>
                ) : null}

                {executionResult !== null ? (
                  <section
                    role={executionResult.isError ? "alert" : "status"}
                    className={`flex flex-col gap-2 border-l-2 pl-3 ${
                      executionResult.isError
                        ? "border-destructive"
                        : "border-success"
                    }`}
                    data-tasks="execution-result"
                    data-is-error={String(executionResult.isError)}
                    data-tool-name={executionResult.toolName}
                  >
                    <h4 className="font-heading text-sm">
                      {executionResult.isError
                        ? locale.tasks.executionResultErrorTitle
                        : locale.tasks.executionResultTitle}
                    </h4>
                    <p
                      className={`text-sm ${
                        executionResult.isError
                          ? "text-destructive"
                          : "text-success"
                      }`}
                    >
                      {executionResult.isError
                        ? locale.tasks.executionResultErrorNotice
                        : locale.tasks.executionResultSuccessNotice}
                    </p>
                    {executionResult.content.length === 0 ? (
                      <p className="text-sm text-muted-foreground">
                        {locale.tasks.executionResultNoContent}
                      </p>
                    ) : (
                      <ul className="flex flex-col gap-2">
                        {executionResult.content.map((content, index) => (
                          <li
                            key={`${content.type}-${index}`}
                            className="flex min-w-0 flex-col gap-0.5"
                            data-tasks-content-type={content.type}
                          >
                            <span className="font-mono text-xs text-muted-foreground">
                              {content.type}
                            </span>
                            <p className="text-break whitespace-pre-wrap font-mono text-xs">
                              {content.text ?? ""}
                            </p>
                          </li>
                        ))}
                      </ul>
                    )}
                    <p className="text-break text-xs text-muted-foreground">
                      {locale.tasks.executionResultTruncated}
                    </p>
                  </section>
                ) : null}
              </div>
            </section>
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  if (layout === "mobile" && mobileDetail) {
    return (
      <div className="flex min-w-0 flex-col gap-4" data-tasks="view">
        {detailCard}
      </div>
    );
  }

  return (
    <div className="flex min-w-0 flex-col gap-4" data-tasks="view">
      {createCard}
      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-[380px_minmax(0,1fr)]">
        {taskListCard}
        {layout === "desktop" ? detailCard : null}
      </div>
    </div>
  );
}
