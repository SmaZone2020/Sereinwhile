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
  deleteWorldClaim,
  getWorldClaim,
  listWorldProjects,
  recallWorldClaims,
  rememberWorldClaim,
  supersedeWorldClaim,
  type ChatAgent,
  type WorldClaim,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel } from "./useConfirmationKeys";

const ERROR_TABLE = locale.world.errors as unknown as Record<string, string>;
const UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const HASH_PATTERN = /^[0-9a-f]{32,128}$/i;
const CONTROL_PATTERN = /[\u0000-\u001F\u007F]/;

interface WorldViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface RecallFilters {
  subject: string;
  predicate: string;
  at: string;
}

interface AppliedFilters extends RecallFilters {
  projectId: string;
}

interface RememberForm {
  subject: string;
  predicate: string;
  value: string;
  sourceKind: string;
  sourceReference: string;
  sourceHash: string;
  validFrom: string;
  validUntil: string;
  claimId: string;
  derivedFrom: string;
}

type RememberField = keyof RememberForm;
type RecallField = keyof RecallFilters;
type ConfirmKind = "supersede" | "delete";

function initialRememberForm(): RememberForm {
  return {
    subject: "",
    predicate: "",
    value: "",
    sourceKind: "owner",
    sourceReference: "owner-ui",
    sourceHash: "",
    validFrom: "",
    validUntil: "",
    claimId: "",
    derivedFrom: "",
  };
}

function isProjectId(value: string): boolean {
  const trimmed = value.trim();
  return (
    trimmed.length > 0 &&
    trimmed.length <= 128 &&
    !CONTROL_PATTERN.test(trimmed)
  );
}

function parseDateInput(value: string): Date | null {
  if (value.length === 0) {
    return null;
  }
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? null : parsed;
}

function statusLabel(status: string): string {
  if (status === "Active") {
    return locale.world.statusActive;
  }
  if (status === "Superseded") {
    return locale.world.statusSuperseded;
  }
  if (status === "Deleted") {
    return locale.world.statusDeleted;
  }
  return status;
}

function validityText(claim: WorldClaim): string {
  const until =
    claim.validUntil != null
      ? locale.world.validityUntil.replace(
          "{until}",
          formatDateTime(claim.validUntil),
        )
      : locale.world.validityOpen;
  return locale.world.validityValue
    .replace("{from}", formatDateTime(claim.validFrom))
    .replace("{until}", until);
}

