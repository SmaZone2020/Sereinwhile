import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import {
  getPersona,
  listProfileFacts,
  setPersona as setPersonaRequest,
  setProfileFact,
  type ChatAgent,
  type Persona,
  type ProfileFact,
  type SetPersonaInput,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";

const ERROR_TABLE = locale.profile.errors as unknown as Record<string, string>;
const DISALLOWED_CONTROL = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F]/;

interface PersonaFormState {
  name: string;
  tone: string;
  instructions: string[];
}

const EMPTY_PERSONA_FORM: PersonaFormState = {
  name: "Lvy Ma",
  tone: "",
  instructions: [""],
};

interface ProfileViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

export function ProfileView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: ProfileViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="profile"
      title={locale.profile.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <ProfilePanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function ProfilePanel({ agent, layout }: { agent: ChatAgent; layout: ChatLayout }) {
  const agentId = agent.agentId;
  const [personaState, setPersonaState] = useState<"loading" | "ready" | "error">("loading");
  const [persona, setPersona] = useState<Persona | null>(null);
  const [personaError, setPersonaError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [personaForm, setPersonaForm] = useState<PersonaFormState>(EMPTY_PERSONA_FORM);
  const [personaErrors, setPersonaErrors] = useState<{
    name?: string;
    tone?: string;
  }>({});
  const [instructionErrors, setInstructionErrors] = useState<Record<number, string>>({});
  const [personaFormError, setPersonaFormError] = useState<string | null>(null);
  const [personaNotice, setPersonaNotice] = useState<string | null>(null);
  const [personaBusy, setPersonaBusy] = useState(false);

  const [factsState, setFactsState] = useState<"loading" | "ready" | "error">("loading");
  const [facts, setFacts] = useState<ProfileFact[]>([]);
  const [factsError, setFactsError] = useState<{
    message: string;
    offline: boolean;
  } | null>(null);
  const [factForm, setFactForm] = useState({
    key: "",
    value: "",
    source: "owner",
  });
  const [factErrors, setFactErrors] = useState<{
    key?: string;
    value?: string;
    source?: string;
  }>({});
  const [factFormError, setFactFormError] = useState<string | null>(null);
  const [factNotice, setFactNotice] = useState<string | null>(null);
  const [factBusy, setFactBusy] = useState(false);

  const personaEpoch = useRef(0);
  const factsEpoch = useRef(0);
  const personaNameRef = useRef<HTMLInputElement | null>(null);
  const personaToneRef = useRef<HTMLInputElement | null>(null);
  const instructionRefs = useRef<Array<HTMLInputElement | null>>([]);
  const factKeyRef = useRef<HTMLInputElement | null>(null);
  const factValueRef = useRef<HTMLInputElement | null>(null);
  const factSourceRef = useRef<HTMLInputElement | null>(null);

  const now = Date.now();
  const activeCapabilities = Array.from(
    new Set(
      agent.grants
        .filter(
          (grant) =>
            !grant.revoked && new Date(grant.expiresAt).getTime() > now,
        )
        .map((grant) => grant.capability),
    ),
  ).sort((left, right) => left.localeCompare(right));
  const activeCapabilitySet = new Set(activeCapabilities);
  const requestedPermissions = persona?.requestedPermissions ?? [];
  const keptPermissions = requestedPermissions.filter((permission) =>
    activeCapabilitySet.has(permission),
  );
  const removedPermissions = requestedPermissions.filter(
    (permission) => !activeCapabilitySet.has(permission),
  );

  const resetPersonaForm = useCallback((loaded: Persona | null) => {
    setPersonaForm(
      loaded === null
        ? {
            name: EMPTY_PERSONA_FORM.name,
            tone: EMPTY_PERSONA_FORM.tone,
            instructions: [...EMPTY_PERSONA_FORM.instructions],
          }
        : {
            name: loaded.name,
            tone: loaded.tone,
            instructions: [...loaded.instructions],
          },
    );
    setPersonaErrors({});
    setInstructionErrors({});
    setPersonaFormError(null);
  }, []);

  const loadPersona = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++personaEpoch.current;
      setPersonaState("loading");
      setPersonaError(null);
      try {
        const loaded = await getPersona(agentId, signal);
        if (epoch !== personaEpoch.current || signal?.aborted) {
          return;
        }
        setPersona(loaded);
        resetPersonaForm(loaded);
        setPersonaNotice(null);
        setPersonaState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== personaEpoch.current
        ) {
          return;
        }
        setPersonaState("error");
        setPersonaError({
          message: errorMessageFor(error, ERROR_TABLE, locale.profile.loadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId, resetPersonaForm],
  );

  const loadFacts = useCallback(
    async (signal?: AbortSignal): Promise<void> => {
      const epoch = ++factsEpoch.current;
      setFactsState("loading");
      setFactsError(null);
      try {
        const loaded = await listProfileFacts(agentId, signal);
        if (epoch !== factsEpoch.current || signal?.aborted) {
          return;
        }
        setFacts(loaded);
        setFactsState("ready");
      } catch (error) {
        if (
          isAbortError(error) ||
          signal?.aborted ||
          epoch !== factsEpoch.current
        ) {
          return;
        }
        setFactsState("error");
        setFactsError({
          message: errorMessageFor(error, ERROR_TABLE, locale.profile.factsError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadPersona(controller.signal);
    void loadFacts(controller.signal);
    return () => {
      personaEpoch.current += 1;
      factsEpoch.current += 1;
      controller.abort();
    };
  }, [loadPersona, loadFacts]);

  const refreshAll = () => {
    if (personaState === "loading" || factsState === "loading") {
      return;
    }
    setPersonaNotice(null);
    setFactNotice(null);
    void loadPersona();
    void loadFacts();
  };

  const updateInstruction = (index: number, value: string) => {
    setPersonaForm((current) => ({
      ...current,
      instructions: current.instructions.map((item, itemIndex) =>
        itemIndex === index ? value : item,
      ),
    }));
    setInstructionErrors((current) => {
      const next = { ...current };
      delete next[index];
      return next;
    });
    setPersonaFormError(null);
    setPersonaNotice(null);
  };

  const addInstruction = () => {
    if (personaForm.instructions.length >= 32) {
      return;
    }
    const nextIndex = personaForm.instructions.length;
    setPersonaForm((current) => ({
      ...current,
      instructions: [...current.instructions, ""],
    }));
    setPersonaFormError(null);
    setPersonaNotice(null);
    requestAnimationFrame(() => {
      instructionRefs.current[nextIndex]?.focus();
    });
  };

  const removeInstruction = (index: number) => {
    setPersonaForm((current) => ({
      ...current,
      instructions: current.instructions.filter(
        (_, itemIndex) => itemIndex !== index,
      ),
    }));
    setInstructionErrors({});
    setPersonaFormError(null);
    setPersonaNotice(null);
  };

  const submitPersona = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (personaBusy) {
      return;
    }
    const name = personaForm.name.trim();
    const tone = personaForm.tone.trim();
    const nextPersonaErrors: { name?: string; tone?: string } = {};
    const nextInstructionErrors: Record<number, string> = {};
    const payloadInstructions: string[] = [];
    let totalLength = 0;
    let generalError: string | null = null;

    if (name.length === 0) {
      nextPersonaErrors.name = ERROR_TABLE.nameRequired;
    } else if (name.length > 128) {
      nextPersonaErrors.name = ERROR_TABLE.nameTooLong;
    }
    if (tone.length === 0) {
      nextPersonaErrors.tone = ERROR_TABLE.toneRequired;
    } else if (tone.length > 256) {
      nextPersonaErrors.tone = ERROR_TABLE.toneTooLong;
    }
    if (personaForm.instructions.length > 32) {
      generalError = ERROR_TABLE.instructionsTooMany;
    }
    personaForm.instructions.forEach((instruction, index) => {
      if (instruction.trim().length === 0) {
        return;
      }
      if (instruction.length > 8_000) {
        nextInstructionErrors[index] = ERROR_TABLE.instructionTooLong;
      } else if (DISALLOWED_CONTROL.test(instruction)) {
        nextInstructionErrors[index] = ERROR_TABLE.instructionControl;
      }
      payloadInstructions.push(instruction);
      totalLength += instruction.length;
    });
    if (
      generalError === null &&
      totalLength > 24_000
    ) {
      generalError = ERROR_TABLE.instructionsTotalTooLong;
    }

    setPersonaErrors(nextPersonaErrors);
    setInstructionErrors(nextInstructionErrors);
    setPersonaFormError(generalError);
    setPersonaNotice(null);
    if (nextPersonaErrors.name !== undefined) {
      personaNameRef.current?.focus();
      return;
    }
    if (nextPersonaErrors.tone !== undefined) {
      personaToneRef.current?.focus();
      return;
    }
    const firstInstructionError = Object.keys(nextInstructionErrors)
      .map(Number)
      .sort((left, right) => left - right)[0];
    if (firstInstructionError !== undefined) {
      instructionRefs.current[firstInstructionError]?.focus();
      return;
    }
    if (generalError !== null) {
      instructionRefs.current[0]?.focus();
      return;
    }

    const input: SetPersonaInput = {
      ...(persona?.personaId ? { personaId: persona.personaId } : {}),
      name,
      tone,
      instructions: payloadInstructions,
      requestedPermissions: keptPermissions,
    };
    setPersonaBusy(true);
    try {
      const saved = await setPersonaRequest(agentId, input);
      setPersona(saved);
      resetPersonaForm(saved);
      setPersonaState("ready");
      setPersonaError(null);
      setPersonaNotice(locale.profile.personaSaved);
    } catch (error) {
      setPersonaFormError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setPersonaBusy(false);
    }
  };

  const submitFact = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (factBusy) {
      return;
    }
    const key = factForm.key.trim();
    const value = factForm.value;
    const source = factForm.source.trim();
    const errors: { key?: string; value?: string; source?: string } = {};
    if (key.length === 0) {
      errors.key = ERROR_TABLE.factKeyRequired;
    } else if (
      key.length > 128 ||
      DISALLOWED_CONTROL.test(key) ||
      key.includes("/")
    ) {
      errors.key = ERROR_TABLE.factKeyInvalid;
    }
    if (value.trim().length === 0) {
      errors.value = ERROR_TABLE.factValueRequired;
    } else if (value.length > 2_000) {
      errors.value = ERROR_TABLE.factValueTooLong;
    }
    if (source.length === 0) {
      errors.source = ERROR_TABLE.factSourceRequired;
    } else if (source.length > 128) {
      errors.source = ERROR_TABLE.factSourceTooLong;
    }

    setFactErrors(errors);
    setFactFormError(null);
    setFactNotice(null);
    if (errors.key !== undefined) {
      factKeyRef.current?.focus();
      return;
    }
    if (errors.value !== undefined) {
      factValueRef.current?.focus();
      return;
    }
    if (errors.source !== undefined) {
      factSourceRef.current?.focus();
      return;
    }

    setFactBusy(true);
    try {
      await setProfileFact(agentId, key, { value, source });
      setFactNotice(locale.profile.factSaved);
      setFactErrors({});
      await loadFacts();
    } catch (error) {
      setFactFormError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setFactBusy(false);
    }
  };

  const editFact = (fact: ProfileFact) => {
    setFactForm({ key: fact.key, value: fact.value, source: fact.source });
    setFactErrors({});
    setFactFormError(null);
    setFactNotice(null);
    requestAnimationFrame(() => {
      factValueRef.current?.focus();
    });
  };

  const personaCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-profile="persona"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.profile.personaTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {personaState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-profile="persona-loading">
            {locale.profile.loading}
          </p>
        ) : null}
        {personaState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-profile="persona-error"
            data-error-kind={personaError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {personaError?.message ?? locale.profile.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadPersona();
              }}
              data-profile-action="retry-persona"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {personaState === "ready" ? (
          <>
            {persona === null ? (
              <div className="flex flex-col gap-1" data-profile="persona-empty">
                <p className="text-sm font-medium">
                  {locale.profile.personaEmptyTitle}
                </p>
                <p className="text-sm text-muted-foreground">
                  {locale.profile.personaEmptyBody}
                </p>
              </div>
            ) : (
              <section
                className="flex flex-col gap-1.5 border-b border-border pb-4"
                data-profile="persona-current"
              >
                <div className="flex flex-wrap items-baseline justify-between gap-2">
                  <h3 className="font-heading text-base">
                    {locale.profile.personaCurrentTitle}
                  </h3>
                  <span
                    className="text-xs text-muted-foreground"
                    data-profile="persona-version"
                  >
                    {locale.profile.personaVersion
                      .replace("{version}", String(persona.version))
                      .replace("{date}", formatDateTime(persona.activatedAt))}
                  </span>
                </div>
                <p className="text-break text-sm font-medium">{persona.name}</p>
                <p className="text-break text-sm text-muted-foreground">
                  {persona.tone}
                </p>
                {persona.instructions.length > 0 ? (
                  <ul className="flex list-disc flex-col gap-1 pl-5">
                    {persona.instructions.map((instruction, index) => (
                      <li
                        key={index}
                        className="text-break whitespace-pre-wrap text-sm"
                        data-profile="persona-instruction"
                      >
                        {instruction}
                      </li>
                    ))}
                  </ul>
                ) : null}
              </section>
            )}

            <section
              className="flex flex-col gap-2 border-b border-border pb-4"
              data-profile="permissions"
            >
              <dl className="grid min-w-0 gap-2 sm:grid-cols-2">
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-xs text-muted-foreground">
                    {locale.profile.requestedPermissionsLabel}
                  </dt>
                  <dd className="text-break text-sm" data-profile="requested-permissions">
                    {requestedPermissions.length > 0
                      ? requestedPermissions.join(", ")
                      : locale.profile.requestedPermissionsNone}
                  </dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-xs text-muted-foreground">
                    {locale.profile.activeGrantsLabel}
                  </dt>
                  <dd className="text-break text-sm" data-profile="active-grants">
                    {activeCapabilities.length > 0
                      ? activeCapabilities.join(", ")
                      : locale.profile.activeGrantsNone}
                  </dd>
                </div>
              </dl>
              <p className="text-break text-xs text-muted-foreground">
                {locale.profile.personaStyleOnlyNote}
              </p>
              {removedPermissions.length > 0 ? (
                <p
                  role="status"
                  className="text-break text-xs text-warning"
                  data-profile="removed-permissions"
                >
                  {locale.profile.removedPermissionsNote.replace(
                    "{permissions}",
                    removedPermissions.join(", "),
                  )}
                </p>
              ) : null}
            </section>

            <form
              onSubmit={submitPersona}
              noValidate
              className="flex flex-col gap-4"
              data-profile="persona-form"
            >
              <Input
                ref={personaNameRef}
                label={locale.profile.personaNameLabel}
                value={personaForm.name}
                onChange={(value) => {
                  setPersonaForm((current) => ({ ...current, name: value }));
                  setPersonaErrors((current) => ({
                    ...current,
                    name: undefined,
                  }));
                  setPersonaFormError(null);
                  setPersonaNotice(null);
                }}
                error={personaErrors.name}
                reserveErrorLine
                disabled={personaBusy}
                maxLength={128}
                autoComplete="off"
                classNames={inputClassNames}
                data-profile-field="persona-name"
              />
              <Input
                ref={personaToneRef}
                label={locale.profile.personaToneLabel}
                value={personaForm.tone}
                onChange={(value) => {
                  setPersonaForm((current) => ({ ...current, tone: value }));
                  setPersonaErrors((current) => ({
                    ...current,
                    tone: undefined,
                  }));
                  setPersonaFormError(null);
                  setPersonaNotice(null);
                }}
                error={personaErrors.tone}
                reserveErrorLine
                disabled={personaBusy}
                maxLength={256}
                autoComplete="off"
                classNames={inputClassNames}
                data-profile-field="persona-tone"
              />
              <div className="flex flex-col gap-3">
                {personaForm.instructions.map((instruction, index) => (
                  <div
                    key={index}
                    className="flex flex-col gap-2 sm:flex-row sm:items-start"
                  >
                    <Input
                      ref={(element) => {
                        instructionRefs.current[index] = element;
                      }}
                      label={locale.profile.personaInstructionLabel.replace(
                        "{index}",
                        String(index + 1),
                      )}
                      value={instruction}
                      onChange={(value) => updateInstruction(index, value)}
                      error={instructionErrors[index]}
                      reserveErrorLine
                      disabled={personaBusy}
                      maxLength={8_000}
                      autoComplete="off"
                      className="min-w-0 flex-1"
                      classNames={inputClassNames}
                      data-profile-field="persona-instruction"
                    />
                    <Button
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={personaBusy}
                      aria-label={locale.profile.removeInstruction.replace(
                        "{index}",
                        String(index + 1),
                      )}
                      onClick={() => removeInstruction(index)}
                      className="shape-control control-outline h-11 shrink-0 sm:mt-6"
                      data-profile-action="remove-instruction"
                    >
                      {locale.profile.removeInstruction.replace(
                        "{index}",
                        String(index + 1),
                      )}
                    </Button>
                  </div>
                ))}
                <Button
                  type="button"
                  variant="secondary"
                  size="md"
                  disabled={personaBusy || personaForm.instructions.length >= 32}
                  onClick={addInstruction}
                  className="shape-control control-outline h-11 self-start"
                  data-profile-action="add-instruction"
                >
                  {locale.profile.addInstruction}
                </Button>
              </div>
              {personaFormError !== null ? (
                <div
                  role="alert"
                  className="border-l-2 border-destructive pl-3"
                  data-profile="persona-form-error"
                >
                  <p className="text-sm text-destructive">{personaFormError}</p>
                </div>
              ) : null}
              {personaNotice !== null ? (
                <p role="status" className="text-sm text-success" data-profile="persona-notice">
                  {personaNotice}
                </p>
              ) : null}
              <div className="flex flex-col gap-2 border-t border-border pt-3 sm:flex-row sm:items-center sm:justify-between">
                <p className="text-break text-xs text-muted-foreground">
                  {locale.profile.personaConflictHint}
                </p>
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={personaBusy}
                  className="shape-control h-11 w-full shrink-0 sm:w-auto"
                  data-profile-action="save-persona"
                >
                  {personaBusy
                    ? locale.profile.savingPersona
                    : locale.profile.savePersona}
                </Button>
              </div>
            </form>
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  const factsCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-profile="facts"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.profile.factsTitle}
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {factsState === "loading" ? (
          <p role="status" className="text-sm text-muted-foreground" data-profile="facts-loading">
            {locale.profile.factsLoading}
          </p>
        ) : null}
        {factsState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-profile="facts-error"
            data-error-kind={factsError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {factsError?.message ?? locale.profile.factsError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadFacts();
              }}
              data-profile-action="retry-facts"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}
        {factsState === "ready" && facts.length === 0 ? (
          <p className="text-sm text-muted-foreground" data-profile="facts-empty">
            {locale.profile.factsEmpty}
          </p>
        ) : null}
        {factsState === "ready" && facts.length > 0 ? (
          <ul className="flex flex-col" data-profile="facts-list">
            {facts.map((fact) => (
              <li
                key={fact.key}
                className="flex flex-col gap-2 border-b border-border/70 py-3 first:pt-0 last:border-b-0 last:pb-0"
                data-profile-fact
                data-fact-key={fact.key}
              >
                <div className="flex min-w-0 items-start justify-between gap-2">
                  <span className="text-break font-mono text-xs text-muted-foreground">
                    {fact.key}
                  </span>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    disabled={factBusy}
                    aria-label={locale.profile.factEditLabel.replace(
                      "{key}",
                      fact.key,
                    )}
                    onClick={() => editFact(fact)}
                    className="shape-control control-outline h-11 shrink-0"
                    data-profile-action="edit-fact"
                    data-fact-key={fact.key}
                  >
                    {locale.profile.factEdit}
                  </Button>
                </div>
                <p
                  className="text-break whitespace-pre-wrap text-sm"
                  data-profile="fact-value"
                >
                  {fact.value}
                </p>
                <p
                  className="text-break text-xs text-muted-foreground"
                  data-profile="fact-meta"
                >
                  {locale.profile.factMeta
                    .replace("{source}", fact.source)
                    .replace("{version}", String(fact.version))
                    .replace("{date}", formatDateTime(fact.updatedAt))}
                </p>
              </li>
            ))}
          </ul>
        ) : null}

        <form
          onSubmit={submitFact}
          noValidate
          className="flex flex-col gap-3 border-t border-border pt-4"
          data-profile="fact-form"
        >
          <h3 className="font-heading text-base">
            {locale.profile.factsFormTitle}
          </h3>
          <Input
            ref={factKeyRef}
            label={locale.profile.factKeyLabel}
            value={factForm.key}
            onChange={(value) => {
              setFactForm((current) => ({ ...current, key: value }));
              setFactErrors((current) => ({ ...current, key: undefined }));
              setFactFormError(null);
              setFactNotice(null);
            }}
            error={factErrors.key}
            reserveErrorLine
            disabled={factBusy}
            maxLength={128}
            autoComplete="off"
            classNames={inputClassNames}
            data-profile-field="fact-key"
          />
          <Input
            ref={factValueRef}
            label={locale.profile.factValueLabel}
            value={factForm.value}
            onChange={(value) => {
              setFactForm((current) => ({ ...current, value }));
              setFactErrors((current) => ({ ...current, value: undefined }));
              setFactFormError(null);
              setFactNotice(null);
            }}
            error={factErrors.value}
            reserveErrorLine
            disabled={factBusy}
            maxLength={2_000}
            autoComplete="off"
            classNames={inputClassNames}
            data-profile-field="fact-value"
          />
          <Input
            ref={factSourceRef}
            label={locale.profile.factSourceLabel}
            value={factForm.source}
            onChange={(value) => {
              setFactForm((current) => ({ ...current, source: value }));
              setFactErrors((current) => ({ ...current, source: undefined }));
              setFactFormError(null);
              setFactNotice(null);
            }}
            error={factErrors.source}
            reserveErrorLine
            disabled={factBusy}
            maxLength={128}
            autoComplete="off"
            classNames={inputClassNames}
            data-profile-field="fact-source"
          />
          {factFormError !== null ? (
            <div
              role="alert"
              className="border-l-2 border-destructive pl-3"
              data-profile="fact-form-error"
            >
              <p className="text-sm text-destructive">{factFormError}</p>
            </div>
          ) : null}
          {factNotice !== null ? (
            <p role="status" className="text-sm text-success" data-profile="fact-notice">
              {factNotice}
            </p>
          ) : null}
          <Button
            type="submit"
            variant="primary"
            size="md"
            disabled={factBusy}
            className="shape-control h-11 w-full sm:w-auto sm:self-end"
            data-profile-action="save-fact"
          >
            {factBusy
              ? locale.profile.factSaving
              : locale.profile.factSave}
          </Button>
        </form>
      </CardContent>
    </Card>
  );

  const refreshing = personaState === "loading" || factsState === "loading";

  return (
    <div className="flex min-w-0 flex-col gap-4" data-profile="view">
      <div className="flex justify-end">
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={refreshing}
          onClick={refreshAll}
          className="shape-control control-outline h-11"
          data-profile="refresh"
        >
          {refreshing ? locale.profile.refreshing : locale.profile.refresh}
        </Button>
      </div>
      <div className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
        {personaCard}
        {factsCard}
      </div>
    </div>
  );
}
