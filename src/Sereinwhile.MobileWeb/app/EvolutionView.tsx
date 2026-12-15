import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ArrowChevronDown, Plus } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardAction,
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
  abortLabExperiment,
  completeLabExperiment,
  createEvolutionProposal,
  getEvolutionProposal,
  getLabExperiment,
  listEvolutionProposals,
  listLabExperiments,
  reviewEvolutionProposal,
  revokeEvolutionProposal,
  startLabExperiment,
  type ChatAgent,
  type EvolutionProposal,
  type LabExperiment,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel } from "./useConfirmationKeys";

const ERROR_TABLE = locale.evolution.errors as unknown as Record<string, string>;
const PROPOSAL_KINDS = ["Skill", "Prompt", "Rule", "Plugin"] as const;
type ProposalKind = (typeof PROPOSAL_KINDS)[number];
type ConfirmAction = "approve" | "reject" | "revoke";
const SOURCE_HASH_PATTERN = /^[0-9a-f]{64}$/i;

interface EvolutionViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface ProposalErrors {
  title?: string;
  rationale?: string;
  sourceHash?: string;
}

function kindLabel(kind: string): string {
  const table = locale.evolution.kinds as Record<string, string>;
  return table[kind] ?? kind;
}

function proposalStateLabel(state: string): string {
  const table = locale.evolution.states as Record<string, string>;
  return table[state] ?? state;
}

function experimentStateLabel(state: string): string {
  const table = locale.evolution.experimentStates as Record<string, string>;
  return table[state] ?? state;
}

async function sha256Hex(text: string): Promise<string> {
  const subtle = globalThis.crypto?.subtle;
  if (!subtle) {
    throw new Error("SubtleCrypto unavailable");
  }
  const data = new TextEncoder().encode(text);
  const digest = await subtle.digest("SHA-256", data);
  return Array.from(new Uint8Array(digest))
    .map((byte) => byte.toString(16).padStart(2, "0"))
    .join("");
}