export function WorldView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: WorldViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="world"
      title={locale.world.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <WorldPanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function WorldPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;

  const [projectsState, setProjectsState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [projects, setProjects] = useState<string[]>([]);
  const [projectsError, setProjectsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);

  const [projectId, setProjectId] = useState("");
  const [projectError, setProjectError] = useState<string | undefined>(undefined);

  const [filters, setFilters] = useState<RecallFilters>({
    subject: "",
    predicate: "",
    at: "",
  });
  const [filterErrors, setFilterErrors] = useState<
    Partial<Record<RecallField, string>>
  >({});
  const [appliedFilters, setAppliedFilters] = useState<AppliedFilters | null>(
    null,
  );
  const [claimsState, setClaimsState] = useState<
    "idle" | "loading" | "ready" | "error"
  >("idle");
  const [claims, setClaims] = useState<WorldClaim[]>([]);
  const [claimsError, setClaimsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [claimsNotice, setClaimsNotice] = useState<string | null>(null);

  const [getBusyId, setGetBusyId] = useState<string | null>(null);
  const [confirmation, setConfirmation] = useState<{
    claimId: string;
    kind: ConfirmKind;
  } | null>(null);
  const [mutationBusy, setMutationBusy] = useState<{
    claimId: string;
    kind: ConfirmKind;
  } | null>(null);
  const [mutationError, setMutationError] = useState<{
    claimId: string;
    message: string;
  } | null>(null);

  const [form, setForm] = useState<RememberForm>(initialRememberForm);
  const [formErrors, setFormErrors] = useState<
    Partial<Record<RememberField, string>>
  >({});
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);
  const [formNotice, setFormNotice] = useState<string | null>(null);
  const [outcome, setOutcome] = useState<
    { kind: "conflict" | "duplicate"; claim: WorldClaim } | null
  >(null);

  const projectsEpoch = useRef(0);
  const claimsEpoch = useRef(0);
  const recalledOnce = useRef(false);
  const projectInputRef = useRef<HTMLInputElement | null>(null);
  const subjectFilterRef = useRef<HTMLInputElement | null>(null);
  const predicateFilterRef = useRef<HTMLInputElement | null>(null);
  const atFilterRef = useRef<HTMLInputElement | null>(null);
  const cancelRef = useRef<HTMLButtonElement | null>(null);
  const formSubjectRef = useRef<HTMLInputElement | null>(null);
  const formPredicateRef = useRef<HTMLInputElement | null>(null);
  const formValueRef = useRef<HTMLInputElement | null>(null);
  const formSourceKindRef = useRef<HTMLInputElement | null>(null);
  const formSourceReferenceRef = useRef<HTMLInputElement | null>(null);
  const formSourceHashRef = useRef<HTMLInputElement | null>(null);
  const formValidFromRef = useRef<HTMLInputElement | null>(null);
  const formValidUntilRef = useRef<HTMLInputElement | null>(null);
  const formClaimIdRef = useRef<HTMLInputElement | null>(null);
  const formDerivedFromRef = useRef<HTMLInputElement | null>(null);

  const loadProjects = useCallback(
    async (signal?: AbortSignal) => {
      const epoch = ++projectsEpoch.current;
      setProjectsState("loading");
      setProjectsError(null);
      try {
        const loaded = await listWorldProjects(agentId, signal);
        if (epoch !== projectsEpoch.current || signal?.aborted) {
          return;
        }
        setProjects(loaded);
        setProjectsState("ready");
        setProjectId((current) =>
          current.trim().length > 0 ? current : (loaded[0] ?? ""),
        );
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== projectsEpoch.current
        ) {
          return;
        }
        setProjectsState("error");
        setProjectsError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.world.projectsLoadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadClaims = useCallback(
    async (query: AppliedFilters, signal?: AbortSignal) => {
      const epoch = ++claimsEpoch.current;
      setClaimsState("loading");
      setClaimsError(null);
      try {
        const loaded = await recallWorldClaims(
          agentId,
          {
            projectId: query.projectId,
            subject: query.subject,
            predicate: query.predicate,
            at: query.at,
          },
          signal,
        );
        if (
          epoch !== claimsEpoch.current ||
          signal?.aborted
        ) {
          return;
        }
        setClaims(loaded);
        setClaimsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== claimsEpoch.current
        ) {
          return;
        }
        setClaimsState("error");
        setClaimsError({
          message: errorMessageFor(error, ERROR_TABLE, locale.world.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadProjects(controller.signal);
    return () => {
      projectsEpoch.current += 1;
      claimsEpoch.current += 1;
      controller.abort();
    };
  }, [loadProjects]);

  useEffect(() => {
    if (
      projectsState !== "ready" ||
      recalledOnce.current ||
      projectId.trim().length === 0 ||
      (projects.length > 0 && projectId !== projects[0])
    ) {
      return;
    }
    recalledOnce.current = true;
    const next: AppliedFilters = {
      projectId: projectId.trim(),
      subject: "",
      predicate: "",
      at: "",
    };
    setAppliedFilters(next);
    void loadClaims(next);
  }, [projectsState, projects, projectId, loadClaims]);

  useEffect(() => {
    if (confirmation === null) {
      return;
    }
    cancelRef.current?.focus();
  }, [confirmation]);

  useEscapeToCancel(confirmation !== null, () => {
    if (mutationBusy === null) {
      setConfirmation(null);
      setMutationError(null);
    }
  });

  const setFilterField = (field: RecallField, value: string) => {
    setFilters((current) => ({ ...current, [field]: value }));
    setFilterErrors((current) => ({ ...current, [field]: undefined }));
  };

  const setFormField = (field: RememberField, value: string) => {
    setForm((current) => ({ ...current, [field]: value }));
    setFormErrors((current) => ({ ...current, [field]: undefined }));
    setFormError(null);
    setFormNotice(null);
    setOutcome(null);
  };

  const selectProject = (project: string) => {
    setProjectId(project);
    setProjectError(undefined);
    setFilters({ subject: "", predicate: "", at: "" });
    setFilterErrors({});
    setClaimsNotice(null);
    const next: AppliedFilters = {
      projectId: project,
      subject: "",
      predicate: "",
      at: "",
    };
    recalledOnce.current = true;
    setAppliedFilters(next);
    void loadClaims(next);
  };

  const validateRecall = (
    candidate: AppliedFilters,
  ): Partial<Record<keyof AppliedFilters, string>> => {
    const errors: Partial<Record<keyof AppliedFilters, string>> = {};
    if (!isProjectId(candidate.projectId)) {
      errors.projectId = locale.world.projectRequired;
    }
    if (candidate.subject.trim().length > 512) {
      errors.subject = locale.world.subjectRequired;
    }
    if (candidate.predicate.trim().length > 128) {
      errors.predicate = locale.world.predicateRequired;
    }
    if (candidate.at.trim().length > 0) {
      const parsed = parseDateInput(candidate.at);
      if (parsed === null) {
        errors.at = locale.world.atInvalid;
      }
    }
    return errors;
  };

  const submitRecall = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (claimsState === "loading") {
      return;
    }
    const candidate: AppliedFilters = {
      projectId: projectId.trim(),
      subject: filters.subject,
      predicate: filters.predicate,
      at: filters.at,
    };
    const errors = validateRecall(candidate);
    setProjectError(errors.projectId);
    setFilterErrors({
      subject: errors.subject,
      predicate: errors.predicate,
      at: errors.at,
    });
    setClaimsNotice(null);
    setConfirmation(null);
    if (errors.projectId !== undefined) {
      projectInputRef.current?.focus();
      return;
    }
    if (errors.subject !== undefined) {
      subjectFilterRef.current?.focus();
      return;
    }
    if (errors.predicate !== undefined) {
      predicateFilterRef.current?.focus();
      return;
    }
    if (errors.at !== undefined) {
      atFilterRef.current?.focus();
      return;
    }
    const atDate = parseDateInput(candidate.at);
    const next: AppliedFilters = {
      projectId: candidate.projectId,
      subject: candidate.subject.trim(),
      predicate: candidate.predicate.trim(),
      at: atDate !== null ? atDate.toISOString() : "",
    };
    recalledOnce.current = true;
    setAppliedFilters(next);
    void loadClaims(next);
  };

  const refreshClaims = () => {
    if (claimsState === "loading") {
      return;
    }
    setClaimsNotice(null);
    const query =
      appliedFilters !== null
        ? appliedFilters
        : {
            projectId: projectId.trim(),
            subject: filters.subject,
            predicate: filters.predicate,
            at: "",
          };
    if (!isProjectId(query.projectId)) {
      setProjectError(locale.world.projectRequired);
      projectInputRef.current?.focus();
      return;
    }
    void loadClaims(query);
  };

  const submitRemember = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) {
      return;
    }
    const trimmedProjectId = projectId.trim();
    const subject = form.subject.trim();
    const predicate = form.predicate.trim();
    const value = form.value;
    const sourceKind = form.sourceKind.trim();
    const sourceReference = form.sourceReference.trim();
    const sourceHash = form.sourceHash.trim();
    const claimId = form.claimId.trim();
    let validFromIso: string | undefined;
    let validUntilIso: string | undefined;
    let derivedFrom: string[] | undefined;
    const errors: Partial<Record<RememberField, string>> = {};

    if (!isProjectId(trimmedProjectId)) {
      setProjectError(locale.world.projectRequired);
      projectInputRef.current?.focus();
      return;
    }
    setProjectError(undefined);

    if (subject.length === 0 || subject.length > 512) {
      errors.subject = locale.world.subjectRequired;
    }
    if (predicate.length === 0 || predicate.length > 128) {
      errors.predicate = locale.world.predicateRequired;
    }
    if (value.trim().length === 0 || value.length > 4_096) {
      errors.value = locale.world.valueRequired;
    }
    if (sourceKind.length === 0 || sourceKind.length > 128) {
      errors.sourceKind = locale.world.sourceKindRequired;
    }
    if (sourceReference.length === 0 || sourceReference.length > 512) {
      errors.sourceReference = locale.world.sourceReferenceRequired;
    }
    if (!HASH_PATTERN.test(sourceHash)) {
      errors.sourceHash = locale.world.sourceHashInvalid;
    }
    if (form.validFrom.length > 0) {
      const parsed = parseDateInput(form.validFrom);
      if (parsed === null) {
        errors.validFrom = locale.world.validFromInvalid;
      } else {
        validFromIso = parsed.toISOString();
      }
    }
    if (form.validUntil.length > 0) {
      const parsed = parseDateInput(form.validUntil);
      if (parsed === null) {
        errors.validUntil = locale.world.validUntilInvalid;
      } else {
        validUntilIso = parsed.toISOString();
      }
    }
    if (
      errors.validUntil === undefined &&
      validUntilIso !== undefined &&
      validFromIso !== undefined &&
      new Date(validUntilIso).getTime() <= new Date(validFromIso).getTime()
    ) {
      errors.validUntil = locale.world.validUntilInvalid;
    }
    if (
      errors.validUntil === undefined &&
      validUntilIso !== undefined &&
      validFromIso === undefined &&
      new Date(validUntilIso).getTime() <= Date.now()
    ) {
      errors.validUntil = locale.world.validUntilInvalid;
    }
    if (claimId.length > 0 && !UUID_PATTERN.test(claimId)) {
      errors.claimId = locale.world.claimIdInvalid;
    }
    if (form.derivedFrom.trim().length > 0) {
      const parts = form.derivedFrom
        .split(",")
        .map((entry) => entry.trim())
        .filter((entry) => entry.length > 0);
      const unique = new Set(parts.map((entry) => entry.toLowerCase()));
      if (
        parts.length > 32 ||
        parts.length === 0 ||
        unique.size !== parts.length ||
        parts.some((entry) => !UUID_PATTERN.test(entry))
      ) {
        errors.derivedFrom = locale.world.derivedFromInvalid;
      } else if (
        claimId.length > 0 &&
        unique.has(claimId.toLowerCase())
      ) {
        errors.derivedFrom = locale.world.derivedFromSelf;
      } else {
        derivedFrom = parts;
      }
    }

    setFormErrors(errors);
    setFormError(null);
    setFormNotice(null);
    setOutcome(null);
    if (errors.subject !== undefined) {
      formSubjectRef.current?.focus();
      return;
    }
    if (errors.predicate !== undefined) {
      formPredicateRef.current?.focus();
      return;
    }
    if (errors.value !== undefined) {
      formValueRef.current?.focus();
      return;
    }
    if (errors.sourceKind !== undefined) {
      formSourceKindRef.current?.focus();
      return;
    }
    if (errors.sourceReference !== undefined) {
      formSourceReferenceRef.current?.focus();
      return;
    }
    if (errors.sourceHash !== undefined) {
      formSourceHashRef.current?.focus();
      return;
    }
    if (errors.validFrom !== undefined) {
      formValidFromRef.current?.focus();
      return;
    }
    if (errors.validUntil !== undefined) {
      formValidUntilRef.current?.focus();
      return;
    }
    if (errors.claimId !== undefined) {
      formClaimIdRef.current?.focus();
      return;
    }
    if (errors.derivedFrom !== undefined) {
      formDerivedFromRef.current?.focus();
      return;
    }

    setFormBusy(true);
    try {
      const result = await rememberWorldClaim(agentId, {
        projectId: trimmedProjectId,
        subject,
        predicate,
        value,
        sourceKind,
        sourceReference,
        sourceHash,
        ...(claimId.length > 0 ? { claimId } : {}),
        ...(validFromIso !== undefined ? { validFrom: validFromIso } : {}),
        ...(validUntilIso !== undefined ? { validUntil: validUntilIso } : {}),
        ...(derivedFrom !== undefined ? { derivedFrom } : {}),
      });
      if (result.kind === "saved") {
        setFormNotice(locale.world.savedNotice);
        setForm((current) => ({
          ...initialRememberForm(),
          sourceKind: current.sourceKind,
          sourceReference: current.sourceReference,
        }));
        const next: AppliedFilters = {
          projectId: trimmedProjectId,
          subject: "",
          predicate: "",
          at: "",
        };
        setFilters({ subject: "", predicate: "", at: "" });
        setFilterErrors({});
        setAppliedFilters(next);
        recalledOnce.current = true;
        await loadProjects();
        await loadClaims(next);
        return;
      }
      setOutcome({
        kind: result.kind,
        claim: result.kind === "conflict" ? result.conflict : result.existing,
      });
      const next: AppliedFilters = {
        projectId: trimmedProjectId,
        subject: "",
        predicate: "",
        at: "",
      };
      setFilters({ subject: "", predicate: "", at: "" });
      setAppliedFilters(next);
      recalledOnce.current = true;
      await loadClaims(next);
    } catch (error) {
      setFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const getClaim = async (claim: WorldClaim) => {
    if (getBusyId !== null || mutationBusy !== null) {
      return;
    }
    setGetBusyId(claim.claimId);
    setMutationError(null);
    setClaimsNotice(null);
    try {
      const updated = await getWorldClaim(
        agentId,
        claim.claimId,
        claim.projectId,
      );
      setClaims((current) =>
        current.map((entry) =>
          entry.claimId === updated.claimId ? updated : entry,
        ),
      );
      setClaimsNotice(locale.world.claimRefreshedNotice);
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "NotFound") {
        void refreshClaims();
      }
      setMutationError({
        claimId: claim.claimId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setGetBusyId(null);
    }
  };

  const openConfirmation = (claimId: string, kind: ConfirmKind) => {
    setConfirmation({ claimId, kind });
    setMutationError(null);
    setClaimsNotice(null);
  };

  const cancelConfirmation = () => {
    if (mutationBusy !== null) {
      return;
    }
    setConfirmation(null);
    setMutationError(null);
  };

  const confirmMutation = async (claim: WorldClaim) => {
    if (
      confirmation === null ||
      confirmation.claimId !== claim.claimId ||
      mutationBusy !== null
    ) {
      return;
    }
    const kind = confirmation.kind;
    setMutationBusy({ claimId: claim.claimId, kind });
    setMutationError(null);
    setClaimsNotice(null);
    try {
      if (kind === "supersede") {
        await supersedeWorldClaim(agentId, claim.claimId, claim.projectId);
        setClaimsNotice(locale.world.supersededNotice);
      } else {
        await deleteWorldClaim(agentId, claim.claimId, claim.projectId);
        setClaimsNotice(locale.world.deletedNotice);
      }
      setConfirmation(null);
      const query = appliedFilters ?? {
        projectId: claim.projectId,
        subject: "",
        predicate: "",
        at: "",
      };
      await loadClaims(query);
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "NotFound") {
        setConfirmation(null);
        const query = appliedFilters ?? {
          projectId: claim.projectId,
          subject: "",
          predicate: "",
          at: "",
        };
        await loadClaims(query);
      }
      setMutationError({
        claimId: claim.claimId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setMutationBusy(null);
    }
  };

  const rememberOutcomeCard = outcome !== null ? (
    <div
      role="alert"
      className="flex flex-col gap-1 border-l-2 border-warning pl-3"
      data-world={outcome.kind === "conflict" ? "conflict" : "duplicate"}
    >
      <p className="text-sm font-medium text-warning">
        {outcome.kind === "conflict"
          ? locale.world.conflictTitle
          : locale.world.duplicateTitle}
      </p>
      <p className="text-break text-sm text-muted-foreground">
        {outcome.kind === "conflict"
          ? locale.world.conflictBody
              .replace("{subject}", outcome.claim.subject)
              .replace("{predicate}", outcome.claim.predicate)
              .replace("{value}", outcome.claim.value)
          : locale.world.duplicateBody.replace("{value}", outcome.claim.value)}
      </p>
      <p className="text-break text-xs text-muted-foreground">
        {locale.world.existingStatus
          .replace("{status}", statusLabel(outcome.claim.status))
          .replace("{validity}", validityText(outcome.claim))}
      </p>
    </div>
  ) : null;

  return (
    <div
      className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]"
      data-world="view"
    >
      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-world="recall"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.world.recallTitle}
          </CardTitle>
          <CardAction>
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={claimsState === "loading"}
              onClick={refreshClaims}
              className="shape-control control-outline h-11"
              data-world="refresh"
            >
              {claimsState === "loading"
                ? locale.world.refreshing
                : locale.world.refresh}
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <section className="flex min-w-0 flex-col gap-2" data-world="projects">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="text-sm font-medium">{locale.world.projectsTitle}</h3>
              {projectsState === "loading" ? (
                <span
                  role="status"
                  className="text-xs text-muted-foreground"
                  data-world="projects-loading"
                >
                  {locale.world.projectsLoading}
                </span>
              ) : null}
            </div>
            {projectsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3"
                data-world="projects-error"
                data-error-kind={projectsError?.offline ? "network" : "http"}
              >
                <p className="text-sm text-destructive">
                  {projectsError?.message ?? locale.world.projectsLoadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={() => {
                    void loadProjects();
                  }}
                  data-world-action="retry-projects"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}
            {projectsState === "ready" && projects.length === 0 ? (
              <p
                className="text-sm text-muted-foreground"
                data-world="projects-empty"
              >
                {locale.world.projectsEmpty}
              </p>
            ) : null}
            {projectsState === "ready" && projects.length > 0 ? (
              <>
                <p
                  className="text-xs text-muted-foreground"
                  data-world="projects-summary"
                >
                  {locale.world.projectsSummary.replace(
                    "{count}",
                    String(projects.length),
                  )}
                </p>
                <div className="flex flex-wrap gap-2" data-world="project-list">
                  {projects.map((project) => (
                    <Button
                      key={project}
                      type="button"
                      variant={projectId.trim() === project ? "primary" : "secondary"}
                      size="sm"
                      aria-pressed={projectId.trim() === project}
                      onClick={() => selectProject(project)}
                      className="shape-control control-outline h-11 max-w-full"
                      data-world-action="select-project"
                      data-project-id={project}
                    >
                      <span className="max-w-[220px] truncate">{project}</span>
                    </Button>
                  ))}
                </div>
              </>
            ) : null}

            <form
              onSubmit={submitRecall}
              noValidate
              className="flex flex-col gap-3"
              data-world="recall-form"
            >
              <Input
                ref={projectInputRef}
                label={locale.world.projectLabel}
                placeholder={locale.world.projectPlaceholder}
                value={projectId}
                onChange={(value) => {
                  setProjectId(value);
                  setProjectError(undefined);
                  setClaimsNotice(null);
                }}
                error={projectError}
                reserveErrorLine
                disabled={claimsState === "loading"}
                maxLength={128}
                autoComplete="off"
                classNames={inputClassNames}
                data-world-field="project"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.world.projectHint}
              </p>
              <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                <Input
                  ref={subjectFilterRef}
                  label={locale.world.subjectLabel}
                  placeholder={locale.world.subjectPlaceholder}
                  value={filters.subject}
                  onChange={(value) => setFilterField("subject", value)}
                  error={filterErrors.subject}
                  reserveErrorLine
                  disabled={claimsState === "loading"}
                  maxLength={512}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-world-field="subject-filter"
                />
                <Input
                  ref={predicateFilterRef}
                  label={locale.world.predicateLabel}
                  placeholder={locale.world.predicatePlaceholder}
                  value={filters.predicate}
                  onChange={(value) => setFilterField("predicate", value)}
                  error={filterErrors.predicate}
                  reserveErrorLine
                  disabled={claimsState === "loading"}
                  maxLength={128}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-world-field="predicate-filter"
                />
              </div>
              <Input
                ref={atFilterRef}
                type="datetime-local"
                label={locale.world.atLabel}
                value={filters.at}
                onChange={(value) => setFilterField("at", value)}
                error={filterErrors.at}
                reserveErrorLine
                disabled={claimsState === "loading"}
                classNames={inputClassNames}
                data-world-field="at"
              />
              <div className="flex justify-end">
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={claimsState === "loading"}
                  className="shape-control h-11 w-full sm:w-auto"
                  data-world-action="recall"
                >
                  {claimsState === "loading"
                    ? locale.world.searching
                    : locale.world.search}
                </Button>
              </div>
            </form>
          </section>

          {claimsNotice !== null ? (
            <p role="status" className="text-sm text-success" data-world="notice">
              {claimsNotice}
            </p>
          ) : null}

          {claimsState === "idle" ? (
            <div className="flex flex-col gap-1 py-1" data-world="claims-idle">
              <p className="text-sm font-medium">
                {locale.world.claimsIdleTitle}
              </p>
              <p className="text-sm text-muted-foreground">
                {locale.world.claimsIdleBody}
              </p>
            </div>
          ) : null}

          {claimsState === "loading" ? (
            <p
              role="status"
              className="text-sm text-muted-foreground"
              data-world="loading"
            >
              {locale.world.loading}
            </p>
          ) : null}

          {claimsState === "error" ? (
            <div
              role="alert"
              className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
              data-world="error"
              data-error-kind={claimsError?.offline ? "network" : "http"}
            >
              <p className="text-sm text-destructive">
                {claimsError?.message ?? locale.world.loadError}
              </p>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="shape-control control-outline h-11"
                onClick={refreshClaims}
                data-world-action="retry-claims"
              >
                {locale.boot.retry}
              </Button>
            </div>
          ) : null}

          {claimsState === "ready" && claims.length === 0 ? (
            <div className="flex flex-col gap-1 py-1" data-world="empty">
              <p className="text-sm font-medium">{locale.world.emptyTitle}</p>
              <p className="text-sm text-muted-foreground">
                {locale.world.emptyBody}
              </p>
            </div>
          ) : null}

          {claimsState === "ready" && claims.length > 0 ? (
            <div className="flex flex-col gap-2">
              <p
                role="status"
                className="text-xs text-muted-foreground"
                data-world="claims-summary"
              >
                {locale.world.claimsSummary.replace(
                  "{count}",
                  String(claims.length),
                )}
              </p>
              <ul className="flex flex-col" data-world="claims">
                {claims.map((claim) => {
                  const activeConfirmation =
                    confirmation?.claimId === claim.claimId
                      ? confirmation.kind
                      : null;
                  const busy =
                    mutationBusy?.claimId === claim.claimId
                      ? mutationBusy.kind
                      : null;
                  const disabled =
                    mutationBusy !== null || getBusyId !== null;
                  const itemError =
                    mutationError?.claimId === claim.claimId
                      ? mutationError.message
                      : null;
                  return (
                    <li
                      key={claim.claimId}
                      className="flex flex-col gap-3 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-world-claim
                      data-claim-id={claim.claimId}
                      data-claim-status={claim.status}
                    >
                      <div className="flex min-w-0 flex-col gap-1.5">
                        <span
                          className="text-break text-sm font-medium"
                          data-world-claim-field="value"
                        >
                          {claim.value}
                        </span>
                        <p
                          className="text-break font-mono text-xs text-muted-foreground"
                          data-world-claim-field="identity"
                        >
                          {claim.subject} / {claim.predicate}
                        </p>
                        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                          <span data-world-claim-field="status">
                            {statusLabel(claim.status)}
                          </span>
                          <span>
                            {locale.world.versionLabel.replace(
                              "{version}",
                              String(claim.version),
                            )}
                          </span>
                        </div>
                      </div>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.validityLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-world-claim-field="validity"
                          >
                            {validityText(claim)}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.provenanceLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-world-claim-field="provenance"
                          >
                            {locale.world.provenanceValue
                              .replace("{kind}", claim.source.kind)
                              .replace("{reference}", claim.source.reference)}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.sourceObservedLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-world-claim-field="observed"
                          >
                            {formatDateTime(claim.source.observedAt)}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.derivedFromLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-world-claim-field="derived"
                          >
                            {claim.derivedFrom.length > 0
                              ? claim.derivedFrom.join(", ")
                              : locale.world.derivedFromNone}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.world.sourceHashLabel}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-world-claim-field="source-hash"
                          >
                            {claim.source.contentHash}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.claimIdLabel}
                          </dt>
                          <dd
                            className="text-break font-mono"
                            data-world-claim-field="claim-id"
                          >
                            {claim.claimId}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.world.createdLabel}
                          </dt>
                          <dd
                            className="text-break"
                            data-world-claim-field="created"
                          >
                            {formatDateTime(claim.createdAt)}
                          </dd>
                        </div>
                      </dl>

                      {itemError !== null ? (
                        <p
                          role="alert"
                          className="text-sm text-destructive"
                          data-world-claim-error
                        >
                          {itemError}
                        </p>
                      ) : null}

                      <div
                        role="group"
                        aria-label={locale.world.actionsLabel}
                        className="flex flex-wrap gap-2"
                      >
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={disabled}
                          onClick={() => {
                            void getClaim(claim);
                          }}
                          className="shape-control control-outline h-11"
                          data-world-action="get-claim"
                          data-claim-id={claim.claimId}
                        >
                          {getBusyId === claim.claimId
                            ? locale.world.gettingClaim
                            : locale.world.getClaim}
                        </Button>
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={disabled}
                          onClick={() =>
                            openConfirmation(claim.claimId, "supersede")
                          }
                          className="shape-control control-outline h-11"
                          data-world-action="supersede"
                          data-claim-id={claim.claimId}
                        >
                          {locale.world.supersede}
                        </Button>
                        <Button
                          type="button"
                          variant="outline"
                          size="md"
                          disabled={disabled}
                          onClick={() => openConfirmation(claim.claimId, "delete")}
                          className="shape-control h-11 text-destructive"
                          data-world-action="delete"
                          data-claim-id={claim.claimId}
                        >
                          {locale.world.delete}
                        </Button>
                      </div>

                      {activeConfirmation !== null ? (
                        <section
                          role="group"
                          aria-label={
                            activeConfirmation === "supersede"
                              ? locale.world.supersedeTitle
                              : locale.world.deleteTitle
                          }
                          className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                          data-world="confirm"
                          data-world-confirm={activeConfirmation}
                        >
                          <h3 className="font-heading text-base">
                            {activeConfirmation === "supersede"
                              ? locale.world.supersedeTitle
                              : locale.world.deleteTitle}
                          </h3>
                          <p className="text-break text-sm text-muted-foreground">
                            {activeConfirmation === "supersede"
                              ? locale.world.supersedeWarning
                              : locale.world.deleteWarning}
                          </p>
                          <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                            <Button
                              ref={cancelRef}
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={busy !== null}
                              onClick={cancelConfirmation}
                              className="shape-control control-outline h-11"
                              data-world-action="confirm-cancel"
                            >
                              {locale.world.confirmCancel}
                            </Button>
                            <Button
                              type="button"
                              variant="outline"
                              size="md"
                              disabled={busy !== null}
                              onClick={() => {
                                void confirmMutation(claim);
                              }}
                              className="shape-control h-11 text-destructive"
                              data-world-action="confirm-submit"
                            >
                              {activeConfirmation === "supersede"
                                ? busy === "supersede"
                                  ? locale.world.superseding
                                  : locale.world.supersedeConfirm
                                : busy === "delete"
                                  ? locale.world.deleting
                                  : locale.world.deleteConfirm}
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

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-world="remember"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.world.rememberTitle}
          </CardTitle>
        </CardHeader>
        <form onSubmit={submitRemember} noValidate>
          <CardContent className="flex flex-col gap-3">
            <Input
              ref={formSubjectRef}
              label={locale.world.rememberSubjectLabel}
              value={form.subject}
              onChange={(value) => setFormField("subject", value)}
              error={formErrors.subject}
              reserveErrorLine
              disabled={formBusy}
              maxLength={512}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-subject"
            />
            <Input
              ref={formPredicateRef}
              label={locale.world.rememberPredicateLabel}
              value={form.predicate}
              onChange={(value) => setFormField("predicate", value)}
              error={formErrors.predicate}
              reserveErrorLine
              disabled={formBusy}
              maxLength={128}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-predicate"
            />
            <Input
              ref={formValueRef}
              label={locale.world.rememberValueLabel}
              value={form.value}
              onChange={(value) => setFormField("value", value)}
              error={formErrors.value}
              reserveErrorLine
              disabled={formBusy}
              maxLength={4_096}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-value"
            />
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <Input
                ref={formSourceKindRef}
                label={locale.world.rememberSourceKindLabel}
                value={form.sourceKind}
                onChange={(value) => setFormField("sourceKind", value)}
                error={formErrors.sourceKind}
                reserveErrorLine
                disabled={formBusy}
                maxLength={128}
                autoComplete="off"
                classNames={inputClassNames}
                data-world-field="remember-source-kind"
              />
              <Input
                ref={formSourceReferenceRef}
                label={locale.world.rememberSourceReferenceLabel}
                value={form.sourceReference}
                onChange={(value) => setFormField("sourceReference", value)}
                error={formErrors.sourceReference}
                reserveErrorLine
                disabled={formBusy}
                maxLength={512}
                autoComplete="off"
                classNames={inputClassNames}
                data-world-field="remember-source-reference"
              />
            </div>
            <Input
              ref={formSourceHashRef}
              label={locale.world.rememberSourceHashLabel}
              value={form.sourceHash}
              onChange={(value) => setFormField("sourceHash", value)}
              error={formErrors.sourceHash}
              reserveErrorLine
              disabled={formBusy}
              maxLength={128}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-source-hash"
            />
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              <Input
                ref={formValidFromRef}
                type="datetime-local"
                label={locale.world.rememberValidFromLabel}
                value={form.validFrom}
                onChange={(value) => setFormField("validFrom", value)}
                error={formErrors.validFrom}
                reserveErrorLine
                disabled={formBusy}
                classNames={inputClassNames}
                data-world-field="remember-valid-from"
              />
              <Input
                ref={formValidUntilRef}
                type="datetime-local"
                label={locale.world.rememberValidUntilLabel}
                value={form.validUntil}
                onChange={(value) => setFormField("validUntil", value)}
                error={formErrors.validUntil}
                reserveErrorLine
                disabled={formBusy}
                classNames={inputClassNames}
                data-world-field="remember-valid-until"
              />
            </div>
            <Input
              ref={formClaimIdRef}
              label={locale.world.rememberClaimIdLabel}
              value={form.claimId}
              onChange={(value) => setFormField("claimId", value)}
              error={formErrors.claimId}
              reserveErrorLine
              disabled={formBusy}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-claim-id"
            />
            <Input
              ref={formDerivedFromRef}
              label={locale.world.rememberDerivedFromLabel}
              value={form.derivedFrom}
              onChange={(value) => setFormField("derivedFrom", value)}
              error={formErrors.derivedFrom}
              reserveErrorLine
              disabled={formBusy}
              autoComplete="off"
              classNames={inputClassNames}
              data-world-field="remember-derived-from"
            />
            <p className="px-1 text-xs text-muted-foreground">
              {locale.world.rememberDerivedFromHint}
            </p>

            {rememberOutcomeCard}

            {formError !== null ? (
              <div
                role="alert"
                className="border-l-2 border-destructive pl-3"
                data-world="form-error"
              >
                <p className="text-sm text-destructive">{formError}</p>
              </div>
            ) : null}
            {formNotice !== null ? (
              <p role="status" className="text-sm text-success" data-world="form-notice">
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
              data-world-action="remember"
            >
              {formBusy ? locale.world.remembering : locale.world.remember}
            </Button>
          </CardFooter>
        </form>
      </Card>
    </div>
  );
}
