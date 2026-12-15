import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { ArrowChevronDown } from "@gravity-ui/icons";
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
  changeStudioSkillState,
  evaluateLab,
  getStudioSkill,
  listLabEvaluations,
  listStudioSkills,
  registerStudioSkill,
  reviewStudioSkill,
  type ChatAgent,
  type EvaluateLabInput,
  type LabEvaluation,
  type StudioSkillDetail,
  type StudioSkillSummary,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

const SKILL_ERROR_TABLE = locale.skills.errors as unknown as Record<string, string>;
const LAB_ERROR_TABLE = locale.lab.errors as unknown as Record<string, string>;
const NAME_PATTERN = /^[a-z0-9][a-z0-9-]{0,63}$/;
const TARGET_TYPES = ["Prompt", "Skill", "Proposal", "Inline"] as const;
type TargetType = (typeof TARGET_TYPES)[number];
type ConfirmAction = "activate" | "disable" | "revoke";

interface SkillStudioViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

function skillStatusLabel(status: string): string {
  const table = locale.skills.statuses as unknown as Record<string, string>;
  return table[status] ?? status;
}

function targetTypeLabel(target: string): string {
  const table = locale.lab.targetTypes as unknown as Record<string, string>;
  return table[target] ?? target;
}

function checkLabel(id: string): string {
  const table = locale.lab.checkIds as unknown as Record<string, string>;
  return table[id] ?? id;
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
}