export function EvolutionView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: EvolutionViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="evolution"
      title={locale.evolution.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <EvolutionPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function EvolutionPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;

  const [proposalsState, setProposalsState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [proposals, setProposals] = useState<EvolutionProposal[]>([]);
  const [proposalsError, setProposalsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [experimentsState, setExperimentsState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [experiments, setExperiments] = useState<LabExperiment[]>([]);
  const [experimentsError, setExperimentsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [kind, setKind] = useState<ProposalKind>("Skill");
  const [title, setTitle] = useState("");
  const [rationale, setRationale] = useState("");
  const [sourceText, setSourceText] = useState("");
  const [sourceHash, setSourceHash] = useState("");
  const [formErrors, setFormErrors] = useState<ProposalErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);
  const [hashBusy, setHashBusy] = useState(false);
  const [hashError, setHashError] = useState<string | null>(null);
  const [hashNotice, setHashNotice] = useState<string | null>(null);

  const [confirm, setConfirm] = useState<{
    proposalId: string;
    action: ConfirmAction;
  } | null>(null);
  const [confirmBusy, setConfirmBusy] = useState<ConfirmAction | null>(null);
  const [proposalError, setProposalError] = useState<{
    proposalId: string;
    message: string;
  } | null>(null);

  const [proposalDetailId, setProposalDetailId] = useState<string | null>(null);
  const [proposalDetailState, setProposalDetailState] = useState<
    "idle" | "loading" | "ready" | "error"
  >("idle");
  const [proposalDetail, setProposalDetail] =
    useState<EvolutionProposal | null>(null);
  const [proposalDetailError, setProposalDetailError] = useState<string | null>(
    null,
  );

  const [startProposalId, setStartProposalId] = useState<string | null>(null);
  const [hypothesis, setHypothesis] = useState("");
  const [hypothesisError, setHypothesisError] = useState<string | undefined>(
    undefined,
  );
  const [startBusy, setStartBusy] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);

  const [experimentDetailId, setExperimentDetailId] = useState<string | null>(
    null,
  );
  const [experimentDetailState, setExperimentDetailState] = useState<
    "idle" | "loading" | "ready" | "error"
  >("idle");
  const [experimentDetail, setExperimentDetail] =
    useState<LabExperiment | null>(null);
  const [experimentDetailError, setExperimentDetailError] = useState<
    string | null
  >(null);

  const [completeId, setCompleteId] = useState<string | null>(null);
  const [metrics, setMetrics] = useState("");
  const [metricsError, setMetricsError] = useState<string | undefined>(
    undefined,
  );
  const [completeBusy, setCompleteBusy] = useState(false);
  const [completeError, setCompleteError] = useState<string | null>(null);

  const [abortId, setAbortId] = useState<string | null>(null);
  const [abortBusy, setAbortBusy] = useState(false);
  const [experimentError, setExperimentError] = useState<{
    experimentId: string;
    message: string;
  } | null>(null);

  const proposalsEpoch = useRef(0);
  const experimentsEpoch = useRef(0);
  const detailEpoch = useRef(0);
  const experimentDetailEpoch = useRef(0);
  const titleRef = useRef<HTMLInputElement | null>(null);
  const rationaleRef = useRef<HTMLInputElement | null>(null);
  const sourceHashRef = useRef<HTMLInputElement | null>(null);
  const hypothesisRef = useRef<HTMLInputElement | null>(null);
  const metricsRef = useRef<HTMLInputElement | null>(null);
  const cancelRef = useRef<HTMLButtonElement | null>(null);
  const abortCancelRef = useRef<HTMLButtonElement | null>(null);

  const loadProposals = useCallback(
    async (signal?: AbortSignal) => {
      const epoch = ++proposalsEpoch.current;
      setProposalsState("loading");
      setProposalsError(null);
      try {
        const loaded = await listEvolutionProposals(agentId, signal);
        if (epoch !== proposalsEpoch.current || signal?.aborted) {
          return;
        }
        setProposals(loaded);
        setProposalsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== proposalsEpoch.current
        ) {
          return;
        }
        setProposalsState("error");
        setProposalsError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.evolution.proposalsLoadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadExperiments = useCallback(
    async (signal?: AbortSignal) => {
      const epoch = ++experimentsEpoch.current;
      setExperimentsState("loading");
      setExperimentsError(null);
      try {
        const loaded = await listLabExperiments(agentId, signal);
        if (epoch !== experimentsEpoch.current || signal?.aborted) {
          return;
        }
        setExperiments(loaded);
        setExperimentsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== experimentsEpoch.current
        ) {
          return;
        }
        setExperimentsState("error");
        setExperimentsError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.evolution.experimentsLoadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadProposals(controller.signal);
    void loadExperiments(controller.signal);
    return () => {
      proposalsEpoch.current += 1;
      experimentsEpoch.current += 1;
      detailEpoch.current += 1;
      experimentDetailEpoch.current += 1;
      controller.abort();
    };
  }, [loadProposals, loadExperiments]);

  useEffect(() => {
    if (confirm === null) {
      return;
    }
    cancelRef.current?.focus();
  }, [confirm]);

  useEffect(() => {
    if (abortId === null) {
      return;
    }
    abortCancelRef.current?.focus();
  }, [abortId]);

  useEscapeToCancel(confirm !== null, () => {
    if (confirmBusy === null) {
      setConfirm(null);
      setProposalError(null);
    }
  });
  useEscapeToCancel(abortId !== null, () => {
    if (!abortBusy) {
      setAbortId(null);
      setExperimentError(null);
    }
  });

  const refreshAll = () => {
    if (proposalsState === "loading" || experimentsState === "loading") {
      return;
    }
    setNotice(null);
    void loadProposals();
    void loadExperiments();
  };

  const openProposalForm = () => {
    setFormOpen(true);
    setKind("Skill");
    setTitle("");
    setRationale("");
    setSourceText("");
    setSourceHash("");
    setFormErrors({});
    setFormError(null);
    setHashError(null);
    setHashNotice(null);
    setNotice(null);
  };

  const closeProposalForm = () => {
    if (formBusy) {
      return;
    }
    setFormOpen(false);
    setFormErrors({});
    setFormError(null);
    setHashError(null);
    setHashNotice(null);
  };

  const computeHash = async () => {
    if (hashBusy) {
      return;
    }
    if (sourceText.length === 0) {
      setHashError(locale.evolution.sourceTextRequired);
      setHashNotice(null);
      return;
    }
    setHashBusy(true);
    setHashError(null);
    setHashNotice(null);
    setFormError(null);
    try {
      const computed = await sha256Hex(sourceText);
      setSourceHash(computed);
      setFormErrors((current) => ({ ...current, sourceHash: undefined }));
      setHashNotice(locale.evolution.hashComputedNotice);
    } catch {
      setHashError(locale.evolution.hashComputeFailed);
    } finally {
      setHashBusy(false);
    }
  };

  const submitProposal = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) {
      return;
    }
    const trimmedTitle = title.trim();
    const trimmedRationale = rationale.trim();
    const trimmedHash = sourceHash.trim();
    const errors: ProposalErrors = {};
    if (trimmedTitle.length === 0 || trimmedTitle.length > 256) {
      errors.title = locale.evolution.titleRequired;
    }
    if (trimmedRationale.length === 0 || trimmedRationale.length > 4_096) {
      errors.rationale = locale.evolution.rationaleRequired;
    }
    if (!SOURCE_HASH_PATTERN.test(trimmedHash)) {
      errors.sourceHash = locale.evolution.sourceHashInvalid;
    }
    setFormErrors(errors);
    setFormError(null);
    setHashError(null);
    setNotice(null);
    if (errors.title !== undefined) {
      titleRef.current?.focus();
      return;
    }
    if (errors.rationale !== undefined) {
      rationaleRef.current?.focus();
      return;
    }
    if (errors.sourceHash !== undefined) {
      sourceHashRef.current?.focus();
      return;
    }
    setFormBusy(true);
    try {
      const created = await createEvolutionProposal(agentId, {
        kind,
        title: trimmedTitle,
        rationale: trimmedRationale,
        sourceHash: trimmedHash,
      });
      setFormOpen(false);
      setTitle("");
      setRationale("");
      setSourceText("");
      setSourceHash("");
      setHashNotice(null);
      setNotice(locale.evolution.createdNotice);
      await loadProposals();
      if (proposalDetailId === created.proposalId) {
        setProposalDetail(created);
        setProposalDetailState("ready");
      }
    } catch (error) {
      setFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const viewProposalDetail = async (proposalId: string) => {
    const epoch = ++detailEpoch.current;
    setProposalDetailId(proposalId);
    setProposalDetailState("loading");
    setProposalDetailError(null);
    setProposalDetail(null);
    setProposalError(null);
    try {
      const loaded = await getEvolutionProposal(agentId, proposalId);
      if (epoch !== detailEpoch.current) {
        return;
      }
      setProposalDetail(loaded);
      setProposalDetailState("ready");
    } catch (error) {
      if (isAbortError(error) || epoch !== detailEpoch.current) {
        return;
      }
      setProposalDetailState("error");
      setProposalDetailError(
        errorMessageFor(error, ERROR_TABLE, locale.evolution.detailError),
      );
    }
  };

  const closeProposalDetail = () => {
    detailEpoch.current += 1;
    setProposalDetailId(null);
    setProposalDetailState("idle");
    setProposalDetail(null);
    setProposalDetailError(null);
  };

  const openConfirm = (proposalId: string, action: ConfirmAction) => {
    setConfirm({ proposalId, action });
    setProposalError(null);
    setNotice(null);
  };

  const cancelConfirm = () => {
    if (confirmBusy !== null) {
      return;
    }
    setConfirm(null);
    setProposalError(null);
  };

  const applyProposalUpdate = (updated: EvolutionProposal) => {
    setProposals((current) =>
      current.map((entry) =>
        entry.proposalId === updated.proposalId ? updated : entry,
      ),
    );
    if (proposalDetailId === updated.proposalId) {
      setProposalDetail(updated);
      setProposalDetailState("ready");
    }
  };

  const confirmReview = async (proposalId: string) => {
    if (
      confirm === null ||
      confirm.proposalId !== proposalId ||
      confirmBusy !== null
    ) {
      return;
    }
    const action = confirm.action;
    setConfirmBusy(action);
    setProposalError(null);
    setNotice(null);
    try {
      let updated: EvolutionProposal;
      if (action === "approve") {
        updated = await reviewEvolutionProposal(agentId, proposalId, true);
        setNotice(locale.evolution.approvedNotice);
      } else if (action === "reject") {
        updated = await reviewEvolutionProposal(agentId, proposalId, false);
        setNotice(locale.evolution.rejectedNotice);
      } else {
        updated = await revokeEvolutionProposal(agentId, proposalId);
        setNotice(locale.evolution.revokedNotice);
      }
      applyProposalUpdate(updated);
      setConfirm(null);
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.code === "StateConflict" ||
          error.code === "NotFound" ||
          error.code === "NotApproved")
      ) {
        setConfirm(null);
        void loadProposals();
      }
      setProposalError({
        proposalId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setConfirmBusy(null);
    }
  };

  const openStartExperiment = (proposalId: string) => {
    setStartProposalId(proposalId);
    setHypothesis("");
    setHypothesisError(undefined);
    setStartError(null);
    setNotice(null);
    setProposalError(null);
  };

  const closeStartExperiment = () => {
    if (startBusy) {
      return;
    }
    setStartProposalId(null);
    setHypothesisError(undefined);
    setStartError(null);
  };

  const submitStartExperiment = async (
    event: FormEvent<HTMLFormElement>,
    proposalId: string,
  ) => {
    event.preventDefault();
    if (startBusy) {
      return;
    }
    const trimmed = hypothesis.trim();
    if (trimmed.length === 0 || trimmed.length > 1_024) {
      setHypothesisError(locale.evolution.hypothesisRequired);
      hypothesisRef.current?.focus();
      return;
    }
    setHypothesisError(undefined);
    setStartError(null);
    setNotice(null);
    setStartBusy(true);
    try {
      await startLabExperiment(agentId, proposalId, { hypothesis: trimmed });
      setStartProposalId(null);
      setHypothesis("");
      setNotice(locale.evolution.startedNotice);
      await loadExperiments();
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.code === "StateConflict" || error.code === "NotApproved")
      ) {
        void loadProposals();
      }
      setStartError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setStartBusy(false);
    }
  };

  const viewExperimentDetail = async (experimentId: string) => {
    const epoch = ++experimentDetailEpoch.current;
    setExperimentDetailId(experimentId);
    setExperimentDetailState("loading");
    setExperimentDetailError(null);
    setExperimentDetail(null);
    setExperimentError(null);
    try {
      const loaded = await getLabExperiment(agentId, experimentId);
      if (epoch !== experimentDetailEpoch.current) {
        return;
      }
      setExperimentDetail(loaded);
      setExperimentDetailState("ready");
    } catch (error) {
      if (isAbortError(error) || epoch !== experimentDetailEpoch.current) {
        return;
      }
      setExperimentDetailState("error");
      setExperimentDetailError(
        errorMessageFor(error, ERROR_TABLE, locale.evolution.detailError),
      );
    }
  };

  const closeExperimentDetail = () => {
    experimentDetailEpoch.current += 1;
    setExperimentDetailId(null);
    setExperimentDetailState("idle");
    setExperimentDetail(null);
    setExperimentDetailError(null);
  };

  const applyExperimentUpdate = (updated: LabExperiment) => {
    setExperiments((current) =>
      current.map((entry) =>
        entry.experimentId === updated.experimentId ? updated : entry,
      ),
    );
    if (experimentDetailId === updated.experimentId) {
      setExperimentDetail(updated);
      setExperimentDetailState("ready");
    }
  };

  const openComplete = (experimentId: string) => {
    setCompleteId(experimentId);
    setMetrics("");
    setMetricsError(undefined);
    setCompleteError(null);
    setAbortId(null);
    setExperimentError(null);
    setNotice(null);
  };

  const closeComplete = () => {
    if (completeBusy) {
      return;
    }
    setCompleteId(null);
    setMetricsError(undefined);
    setCompleteError(null);
  };

  const submitComplete = async (
    event: FormEvent<HTMLFormElement>,
    experimentId: string,
  ) => {
    event.preventDefault();
    if (completeBusy) {
      return;
    }
    const trimmed = metrics.trim();
    if (trimmed.length === 0 || trimmed.length > 4_096) {
      setMetricsError(locale.evolution.metricsRequired);
      metricsRef.current?.focus();
      return;
    }
    setMetricsError(undefined);
    setCompleteError(null);
    setNotice(null);
    setCompleteBusy(true);
    try {
      const updated = await completeLabExperiment(
        agentId,
        experimentId,
        trimmed,
      );
      applyExperimentUpdate(updated);
      setCompleteId(null);
      setMetrics("");
      setNotice(locale.evolution.completedNotice);
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.code === "StateConflict" || error.code === "NotFound")
      ) {
        void loadExperiments();
      }
      setCompleteError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setCompleteBusy(false);
    }
  };

  const confirmAbort = async (experimentId: string) => {
    if (abortId !== experimentId || abortBusy) {
      return;
    }
    setAbortBusy(true);
    setExperimentError(null);
    setNotice(null);
    try {
      const updated = await abortLabExperiment(agentId, experimentId);
      applyExperimentUpdate(updated);
      setAbortId(null);
      setNotice(locale.evolution.abortedNotice);
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.code === "StateConflict" || error.code === "NotFound")
      ) {
        setAbortId(null);
        void loadExperiments();
      }
      setExperimentError({
        experimentId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setAbortBusy(false);
    }
  };

  const proposalDetailSection =
    proposalDetailId !== null ? (
      <section
        className="flex flex-col gap-3 border-t border-border/70 pt-4"
        data-evolution="proposal-detail"
        data-evolution-detail-state={proposalDetailState}
      >
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="font-heading text-base">
            {locale.evolution.proposalDetailTitle}
          </h3>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="shape-control h-11"
            onClick={closeProposalDetail}
            data-evolution-action="close-proposal-detail"
          >
            {locale.evolution.hideDetail}
          </Button>
        </div>
        {proposalDetailState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-evolution="proposal-detail-loading"
          >
            {locale.evolution.detailLoading}
          </p>
        ) : null}
        {proposalDetailState === "error" ? (
          <div
            role="alert"
            className="border-l-2 border-destructive pl-3"
            data-evolution="proposal-detail-error"
          >
            <p className="text-sm text-destructive">
              {proposalDetailError ?? locale.evolution.detailError}
            </p>
          </div>
        ) : null}
        {proposalDetailState === "ready" && proposalDetail !== null ? (
          <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs">
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.proposalIdLabel}
              </dt>
              <dd className="text-break font-mono" data-evolution-detail="id">
                {proposalDetail.proposalId}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.rationaleValue}
              </dt>
              <dd className="text-break" data-evolution-detail="rationale">
                {proposalDetail.rationale}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.sourceHashValue}
              </dt>
              <dd
                className="text-break font-mono"
                data-evolution-detail="source-hash"
              >
                {proposalDetail.sourceHash}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.reviewerLabel}
              </dt>
              <dd className="text-break" data-evolution-detail="reviewer">
                {proposalDetail.reviewer ??
                  locale.evolution.reviewerNone}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.updatedLabel}
              </dt>
              <dd className="text-break">
                {formatDateTime(proposalDetail.updatedAt)}
              </dd>
            </div>
          </dl>
        ) : null}
      </section>
    ) : null;

  const experimentDetailSection =
    experimentDetailId !== null ? (
      <section
        className="flex flex-col gap-3 border-t border-border/70 pt-4"
        data-evolution="experiment-detail"
        data-evolution-detail-state={experimentDetailState}
      >
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="font-heading text-base">
            {locale.evolution.experimentDetailTitle}
          </h3>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="shape-control h-11"
            onClick={closeExperimentDetail}
            data-evolution-action="close-experiment-detail"
          >
            {locale.evolution.hideDetail}
          </Button>
        </div>
        {experimentDetailState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-evolution="experiment-detail-loading"
          >
            {locale.evolution.detailLoading}
          </p>
        ) : null}
        {experimentDetailState === "error" ? (
          <div
            role="alert"
            className="border-l-2 border-destructive pl-3"
            data-evolution="experiment-detail-error"
          >
            <p className="text-sm text-destructive">
              {experimentDetailError ?? locale.evolution.detailError}
            </p>
          </div>
        ) : null}
        {experimentDetailState === "ready" && experimentDetail !== null ? (
          <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs">
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.experimentIdLabel}
              </dt>
              <dd className="text-break font-mono" data-evolution-detail="id">
                {experimentDetail.experimentId}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.proposalIdLabel}
              </dt>
              <dd
                className="text-break font-mono"
                data-evolution-detail="proposal"
              >
                {experimentDetail.proposalId}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.hypothesisValue}
              </dt>
              <dd className="text-break" data-evolution-detail="hypothesis">
                {experimentDetail.hypothesis}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.metricsValue}
              </dt>
              <dd className="text-break" data-evolution-detail="metrics">
                {experimentDetail.metrics.length > 0
                  ? experimentDetail.metrics
                  : locale.evolution.metricsNone}
              </dd>
            </div>
            <div className="flex min-w-0 flex-col gap-0.5">
              <dt className="text-muted-foreground">
                {locale.evolution.updatedLabel}
              </dt>
              <dd className="text-break">
                {formatDateTime(experimentDetail.updatedAt)}
              </dd>
            </div>
          </dl>
        ) : null}
      </section>
    ) : null;

  return (
    <div className="flex min-w-0 flex-col gap-4" data-evolution="view">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p
          className="min-w-0 flex-1 basis-full text-xs text-muted-foreground sm:basis-auto"
          data-evolution="no-auto-apply"
        >
          {locale.evolution.noAutoApplyNote}
        </p>
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={
            proposalsState === "loading" || experimentsState === "loading"
          }
          onClick={refreshAll}
          className="shape-control control-outline h-11"
          data-evolution="refresh"
        >
          {proposalsState === "loading" || experimentsState === "loading"
            ? locale.evolution.refreshing
            : locale.evolution.refresh}
        </Button>
      </div>

      {notice !== null ? (
        <p role="status" className="text-sm text-success" data-evolution="notice">
          {notice}
        </p>
      ) : null}

      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-2">
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-evolution="proposals-card"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.evolution.proposalsTitle}
            </CardTitle>
            <CardAction>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={formOpen}
                onClick={openProposalForm}
                className="shape-control control-outline h-11 gap-1.5"
                data-evolution-action="new-proposal"
              >
                <Plus aria-hidden="true" className="size-4" />
                {locale.evolution.newProposal}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            {formOpen ? (
              <form
                onSubmit={submitProposal}
                noValidate
                className="flex flex-col gap-3 border-b border-border/70 pb-4"
                data-evolution="proposal-form"
              >
                <h3 className="font-heading text-base">
                  {locale.evolution.createTitle}
                </h3>
                <div className="flex flex-col gap-1.5">
                  <span className="px-1 text-sm font-medium">
                    {locale.evolution.kindLabel}
                  </span>
                  <div className="flex">
                    <DropdownMenu>
                      <DropdownMenuTrigger>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          aria-label={`${locale.evolution.kindLabel}: ${kindLabel(kind)}`}
                          disabled={formBusy}
                          className="shape-control control-outline h-11 gap-2 px-3 font-normal"
                          data-evolution="kind-trigger"
                        >
                          {kindLabel(kind)}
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
                        className="shape-card w-44"
                      >
                        <DropdownMenuLabel>
                          {locale.evolution.kindMenuLabel}
                        </DropdownMenuLabel>
                        <DropdownMenuRadioGroup
                          value={kind}
                          onValueChange={(value) => {
                            if (
                              (PROPOSAL_KINDS as readonly string[]).includes(
                                value,
                              )
                            ) {
                              setKind(value as ProposalKind);
                            }
                          }}
                          className="flex flex-col gap-0.5"
                        >
                          {PROPOSAL_KINDS.map((value) => (
                            <DropdownMenuRadioItem
                              key={value}
                              value={value}
                              closeOnSelect
                              textValue={kindLabel(value)}
                            >
                              <span className="min-w-0 flex-1 truncate">
                                {kindLabel(value)}
                              </span>
                            </DropdownMenuRadioItem>
                          ))}
                        </DropdownMenuRadioGroup>
                      </DropdownMenuContent>
                    </DropdownMenu>
                  </div>
                </div>
                <Input
                  ref={titleRef}
                  label={locale.evolution.titleLabel}
                  value={title}
                  onChange={(value) => {
                    setTitle(value);
                    setFormErrors((current) => ({
                      ...current,
                      title: undefined,
                    }));
                    setFormError(null);
                  }}
                  error={formErrors.title}
                  reserveErrorLine
                  disabled={formBusy}
                  maxLength={256}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-evolution-field="title"
                />
                <Input
                  ref={rationaleRef}
                  label={locale.evolution.rationaleLabel}
                  value={rationale}
                  onChange={(value) => {
                    setRationale(value);
                    setFormErrors((current) => ({
                      ...current,
                      rationale: undefined,
                    }));
                    setFormError(null);
                  }}
                  error={formErrors.rationale}
                  reserveErrorLine
                  disabled={formBusy}
                  maxLength={4_096}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-evolution-field="rationale"
                />
                <Input
                  label={locale.evolution.sourceTextLabel}
                  value={sourceText}
                  onChange={(value) => {
                    setSourceText(value);
                    setHashError(null);
                    setHashNotice(null);
                  }}
                  reserveErrorLine
                  disabled={formBusy || hashBusy}
                  maxLength={4_096}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-evolution-field="source-text"
                />
                <div className="flex flex-col gap-2 sm:flex-row sm:items-center">
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    disabled={formBusy || hashBusy}
                    onClick={() => {
                      void computeHash();
                    }}
                    className="shape-control control-outline h-11"
                    data-evolution-action="compute-hash"
                  >
                    {hashBusy
                      ? locale.evolution.computingHash
                      : locale.evolution.computeHash}
                  </Button>
                  {hashNotice !== null ? (
                    <p
                      role="status"
                      className="text-xs text-success"
                      data-evolution="hash-notice"
                    >
                      {hashNotice}
                    </p>
                  ) : null}
                </div>
                {hashError !== null ? (
                  <p
                    role="alert"
                    className="text-sm text-destructive"
                    data-evolution="hash-error"
                  >
                    {hashError}
                  </p>
                ) : null}
                <Input
                  ref={sourceHashRef}
                  label={locale.evolution.sourceHashLabel}
                  value={sourceHash}
                  onChange={(value) => {
                    setSourceHash(value);
                    setFormErrors((current) => ({
                      ...current,
                      sourceHash: undefined,
                    }));
                    setFormError(null);
                  }}
                  error={formErrors.sourceHash}
                  reserveErrorLine
                  disabled={formBusy}
                  maxLength={128}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-evolution-field="source-hash"
                />
                <p className="px-1 text-xs text-muted-foreground">
                  {locale.evolution.sourceHashHint}
                </p>
                {formError !== null ? (
                  <div
                    role="alert"
                    className="border-l-2 border-destructive pl-3"
                    data-evolution="form-error"
                  >
                    <p className="text-sm text-destructive">{formError}</p>
                  </div>
                ) : null}
                <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    disabled={formBusy}
                    onClick={closeProposalForm}
                    className="shape-control control-outline h-11"
                    data-evolution-action="cancel-form"
                  >
                    {locale.evolution.cancelForm}
                  </Button>
                  <Button
                    type="submit"
                    variant="primary"
                    size="md"
                    disabled={formBusy}
                    className="shape-control h-11"
                    data-evolution-action="create-proposal"
                  >
                    {formBusy
                      ? locale.evolution.creating
                      : locale.evolution.create}
                  </Button>
                </div>
              </form>
            ) : null}

            {proposalsState === "loading" ? (
              <p
                role="status"
                className="text-sm text-muted-foreground"
                data-evolution="proposals-loading"
              >
                {locale.evolution.loadingProposals}
              </p>
            ) : null}

            {proposalsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                data-evolution="proposals-error"
                data-error-kind={proposalsError?.offline ? "network" : "http"}
              >
                <p className="text-sm text-destructive">
                  {proposalsError?.message ?? locale.evolution.proposalsLoadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={() => {
                    void loadProposals();
                  }}
                  data-evolution-action="retry-proposals"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}

            {proposalsState === "ready" && proposals.length === 0 ? (
              <div className="flex flex-col gap-1 py-1" data-evolution="proposals-empty">
                <p className="text-sm font-medium">
                  {locale.evolution.emptyProposalsTitle}
                </p>
                <p className="text-sm text-muted-foreground">
                  {locale.evolution.emptyProposalsBody}
                </p>
              </div>
            ) : null}

            {proposalsState === "ready" && proposals.length > 0 ? (
              <ul className="flex flex-col" data-evolution="proposals">
                {proposals.map((proposal) => {
                  const activeConfirm =
                    confirm?.proposalId === proposal.proposalId
                      ? confirm.action
                      : null;
                  const itemError =
                    proposalError?.proposalId === proposal.proposalId
                      ? proposalError.message
                      : null;
                  const busyForProposal = confirmBusy !== null;
                  return (
                    <li
                      key={proposal.proposalId}
                      className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-evolution-proposal
                      data-proposal-id={proposal.proposalId}
                      data-proposal-state={proposal.state}
                    >
                      <div className="flex min-w-0 flex-col gap-1.5">
                        <span
                          className="text-break text-sm font-medium"
                          data-evolution-proposal-field="title"
                        >
                          {proposal.title}
                        </span>
                        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                          <span data-evolution-proposal-field="kind">
                            {kindLabel(proposal.kind)}
                          </span>
                          <span data-evolution-proposal-field="state">
                            {proposalStateLabel(proposal.state)}
                          </span>
                          <span>
                            {locale.evolution.versionLabel.replace(
                              "{version}",
                              String(proposal.version),
                            )}
                          </span>
                        </div>
                        <p
                          className="text-break text-sm text-muted-foreground"
                          data-evolution-proposal-field="rationale"
                        >
                          {proposal.rationale}
                        </p>
                      </div>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.evolution.sourceHashValue}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-evolution-proposal-field="hash"
                          >
                            {proposal.sourceHash}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.evolution.reviewerLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-evolution-proposal-field="reviewer"
                          >
                            {proposal.reviewer ?? locale.evolution.reviewerNone}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.evolution.updatedLabel}
                          </dt>
                          <dd className="text-break">
                            {formatDateTime(proposal.updatedAt)}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.evolution.proposalIdLabel}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-evolution-proposal-field="id"
                          >
                            {proposal.proposalId}
                          </dd>
                        </div>
                      </dl>

                      {itemError !== null ? (
                        <p
                          role="alert"
                          className="text-sm text-destructive"
                          data-evolution-proposal-error
                        >
                          {itemError}
                        </p>
                      ) : null}

                      <div className="flex flex-wrap gap-2">
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={busyForProposal}
                          onClick={() => {
                            void viewProposalDetail(proposal.proposalId);
                          }}
                          className="shape-control control-outline h-11"
                          data-evolution-action="view-proposal"
                          data-proposal-id={proposal.proposalId}
                        >
                          {locale.evolution.viewDetail}
                        </Button>
                        {proposal.state === "Draft" ? (
                          <>
                            <Button
                              type="button"
                              variant="primary"
                              size="md"
                              disabled={busyForProposal}
                              onClick={() =>
                                openConfirm(proposal.proposalId, "approve")
                              }
                              className="shape-control h-11"
                              data-evolution-action="approve"
                              data-proposal-id={proposal.proposalId}
                            >
                              {locale.evolution.approve}
                            </Button>
                            <Button
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={busyForProposal}
                              onClick={() =>
                                openConfirm(proposal.proposalId, "reject")
                              }
                              className="shape-control control-outline h-11"
                              data-evolution-action="reject"
                              data-proposal-id={proposal.proposalId}
                            >
                              {locale.evolution.reject}
                            </Button>
                          </>
                        ) : null}
                        {proposal.state === "Approved" ? (
                          <Button
                            type="button"
                            variant="primary"
                            size="md"
                            disabled={busyForProposal || startBusy}
                            onClick={() =>
                              openStartExperiment(proposal.proposalId)
                            }
                            className="shape-control h-11"
                            data-evolution-action="start-experiment"
                            data-proposal-id={proposal.proposalId}
                          >
                            {locale.evolution.startExperiment}
                          </Button>
                        ) : null}
                        {proposal.state !== "Revoked" ? (
                          <Button
                            type="button"
                            variant="outline"
                            size="md"
                            disabled={busyForProposal}
                            onClick={() =>
                              openConfirm(proposal.proposalId, "revoke")
                            }
                            className="shape-control h-11 text-destructive"
                            data-evolution-action="revoke"
                            data-proposal-id={proposal.proposalId}
                          >
                            {locale.evolution.revoke}
                          </Button>
                        ) : null}
                      </div>

                      {activeConfirm !== null ? (
                        <section
                          role="group"
                          aria-label={
                            activeConfirm === "approve"
                              ? locale.evolution.reviewApproveTitle.replace(
                                  "{title}",
                                  proposal.title,
                                )
                              : activeConfirm === "reject"
                                ? locale.evolution.reviewRejectTitle.replace(
                                    "{title}",
                                    proposal.title,
                                  )
                                : locale.evolution.revokeTitle.replace(
                                    "{title}",
                                    proposal.title,
                                  )
                          }
                          className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                          data-evolution="review-confirm"
                          data-evolution-confirm={activeConfirm}
                        >
                          <h3 className="text-break font-heading text-base">
                            {activeConfirm === "approve"
                              ? locale.evolution.reviewApproveTitle.replace(
                                  "{title}",
                                  proposal.title,
                                )
                              : activeConfirm === "reject"
                                ? locale.evolution.reviewRejectTitle.replace(
                                    "{title}",
                                    proposal.title,
                                  )
                                : locale.evolution.revokeTitle.replace(
                                    "{title}",
                                    proposal.title,
                                  )}
                          </h3>
                          <p className="text-break text-sm text-muted-foreground">
                            {activeConfirm === "approve"
                              ? locale.evolution.reviewApproveBody
                              : activeConfirm === "reject"
                                ? locale.evolution.reviewRejectBody
                                : locale.evolution.revokeBody}
                          </p>
                          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                            <Button
                              ref={cancelRef}
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={confirmBusy !== null}
                              onClick={cancelConfirm}
                              className="shape-control control-outline h-11"
                              data-evolution-action="confirm-cancel"
                            >
                              {locale.evolution.confirmCancel}
                            </Button>
                            <Button
                              type="button"
                              variant="outline"
                              size="md"
                              disabled={confirmBusy !== null}
                              onClick={() => {
                                void confirmReview(proposal.proposalId);
                              }}
                              className="shape-control h-11 text-destructive"
                              data-evolution-action="confirm-submit"
                            >
                              {confirmBusy === "approve"
                                ? locale.evolution.reviewing
                                : confirmBusy === "reject"
                                  ? locale.evolution.reviewing
                                  : confirmBusy === "revoke"
                                    ? locale.evolution.revoking
                                    : activeConfirm === "approve"
                                      ? locale.evolution.reviewConfirmApprove
                                      : activeConfirm === "reject"
                                        ? locale.evolution.reviewConfirmReject
                                        : locale.evolution.revokeConfirm}
                            </Button>
                          </div>
                        </section>
                      ) : null}

                      {startProposalId === proposal.proposalId &&
                      proposal.state === "Approved" ? (
                        <form
                          onSubmit={(event) => {
                            void submitStartExperiment(
                              event,
                              proposal.proposalId,
                            );
                          }}
                          noValidate
                          className="flex flex-col gap-3 border-l-2 border-border-strong pl-4"
                          data-evolution="start-experiment"
                        >
                          <h3 className="text-break font-heading text-base">
                            {locale.evolution.startExperimentTitle.replace(
                              "{title}",
                              proposal.title,
                            )}
                          </h3>
                          <Input
                            ref={hypothesisRef}
                            label={locale.evolution.hypothesisLabel}
                            value={hypothesis}
                            onChange={(value) => {
                              setHypothesis(value);
                              setHypothesisError(undefined);
                              setStartError(null);
                            }}
                            error={hypothesisError}
                            reserveErrorLine
                            disabled={startBusy}
                            maxLength={1_024}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-evolution-field="hypothesis"
                          />
                          {startError !== null ? (
                            <p
                              role="alert"
                              className="text-sm text-destructive"
                              data-evolution="start-error"
                            >
                              {startError}
                            </p>
                          ) : null}
                          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                            <Button
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={startBusy}
                              onClick={closeStartExperiment}
                              className="shape-control control-outline h-11"
                              data-evolution-action="cancel-start"
                            >
                              {locale.evolution.confirmCancel}
                            </Button>
                            <Button
                              type="submit"
                              variant="primary"
                              size="md"
                              disabled={startBusy}
                              className="shape-control h-11"
                              data-evolution-action="submit-start"
                            >
                              {startBusy
                                ? locale.evolution.starting
                                : locale.evolution.startExperimentSubmit}
                            </Button>
                          </div>
                        </form>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : null}

            {proposalDetailSection}
          </CardContent>
        </Card>

        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-evolution="experiments-card"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.evolution.experimentsTitle}
            </CardTitle>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            {experimentsState === "loading" ? (
              <p
                role="status"
                className="text-sm text-muted-foreground"
                data-evolution="experiments-loading"
              >
                {locale.evolution.loadingExperiments}
              </p>
            ) : null}

            {experimentsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                data-evolution="experiments-error"
                data-error-kind={
                  experimentsError?.offline ? "network" : "http"
                }
              >
                <p className="text-sm text-destructive">
                  {experimentsError?.message ??
                    locale.evolution.experimentsLoadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={() => {
                    void loadExperiments();
                  }}
                  data-evolution-action="retry-experiments"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}

            {experimentsState === "ready" && experiments.length === 0 ? (
              <div className="flex flex-col gap-1 py-1" data-evolution="experiments-empty">
                <p className="text-sm font-medium">
                  {locale.evolution.emptyExperimentsTitle}
                </p>
                <p className="text-sm text-muted-foreground">
                  {locale.evolution.emptyExperimentsBody}
                </p>
              </div>
            ) : null}

            {experimentsState === "ready" && experiments.length > 0 ? (
              <ul className="flex flex-col" data-evolution="experiments">
                {experiments.map((experiment) => {
                  const completing =
                    completeId === experiment.experimentId;
                  const aborting = abortId === experiment.experimentId;
                  const itemError =
                    experimentError?.experimentId === experiment.experimentId
                      ? experimentError.message
                      : null;
                  return (
                    <li
                      key={experiment.experimentId}
                      className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-evolution-experiment
                      data-experiment-id={experiment.experimentId}
                      data-experiment-state={experiment.state}
                    >
                      <div className="flex min-w-0 flex-col gap-1.5">
                        <span
                          className="text-break text-sm font-medium"
                          data-evolution-experiment-field="hypothesis"
                        >
                          {experiment.hypothesis}
                        </span>
                        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                          <span data-evolution-experiment-field="state">
                            {experimentStateLabel(experiment.state)}
                          </span>
                          <span>
                            {formatDateTime(experiment.updatedAt)}
                          </span>
                        </div>
                      </div>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs">
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.evolution.metricsValue}
                          </dt>
                          <dd
                            className="text-break"
                            data-evolution-experiment-field="metrics"
                          >
                            {experiment.metrics.length > 0
                              ? experiment.metrics
                              : locale.evolution.metricsNone}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.evolution.proposalIdForLabel}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-evolution-experiment-field="proposal"
                          >
                            {experiment.proposalId}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.evolution.experimentIdLabel}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-evolution-experiment-field="id"
                          >
                            {experiment.experimentId}
                          </dd>
                        </div>
                      </dl>

                      {itemError !== null ? (
                        <p
                          role="alert"
                          className="text-sm text-destructive"
                          data-evolution-experiment-error
                        >
                          {itemError}
                        </p>
                      ) : null}

                      <div className="flex flex-wrap gap-2">
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={completeBusy || abortBusy}
                          onClick={() => {
                            void viewExperimentDetail(experiment.experimentId);
                          }}
                          className="shape-control control-outline h-11"
                          data-evolution-action="view-experiment"
                          data-experiment-id={experiment.experimentId}
                        >
                          {locale.evolution.viewExperimentDetail}
                        </Button>
                        {experiment.state === "Running" ? (
                          <>
                            <Button
                              type="button"
                              variant="primary"
                              size="md"
                              disabled={completeBusy || abortBusy}
                              onClick={() => openComplete(experiment.experimentId)}
                              className="shape-control h-11"
                              data-evolution-action="complete-experiment"
                              data-experiment-id={experiment.experimentId}
                            >
                              {locale.evolution.completeExperiment}
                            </Button>
                            <Button
                              type="button"
                              variant="outline"
                              size="md"
                              disabled={completeBusy || abortBusy}
                              onClick={() => {
                                setAbortId(experiment.experimentId);
                                setCompleteId(null);
                                setExperimentError(null);
                                setNotice(null);
                              }}
                              className="shape-control h-11 text-destructive"
                              data-evolution-action="abort-experiment"
                              data-experiment-id={experiment.experimentId}
                            >
                              {locale.evolution.abortExperiment}
                            </Button>
                          </>
                        ) : null}
                      </div>

                      {completing && experiment.state === "Running" ? (
                        <form
                          onSubmit={(event) => {
                            void submitComplete(event, experiment.experimentId);
                          }}
                          noValidate
                          className="flex flex-col gap-3 border-l-2 border-border-strong pl-4"
                          data-evolution="complete-experiment"
                        >
                          <h3 className="font-heading text-base">
                            {locale.evolution.completeTitle}
                          </h3>
                          <Input
                            ref={metricsRef}
                            label={locale.evolution.metricsLabel}
                            value={metrics}
                            onChange={(value) => {
                              setMetrics(value);
                              setMetricsError(undefined);
                              setCompleteError(null);
                            }}
                            error={metricsError}
                            reserveErrorLine
                            disabled={completeBusy}
                            maxLength={4_096}
                            autoComplete="off"
                            classNames={inputClassNames}
                            data-evolution-field="metrics"
                          />
                          {completeError !== null ? (
                            <p
                              role="alert"
                              className="text-sm text-destructive"
                              data-evolution="complete-error"
                            >
                              {completeError}
                            </p>
                          ) : null}
                          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                            <Button
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={completeBusy}
                              onClick={closeComplete}
                              className="shape-control control-outline h-11"
                              data-evolution-action="cancel-complete"
                            >
                              {locale.evolution.confirmCancel}
                            </Button>
                            <Button
                              type="submit"
                              variant="primary"
                              size="md"
                              disabled={completeBusy}
                              className="shape-control h-11"
                              data-evolution-action="submit-complete"
                            >
                              {completeBusy
                                ? locale.evolution.completing
                                : locale.evolution.completeSubmit}
                            </Button>
                          </div>
                        </form>
                      ) : null}

                      {aborting && experiment.state === "Running" ? (
                        <section
                          role="group"
                          aria-label={locale.evolution.abortTitle}
                          className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                          data-evolution="abort-confirm"
                        >
                          <h3 className="font-heading text-base">
                            {locale.evolution.abortTitle}
                          </h3>
                          <p className="text-sm text-muted-foreground">
                            {locale.evolution.abortBody}
                          </p>
                          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                            <Button
                              ref={abortCancelRef}
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={abortBusy}
                              onClick={() => {
                                setAbortId(null);
                                setExperimentError(null);
                              }}
                              className="shape-control control-outline h-11"
                              data-evolution-action="abort-cancel"
                            >
                              {locale.evolution.confirmCancel}
                            </Button>
                            <Button
                              type="button"
                              variant="outline"
                              size="md"
                              disabled={abortBusy}
                              onClick={() => {
                                void confirmAbort(experiment.experimentId);
                              }}
                              className="shape-control h-11 text-destructive"
                              data-evolution-action="abort-confirm"
                            >
                              {abortBusy
                                ? locale.evolution.aborting
                                : locale.evolution.abortConfirm}
                            </Button>
                          </div>
                        </section>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : null}

            {experimentDetailSection}
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
