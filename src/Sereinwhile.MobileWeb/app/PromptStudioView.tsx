import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardAction,
  CardContent,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import {
  ApiRequestError,
  activatePromptVersion,
  createPromptVersion,
  diffPromptVersions,
  getPromptVersion,
  listPromptTemplates,
  listPromptVersions,
  reviewPromptVersion,
  rollbackPrompt,
  type ChatAgent,
  type PromptDiff,
  type PromptTemplate,
  type PromptVersion,
  type PromptVersionSummary,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

const ERROR_TABLE = locale.prompts.errors as unknown as Record<string, string>;
const NAME_PATTERN = /^[a-z0-9][a-z0-9._-]{0,63}$/;

interface PromptStudioViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

type ConfirmAction = "activate" | "rollback";

function statusLabel(status: string): string {
  const table = locale.prompts.statuses as unknown as Record<string, string>;
  return table[status] ?? status;
}

export function PromptStudioView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: PromptStudioViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="prompts"
      title={locale.prompts.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => <PromptStudioPanel key={agent.agentId} agent={agent} layout={layout} />}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function PromptStudioPanel({ agent, layout }: { agent: ChatAgent; layout: ChatLayout }) {
  const agentId = agent.agentId;
  const [templatesState, setTemplatesState] = useState<"loading" | "ready" | "error">("loading");
  const [templates, setTemplates] = useState<PromptTemplate[]>([]);
  const [templatesError, setTemplatesError] = useState<string | null>(null);

  const [versionsState, setVersionsState] = useState<"loading" | "ready" | "error">("loading");
  const [versions, setVersions] = useState<PromptVersionSummary[]>([]);
  const [versionsError, setVersionsError] = useState<{ message: string; offline: boolean } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<{ message: string; code: string } | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [nameInput, setNameInput] = useState("");
  const [contentInput, setContentInput] = useState("");
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [rowBusy, setRowBusy] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<{
    name: string;
    version: number;
    action: ConfirmAction;
  } | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const [detailKey, setDetailKey] = useState<string | null>(null);
  const [detailState, setDetailState] = useState<"idle" | "loading" | "ready" | "error">("idle");
  const [detail, setDetail] = useState<PromptVersion | null>(null);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [diffState, setDiffState] = useState<"idle" | "loading" | "ready" | "error">("idle");
  const [diff, setDiff] = useState<PromptDiff | null>(null);

  const versionsEpoch = useRef(0);
  const templatesEpoch = useRef(0);
  const detailEpoch = useRef(0);
  const confirmCancelRef = useRef<HTMLButtonElement | null>(null);

  useFocusWhenOpen(confirm !== null, confirmCancelRef);
  useEscapeToCancel(confirm !== null, () => {
    if (!confirmBusy) {
      setConfirm(null);
    }
  });

  const loadTemplates = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++templatesEpoch.current;
    setTemplatesState("loading");
    setTemplatesError(null);
    try {
      const loaded = await listPromptTemplates(agentId, signal);
      if (epoch !== templatesEpoch.current || signal?.aborted) return;
      setTemplates(loaded);
      setTemplatesState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== templatesEpoch.current) return;
      setTemplatesState("error");
      setTemplatesError(errorMessageFor(error, ERROR_TABLE, locale.prompts.templatesError));
    }
  }, [agentId]);

  const loadVersions = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++versionsEpoch.current;
    setVersionsState("loading");
    setVersionsError(null);
    try {
      const loaded = await listPromptVersions(agentId, undefined, signal);
      if (epoch !== versionsEpoch.current || signal?.aborted) return;
      setVersions(loaded);
      setVersionsState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== versionsEpoch.current) return;
      setVersionsState("error");
      setVersionsError({ message: errorMessageFor(error, ERROR_TABLE, locale.prompts.versionsError), offline: errorCode(error) === "Network" });
    }
  }, [agentId]);

  useEffect(() => {
    const controller = new AbortController();
    void loadTemplates(controller.signal);
    void loadVersions(controller.signal);
    return () => controller.abort();
  }, [loadTemplates, loadVersions]);

  const refreshAll = () => {
    void loadTemplates();
    void loadVersions();
  };

  const submitCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) return;
    const name = nameInput.trim();
    if (!NAME_PATTERN.test(name)) {
      setFormError(locale.prompts.nameInvalid);
      return;
    }
    if (contentInput.trim().length === 0 || contentInput.length > 4000) {
      setFormError(locale.prompts.contentRequired);
      return;
    }
    setFormBusy(true);
    setFormError(null);
    setActionError(null);
    setNotice(null);
    try {
      const created = await createPromptVersion(agentId, name, contentInput);
      setNotice(locale.prompts.createdNotice);
      setFormOpen(false);
      setNameInput("");
      setContentInput("");
      await loadVersions();
      void openDetail(created.name, created.version);
    } catch (error) {
      setFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const runReview = async (name: string, version: number) => {
    if (rowBusy !== null) return;
    setRowBusy(`${name}@${version}`);
    setActionError(null);
    setNotice(null);
    try {
      await reviewPromptVersion(agentId, name, version);
      setNotice(locale.prompts.reviewedNotice);
      await loadVersions();
      if (detailKey === `${name}@${version}`) {
        void openDetail(name, version);
      }
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setActionError({ message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown), code });
    } finally {
      setRowBusy(null);
    }
  };

  const confirmMutation = async () => {
    if (!confirm || confirmBusy) return;
    setConfirmBusy(true);
    setActionError(null);
    setNotice(null);
    try {
      if (confirm.action === "activate") {
        await activatePromptVersion(agentId, confirm.name, confirm.version);
        setNotice(locale.prompts.activatedNotice);
      } else {
        await rollbackPrompt(agentId, confirm.name, confirm.version);
        setNotice(locale.prompts.rolledBackNotice);
      }
      setConfirm(null);
      await loadVersions();
      if (detailKey !== null) {
        const [name, versionText] = detailKey.split("@");
        void openDetail(name, Number(versionText));
      }
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setActionError({ message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown), code });
    } finally {
      setConfirmBusy(false);
    }
  };

  const openDetail = async (name: string, version: number) => {
    const epoch = ++detailEpoch.current;
    const key = `${name}@${version}`;
    setDetailKey(key);
    setDetailState("loading");
    setDetailError(null);
    setDetail(null);
    setDiff(null);
    setDiffState("idle");
    try {
      const loaded = await getPromptVersion(agentId, name, version);
      if (epoch !== detailEpoch.current) return;
      setDetail(loaded);
      setDetailState("ready");
      if (version > 1) {
        setDiffState("loading");
        try {
          const loadedDiff = await diffPromptVersions(agentId, name, version - 1, version);
          if (epoch !== detailEpoch.current) return;
          setDiff(loadedDiff);
          setDiffState("ready");
        } catch (error) {
          if (isAbortError(error) || epoch !== detailEpoch.current) return;
          setDiffState("error");
        }
      }
    } catch (error) {
      if (isAbortError(error) || epoch !== detailEpoch.current) return;
      setDetailState("error");
      setDetailError(errorMessageFor(error, ERROR_TABLE, locale.prompts.detailError));
    }
  };

  const closeDetail = () => {
    detailEpoch.current += 1;
    setDetailKey(null);
    setDetailState("idle");
    setDetail(null);
    setDetailError(null);
    setDiff(null);
    setDiffState("idle");
  };

  return (
    <div className="flex min-w-0 flex-col gap-4" data-prompts="view">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="min-w-0 flex-1 basis-full text-xs text-muted-foreground sm:basis-auto" data-prompts="no-apply-note">
          {locale.prompts.noApplyNote}
        </p>
        <Button type="button" variant="secondary" size="md" disabled={versionsState === "loading"} onClick={refreshAll} className="shape-control control-outline h-11" data-prompts="refresh">
          {versionsState === "loading" ? locale.prompts.refreshing : locale.prompts.refresh}
        </Button>
      </div>

      {notice !== null ? (
        <p role="status" className="text-sm text-success" data-prompts="notice">{notice}</p>
      ) : null}
      {actionError !== null ? (
        <p role="alert" className="text-sm text-destructive" data-prompts="error" data-error-code={actionError.code}>
          {actionError.message}
        </p>
      ) : null}

      <Card size={layout === "mobile" ? "compact" : "default"} className="shape-card border-border bg-card" data-prompts="templates-card">
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.prompts.templatesTitle}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-2">
          {templatesState === "loading" ? (
            <p role="status" className="text-sm text-muted-foreground" data-prompts="templates-loading">{locale.prompts.templatesLoading}</p>
          ) : null}
          {templatesState === "error" ? (
            <p role="alert" className="text-sm text-destructive" data-prompts="templates-error">{templatesError ?? locale.prompts.templatesError}</p>
          ) : null}
          {templatesState === "ready" && templates.length === 0 ? (
            <p className="text-sm text-muted-foreground" data-prompts="templates-empty">{locale.prompts.templatesEmpty}</p>
          ) : null}
          {templatesState === "ready" && templates.length > 0 ? (
            <div className="flex flex-col gap-2" data-prompts="templates">
              {templates.map((template) => (
                <div key={template.id} className="flex min-w-0 flex-col gap-0.5 border-t border-border/70 pt-2 first:border-t-0 first:pt-0" data-prompts="template" data-template-id={template.id}>
                  <p className="flex flex-wrap items-center gap-2 text-sm font-medium">
                    <span className="font-mono text-xs">{template.id}</span>
                    <span className="text-xs text-muted-foreground">{locale.prompts.templateVersion.replace("{version}", template.version)}</span>
                  </p>
                  <p className="text-break text-xs text-muted-foreground">
                    {template.variables.length > 0
                      ? locale.prompts.templateVariables.replace("{variables}", template.variables.join(", "))
                      : locale.prompts.templateVariablesNone}
                  </p>
                </div>
              ))}
            </div>
          ) : null}
        </CardContent>
      </Card>

      <Card size={layout === "mobile" ? "compact" : "default"} className="shape-card border-border bg-card" data-prompts="versions-card">
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">{locale.prompts.versionsTitle}</CardTitle>
          <CardAction>
            <Button type="button" variant="secondary" size="md" disabled={formOpen} onClick={() => { setFormOpen(true); setFormError(null); setActionError(null); }} className="shape-control control-outline h-11" data-prompts="new">
              {locale.prompts.newPrompt}
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          {formOpen ? (
            <form onSubmit={submitCreate} noValidate className="flex flex-col gap-3 border-b border-border/70 pb-4" data-prompts="form">
              <h3 className="font-heading text-base">{locale.prompts.newPrompt}</h3>
              <Input label={locale.prompts.nameLabel} type="text" value={nameInput} onChange={(value) => setNameInput(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-prompts-field="name" />
              <p className="text-xs text-muted-foreground">{locale.prompts.nameHint}</p>
              <Input label={locale.prompts.contentLabel} type="text" value={contentInput} onChange={(value) => setContentInput(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-prompts-field="content" />
              <p className="text-break text-xs text-muted-foreground">{locale.prompts.contentHint}</p>
              {formError !== null ? <p role="alert" className="text-sm text-destructive" data-prompts="form-error">{formError}</p> : null}
              <div className="flex flex-wrap gap-2">
                <Button type="submit" variant="primary" size="md" disabled={formBusy} className="shape-control h-11" data-prompts-action="create">
                  {formBusy ? locale.prompts.creating : locale.prompts.create}
                </Button>
                <Button type="button" variant="ghost" size="md" disabled={formBusy} onClick={() => setFormOpen(false)} className="shape-control h-11">
                  {locale.prompts.cancelForm}
                </Button>
              </div>
            </form>
          ) : null}

          {confirm !== null ? (
            <div className="flex flex-col gap-3 border-l-2 border-warning pl-3" role="alertdialog" aria-label={confirm.action === "activate" ? locale.prompts.activateConfirmTitle.replace("{name}", confirm.name).replace("{version}", String(confirm.version)) : locale.prompts.rollbackConfirmTitle.replace("{name}", confirm.name).replace("{version}", String(confirm.version))} data-prompts="confirm" data-confirm-action={confirm.action}>
              <h3 className="font-heading text-base">
                {confirm.action === "activate"
                  ? locale.prompts.activateConfirmTitle.replace("{name}", confirm.name).replace("{version}", String(confirm.version))
                  : locale.prompts.rollbackConfirmTitle.replace("{name}", confirm.name).replace("{version}", String(confirm.version))}
              </h3>
              <p className="text-break text-sm text-muted-foreground">
                {confirm.action === "activate" ? locale.prompts.activateConfirmBody : locale.prompts.rollbackConfirmBody.replace("{version}", String(confirm.version))}
              </p>
              <div className="flex flex-wrap gap-2">
                <Button type="button" variant="primary" size="md" disabled={confirmBusy} onClick={() => void confirmMutation()} className="shape-control h-11" data-prompts-action="confirm-submit">
                  {confirmBusy
                    ? confirm.action === "activate" ? locale.prompts.activating : locale.prompts.rollingBack
                    : confirm.action === "activate" ? locale.prompts.activateConfirmSubmit : locale.prompts.rollbackConfirmSubmit}
                </Button>
                <Button ref={confirmCancelRef} type="button" variant="ghost" size="md" disabled={confirmBusy} onClick={() => setConfirm(null)} className="shape-control h-11" data-prompts-action="confirm-cancel">
                  {locale.prompts.confirmCancel}
                </Button>
              </div>
            </div>
          ) : null}

          {versionsState === "loading" ? (
            <p role="status" className="text-sm text-muted-foreground" data-prompts="loading">{locale.prompts.versionsLoading}</p>
          ) : null}
          {versionsState === "error" ? (
            <div role="alert" className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3" data-prompts="versions-error">
              <p className="text-sm text-destructive">{versionsError?.message ?? locale.prompts.versionsError}</p>
              {versionsError?.offline ? <p className="text-xs text-muted-foreground">{locale.prompts.offline}</p> : null}
              <Button type="button" variant="secondary" size="sm" className="shape-control control-outline h-11" onClick={() => void loadVersions()}>{locale.prompts.refresh}</Button>
            </div>
          ) : null}
          {versionsState === "ready" && versions.length === 0 ? (
            <div className="flex flex-col gap-1" data-prompts="empty">
              <p className="text-sm font-medium">{locale.prompts.noPromptsTitle}</p>
              <p className="text-sm text-muted-foreground">{locale.prompts.noPromptsBody}</p>
            </div>
          ) : null}
          {versions.length > 0 ? (
            <div className="flex flex-col gap-3" data-prompts="list">
              {versions.map((row) => {
                const rowKey = `${row.name}@${row.version}`;
                const busy = rowBusy === rowKey || confirmBusy;
                return (
                  <article key={rowKey} className="flex min-w-0 flex-col gap-2 border-t border-border/70 pt-3" data-prompts="row" data-prompt-key={rowKey}>
                    <div className="flex min-w-0 flex-wrap items-center gap-2">
                      <span className="font-mono text-sm font-medium" data-prompts-field="name">{row.name}</span>
                      <span className="text-xs text-muted-foreground" data-prompts-field="version">{locale.prompts.versionShort.replace("{version}", String(row.version))}</span>
                      <span className="text-xs" data-prompts-field="status" data-status={row.status}>{statusLabel(row.status)}</span>
                    </div>
                    <p className="text-break text-xs text-muted-foreground">
                      <span>{locale.prompts.hashLabel}: {row.contentHash}</span>
                    </p>
                    <p className="text-xs text-muted-foreground">
                      {row.reviewedBy ? locale.prompts.reviewedByLabel.replace("{by}", row.reviewedBy) : locale.prompts.reviewedNever}
                      {row.activatedAt ? ` · ${locale.prompts.activatedValue.replace("{date}", formatDateTime(row.activatedAt))}` : ""}
                    </p>
                    <div className="flex flex-wrap gap-2">
                      <Button type="button" variant="ghost" size="sm" disabled={busy} onClick={() => detailKey === rowKey ? closeDetail() : void openDetail(row.name, row.version)} className="shape-control h-11" data-prompts-action="view">
                        {detailKey === rowKey ? locale.prompts.hideContent : locale.prompts.viewContent}
                      </Button>
                      {row.status === "Draft" ? (
                        <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => void runReview(row.name, row.version)} className="shape-control control-outline h-11" data-prompts-action="review">
                          {rowBusy === rowKey ? locale.prompts.reviewing : locale.prompts.review}
                        </Button>
                      ) : null}
                      {row.status === "Reviewed" ? (
                        <Button type="button" variant="primary" size="sm" disabled={busy} onClick={() => { setConfirm({ name: row.name, version: row.version, action: "activate" }); setActionError(null); }} className="shape-control h-11" data-prompts-action="activate">
                          {locale.prompts.activate}
                        </Button>
                      ) : null}
                      {row.status !== "Draft" ? (
                        <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => { setConfirm({ name: row.name, version: row.version, action: "rollback" }); setActionError(null); }} className="shape-control control-outline h-11" data-prompts-action="rollback">
                          {locale.prompts.rollback}
                        </Button>
                      ) : null}
                    </div>
                  </article>
                );
              })}
            </div>
          ) : null}

          {detailKey !== null ? (
            <section className="flex flex-col gap-3 border-t border-border/70 pt-4" data-prompts="detail" data-detail-key={detailKey}>
              <h3 className="font-heading text-base">
                {detail ? locale.prompts.detailTitle.replace("{version}", String(detail.version)) : locale.prompts.detailTitle.replace("{version}", detailKey.split("@")[1] ?? "")}
              </h3>
              {detailState === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-prompts="detail-loading">{locale.prompts.detailLoading}</p> : null}
              {detailState === "error" ? <p role="alert" className="text-sm text-destructive" data-prompts="detail-error">{detailError ?? locale.prompts.detailError}</p> : null}
              {detailState === "ready" && detail !== null ? (
                <>
                  <p className="text-break whitespace-pre-wrap text-sm" data-prompts-field="content-value">{detail.content}</p>
                  <p className="text-xs text-muted-foreground">{locale.prompts.createdByLabel.replace("{by}", detail.createdBy)} · {locale.prompts.reviewedByLabel.replace("{by}", detail.reviewedBy ?? locale.prompts.reviewedNever)}</p>
                  {diffState === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-prompts="diff-loading">{locale.prompts.diffLoading}</p> : null}
                  {diffState === "error" ? <p role="alert" className="text-sm text-destructive" data-prompts="diff-error">{locale.prompts.diffError}</p> : null}
                  {diffState === "ready" && diff !== null ? (
                    <div className="flex flex-col gap-1" data-prompts="diff">
                      <p className="text-xs font-medium">{locale.prompts.diffTitle.replace("{from}", String(diff.fromVersion)).replace("{to}", String(diff.toVersion))}</p>
                      <div className="flex flex-col gap-0.5 font-mono text-xs">
                        {diff.lines.map((line, index) => (
                          <p key={`${index}-${line.kind}`} className="text-break whitespace-pre-wrap" data-diff-kind={line.kind}>
                            {line.kind === "add" ? "+ " : line.kind === "remove" ? "- " : "  "}{line.text}
                          </p>
                        ))}
                      </div>
                    </div>
                  ) : null}
                </>
              ) : null}
            </section>
          ) : null}
        </CardContent>
      </Card>
    </div>
  );
}