export function SkillStudioView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: SkillStudioViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="skills"
      title={locale.skills.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => <SkillStudioPanel key={agent.agentId} agent={agent} layout={layout} />}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function SkillStudioPanel({ agent, layout }: { agent: ChatAgent; layout: ChatLayout }) {
  const agentId = agent.agentId;

  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [skills, setSkills] = useState<StudioSkillSummary[]>([]);
  const [loadError, setLoadError] = useState<{ message: string; offline: boolean } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<{ message: string; code: string } | null>(null);
  const [rowBusy, setRowBusy] = useState<string | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [content, setContent] = useState("");
  const [license, setLicense] = useState("MIT");
  const [source, setSource] = useState("owner");
  const [capabilities, setCapabilities] = useState("read:metadata");
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [confirm, setConfirm] = useState<{ record: StudioSkillSummary; action: ConfirmAction } | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const [detailKey, setDetailKey] = useState<string | null>(null);
  const [detailState, setDetailState] = useState<"idle" | "loading" | "ready" | "error">("idle");
  const [detail, setDetail] = useState<StudioSkillDetail | null>(null);
  const [detailError, setDetailError] = useState<string | null>(null);

  const [targetType, setTargetType] = useState<TargetType>("Prompt");
  const [targetName, setTargetName] = useState("");
  const [targetVersion, setTargetVersion] = useState("1");
  const [targetId, setTargetId] = useState("");
  const [inlineContent, setInlineContent] = useState("");
  const [fixture, setFixture] = useState("");
  const [evaluateBusy, setEvaluateBusy] = useState(false);
  const [evaluateError, setEvaluateError] = useState<{ message: string; code: string } | null>(null);
  const [runsState, setRunsState] = useState<"loading" | "ready" | "error">("loading");
  const [runs, setRuns] = useState<LabEvaluation[]>([]);
  const [runsError, setRunsError] = useState<{ message: string; offline: boolean } | null>(null);
  const [latestRun, setLatestRun] = useState<LabEvaluation | null>(null);

  const loadEpoch = useRef(0);
  const detailEpoch = useRef(0);
  const runsEpoch = useRef(0);
  const confirmCancelRef = useRef<HTMLButtonElement | null>(null);

  useFocusWhenOpen(confirm !== null, confirmCancelRef);
  useEscapeToCancel(confirm !== null, () => {
    if (!confirmBusy) {
      setConfirm(null);
    }
  });
  const confirmTitle =
    confirm === null
      ? ""
      : (confirm.action === "activate"
          ? locale.skills.activateConfirmTitle
          : confirm.action === "disable"
            ? locale.skills.disableConfirmTitle
            : locale.skills.revokeConfirmTitle)
          .replace("{name}", confirm.record.name)
          .replace("{version}", String(confirm.record.version));

  const loadSkills = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++loadEpoch.current;
    setState("loading");
    setLoadError(null);
    try {
      const loaded = await listStudioSkills(agentId, undefined, signal);
      if (epoch !== loadEpoch.current || signal?.aborted) return;
      setSkills(loaded);
      setState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== loadEpoch.current) return;
      setState("error");
      setLoadError({ message: errorMessageFor(error, SKILL_ERROR_TABLE, locale.skills.loadError), offline: errorCode(error) === "Network" });
    }
  }, [agentId]);

  const loadRuns = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++runsEpoch.current;
    setRunsState("loading");
    setRunsError(null);
    try {
      const loaded = await listLabEvaluations(agentId, 50, signal);
      if (epoch !== runsEpoch.current || signal?.aborted) return;
      setRuns(loaded);
      setLatestRun((current) => current ?? loaded[0] ?? null);
      setRunsState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== runsEpoch.current) return;
      setRunsState("error");
      setRunsError({ message: errorMessageFor(error, LAB_ERROR_TABLE, locale.lab.runsError), offline: errorCode(error) === "Network" });
    }
  }, [agentId]);

  useEffect(() => {
    const controller = new AbortController();
    void loadSkills(controller.signal);
    void loadRuns(controller.signal);
    return () => controller.abort();
  }, [loadSkills, loadRuns]);

  const submitRegister = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) return;
    const skillName = name.trim();
    if (!NAME_PATTERN.test(skillName)) {
      setFormError(locale.skills.nameInvalid);
      return;
    }
    if (description.trim().length === 0 || description.length > 500) {
      setFormError(locale.skills.descriptionRequired);
      return;
    }
    if (content.trim().length === 0 || content.length > 8000) {
      setFormError(locale.skills.contentRequired);
      return;
    }
    setFormBusy(true);
    setFormError(null);
    setActionError(null);
    setNotice(null);
    try {
      await registerStudioSkill(agentId, {
        name: skillName,
        description: description.trim(),
        content,
        license: license.trim() || "unspecified",
        source: source.trim() || "owner",
        declaredCapabilities: splitList(capabilities),
      });
      setNotice(locale.skills.createdNotice);
      setFormOpen(false);
      setName("");
      setDescription("");
      setContent("");
      await loadSkills();
    } catch (error) {
      setFormError(errorMessageFor(error, SKILL_ERROR_TABLE, SKILL_ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const runReview = async (record: StudioSkillSummary, approve: boolean) => {
    const key = `${record.name}@${record.version}`;
    if (rowBusy !== null) return;
    setRowBusy(key);
    setActionError(null);
    setNotice(null);
    try {
      await reviewStudioSkill(agentId, record.name, record.version, approve);
      setNotice(approve ? locale.skills.reviewedNotice : locale.skills.rejectedNotice);
      await loadSkills();
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setActionError({ message: errorMessageFor(error, SKILL_ERROR_TABLE, SKILL_ERROR_TABLE.Unknown), code });
    } finally {
      setRowBusy(null);
    }
  };

  const confirmMutation = async () => {
    if (!confirm || confirmBusy) return;
    setConfirmBusy(true);
    setActionError(null);
    setNotice(null);
    const { record, action } = confirm;
    try {
      await changeStudioSkillState(agentId, record.name, record.version, action);
      setNotice(
        action === "activate"
          ? locale.skills.activatedNotice
          : action === "disable"
            ? locale.skills.disabledNotice
            : locale.skills.revokedNotice,
      );
      setConfirm(null);
      await loadSkills();
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setActionError({ message: errorMessageFor(error, SKILL_ERROR_TABLE, SKILL_ERROR_TABLE.Unknown), code });
    } finally {
      setConfirmBusy(false);
    }
  };

  const openDetail = async (skillName: string, version: number) => {
    const epoch = ++detailEpoch.current;
    const key = `${skillName}@${version}`;
    setDetailKey(key);
    setDetailState("loading");
    setDetailError(null);
    setDetail(null);
    try {
      const loaded = await getStudioSkill(agentId, skillName, version);
      if (epoch !== detailEpoch.current) return;
      setDetail(loaded);
      setDetailState("ready");
    } catch (error) {
      if (isAbortError(error) || epoch !== detailEpoch.current) return;
      setDetailState("error");
      setDetailError(errorMessageFor(error, SKILL_ERROR_TABLE, locale.skills.bodyError));
    }
  };

  const closeDetail = () => {
    detailEpoch.current += 1;
    setDetailKey(null);
    setDetailState("idle");
    setDetail(null);
    setDetailError(null);
  };

  const submitEvaluate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (evaluateBusy) return;
    const input: EvaluateLabInput = { targetType, fixture: fixture.trim() || undefined };
    if (targetType === "Prompt" || targetType === "Skill") {
      const parsedVersion = Number(targetVersion.trim());
      if (!targetName.trim() || !Number.isInteger(parsedVersion) || parsedVersion < 1 || parsedVersion > 10000) {
        setEvaluateError({ message: locale.lab.errors.InvalidRequest, code: "InvalidRequest" });
        return;
      }
      input.targetName = targetName.trim();
      input.targetVersion = parsedVersion;
    } else if (targetType === "Proposal") {
      if (!targetId.trim()) {
        setEvaluateError({ message: locale.lab.errors.InvalidRequest, code: "InvalidRequest" });
        return;
      }
      input.targetId = targetId.trim();
    } else {
      if (!inlineContent.trim() || inlineContent.length > 8000) {
        setEvaluateError({ message: locale.lab.errors.InvalidRequest, code: "InvalidRequest" });
        return;
      }
      input.content = inlineContent;
    }
    setEvaluateBusy(true);
    setEvaluateError(null);
    try {
      const run = await evaluateLab(agentId, input);
      setLatestRun(run);
      await loadRuns();
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setEvaluateError({ message: errorMessageFor(error, LAB_ERROR_TABLE, locale.lab.evaluateError), code });
    } finally {
      setEvaluateBusy(false);
    }
  };

  return (
    <div className="flex min-w-0 flex-col gap-4" data-skills="view">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="min-w-0 flex-1 basis-full text-xs text-muted-foreground sm:basis-auto" data-skills="text-only-note">
          {locale.skills.textOnlyNote}
        </p>
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={state === "loading" && runsState === "loading"}
          onClick={() => { void loadSkills(); void loadRuns(); }}
          className="shape-control control-outline h-11"
          data-skills="refresh"
        >
          {state === "loading" || runsState === "loading" ? locale.skills.refreshing : locale.skills.refresh}
        </Button>
      </div>

      {notice !== null ? <p role="status" className="text-sm text-success" data-skills="notice">{notice}</p> : null}
      {actionError !== null ? (
        <p role="alert" className="text-sm text-destructive" data-skills="error" data-error-code={actionError.code}>{actionError.message}</p>
      ) : null}

      <Card size={layout === "mobile" ? "compact" : "default"} className="shape-card border-border bg-card" data-skills="card">
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.skills.skillsTitle}</CardTitle>
          <CardAction>
            <Button type="button" variant="secondary" size="md" disabled={formOpen} onClick={() => { setFormOpen(true); setFormError(null); setActionError(null); }} className="shape-control control-outline h-11" data-skills="new">
              {locale.skills.newSkill}
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          {formOpen ? (
            <form onSubmit={submitRegister} noValidate className="flex flex-col gap-3 border-b border-border/70 pb-4" data-skills="form">
              <h3 className="font-heading text-base">{locale.skills.formTitle}</h3>
              <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                <Input label={locale.skills.nameLabel} type="text" value={name} onChange={(value) => setName(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="name" />
                <Input label={locale.skills.licenseLabel} type="text" value={license} onChange={(value) => setLicense(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="license" />
                <Input label={locale.skills.descriptionLabel} type="text" value={description} onChange={(value) => setDescription(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="description" />
                <Input label={locale.skills.contentLabel} type="text" value={content} onChange={(value) => setContent(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="content" />
                <Input label={locale.skills.sourceLabel} type="text" value={source} onChange={(value) => setSource(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="source" />
                <Input label={locale.skills.capabilitiesLabel} type="text" value={capabilities} onChange={(value) => setCapabilities(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-skills-field="capabilities" />
              </div>
              <p className="text-xs text-muted-foreground">{locale.skills.nameHint}</p>
              {formError !== null ? <p role="alert" className="text-sm text-destructive" data-skills="form-error">{formError}</p> : null}
              <div className="flex flex-wrap gap-2">
                <Button type="submit" variant="primary" size="md" disabled={formBusy} className="shape-control h-11" data-skills-action="register">
                  {formBusy ? locale.skills.creating : locale.skills.create}
                </Button>
                <Button type="button" variant="ghost" size="md" disabled={formBusy} onClick={() => setFormOpen(false)} className="shape-control h-11">
                  {locale.skills.cancelForm}
                </Button>
              </div>
            </form>
          ) : null}

          {confirm !== null ? (
            <div className="flex flex-col gap-3 border-l-2 border-warning pl-3" role="alertdialog" aria-label={confirmTitle} data-skills="confirm" data-confirm-action={confirm.action}>
              <h3 className="font-heading text-base">
                {confirmTitle}
              </h3>
              <p className="text-break text-sm text-muted-foreground">
                {confirm.action === "activate"
                  ? locale.skills.activateConfirmBody
                  : confirm.action === "disable"
                    ? locale.skills.disableConfirmBody
                    : locale.skills.revokeConfirmBody}
              </p>
              <div className="flex flex-wrap gap-2">
                <Button type="button" variant="primary" size="md" disabled={confirmBusy} onClick={() => void confirmMutation()} className="shape-control h-11" data-skills-action="confirm-submit">
                  {confirmBusy
                    ? confirm.action === "activate" ? locale.skills.activating : confirm.action === "disable" ? locale.skills.disabling : locale.skills.revoking
                    : confirm.action === "activate" ? locale.skills.activateConfirmSubmit : confirm.action === "disable" ? locale.skills.disableConfirmSubmit : locale.skills.revokeConfirmSubmit}
                </Button>
                <Button ref={confirmCancelRef} type="button" variant="ghost" size="md" disabled={confirmBusy} onClick={() => setConfirm(null)} className="shape-control h-11" data-skills-action="confirm-cancel">
                  {locale.skills.confirmCancel}
                </Button>
              </div>
            </div>
          ) : null}

          {state === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-skills="loading">{locale.skills.loading}</p> : null}
          {state === "error" ? (
            <div role="alert" className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3" data-skills="list-error">
              <p className="text-sm text-destructive">{loadError?.message ?? locale.skills.loadError}</p>
              {loadError?.offline ? <p className="text-xs text-muted-foreground">{locale.skills.offline}</p> : null}
              <Button type="button" variant="secondary" size="sm" className="shape-control control-outline h-11" onClick={() => void loadSkills()}>{locale.skills.refresh}</Button>
            </div>
          ) : null}
          {state === "ready" && skills.length === 0 ? (
            <div className="flex flex-col gap-1" data-skills="empty">
              <p className="text-sm font-medium">{locale.skills.noSkillsTitle}</p>
              <p className="text-sm text-muted-foreground">{locale.skills.noSkillsBody}</p>
            </div>
          ) : null}
          {skills.length > 0 ? (
            <div className="flex flex-col gap-4" data-skills="list">
              {skills.map((record) => {
                const key = `${record.name}@${record.version}`;
                const busy = rowBusy === key || confirmBusy;
                return (
                  <article key={key} className="flex min-w-0 flex-col gap-2 border-t border-border/70 pt-3" data-skills="row" data-skill-key={key}>
                    <div className="flex min-w-0 flex-wrap items-center gap-2">
                      <span className="font-mono text-sm font-medium" data-skills-field="name">{record.name}</span>
                      <span className="text-xs text-muted-foreground" data-skills-field="version">{locale.skills.versionShort.replace("{version}", String(record.version))}</span>
                      <span className="text-xs" data-skills-field="status" data-status={record.status}>{skillStatusLabel(record.status)}</span>
                    </div>
                    <p className="text-break text-sm">{record.description}</p>
                    <p className="text-break text-xs text-muted-foreground">{locale.skills.licenseValue.replace("{license}", record.license)} · {locale.skills.sourceValue.replace("{source}", record.source)}</p>
                    <p className="text-break text-xs text-muted-foreground">{locale.skills.capabilitiesValue.replace("{value}", record.declaredCapabilities.length > 0 ? record.declaredCapabilities.join(", ") : locale.skills.capabilitiesNone)}</p>
                    <p className="text-break text-xs text-muted-foreground">{locale.skills.hashLabel}: <span className="font-mono">{record.contentHash}</span></p>
                    <p className="text-xs text-muted-foreground">
                      {record.reviewedBy ? locale.skills.reviewedByLabel.replace("{by}", record.reviewedBy) : locale.skills.reviewedNever} · {formatDateTime(record.updatedAt)}
                    </p>
                    <div className="flex flex-wrap gap-2">
                      <Button type="button" variant="ghost" size="sm" disabled={busy} onClick={() => detailKey === key ? closeDetail() : void openDetail(record.name, record.version)} className="shape-control h-11" data-skills-action="view">
                        {detailKey === key ? locale.skills.hideContent : locale.skills.viewContent}
                      </Button>
                      {record.status === "Quarantined" ? (
                        <>
                          <Button type="button" variant="primary" size="sm" disabled={busy} onClick={() => void runReview(record, true)} className="shape-control h-11" data-skills-action="review-approve">{rowBusy === key ? locale.skills.reviewing : locale.skills.reviewApprove}</Button>
                          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => void runReview(record, false)} className="shape-control control-outline h-11" data-skills-action="review-reject">{locale.skills.reviewReject}</Button>
                        </>
                      ) : null}
                      {record.status === "Reviewed" || record.status === "Disabled" ? (
                        <Button type="button" variant="primary" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "activate" }); setActionError(null); }} className="shape-control h-11" data-skills-action="activate">{locale.skills.activate}</Button>
                      ) : null}
                      {record.status === "Active" ? (
                        <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "disable" }); setActionError(null); }} className="shape-control control-outline h-11" data-skills-action="disable">{locale.skills.disable}</Button>
                      ) : null}
                      {record.status !== "Revoked" ? (
                        <Button type="button" variant="ghost" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "revoke" }); setActionError(null); }} className="shape-control h-11" data-skills-action="revoke">{locale.skills.revoke}</Button>
                      ) : null}
                    </div>
                  </article>
                );
              })}
            </div>
          ) : null}

          {detailKey !== null ? (
            <section className="flex flex-col gap-2 border-t border-border/70 pt-4" data-skills="detail" data-detail-key={detailKey}>
              <h3 className="font-heading text-base">
                {detail
                  ? locale.skills.bodyTitle.replace("{name}", detail.name).replace("{version}", String(detail.version))
                  : detailKey}
              </h3>
              {detailState === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-skills="detail-loading">{locale.skills.bodyLoading}</p> : null}
              {detailState === "error" ? <p role="alert" className="text-sm text-destructive" data-skills="detail-error">{detailError ?? locale.skills.bodyError}</p> : null}
              {detailState === "ready" && detail !== null ? (
                <p className="text-break whitespace-pre-wrap text-sm" data-skills-field="content-value">{detail.content}</p>
              ) : null}
            </section>
          ) : null}
        </CardContent>
      </Card>

      <Card size={layout === "mobile" ? "compact" : "default"} className="shape-card border-border bg-card" data-lab="view">
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.lab.title}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <p className="text-break text-xs text-muted-foreground" data-lab="note">{locale.lab.note}</p>
          <p className="text-break text-xs text-muted-foreground" data-lab="no-auto-apply">{locale.lab.noAutoApplyNote}</p>

          {evaluateError !== null ? (
            <p role="alert" className="text-sm text-destructive" data-lab="error" data-error-code={evaluateError.code}>{evaluateError.message}</p>
          ) : null}

          <form onSubmit={submitEvaluate} noValidate className="flex flex-col gap-3" data-lab="form">
            <div className="flex flex-col gap-1.5">
              <span className="px-1 text-sm font-medium">{locale.lab.targetTypeLabel}</span>
              <DropdownMenu>
                <DropdownMenuTrigger>
                  <Button type="button" variant="secondary" size="md" className="shape-control control-outline h-11 w-full justify-between gap-2" data-lab-target="trigger">
                    <span className="truncate">{targetTypeLabel(targetType)}</span>
                    <ArrowChevronDown aria-hidden="true" className="size-4 shrink-0" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent side="bottom" align="start" className="shape-card w-56 max-w-[calc(100vw-2rem)]">
                  <DropdownMenuLabel>{locale.lab.targetTypeLabel}</DropdownMenuLabel>
                  <DropdownMenuRadioGroup value={targetType} onValueChange={(value) => setTargetType(value as TargetType)}>
                    {TARGET_TYPES.map((type) => (
                      <DropdownMenuRadioItem key={type} value={type} closeOnSelect textValue={targetTypeLabel(type)}>
                        <span className="min-w-0 flex-1 truncate">{targetTypeLabel(type)}</span>
                      </DropdownMenuRadioItem>
                    ))}
                  </DropdownMenuRadioGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            </div>
            <div className="grid min-w-0 gap-3 sm:grid-cols-2">
              {targetType === "Prompt" || targetType === "Skill" ? (
                <>
                  <Input label={locale.lab.targetNameLabel} type="text" value={targetName} onChange={(value) => setTargetName(value)} className="w-full" classNames={inputClassNames} disabled={evaluateBusy} autoComplete="off" data-lab-field="targetName" />
                  <Input label={locale.lab.targetVersionLabel} type="text" inputMode="numeric" value={targetVersion} onChange={(value) => setTargetVersion(value)} className="w-full" classNames={inputClassNames} disabled={evaluateBusy} autoComplete="off" data-lab-field="targetVersion" />
                </>
              ) : null}
              {targetType === "Proposal" ? (
                <Input label={locale.lab.targetIdLabel} type="text" value={targetId} onChange={(value) => setTargetId(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={evaluateBusy} autoComplete="off" data-lab-field="targetId" />
              ) : null}
              {targetType === "Inline" ? (
                <Input label={locale.lab.inlineContentLabel} type="text" value={inlineContent} onChange={(value) => setInlineContent(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={evaluateBusy} autoComplete="off" data-lab-field="content" />
              ) : null}
              <Input label={locale.lab.fixtureLabel} type="text" value={fixture} onChange={(value) => setFixture(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={evaluateBusy} autoComplete="off" data-lab-field="fixture" />
            </div>
            <div>
              <Button type="submit" variant="primary" size="md" disabled={evaluateBusy} className="shape-control h-11" data-lab-action="evaluate">
                {evaluateBusy ? locale.lab.evaluating : locale.lab.evaluate}
              </Button>
            </div>
          </form>

          {latestRun !== null ? (
            <section className="flex flex-col gap-2 border-t border-border/70 pt-4" data-lab="result" data-status={latestRun.status} data-run-id={latestRun.runId}>
              <h3 className="font-heading text-base">{locale.lab.resultTitle}</h3>
              <p className={`text-sm font-medium ${latestRun.passed ? "text-success" : "text-destructive"}`} data-lab="result-status">
                {latestRun.passed ? locale.lab.passedLabel : locale.lab.failedLabel}
              </p>
              <p className="text-break text-xs text-muted-foreground" data-lab="result-target">
                {latestRun.targetType} · {latestRun.targetName ?? latestRun.targetId ?? "inline"}
                {latestRun.targetVersion ? ` v${latestRun.targetVersion}` : ""}
              </p>
              <ul className="flex flex-col gap-1" data-lab="checks">
                {latestRun.checks.map((check) => (
                  <li key={check.id} className="flex flex-wrap items-baseline gap-2 text-xs" data-lab-check={check.id} data-passed={check.passed ? "true" : "false"}>
                    <span className={check.passed ? "text-success" : "text-destructive"}>{check.passed ? locale.lab.checkPassed : locale.lab.checkFailed}</span>
                    <span className="font-medium">{checkLabel(check.id)}</span>
                    <span className="text-break text-muted-foreground">{check.detail}</span>
                  </li>
                ))}
              </ul>
              <dl className="grid grid-cols-1 gap-1 text-xs">
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">{locale.lab.contentHashLabel}</dt>
                  <dd className="text-break font-mono">{latestRun.contentHash}</dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">{locale.lab.resultHashLabel}</dt>
                  <dd className="text-break font-mono" data-lab="result-hash">{latestRun.resultHash}</dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">{locale.lab.createdAtLabel}</dt>
                  <dd>{formatDateTime(latestRun.createdAt)}</dd>
                </div>
              </dl>
            </section>
          ) : null}

          <section className="flex flex-col gap-2 border-t border-border/70 pt-4" data-lab="runs-section">
            <h3 className="font-heading text-base">{locale.lab.runsTitle}</h3>
            {runsState === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-lab="runs-loading">{locale.lab.runsLoading}</p> : null}
            {runsState === "error" ? (
              <div role="alert" className="flex flex-col items-start gap-2" data-lab="runs-error">
                <p className="text-sm text-destructive">{runsError?.message ?? locale.lab.runsError}</p>
                {runsError?.offline ? <p className="text-xs text-muted-foreground">{locale.lab.runsError}</p> : null}
              </div>
            ) : null}
            {runsState === "ready" && runs.length === 0 ? <p className="text-sm text-muted-foreground" data-lab="runs-empty">{locale.lab.runsEmpty}</p> : null}
            {runs.length > 0 ? (
              <div className="flex flex-col gap-2" data-lab="runs">
                {runs.map((run) => (
                  <article key={run.runId} className="flex min-w-0 flex-col gap-1 border-t border-border/70 pt-2 text-xs first:border-t-0 first:pt-0" data-lab="run" data-lab-run-id={run.runId} data-status={run.status}>
                    <p className="flex flex-wrap items-center gap-2">
                      <span className={run.passed ? "text-success" : "text-destructive"}>{run.passed ? locale.lab.passedLabel : locale.lab.failedLabel}</span>
                      <span className="font-medium">{run.targetType}</span>
                      <span className="text-muted-foreground">{run.targetName ?? run.targetId ?? "inline"}{run.targetVersion ? ` v${run.targetVersion}` : ""}</span>
                      <span className="text-muted-foreground">{formatDateTime(run.createdAt)}</span>
                    </p>
                    <p className="text-break font-mono text-muted-foreground">{run.resultHash}</p>
                  </article>
                ))}
              </div>
            ) : null}
          </section>
        </CardContent>
      </Card>
    </div>
  );
}
