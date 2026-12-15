import { useRef, useState, type FormEvent } from "react";
import { Key, Lock } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import {
  ApiRequestError,
  completeSetup,
  createFirstAgent,
  getSetupStatus,
  type AuthSession,
  type SetupStatus,
} from "./api";
import { errorMessageFor } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { locale } from "./i18n";
import type { ChatLayout } from "./RealChatApp";

type Step = "access" | "provider" | "agent" | "complete";
type FinishKind = "pending" | "existing" | "created" | "skipped";

interface SetupWizardProps {
  layout: ChatLayout;
  status: SetupStatus;
  onOpenWorkspace: (auth: AuthSession, status: SetupStatus) => Promise<void>;
  onGoToSignIn: () => void;
}

const controlCharacters = /[\u0000-\u001F\u007F]/;

function validCredential(value: string): boolean {
  return (
    value.length >= 12 &&
    value.length <= 256 &&
    value.trim() === value &&
    !controlCharacters.test(value)
  );
}

function errorTable(): Record<string, string> {
  return locale.setup.access.errors as unknown as Record<string, string>;
}

export function SetupWizard({
  layout,
  status,
  onOpenWorkspace,
  onGoToSignIn,
}: SetupWizardProps) {
  const [step, setStep] = useState<Step>("access");
  const [currentStatus, setCurrentStatus] = useState<SetupStatus>(status);
  const [auth, setAuth] = useState<AuthSession | null>(null);
  const [finishKind, setFinishKind] = useState<FinishKind>("pending");
  const [created, setCreated] = useState<{
    name: string;
    budget: number;
  } | null>(null);

  const [code, setCode] = useState("");
  const [credential, setCredential] = useState("");
  const [confirm, setConfirm] = useState("");
  const [codeError, setCodeError] = useState<string | undefined>(undefined);
  const [credentialError, setCredentialError] = useState<string | undefined>(
    undefined,
  );
  const [confirmError, setConfirmError] = useState<string | undefined>(
    undefined,
  );
  const [accessError, setAccessError] = useState<{
    message: string;
    showSignIn: boolean;
  } | null>(null);
  const [accessBusy, setAccessBusy] = useState(false);

  const [name, setName] = useState("Lvy Ma");
  const [budget, setBudget] = useState("100000");
  const [nameError, setNameError] = useState<string | undefined>(undefined);
  const [budgetError, setBudgetError] = useState<string | undefined>(undefined);
  const [agentError, setAgentError] = useState<string | null>(null);
  const [agentBusy, setAgentBusy] = useState(false);
  const [opening, setOpening] = useState(false);
  const [completeError, setCompleteError] = useState<string | null>(null);

  const codeRef = useRef<HTMLInputElement | null>(null);
  const credentialRef = useRef<HTMLInputElement | null>(null);
  const confirmRef = useRef<HTMLInputElement | null>(null);
  const nameRef = useRef<HTMLInputElement | null>(null);
  const budgetRef = useRef<HTMLInputElement | null>(null);

  const canCreateFirst =
    currentStatus.provider.ready &&
    !currentStatus.existingWorkspace &&
    !currentStatus.existingAgents;
  const steps: ReadonlyArray<{ id: Step; label: string }> =
    canCreateFirst || step === "agent" || finishKind === "created" || finishKind === "skipped"
      ? [
          { id: "access", label: locale.setup.steps.access },
          { id: "provider", label: locale.setup.steps.provider },
          { id: "agent", label: locale.setup.steps.agent },
        ]
      : [
          { id: "access", label: locale.setup.steps.access },
          { id: "provider", label: locale.setup.steps.provider },
          { id: "complete", label: locale.setup.steps.complete },
        ];
  const activeStep = step === "complete" ? steps[steps.length - 1].id : step;
  const activeIndex = steps.findIndex((item) => item.id === activeStep);

  const submitAccess = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (accessBusy) {
      return;
    }
    const nextCodeError =
      code.trim().length === 0 ? locale.setup.access.errors.codeRequired : undefined;
    const nextCredentialError = validCredential(credential)
      ? undefined
      : locale.setup.access.errors.credentialInvalid;
    const nextConfirmError =
      confirm === credential ? undefined : locale.setup.access.errors.confirmMismatch;
    setCodeError(nextCodeError);
    setCredentialError(nextCredentialError);
    setConfirmError(nextConfirmError);
    setAccessError(null);
    if (nextCodeError !== undefined) {
      codeRef.current?.focus();
      return;
    }
    if (nextCredentialError !== undefined) {
      credentialRef.current?.focus();
      return;
    }
    if (nextConfirmError !== undefined) {
      confirmRef.current?.focus();
      return;
    }

    setAccessBusy(true);
    try {
      const session = await completeSetup(code.trim(), credential);
      const latest = await getSetupStatus().catch(() => null);
      setCurrentStatus(
        latest === null
          ? { ...currentStatus, setupRequired: false, ownerConfigured: true }
          : { ...latest, setupRequired: false, ownerConfigured: true },
      );
      setAuth(session);
      setCode("");
      setCredential("");
      setConfirm("");
      setCodeError(undefined);
      setCredentialError(undefined);
      setConfirmError(undefined);
      setStep("provider");
    } catch (error) {
      const codeValue =
        error instanceof ApiRequestError ? error.code : "Unknown";
      setAccessError({
        message: errorMessageFor(error, errorTable(), locale.setup.access.errors.Unknown),
        showSignIn: codeValue === "SetupAlreadyCompleted",
      });
    } finally {
      setAccessBusy(false);
    }
  };

  const continueFromProvider = () => {
    if (canCreateFirst) {
      setStep("agent");
      return;
    }
    setFinishKind(currentStatus.existingWorkspace ? "existing" : "pending");
    setStep("complete");
  };

  const submitAgent = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (agentBusy) {
      return;
    }
    const trimmedName = name.trim();
    const nextNameError =
      trimmedName.length === 0
        ? locale.setup.agent.errors.nameRequired
        : trimmedName.length > 128 || controlCharacters.test(trimmedName)
          ? locale.setup.agent.errors.nameInvalid
          : undefined;
    const budgetText = budget.trim();
    const budgetValue = /^\d+$/.test(budgetText) ? Number(budgetText) : Number.NaN;
    const nextBudgetError =
      Number.isSafeInteger(budgetValue) && budgetValue >= 0 && budgetValue <= 1_000_000_000_000
        ? undefined
        : locale.setup.agent.errors.budgetInvalid;
    setNameError(nextNameError);
    setBudgetError(nextBudgetError);
    setAgentError(null);
    if (nextNameError !== undefined) {
      nameRef.current?.focus();
      return;
    }
    if (nextBudgetError !== undefined) {
      budgetRef.current?.focus();
      return;
    }

    setAgentBusy(true);
    try {
      const firstAgent = await createFirstAgent(trimmedName, budgetValue);
      const latest = await getSetupStatus().catch(() => null);
      setCurrentStatus(
        latest === null
          ? {
              ...currentStatus,
              existingWorkspace: true,
              existingAgents: true,
            }
          : latest,
      );
      setCreated({
        name: firstAgent.name,
        budget: firstAgent.budgetLimitUnits,
      });
      setFinishKind("created");
      setStep("complete");
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "ExistingWorkspace") {
        const latest = await getSetupStatus().catch(() => null);
        setCurrentStatus(
          latest === null
            ? {
                ...currentStatus,
                existingWorkspace: true,
                existingAgents: true,
              }
            : latest,
        );
        setFinishKind("existing");
        setStep("complete");
        return;
      }
      if (error instanceof ApiRequestError && error.code === "ProviderNotReady") {
        const latest = await getSetupStatus().catch(() => null);
        if (latest !== null) {
          setCurrentStatus(latest);
        }
      }
      setAgentError(
        errorMessageFor(
          error,
          locale.setup.agent.errors as unknown as Record<string, string>,
          locale.setup.agent.errors.Unknown,
        ),
      );
    } finally {
      setAgentBusy(false);
    }
  };

  const skipAgent = () => {
    setCreated(null);
    setFinishKind("skipped");
    setAgentError(null);
    setStep("complete");
  };

  const openWorkspace = async () => {
    if (auth === null || opening) {
      return;
    }
    setOpening(true);
    setCompleteError(null);
    try {
      await onOpenWorkspace(auth, currentStatus);
    } catch {
      setCompleteError(locale.setup.access.errors.Unknown);
      setOpening(false);
    }
  };

  const providerGuidance =
    (locale.setup.provider.guidance as unknown as Record<string, string>)[
      currentStatus.provider.guidanceKey
    ] ?? locale.setup.provider.guidance.provider_not_configured;
  const providerFlags: ReadonlyArray<{
    key: string;
    label: string;
    value: boolean;
  }> = [
    {
      key: "configured",
      label: locale.setup.provider.configured,
      value: currentStatus.provider.configured,
    },
    {
      key: "routeValid",
      label: locale.setup.provider.routeValid,
      value: currentStatus.provider.routeValid,
    },
    {
      key: "secretAvailable",
      label: locale.setup.provider.secretAvailable,
      value: currentStatus.provider.secretAvailable,
    },
    {
      key: "ready",
      label: locale.setup.provider.ready,
      value: currentStatus.provider.ready,
    },
  ];

  const cardSize = layout === "mobile" ? "compact" : "default";

  return (
    <div
      className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell={layout}
      data-setup="wizard"
      data-setup-step={step}
    >
      <header className="workstation-header flex min-h-14 shrink-0 items-center border-b px-4 pt-[var(--safe-top)] sm:px-6">
        <h1 className="min-w-0 flex-1 truncate font-heading text-lg tracking-tight sm:text-xl">
          {locale.setup.heading}
        </h1>
      </header>

      <main className="scroll-region flex-1 px-3 py-4 sm:px-6 sm:py-6">
        <div className="mx-auto flex w-full max-w-[760px] flex-col gap-4 pb-[max(1rem,var(--safe-bottom))] sm:gap-5">
          <ol
            aria-label={locale.setup.progressLabel}
            className="flex flex-wrap items-center gap-x-4 gap-y-1.5 px-1 text-xs sm:text-sm"
            data-setup="progress"
          >
            {steps.map((item, index) => {
              const current = item.id === activeStep;
              const done = index < activeIndex;
              return (
                <li
                  key={item.id}
                  aria-current={current ? "step" : undefined}
                  data-step-id={item.id}
                  data-step-state={current ? "current" : done ? "done" : "upcoming"}
                  className={
                    current
                      ? "font-medium text-foreground"
                      : done
                        ? "text-muted-foreground"
                        : "text-muted-foreground/80"
                  }
                >
                  <span aria-hidden="true">{index + 1}.</span>{" "}
                  <span>{item.label}</span>
                </li>
              );
            })}
          </ol>

          {step === "access" ? (
            <Card
              size={cardSize}
              className="view-reveal shape-surface border-border bg-card"
              data-setup-panel="access"
            >
              <form
                className="flex flex-col gap-5"
                onSubmit={submitAccess}
                noValidate
                aria-busy={accessBusy}
              >
                <CardHeader>
                  <CardTitle as="h2" className="font-heading text-xl">
                    {locale.setup.access.title}
                  </CardTitle>
                  <CardDescription className="text-break">
                    {locale.setup.access.help}
                  </CardDescription>
                </CardHeader>
                <CardContent className="flex flex-col gap-4">
                  <Input
                    ref={codeRef}
                    label={locale.setup.access.codeLabel}
                    value={code}
                    onChange={(value) => {
                      setCode(value);
                      setCodeError(undefined);
                      setAccessError(null);
                    }}
                    leftIcon={<Key />}
                    error={codeError}
                    reserveErrorLine
                    disabled={accessBusy}
                    autoComplete="off"
                    spellCheck={false}
                    classNames={inputClassNames}
                    data-setup-field="code"
                  />
                  <div className="flex flex-col gap-1">
                    <Input
                      ref={credentialRef}
                      label={locale.setup.access.credentialLabel}
                      type="password"
                      value={credential}
                      onChange={(value) => {
                        setCredential(value);
                        setCredentialError(undefined);
                        setConfirmError(undefined);
                        setAccessError(null);
                      }}
                      leftIcon={<Lock />}
                      error={credentialError}
                      reserveErrorLine
                      disabled={accessBusy}
                      autoComplete="new-password"
                      classNames={inputClassNames}
                      data-setup-field="credential"
                    />
                    <p className="px-1 text-xs text-muted-foreground">
                      {locale.setup.access.credentialHelp}
                    </p>
                  </div>
                  <Input
                    ref={confirmRef}
                    label={locale.setup.access.confirmLabel}
                    type="password"
                    value={confirm}
                    onChange={(value) => {
                      setConfirm(value);
                      setConfirmError(undefined);
                      setAccessError(null);
                    }}
                    leftIcon={<Lock />}
                    error={confirmError}
                    reserveErrorLine
                    disabled={accessBusy}
                    autoComplete="new-password"
                    classNames={inputClassNames}
                    data-setup-field="confirm"
                  />
                  {accessError !== null ? (
                    <div
                      role="alert"
                      className="flex flex-col gap-3 border-l-2 border-destructive pl-3"
                      data-setup="error"
                    >
                      <p className="text-sm text-destructive">{accessError.message}</p>
                      {accessError.showSignIn ? (
                        <Button
                          type="button"
                          variant="secondary"
                          size="md"
                          className="shape-control control-outline h-11 self-start"
                          onClick={onGoToSignIn}
                        >
                          {locale.setup.access.goToSignIn}
                        </Button>
                      ) : null}
                    </div>
                  ) : null}
                </CardContent>
                <CardFooter className="flex-col-reverse items-stretch sm:flex-row sm:items-center sm:justify-end">
                  <Button
                    type="submit"
                    variant="primary"
                    size="lg"
                    disabled={accessBusy}
                    className="shape-control w-full sm:w-auto"
                    data-setup-action="access-continue"
                  >
                    {accessBusy
                      ? locale.setup.access.submitting
                      : locale.setup.access.submit}
                  </Button>
                </CardFooter>
              </form>
            </Card>
          ) : null}

          {step === "provider" ? (
            <Card
              size={cardSize}
              className="view-reveal shape-surface border-border bg-card"
              data-setup-panel="provider"
              data-provider-ready={String(currentStatus.provider.ready)}
            >
              <CardHeader>
                <CardTitle as="h2" className="font-heading text-xl">
                  {locale.setup.provider.title}
                </CardTitle>
              </CardHeader>
              <CardContent className="flex flex-col gap-4">
                <dl className="flex flex-col">
                  {providerFlags.map((flag) => (
                    <div
                      key={flag.key}
                      className="flex items-center justify-between gap-4 border-b border-border/70 py-2.5 last:border-b-0"
                      data-provider-flag={flag.key}
                      data-value={String(flag.value)}
                    >
                      <dt className="min-w-0 text-sm text-muted-foreground">
                        {flag.label}
                      </dt>
                      <dd
                        className={
                          flag.value
                            ? "shrink-0 text-sm font-medium text-success"
                            : "shrink-0 text-sm font-medium text-warning"
                        }
                      >
                        {flag.value
                          ? locale.setup.provider.yes
                          : locale.setup.provider.no}
                      </dd>
                    </div>
                  ))}
                  <div className="flex items-center justify-between gap-4 border-b border-border/70 py-2.5">
                    <dt className="text-sm text-muted-foreground">
                      {locale.setup.provider.provider}
                    </dt>
                    <dd className="min-w-0 text-right text-sm font-medium text-break">
                      {currentStatus.provider.provider ?? locale.setup.provider.notAvailable}
                    </dd>
                  </div>
                  <div className="flex items-center justify-between gap-4 py-2.5">
                    <dt className="text-sm text-muted-foreground">
                      {locale.setup.provider.model}
                    </dt>
                    <dd className="min-w-0 text-right text-sm font-medium text-break">
                      {currentStatus.provider.model ?? locale.setup.provider.notAvailable}
                    </dd>
                  </div>
                </dl>
                <section className="flex flex-col gap-2 border-t border-border pt-4">
                  <h3 className="font-heading text-base">
                    {locale.setup.provider.guidanceTitle}
                  </h3>
                  <p className="text-sm text-muted-foreground text-break">
                    {providerGuidance}
                  </p>
                  <p className="text-break font-mono text-xs leading-5 text-muted-foreground">
                    {locale.setup.provider.env}
                  </p>
                  {!currentStatus.provider.ready ? (
                    <p className="text-sm text-warning" data-setup="provider-pending-note">
                      {locale.setup.provider.pendingNote}
                    </p>
                  ) : null}
                </section>
              </CardContent>
              <CardFooter className="justify-end">
                <Button
                  type="button"
                  variant="primary"
                  size="lg"
                  className="shape-control w-full sm:w-auto"
                  onClick={continueFromProvider}
                  data-setup-action="provider-continue"
                >
                  {locale.setup.provider.continue}
                </Button>
              </CardFooter>
            </Card>
          ) : null}

          {step === "agent" ? (
            <Card
              size={cardSize}
              className="view-reveal shape-surface border-border bg-card"
              data-setup-panel="agent"
            >
              <form
                className="flex flex-col gap-5"
                onSubmit={submitAgent}
                noValidate
                aria-busy={agentBusy}
              >
                <CardHeader>
                  <CardTitle as="h2" className="font-heading text-xl">
                    {locale.setup.agent.title}
                  </CardTitle>
                  <CardDescription>{locale.setup.agent.description}</CardDescription>
                </CardHeader>
                <CardContent className="flex flex-col gap-4">
                  <Input
                    ref={nameRef}
                    label={locale.setup.agent.nameLabel}
                    value={name}
                    onChange={(value) => {
                      setName(value);
                      setNameError(undefined);
                      setAgentError(null);
                    }}
                    error={nameError}
                    reserveErrorLine
                    disabled={agentBusy}
                    maxLength={128}
                    autoComplete="off"
                    classNames={inputClassNames}
                    data-setup-field="agent-name"
                  />
                  <div className="flex flex-col gap-1">
                    <Input
                      ref={budgetRef}
                      label={locale.setup.agent.budgetLabel}
                      value={budget}
                      onChange={(value) => {
                        setBudget(value);
                        setBudgetError(undefined);
                        setAgentError(null);
                      }}
                      error={budgetError}
                      reserveErrorLine
                      disabled={agentBusy}
                      inputMode="numeric"
                      autoComplete="off"
                      classNames={inputClassNames}
                      data-setup-field="agent-budget"
                    />
                    <p className="px-1 text-xs text-muted-foreground">
                      {locale.setup.agent.budgetHelp}
                    </p>
                  </div>
                  <p className="text-break text-sm text-muted-foreground">
                    {locale.setup.agent.grantNote}
                  </p>
                  {agentError !== null ? (
                    <div
                      role="alert"
                      className="border-l-2 border-destructive pl-3"
                      data-setup="error"
                    >
                      <p className="text-sm text-destructive">{agentError}</p>
                    </div>
                  ) : null}
                </CardContent>
                <CardFooter className="flex-col-reverse items-stretch sm:flex-row sm:items-center sm:justify-end">
                  <Button
                    type="button"
                    variant="secondary"
                    size="lg"
                    disabled={agentBusy}
                    onClick={skipAgent}
                    className="shape-control control-outline w-full sm:w-auto"
                    data-setup-action="agent-skip"
                  >
                    {locale.setup.agent.skip}
                  </Button>
                  <Button
                    type="submit"
                    variant="primary"
                    size="lg"
                    disabled={agentBusy}
                    className="shape-control w-full sm:w-auto"
                    data-setup-action="agent-create"
                  >
                    {agentBusy
                      ? locale.setup.agent.creating
                      : locale.setup.agent.create}
                  </Button>
                </CardFooter>
              </form>
            </Card>
          ) : null}

          {step === "complete" ? (
            <Card
              size={cardSize}
              className="view-reveal shape-surface border-border bg-card"
              data-setup-panel="complete"
              data-finish-kind={finishKind}
            >
              <CardHeader>
                <CardTitle as="h2" className="font-heading text-xl">
                  {finishKind === "existing"
                    ? locale.setup.existing.title
                    : finishKind === "pending"
                      ? locale.setup.complete.pendingTitle
                      : locale.setup.complete.title}
                </CardTitle>
              </CardHeader>
              <CardContent className="flex flex-col gap-3">
                <p className="text-sm text-muted-foreground text-break">
                  {finishKind === "existing"
                    ? locale.setup.existing.body
                    : finishKind === "pending"
                      ? locale.setup.complete.pendingBody
                      : finishKind === "created" && created !== null
                        ? locale.setup.complete.created
                            .replace("{name}", created.name)
                            .replace("{budget}", String(created.budget))
                        : locale.setup.complete.skipped}
                </p>
                {finishKind === "existing" && !currentStatus.provider.ready ? (
                  <p className="text-sm text-warning">
                    {locale.setup.provider.pendingNote}
                  </p>
                ) : null}
                {completeError !== null ? (
                  <p role="alert" className="text-sm text-destructive">
                    {completeError}
                  </p>
                ) : null}
              </CardContent>
              <CardFooter className="justify-end">
                <Button
                  type="button"
                  variant="primary"
                  size="lg"
                  disabled={opening}
                  onClick={() => {
                    void openWorkspace();
                  }}
                  className="shape-control w-full sm:w-auto"
                  data-setup-action="open-workspace"
                >
                  {opening
                    ? locale.setup.complete.opening
                    : finishKind === "existing"
                      ? locale.setup.existing.open
                      : locale.setup.complete.open}
                </Button>
              </CardFooter>
            </Card>
          ) : null}
        </div>
      </main>
    </div>
  );
}
