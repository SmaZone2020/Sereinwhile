import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardAction,
  CardContent,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import { Switch } from "@/components/motion/switch";
import {
  getCommunicationPolicy,
  listLocalNotifications,
  markLocalNotificationRead,
  updateCommunicationPolicy,
  type ChatAgent,
  type CommunicationPolicy,
  type LocalNotification,
  type UpdateCommunicationPolicyInput,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

const ERROR_TABLE = locale.communication.errors as unknown as Record<string, string>;

interface Draft {
  proactiveEnabled: boolean;
  timeZone: string;
  quietStart: string;
  quietEnd: string;
  dailyLimit: string;
  minimumIntervalMinutes: string;
  minimumValue: string;
  allowedChannels: string;
  mutedTopics: string;
}

type DraftField = Exclude<keyof Draft, "proactiveEnabled">;

function draftFromPolicy(policy: CommunicationPolicy): Draft {
  return {
    proactiveEnabled: policy.proactiveEnabled,
    timeZone: policy.timeZone,
    quietStart: policy.quietStart ?? "",
    quietEnd: policy.quietEnd ?? "",
    dailyLimit: String(policy.dailyLimit),
    minimumIntervalMinutes: String(policy.minimumIntervalMinutes),
    minimumValue: String(policy.minimumValue),
    allowedChannels: policy.allowedChannels.join(", "),
    mutedTopics: policy.mutedTopics.join(", "),
  };
}

function sameDraft(left: Draft, right: Draft): boolean {
  return (
    left.proactiveEnabled === right.proactiveEnabled &&
    left.timeZone === right.timeZone &&
    left.quietStart === right.quietStart &&
    left.quietEnd === right.quietEnd &&
    left.dailyLimit === right.dailyLimit &&
    left.minimumIntervalMinutes === right.minimumIntervalMinutes &&
    left.minimumValue === right.minimumValue &&
    left.allowedChannels === right.allowedChannels &&
    left.mutedTopics === right.mutedTopics
  );
}

function kindLabel(kind: string): string {
  const table = locale.inbox.kinds as Record<string, string>;
  return table[kind] ?? kind;
}

function statusLabel(status: string): string {
  const table = locale.inbox.statuses as Record<string, string>;
  return table[status] ?? status;
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
}

function parseTime(value: string): boolean {
  return /^([01]\d|2[0-3]):[0-5]\d$/.test(value);
}

export function CommunicationPanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;
  const confirmTitleId = useId();

  const [policyState, setPolicyState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [policy, setPolicy] = useState<CommunicationPolicy | null>(null);
  const [policyError, setPolicyError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<DraftField, string>>>(
    {},
  );
  const [saving, setSaving] = useState(false);
  const [pendingSave, setPendingSave] = useState<UpdateCommunicationPolicyInput | null>(
    null,
  );
  const [saveError, setSaveError] = useState<{
    message: string;
    code: string;
  } | null>(null);
  const [saveNotice, setSaveNotice] = useState<string | null>(null);

  const [notificationsState, setNotificationsState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [notifications, setNotifications] = useState<LocalNotification[]>([]);
  const [notificationsError, setNotificationsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [readingId, setReadingId] = useState<string | null>(null);
  const [notificationError, setNotificationError] = useState<{
    notificationId: string;
    message: string;
  } | null>(null);
  const [notificationNotice, setNotificationNotice] = useState<string | null>(null);

  const policyEpoch = useRef(0);
  const notificationsEpoch = useRef(0);
  const timeZoneRef = useRef<HTMLInputElement | null>(null);
  const quietStartRef = useRef<HTMLInputElement | null>(null);
  const dailyLimitRef = useRef<HTMLInputElement | null>(null);
  const intervalRef = useRef<HTMLInputElement | null>(null);
  const valueRef = useRef<HTMLInputElement | null>(null);
  const channelsRef = useRef<HTMLInputElement | null>(null);
  const mutedRef = useRef<HTMLInputElement | null>(null);
  const policyCancelRef = useRef<HTMLButtonElement | null>(null);

  useFocusWhenOpen(pendingSave !== null, policyCancelRef);
  useEscapeToCancel(pendingSave !== null, () => {
    if (!saving) {
      setPendingSave(null);
    }
  });

  const loadPolicy = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++policyEpoch.current;
      setPolicyState("loading");
      setPolicyError(null);
      setPendingSave(null);
      setSaveError(null);
      try {
        const loaded = await getCommunicationPolicy(agentId, signal);
        if (epoch !== policyEpoch.current || signal?.aborted) {
          return;
        }
        setPolicy(loaded);
        setDraft(draftFromPolicy(loaded));
        setFieldErrors({});
        setPolicyState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== policyEpoch.current
        ) {
          return;
        }
        setPolicyState("error");
        setPolicyError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.communication.loadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadNotifications = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++notificationsEpoch.current;
      setNotificationsState("loading");
      setNotificationsError(null);
      setNotificationError(null);
      try {
        const loaded = await listLocalNotifications(agentId, 50, signal);
        if (epoch !== notificationsEpoch.current || signal?.aborted) {
          return;
        }
        setNotifications(loaded);
        setNotificationsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== notificationsEpoch.current
        ) {
          return;
        }
        setNotificationsState("error");
        setNotificationsError({
          message: errorMessageFor(
            error,
            ERROR_TABLE,
            locale.communication.notificationsLoadError,
          ),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadPolicy(controller.signal);
    void loadNotifications(controller.signal);
    return () => {
      policyEpoch.current += 1;
      notificationsEpoch.current += 1;
      controller.abort();
    };
  }, [loadPolicy, loadNotifications]);

  const setField = (field: DraftField, value: string) => {
    setDraft((current) =>
      current === null ? current : { ...current, [field]: value },
    );
    setFieldErrors((current) => ({ ...current, [field]: undefined }));
    setSaveError(null);
    setSaveNotice(null);
    setPendingSave(null);
  };

  const reviewPolicy = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (policy === null || draft === null || saving) {
      return;
    }
    const errors: Partial<Record<DraftField, string>> = {};
    const timeZone = draft.timeZone.trim();
    if (timeZone.length === 0 || timeZone.length > 128) {
      errors.timeZone = locale.communication.timeZoneInvalid;
    }
    const quietStart = draft.quietStart.trim();
    const quietEnd = draft.quietEnd.trim();
    let quietStartValue: string | null = null;
    let quietEndValue: string | null = null;
    if (quietStart.length > 0 || quietEnd.length > 0) {
      if (
        quietStart.length === 0 ||
        quietEnd.length === 0 ||
        !parseTime(quietStart) ||
        !parseTime(quietEnd) ||
        quietStart === quietEnd
      ) {
        errors.quietStart = locale.communication.quietInvalid;
      } else {
        quietStartValue = quietStart;
        quietEndValue = quietEnd;
      }
    }

    const dailyLimit = /^\d+$/.test(draft.dailyLimit.trim())
      ? Number(draft.dailyLimit.trim())
      : Number.NaN;
    if (!Number.isInteger(dailyLimit) || dailyLimit < 0 || dailyLimit > 100) {
      errors.dailyLimit = locale.communication.dailyLimitInvalid;
    }
    const interval = /^\d+$/.test(draft.minimumIntervalMinutes.trim())
      ? Number(draft.minimumIntervalMinutes.trim())
      : Number.NaN;
    if (!Number.isInteger(interval) || interval < 0 || interval > 10_080) {
      errors.minimumIntervalMinutes = locale.communication.intervalInvalid;
    }
    const valueText = draft.minimumValue.trim();
    const minimumValue = valueText.length > 0 ? Number(valueText) : Number.NaN;
    if (!Number.isFinite(minimumValue) || minimumValue < 0 || minimumValue > 1) {
      errors.minimumValue = locale.communication.valueInvalid;
    }
    const supported = policy.supportedChannels;
    const channels = splitList(draft.allowedChannels);
    if (
      channels.length < 1 ||
      channels.length > 16 ||
      channels.some((channel) => !supported.includes(channel)) ||
      new Set(channels).size !== channels.length
    ) {
      errors.allowedChannels = locale.communication.channelsInvalid;
    }
    const muted = splitList(draft.mutedTopics);
    if (
      muted.length > 64 ||
      muted.some(
        (topic) =>
          topic.length > 256 ||
          Array.from(topic).some((character) => character.charCodeAt(0) < 32),
      )
    ) {
      errors.mutedTopics = locale.communication.mutedInvalid;
    }

    setFieldErrors(errors);
    setSaveError(null);
    setSaveNotice(null);
    setPendingSave(null);
    if (errors.timeZone !== undefined) {
      timeZoneRef.current?.focus();
      return;
    }
    if (errors.quietStart !== undefined) {
      quietStartRef.current?.focus();
      return;
    }
    if (errors.dailyLimit !== undefined) {
      dailyLimitRef.current?.focus();
      return;
    }
    if (errors.minimumIntervalMinutes !== undefined) {
      intervalRef.current?.focus();
      return;
    }
    if (errors.minimumValue !== undefined) {
      valueRef.current?.focus();
      return;
    }
    if (errors.allowedChannels !== undefined) {
      channelsRef.current?.focus();
      return;
    }
    if (errors.mutedTopics !== undefined) {
      mutedRef.current?.focus();
      return;
    }

    setPendingSave({
      expectedVersion: policy.version,
      proactiveEnabled: draft.proactiveEnabled,
      timeZone,
      quietStart: quietStartValue,
      quietEnd: quietEndValue,
      dailyLimit,
      minimumIntervalMinutes: interval,
      minimumValue,
      allowedChannels: channels,
      mutedTopics: muted,
    });
  };

  const confirmPolicy = async () => {
    if (pendingSave === null || saving) {
      return;
    }
    setSaving(true);
    setSaveError(null);
    setSaveNotice(null);
    try {
      const updated = await updateCommunicationPolicy(agentId, pendingSave);
      setPolicy(updated);
      setDraft(draftFromPolicy(updated));
      setPendingSave(null);
      setFieldErrors({});
      setSaveNotice(locale.communication.savedNotice);
    } catch (error) {
      if (isAbortError(error)) {
        return;
      }
      setSaveError({
        code: errorCode(error),
        message: errorMessageFor(
          error,
          ERROR_TABLE,
          ERROR_TABLE.Unknown,
        ),
      });
    } finally {
      setSaving(false);
    }
  };

  const refreshNotifications = () => {
    if (notificationsState === "loading") {
      return;
    }
    setNotificationNotice(null);
    void loadNotifications();
  };

  const markRead = async (item: LocalNotification) => {
    if (readingId !== null || item.status === "Read") {
      return;
    }
    setReadingId(item.notificationId);
    setNotificationError(null);
    setNotificationNotice(null);
    try {
      const updated = await markLocalNotificationRead(agentId, item.notificationId);
      setNotifications((current) =>
        current.map((entry) =>
          entry.notificationId === updated.notificationId ? updated : entry,
        ),
      );
      setNotificationNotice(locale.communication.markedReadNotice);
    } catch (error) {
      setNotificationError({
        notificationId: item.notificationId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setReadingId(null);
    }
  };

  const dirty =
    policy !== null && draft !== null && !sameDraft(draft, draftFromPolicy(policy));

  return (
    <div className="flex min-w-0 flex-col gap-4" data-communication="panel">
      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-communication="policy"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.communication.title}
          </CardTitle>
          <CardAction>
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={policyState === "loading" || saving}
              onClick={() => {
                void loadPolicy();
              }}
              className="shape-control control-outline h-11"
              data-communication-action="refresh-policy"
            >
              {policyState === "loading"
                ? locale.inbox.refreshing
                : locale.inbox.refresh}
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <div className="flex flex-col gap-1">
            <p className="text-break text-sm text-muted-foreground">
              {locale.communication.defaultOffNote}
            </p>
            <p className="text-break text-xs text-muted-foreground">
              {locale.communication.unsupportedChannelsNote}
            </p>
          </div>

          {policyState === "loading" ? (
            <p
              role="status"
              className="text-sm text-muted-foreground"
              data-communication="policy-loading"
            >
              {locale.communication.loading}
            </p>
          ) : null}

          {policyState === "error" ? (
            <div
              role="alert"
              className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
              data-communication="policy-error"
              data-error-kind={policyError?.offline ? "network" : "http"}
            >
              <p className="text-sm text-destructive">
                {policyError?.message ?? locale.communication.loadError}
              </p>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="shape-control control-outline h-11"
                onClick={() => {
                  void loadPolicy();
                }}
                data-communication-action="retry-policy"
              >
                {locale.boot.retry}
              </Button>
            </div>
          ) : null}

          {policyState === "ready" && policy !== null && draft !== null ? (
            <form onSubmit={reviewPolicy} noValidate className="flex flex-col gap-3">
              <div
                className="flex min-w-0 flex-col gap-1.5 border-b border-border/70 pb-3"
                data-communication-control="proactive"
                data-communication-checked={String(draft.proactiveEnabled)}
              >
                <Switch
                  checked={draft.proactiveEnabled}
                  disabled={saving}
                  onCheckedChange={(checked) => {
                    setDraft((current) =>
                      current === null
                        ? current
                        : { ...current, proactiveEnabled: checked },
                    );
                    setPendingSave(null);
                    setSaveError(null);
                    setSaveNotice(null);
                  }}
                  label={locale.communication.proactiveLabel}
                />
                <p className="text-break text-xs text-muted-foreground">
                  {draft.proactiveEnabled
                    ? locale.communication.proactiveOnNote
                    : locale.communication.proactiveOffNote}
                </p>
              </div>

              <Input
                ref={timeZoneRef}
                label={locale.communication.timeZoneLabel}
                value={draft.timeZone}
                onChange={(value) => setField("timeZone", value)}
                error={fieldErrors.timeZone}
                reserveErrorLine
                disabled={saving}
                autoComplete="off"
                classNames={inputClassNames}
                data-communication-field="time-zone"
              />
              <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                <Input
                  ref={quietStartRef}
                  label={locale.communication.quietStartLabel}
                  placeholder="22:00"
                  value={draft.quietStart}
                  onChange={(value) => setField("quietStart", value)}
                  error={fieldErrors.quietStart}
                  reserveErrorLine
                  disabled={saving}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-communication-field="quiet-start"
                />
                <Input
                  label={locale.communication.quietEndLabel}
                  placeholder="07:00"
                  value={draft.quietEnd}
                  onChange={(value) => setField("quietEnd", value)}
                  error={fieldErrors.quietEnd}
                  reserveErrorLine
                  disabled={saving}
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-communication-field="quiet-end"
                />
              </div>
              <div className="grid min-w-0 gap-3 sm:grid-cols-2">
                <Input
                  ref={dailyLimitRef}
                  label={locale.communication.dailyLimitLabel}
                  value={draft.dailyLimit}
                  onChange={(value) => setField("dailyLimit", value)}
                  error={fieldErrors.dailyLimit}
                  reserveErrorLine
                  disabled={saving}
                  inputMode="numeric"
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-communication-field="daily-limit"
                />
                <Input
                  ref={intervalRef}
                  label={locale.communication.minimumIntervalLabel}
                  value={draft.minimumIntervalMinutes}
                  onChange={(value) => setField("minimumIntervalMinutes", value)}
                  error={fieldErrors.minimumIntervalMinutes}
                  reserveErrorLine
                  disabled={saving}
                  inputMode="numeric"
                  autoComplete="off"
                  classNames={inputClassNames}
                  data-communication-field="minimum-interval"
                />
              </div>
              <Input
                ref={valueRef}
                label={locale.communication.minimumValueLabel}
                value={draft.minimumValue}
                onChange={(value) => setField("minimumValue", value)}
                error={fieldErrors.minimumValue}
                reserveErrorLine
                disabled={saving}
                inputMode="decimal"
                autoComplete="off"
                classNames={inputClassNames}
                data-communication-field="minimum-value"
              />
              <Input
                ref={channelsRef}
                label={locale.communication.allowedChannelsLabel}
                value={draft.allowedChannels}
                onChange={(value) => setField("allowedChannels", value)}
                error={fieldErrors.allowedChannels}
                reserveErrorLine
                disabled={saving}
                autoComplete="off"
                classNames={inputClassNames}
                data-communication-field="allowed-channels"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.communication.allowedChannelsHint}
              </p>
              <Input
                ref={mutedRef}
                label={locale.communication.mutedTopicsLabel}
                value={draft.mutedTopics}
                onChange={(value) => setField("mutedTopics", value)}
                error={fieldErrors.mutedTopics}
                reserveErrorLine
                disabled={saving}
                autoComplete="off"
                classNames={inputClassNames}
                data-communication-field="muted-topics"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.communication.mutedTopicsHint}
              </p>

              {pendingSave !== null ? (
                <section
                  role="alertdialog"
                  aria-labelledby={confirmTitleId}
                  className="flex flex-col gap-3 border-l-2 border-warning pl-3"
                  data-communication="confirm"
                >
                  <h3 id={confirmTitleId} className="text-break text-sm font-medium">
                    {locale.communication.confirmTitle}
                  </h3>
                  <p className="text-break text-sm text-muted-foreground">
                    {locale.communication.confirmBody}
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      type="button"
                      variant="primary"
                      size="md"
                      disabled={saving}
                      onClick={() => {
                        void confirmPolicy();
                      }}
                      className="shape-control h-11"
                      data-communication-action="confirm-policy"
                    >
                      {saving
                        ? locale.communication.saving
                        : locale.communication.confirmSave}
                    </Button>
                    <Button
                      ref={policyCancelRef}
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={saving}
                      onClick={() => setPendingSave(null)}
                      className="shape-control control-outline h-11"
                      data-communication-action="cancel-policy"
                    >
                      {locale.communication.cancel}
                    </Button>
                  </div>
                </section>
              ) : null}

              {saveNotice !== null ? (
                <p
                  role="status"
                  className="text-break text-sm text-success"
                  data-communication="policy-notice"
                >
                  {saveNotice}
                </p>
              ) : null}
              {saveError !== null ? (
                <p
                  role="alert"
                  className="text-break text-sm text-destructive"
                  data-communication="policy-save-error"
                  data-error-code={saveError.code}
                >
                  {saveError.message}
                </p>
              ) : null}

              <div className="flex flex-wrap items-center gap-3 border-t border-border pt-4">
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={!dirty || saving}
                  className="shape-control h-11"
                  data-communication-action="review-policy"
                >
                  {locale.communication.save}
                </Button>
                <span
                  className="text-break text-xs text-muted-foreground"
                  data-communication="policy-version"
                >
                  {locale.communication.version.replace(
                    "{version}",
                    String(policy.version),
                  )}
                  {policy.updatedAt != null && policy.updatedAt.length > 0
                    ? ` · ${formatDateTime(policy.updatedAt)}`
                    : ""}
                </span>
                {dirty && !saving ? (
                  <span
                    className="text-break text-xs text-warning"
                    data-communication="policy-dirty"
                  >
                    {locale.communication.dirty}
                  </span>
                ) : null}
              </div>
            </form>
          ) : null}
        </CardContent>
      </Card>

      <Card
        size={layout === "mobile" ? "compact" : "default"}
        className="shape-card border-border bg-card"
        data-communication="notifications"
      >
        <CardHeader>
          <CardTitle as="h2" className="font-heading text-lg">
            {locale.communication.notificationsTitle}
          </CardTitle>
          <CardAction>
            <Button
              type="button"
              variant="secondary"
              size="md"
              disabled={notificationsState === "loading"}
              onClick={refreshNotifications}
              className="shape-control control-outline h-11"
              data-communication-action="refresh-notifications"
            >
              {notificationsState === "loading"
                ? locale.communication.notificationsRefreshing
                : locale.communication.notificationsRefresh}
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          {notificationNotice !== null ? (
            <p
              role="status"
              className="text-sm text-success"
              data-communication="notification-notice"
            >
              {notificationNotice}
            </p>
          ) : null}
          {notificationsState === "loading" ? (
            <p
              role="status"
              className="text-sm text-muted-foreground"
              data-communication="notifications-loading"
            >
              {locale.communication.notificationsLoading}
            </p>
          ) : null}
          {notificationsState === "error" ? (
            <div
              role="alert"
              className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
              data-communication="notifications-error"
              data-error-kind={notificationsError?.offline ? "network" : "http"}
            >
              <p className="text-sm text-destructive">
                {notificationsError?.message ??
                  locale.communication.notificationsLoadError}
              </p>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="shape-control control-outline h-11"
                onClick={refreshNotifications}
                data-communication-action="retry-notifications"
              >
                {locale.boot.retry}
              </Button>
            </div>
          ) : null}
          {notificationsState === "ready" && notifications.length === 0 ? (
            <div className="flex flex-col gap-1 py-1" data-communication="notifications-empty">
              <p className="text-sm font-medium">
                {locale.communication.notificationsEmptyTitle}
              </p>
              <p className="text-sm text-muted-foreground">
                {locale.communication.notificationsEmptyBody}
              </p>
            </div>
          ) : null}
          {notificationsState === "ready" && notifications.length > 0 ? (
            <div className="flex flex-col gap-2">
              <p
                role="status"
                className="text-xs text-muted-foreground"
                data-communication="notifications-summary"
              >
                {locale.communication.notificationsSummary.replace(
                  "{count}",
                  String(notifications.length),
                )}
              </p>
              <ul className="flex flex-col" data-communication="notification-list">
                {notifications.map((item) => {
                  const busy = readingId === item.notificationId;
                  const error =
                    notificationError?.notificationId === item.notificationId
                      ? notificationError.message
                      : null;
                  const receipt = item.receipt;
                  return (
                    <li
                      key={item.notificationId}
                      className="flex flex-col gap-2 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-communication-notification
                      data-notification-id={item.notificationId}
                      data-notification-status={item.status}
                    >
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
                        <span>{kindLabel(item.kind)}</span>
                        <span data-communication-notification-field="status">
                          {statusLabel(item.status)}
                        </span>
                        <span data-communication-notification-field="channel">
                          {item.channel}
                        </span>
                      </div>
                      <span
                        className="text-break text-sm font-medium"
                        data-communication-notification-field="title"
                      >
                        {item.title}
                      </span>
                      <p
                        className="text-break text-sm text-muted-foreground"
                        data-communication-notification-field="body"
                      >
                        {item.body}
                      </p>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.communication.createdLabel}
                          </dt>
                          <dd className="text-break">{formatDateTime(item.createdAt)}</dd>
                        </div>
                        {item.topic != null && item.topic.length > 0 ? (
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.communication.topicLabel}
                            </dt>
                            <dd className="text-break">{item.topic}</dd>
                          </div>
                        ) : null}
                        {item.readAt != null && item.readAt.length > 0 ? (
                          <div className="flex min-w-0 flex-col gap-0.5">
                            <dt className="text-muted-foreground">
                              {locale.communication.readLabel}
                            </dt>
                            <dd className="text-break">{formatDateTime(item.readAt)}</dd>
                          </div>
                        ) : null}
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.communication.evidenceLabel}
                          </dt>
                          <dd className="text-break">{item.evidenceRefs.join(", ")}</dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.communication.receiptLabel}
                          </dt>
                          <dd className="text-break">
                            <span className="block">
                              {locale.communication.receiptMeta
                                .replace("{channel}", receipt.channel)
                                .replace("{policyVersion}", receipt.policyVersion)
                                .replace("{status}", statusLabel(receipt.status))}
                            </span>
                            <span className="block text-muted-foreground">
                              {locale.communication.receiptDetail
                                .replace("{attempts}", String(receipt.attempts))
                                .replace("{at}", formatDateTime(receipt.at))
                                .replace(
                                  "{reason}",
                                  receipt.reason != null && receipt.reason.length > 0
                                    ? locale.communication.receiptReason.replace(
                                        "{reason}",
                                        receipt.reason,
                                      )
                                    : "",
                                )}
                            </span>
                          </dd>
                        </div>
                      </dl>
                      {error !== null ? (
                        <p role="alert" className="text-sm text-destructive">
                          {error}
                        </p>
                      ) : null}
                      {item.status === "Delivered" ? (
                        <div>
                          <Button
                            type="button"
                            variant="secondary"
                            size="md"
                            disabled={readingId !== null}
                            onClick={() => {
                              void markRead(item);
                            }}
                            className="shape-control control-outline h-11"
                            data-communication-action="mark-read"
                            data-notification-id={item.notificationId}
                          >
                            {busy
                              ? locale.communication.markingRead
                              : locale.communication.markRead}
                          </Button>
                        </div>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            </div>
          ) : null}
        </CardContent>
      </Card>
    </div>
  );
}
