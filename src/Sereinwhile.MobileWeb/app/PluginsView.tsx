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
  changePluginState,
  listPlugins,
  registerPlugin,
  reviewPlugin,
  type PluginRecord,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

const ERROR_TABLE = locale.plugins.errors as unknown as Record<string, string>;
const PLUGIN_ID_PATTERN = /^[a-z0-9][a-z0-9-]{0,63}$/;
const VERSION_PATTERN = /^\d{1,4}\.\d{1,4}\.\d{1,4}(?:[-+][0-9A-Za-z.-]{1,32})?$/;
const CAPABILITY_OPTIONS = new Set([
  "Tool",
  "Sensor",
  "EventProvider",
  "Resource",
  "Channel",
  "UiExtension",
  "BackgroundWorker",
]);
const PERMISSION_PATTERN = /^[a-z][a-z0-9._:-]{0,63}$/;

interface PluginsViewProps {
  layout: ChatLayout;
  scope?: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

type ConfirmAction = "enable" | "disable" | "revoke";

function statusLabel(status: string): string {
  const table = locale.plugins.statuses as unknown as Record<string, string>;
  return table[status] ?? status;
}

function runtimeLabel(runtime: string): string {
  const table = locale.plugins.runtimeValues as unknown as Record<string, string>;
  return table[runtime] ?? runtime;
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
}

function isSafeEntrypoint(value: string): boolean {
  if (value.length === 0 || value.length > 256) return value.length === 0;
  if (!/^[a-z0-9][a-z0-9._/-]{0,255}$/.test(value)) return false;
  if (value.includes("..") || value.includes("//") || value.includes(":")) return false;
  return !/\.(exe|dll|bat|cmd|com|msi|ps1|psm1|sh|bash|zsh|py|js|mjs|cjs|ts|jar|vbs|scr)$/i.test(value);
}

export function PluginsView({
  layout,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: PluginsViewProps) {
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [plugins, setPlugins] = useState<PluginRecord[]>([]);
  const [loadError, setLoadError] = useState<{ message: string; offline: boolean } | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<{ message: string; code: string } | null>(null);
  const [rowBusy, setRowBusy] = useState<string | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [pluginId, setPluginId] = useState("");
  const [version, setVersion] = useState("1.0.0");
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [publisher, setPublisher] = useState("");
  const [protocolVersion, setProtocolVersion] = useState("plugin-v1");
  const [capabilities, setCapabilities] = useState("Tool");
  const [permissions, setPermissions] = useState("read:metadata");
  const [entrypoint, setEntrypoint] = useState("");
  const [license, setLicense] = useState("MIT");
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [confirm, setConfirm] = useState<{ record: PluginRecord; action: ConfirmAction } | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);
  const confirmCancelRef = useRef<HTMLButtonElement | null>(null);

  const loadEpoch = useRef(0);

  useFocusWhenOpen(confirm !== null, confirmCancelRef);
  useEscapeToCancel(confirm !== null, () => {
    if (!confirmBusy) {
      setConfirm(null);
    }
  });
  const confirmTitle =
    confirm === null
      ? ""
      : (confirm.action === "enable"
          ? locale.plugins.enableConfirmTitle
          : confirm.action === "disable"
            ? locale.plugins.disableConfirmTitle
            : locale.plugins.revokeConfirmTitle)
          .replace("{id}", confirm.record.pluginId)
          .replace("{version}", confirm.record.version);

  const load = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++loadEpoch.current;
    setState("loading");
    setLoadError(null);
    try {
      const loaded = await listPlugins(signal);
      if (epoch !== loadEpoch.current || signal?.aborted) return;
      setPlugins(loaded);
      setState("ready");
    } catch (error) {
      if (isAbortError(error) || signal?.aborted || epoch !== loadEpoch.current) return;
      setState("error");
      setLoadError({ message: errorMessageFor(error, ERROR_TABLE, locale.plugins.loadError), offline: errorCode(error) === "Network" });
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [load]);

  const submitRegister = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) return;
    const id = pluginId.trim();
    const ver = version.trim();
    if (!id || !ver || !name.trim() || !description.trim() || !publisher.trim() || !license.trim()) {
      setFormError(locale.plugins.requiredFields);
      return;
    }
    if (!PLUGIN_ID_PATTERN.test(id)) {
      setFormError(locale.plugins.idInvalid);
      return;
    }
    if (!VERSION_PATTERN.test(ver)) {
      setFormError(locale.plugins.versionInvalid);
      return;
    }
    const caps = splitList(capabilities);
    if (caps.length > 16 || caps.some((cap) => !CAPABILITY_OPTIONS.has(cap)) || new Set(caps).size !== caps.length) {
      setFormError(locale.plugins.capabilitiesInvalid);
      return;
    }
    const perms = splitList(permissions);
    if (perms.length > 16 || perms.some((perm) => !PERMISSION_PATTERN.test(perm)) || new Set(perms).size !== perms.length) {
      setFormError(locale.plugins.permissionsInvalid);
      return;
    }
    const entry = entrypoint.trim();
    if (!isSafeEntrypoint(entry)) {
      setFormError(locale.plugins.entrypointInvalid);
      return;
    }
    setFormBusy(true);
    setFormError(null);
    setActionError(null);
    setNotice(null);
    try {
      await registerPlugin({
        pluginId: id,
        version: ver,
        name: name.trim(),
        description: description.trim(),
        publisher: publisher.trim(),
        protocolVersion: protocolVersion.trim(),
        capabilities: caps,
        permissions: perms,
        entrypoint: entry.length > 0 ? entry : null,
        license: license.trim(),
      });
      setNotice(locale.plugins.registeredNotice);
      setFormOpen(false);
      setPluginId("");
      setVersion("1.0.0");
      setName("");
      setDescription("");
      setPublisher("");
      setEntrypoint("");
      await load();
    } catch (error) {
      setFormError(errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown));
    } finally {
      setFormBusy(false);
    }
  };

  const runReview = async (record: PluginRecord, approve: boolean) => {
    const key = `${record.pluginId}@${record.version}`;
    if (rowBusy !== null) return;
    setRowBusy(key);
    setActionError(null);
    setNotice(null);
    try {
      await reviewPlugin(record.pluginId, record.version, approve);
      setNotice(approve ? locale.plugins.reviewedNotice : locale.plugins.rejectedNotice);
      await load();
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
    const { record, action } = confirm;
    try {
      await changePluginState(record.pluginId, record.version, action);
      setNotice(
        action === "enable"
          ? locale.plugins.enabledNotice
          : action === "disable"
            ? locale.plugins.disabledNotice
            : locale.plugins.revokedNotice,
      );
      setConfirm(null);
      await load();
    } catch (error) {
      const code = error instanceof ApiRequestError ? error.code : errorCode(error);
      setActionError({ message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown), code });
    } finally {
      setConfirmBusy(false);
    }
  };

  return (
    <OwnerScopedShell
      layout={layout}
      section="plugins"
      title={locale.plugins.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <div className="flex min-w-0 flex-col gap-4" data-plugins="view">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <p className="min-w-0 flex-1 basis-full text-xs text-muted-foreground sm:basis-auto" data-plugins="no-code-note">
            {locale.plugins.noExecutionNote}
          </p>
          <Button type="button" variant="secondary" size="md" disabled={state === "loading"} onClick={() => void load()} className="shape-control control-outline h-11" data-plugins="refresh">
            {state === "loading" ? locale.plugins.refreshing : locale.plugins.refresh}
          </Button>
        </div>

        {notice !== null ? <p role="status" className="text-sm text-success" data-plugins="notice">{notice}</p> : null}
        {actionError !== null ? (
          <p role="alert" className="text-sm text-destructive" data-plugins="error" data-error-code={actionError.code}>{actionError.message}</p>
        ) : null}

        <Card size={layout === "mobile" ? "compact" : "default"} className="shape-card border-border bg-card" data-plugins="card">
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">{locale.plugins.title}</CardTitle>
            <CardAction>
              <Button type="button" variant="secondary" size="md" disabled={formOpen} onClick={() => { setFormOpen(true); setFormError(null); setActionError(null); }} className="shape-control control-outline h-11" data-plugins="new">
                {locale.plugins.newPlugin}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            {formOpen ? (
              <form onSubmit={submitRegister} noValidate className="flex flex-col gap-3 border-b border-border/70 pb-4" data-plugins="form">
                <h3 className="font-heading text-base">{locale.plugins.formTitle}</h3>
                <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                  <Input label={locale.plugins.pluginIdLabel} type="text" value={pluginId} onChange={(value) => setPluginId(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="pluginId" />
                  <Input label={locale.plugins.versionLabel} type="text" value={version} onChange={(value) => setVersion(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="version" />
                  <Input label={locale.plugins.nameLabel} type="text" value={name} onChange={(value) => setName(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="name" />
                  <Input label={locale.plugins.publisherLabel} type="text" value={publisher} onChange={(value) => setPublisher(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="publisher" />
                  <Input label={locale.plugins.descriptionLabel} type="text" value={description} onChange={(value) => setDescription(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="description" />
                  <Input label={locale.plugins.protocolLabel} type="text" value={protocolVersion} onChange={(value) => setProtocolVersion(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="protocolVersion" />
                  <Input label={locale.plugins.licenseLabel} type="text" value={license} onChange={(value) => setLicense(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="license" />
                  <Input label={locale.plugins.capabilitiesLabel} type="text" value={capabilities} onChange={(value) => setCapabilities(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="capabilities" />
                  <Input label={locale.plugins.permissionsLabel} type="text" value={permissions} onChange={(value) => setPermissions(value)} className="w-full" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="permissions" />
                  <Input label={locale.plugins.entrypointLabel} type="text" value={entrypoint} onChange={(value) => setEntrypoint(value)} className="w-full sm:col-span-2" classNames={inputClassNames} disabled={formBusy} autoComplete="off" data-plugins-field="entrypoint" />
                </div>
                <p className="text-break text-xs text-muted-foreground">{locale.plugins.entrypointHint}</p>
                {formError !== null ? <p role="alert" className="text-sm text-destructive" data-plugins="form-error">{formError}</p> : null}
                <div className="flex flex-wrap gap-2">
                  <Button type="submit" variant="primary" size="md" disabled={formBusy} className="shape-control h-11" data-plugins-action="register">
                    {formBusy ? locale.plugins.registering : locale.plugins.register}
                  </Button>
                  <Button type="button" variant="ghost" size="md" disabled={formBusy} onClick={() => setFormOpen(false)} className="shape-control h-11">
                    {locale.plugins.cancelForm}
                  </Button>
                </div>
              </form>
            ) : null}

            {confirm !== null ? (
              <div className="flex flex-col gap-3 border-l-2 border-warning pl-3" role="alertdialog" aria-label={confirmTitle} data-plugins="confirm" data-confirm-action={confirm.action}>
                <h3 className="font-heading text-base">
                  {confirmTitle}
                </h3>
                <p className="text-break text-sm text-muted-foreground">
                  {confirm.action === "enable"
                    ? locale.plugins.enableConfirmBody
                    : confirm.action === "disable"
                      ? locale.plugins.disableConfirmBody
                      : locale.plugins.revokeConfirmBody}
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button type="button" variant="primary" size="md" disabled={confirmBusy} onClick={() => void confirmMutation()} className="shape-control h-11" data-plugins-action="confirm-submit">
                    {confirmBusy
                      ? confirm.action === "enable" ? locale.plugins.enabling : confirm.action === "disable" ? locale.plugins.disabling : locale.plugins.revoking
                      : confirm.action === "enable" ? locale.plugins.enableConfirmSubmit : confirm.action === "disable" ? locale.plugins.disableConfirmSubmit : locale.plugins.revokeConfirmSubmit}
                  </Button>
                  <Button ref={confirmCancelRef} type="button" variant="ghost" size="md" disabled={confirmBusy} onClick={() => setConfirm(null)} className="shape-control h-11" data-plugins-action="confirm-cancel">
                    {locale.plugins.confirmCancel}
                  </Button>
                </div>
              </div>
            ) : null}

            {state === "loading" ? <p role="status" className="text-sm text-muted-foreground" data-plugins="loading">{locale.plugins.loading}</p> : null}
            {state === "error" ? (
              <div role="alert" className="flex flex-col items-start gap-2 border-l-2 border-destructive pl-3" data-plugins="list-error">
                <p className="text-sm text-destructive">{loadError?.message ?? locale.plugins.loadError}</p>
                {loadError?.offline ? <p className="text-xs text-muted-foreground">{locale.plugins.offline}</p> : null}
                <Button type="button" variant="secondary" size="sm" className="shape-control control-outline h-11" onClick={() => void load()}>{locale.plugins.refresh}</Button>
              </div>
            ) : null}
            {state === "ready" && plugins.length === 0 ? (
              <div className="flex flex-col gap-1" data-plugins="empty">
                <p className="text-sm font-medium">{locale.plugins.emptyTitle}</p>
                <p className="text-sm text-muted-foreground">{locale.plugins.emptyBody}</p>
              </div>
            ) : null}
            {plugins.length > 0 ? (
              <div className="flex flex-col gap-4" data-plugins="list">
                {plugins.map((record) => {
                  const key = `${record.pluginId}@${record.version}`;
                  const busy = rowBusy === key || confirmBusy;
                  return (
                    <article key={key} className="flex min-w-0 flex-col gap-2 border-t border-border/70 pt-3" data-plugins="row" data-plugin-key={key}>
                      <div className="flex min-w-0 flex-wrap items-center gap-2">
                        <span className="font-mono text-sm font-medium" data-plugins-field="pluginId">{record.pluginId}</span>
                        <span className="font-mono text-xs text-muted-foreground" data-plugins-field="version">{record.version}</span>
                        <span className="text-xs" data-plugins-field="status" data-status={record.status}>{statusLabel(record.status)}</span>
                      </div>
                      <p className="text-break text-sm font-medium">{record.name}</p>
                      <p className="text-break text-sm text-muted-foreground">{record.description}</p>
                      <p className="text-break text-xs text-muted-foreground">
                        {locale.plugins.publisherValue.replace("{publisher}", record.publisher)} · {locale.plugins.protocolValue.replace("{protocol}", record.protocolVersion)} · {locale.plugins.licenseValue.replace("{license}", record.license)}
                      </p>
                      <p className="text-break text-xs text-muted-foreground">{locale.plugins.capabilitiesValue.replace("{value}", record.capabilities.length > 0 ? record.capabilities.join(", ") : "—")}</p>
                      <p className="text-break text-xs text-muted-foreground">{locale.plugins.permissionsValue.replace("{value}", record.permissions.length > 0 ? record.permissions.join(", ") : "—")}</p>
                      <p className="text-break text-xs text-muted-foreground">{locale.plugins.entrypointValue.replace("{value}", record.entrypoint ?? locale.plugins.entrypointNone)}</p>
                      <p className="text-break text-xs text-muted-foreground">{locale.plugins.manifestHashLabel}: <span className="font-mono">{record.manifestHash}</span></p>
                      <p className="text-xs text-muted-foreground">
                        {locale.plugins.runtimeLabel}: {runtimeLabel(record.runtimeExecution)} · {locale.plugins.codeLoadedLabel}: {record.codeLoaded ? locale.plugins.codeLoadedTrue : locale.plugins.codeLoadedFalse} · {locale.plugins.revisionLabel.replace("{revision}", String(record.revision))} · {record.reviewedBy ? locale.plugins.reviewedByLabel.replace("{by}", record.reviewedBy) : locale.plugins.reviewedNever} · {formatDateTime(record.updatedAt)}
                      </p>
                      <div className="flex flex-wrap gap-2">
                        {record.status === "Quarantined" ? (
                          <>
                            <Button type="button" variant="primary" size="sm" disabled={busy} onClick={() => void runReview(record, true)} className="shape-control h-11" data-plugins-action="review-approve">{rowBusy === key ? locale.plugins.reviewing : locale.plugins.reviewApprove}</Button>
                            <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => void runReview(record, false)} className="shape-control control-outline h-11" data-plugins-action="review-reject">{locale.plugins.reviewReject}</Button>
                          </>
                        ) : null}
                        {record.status === "Reviewed" || record.status === "Disabled" ? (
                          <Button type="button" variant="primary" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "enable" }); setActionError(null); }} className="shape-control h-11" data-plugins-action="enable">{locale.plugins.enable}</Button>
                        ) : null}
                        {record.status === "Enabled" ? (
                          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "disable" }); setActionError(null); }} className="shape-control control-outline h-11" data-plugins-action="disable">{locale.plugins.disable}</Button>
                        ) : null}
                        {record.status !== "Revoked" ? (
                          <Button type="button" variant="ghost" size="sm" disabled={busy} onClick={() => { setConfirm({ record, action: "revoke" }); setActionError(null); }} className="shape-control h-11" data-plugins-action="revoke">{locale.plugins.revoke}</Button>
                        ) : null}
                      </div>
                    </article>
                  );
                })}
              </div>
            ) : null}
          </CardContent>
        </Card>
      </div>
    </OwnerScopedShell>
  );
}
