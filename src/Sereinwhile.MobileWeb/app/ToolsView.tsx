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
  getSkillDetail,
  getToolCatalog,
  issueToolGrant,
  listToolGrants,
  revokeToolGrant,
  type ChatAgent,
  type McpToolDescriptor,
  type SkillDetail,
  type ToolCatalog,
  type ToolGrant,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel } from "./useConfirmationKeys";
import { isSafeResourcePath, localDateTimeInput } from "./scopeValidation";

const ERROR_TABLE = locale.tools.errors as unknown as Record<string, string>;
const TOOL_CLASSES = ["ReadOnly", "Mutating", "External"] as const;
type ToolClass = (typeof TOOL_CLASSES)[number];

interface ToolsViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

function classLabel(value: string): string {
  const table = locale.tools.classes as Record<string, string>;
  return table[value] ?? value;
}

function grantStatusLabel(grant: ToolGrant): string {
  if (grant.revokedAt != null && grant.revokedAt.length > 0) {
    return locale.tools.grantStatusRevoked;
  }
  if (new Date(grant.expiresAt).getTime() <= Date.now()) {
    return locale.tools.grantStatusExpired;
  }
  return locale.tools.grantStatusActive;
}

export function ToolsView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: ToolsViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="tools"
      title={locale.tools.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <ToolsPanel
            key={agent.agentId}
            agent={agent}
            layout={layout}
            onNavigate={onNavigate}
          />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function ToolsPanel({
  agent,
  layout,
  onNavigate,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
  onNavigate: (section: OwnerSection) => void;
}) {
  const agentId = agent.agentId;

  const [catalogState, setCatalogState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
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
  const [grantsNotice, setGrantsNotice] = useState<string | null>(null);
  const [grantsActionError, setGrantsActionError] = useState<string | null>(null);

  const [selectedSkill, setSelectedSkill] = useState<string | null>(null);
  const [skillState, setSkillState] = useState<"idle" | "loading" | "ready" | "error">(
    "idle",
  );
  const [skillDetail, setSkillDetail] = useState<SkillDetail | null>(null);
  const [skillError, setSkillError] = useState<string | null>(null);

  const [formOpen, setFormOpen] = useState(false);
  const [grantTool, setGrantTool] = useState("");
  const [grantPrefix, setGrantPrefix] = useState("");
  const [grantClass, setGrantClass] = useState<ToolClass>("ReadOnly");
  const [grantExpires, setGrantExpires] = useState("");
  const [grantToolError, setGrantToolError] = useState<string | undefined>(undefined);
  const [grantPrefixError, setGrantPrefixError] = useState<string | undefined>(undefined);
  const [grantExpiresError, setGrantExpiresError] = useState<string | undefined>(undefined);
  const [formError, setFormError] = useState<string | null>(null);
  const [formBusy, setFormBusy] = useState(false);

  const [revokeConfirm, setRevokeConfirm] = useState<string | null>(null);
  const [revokeBusy, setRevokeBusy] = useState<string | null>(null);
  const [revokeError, setRevokeError] = useState<{
    grantId: string;
    message: string;
  } | null>(null);

  const catalogEpoch = useRef(0);
  const grantsEpoch = useRef(0);
  const skillEpoch = useRef(0);
  const prefixRef = useRef<HTMLInputElement | null>(null);
  const expiresRef = useRef<HTMLInputElement | null>(null);
  const revokeCancelRef = useRef<HTMLButtonElement | null>(null);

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
      setGrantTool((current) =>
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
        message: errorMessageFor(error, ERROR_TABLE, locale.tools.loadError),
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
          message: errorMessageFor(error, ERROR_TABLE, locale.tools.grantsError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadCatalog(controller.signal);
    void loadGrants(controller.signal);
    return () => {
      catalogEpoch.current += 1;
      grantsEpoch.current += 1;
      skillEpoch.current += 1;
      controller.abort();
    };
  }, [loadCatalog, loadGrants]);

  useEffect(() => {
    if (revokeConfirm !== null) {
      revokeCancelRef.current?.focus();
    }
  }, [revokeConfirm]);

  useEscapeToCancel(revokeConfirm !== null, () => {
    if (revokeBusy === null) {
      setRevokeConfirm(null);
      setRevokeError(null);
    }
  });

  const openSkill = async (name: string) => {
    if (selectedSkill === name && skillState === "ready") {
      skillEpoch.current += 1;
      setSelectedSkill(null);
      setSkillState("idle");
      setSkillDetail(null);
      setSkillError(null);
      return;
    }
    const epoch = ++skillEpoch.current;
    setSelectedSkill(name);
    setSkillState("loading");
    setSkillDetail(null);
    setSkillError(null);
    try {
      const detail = await getSkillDetail(name);
      if (epoch !== skillEpoch.current) {
        return;
      }
      setSkillDetail(detail);
      setSkillState("ready");
    } catch (error) {
      if (epoch !== skillEpoch.current || isAbortError(error)) {
        return;
      }
      setSkillState("error");
      setSkillError(
        errorMessageFor(error, ERROR_TABLE, locale.tools.skillLoadError),
      );
    }
  };

  const openGrantForm = () => {
    setGrantTool((current) =>
      catalog.mcpTools.some((tool) => tool.toolName === current)
        ? current
        : catalog.mcpTools[0]?.toolName ?? "",
    );
    setGrantPrefix("");
    setGrantClass("ReadOnly");
    setGrantExpires(
      localDateTimeInput(new Date(Date.now() + 60 * 60 * 1000)),
    );
    setGrantToolError(undefined);
    setGrantPrefixError(undefined);
    setGrantExpiresError(undefined);
    setFormError(null);
    setGrantsNotice(null);
    setFormOpen(true);
  };

  const closeGrantForm = () => {
    if (formBusy) {
      return;
    }
    setFormOpen(false);
    setFormError(null);
  };

  const submitGrant = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (formBusy) {
      return;
    }
    const toolKnown = catalog.mcpTools.some(
      (tool) => tool.toolName === grantTool,
    );
    const nextToolError = toolKnown ? undefined : locale.tools.grantToolRequired;
    const nextPrefixError = isSafeResourcePath(grantPrefix)
      ? undefined
      : locale.tools.grantPrefixInvalid;
    const parsedExpiry = new Date(grantExpires);
    const expiryTime = parsedExpiry.getTime();
    const nextExpiresError =
      grantExpires.length > 0 &&
      !Number.isNaN(expiryTime) &&
      expiryTime > Date.now() &&
      expiryTime <= Date.now() + 365 * 24 * 60 * 60 * 1000
        ? undefined
        : locale.tools.grantExpiryInvalid;
    setGrantToolError(nextToolError);
    setGrantPrefixError(nextPrefixError);
    setGrantExpiresError(nextExpiresError);
    setFormError(null);
    if (nextToolError !== undefined) {
      return;
    }
    if (nextPrefixError !== undefined) {
      prefixRef.current?.focus();
      return;
    }
    if (nextExpiresError !== undefined) {
      expiresRef.current?.focus();
      return;
    }

    setFormBusy(true);
    try {
      await issueToolGrant(agentId, {
        toolName: grantTool,
        resourcePrefix: grantPrefix,
        class: grantClass,
        expiresAt: parsedExpiry.toISOString(),
      });
      setFormOpen(false);
      setGrantsNotice(locale.tools.grantIssuedNotice);
      await loadGrants();
    } catch (error) {
      setFormError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
    } finally {
      setFormBusy(false);
    }
  };

  const confirmRevoke = async (grantId: string) => {
    if (revokeBusy !== null) {
      return;
    }
    setRevokeBusy(grantId);
    setGrantsActionError(null);
    setGrantsNotice(null);
    try {
      await revokeToolGrant(agentId, grantId);
      setRevokeConfirm(null);
      setGrantsNotice(locale.tools.grantRevokedNotice);
      await loadGrants();
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === "NotFound") {
        setRevokeConfirm(null);
        await loadGrants();
      }
      setRevokeError({
        grantId,
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setRevokeBusy(null);
    }
  };

  const selectedTool: McpToolDescriptor | undefined = catalog.mcpTools.find(
    (tool) => tool.toolName === grantTool,
  );
  const canIssueGrant =
    catalogState === "ready" && catalog.mcpTools.length > 0;

  const catalogCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-tools="catalog"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.tools.catalogTitle}
        </CardTitle>
        <CardAction>
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={catalogState === "loading"}
            onClick={() => {
              void loadCatalog();
            }}
            className="shape-control control-outline h-11"
            data-tools="refresh-catalog"
          >
            {catalogState === "loading"
              ? locale.tools.refreshing
              : locale.tools.refresh}
          </Button>
        </CardAction>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {catalogState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-tools="catalog-loading"
          >
            {locale.tools.loading}
          </p>
        ) : null}

        {catalogState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-tools="catalog-error"
            data-error-kind={catalogError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {catalogError?.message ?? locale.tools.loadError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadCatalog();
              }}
              data-tools-action="retry-catalog"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}

        {catalogState === "ready" ? (
          <>
            <section
              className="flex flex-col gap-2"
              aria-label={locale.tools.catalogTitle}
              data-tools="mcp"
            >
              {catalog.mcpTools.length === 0 ? (
                <p
                  className="text-sm text-muted-foreground"
                  data-tools="mcp-empty"
                >
                  {locale.tools.catalogEmpty}
                </p>
              ) : (
                <ul className="flex flex-col" data-tools="mcp-list">
                  {catalog.mcpTools.map((tool) => (
                    <li
                      key={tool.toolName}
                      className="flex flex-col gap-0.5 border-b border-border/70 py-2.5 first:pt-0 last:border-b-0 last:pb-0"
                      data-tools="mcp-tool"
                      data-tool-name={tool.toolName}
                    >
                      <span className="text-break font-mono text-sm">
                        {tool.toolName}
                      </span>
                      <span className="text-break text-xs text-muted-foreground">
                        {locale.tools.catalogMeta
                          .replace("{serverId}", tool.serverId)
                          .replace("{rawName}", tool.rawName)}
                      </span>
                    </li>
                  ))}
                </ul>
              )}
            </section>

            <section
              className="flex flex-col gap-2 border-t border-border pt-4"
              data-tools="skills"
            >
              <h3 className="font-heading text-base">
                {locale.tools.skillsTitle}
              </h3>
              {catalog.skills.length === 0 ? (
                <p
                  className="text-sm text-muted-foreground"
                  data-tools="skills-empty"
                >
                  {locale.tools.skillsEmpty}
                </p>
              ) : (
                <ul className="flex flex-col" data-tools="skills-list">
                  {catalog.skills.map((skill) => {
                    const active = selectedSkill === skill.name;
                    return (
                      <li
                        key={skill.name}
                        className="flex flex-col gap-2 border-b border-border/70 py-3 first:pt-0 last:border-b-0 last:pb-0"
                        data-tools="skill"
                        data-skill-name={skill.name}
                      >
                        <div className="flex min-w-0 flex-col gap-1">
                          <span className="text-break text-sm font-medium">
                            {skill.name}
                          </span>
                          <p className="text-break text-sm text-muted-foreground">
                            {skill.description}
                          </p>
                          <p className="text-break font-mono text-xs text-muted-foreground">
                            {locale.tools.skillShaLabel}: {skill.sha256}
                          </p>
                          <p className="text-break text-xs text-muted-foreground">
                            {skill.hasScripts
                              ? locale.tools.skillScriptsWarning
                              : locale.tools.skillNoScripts}
                          </p>
                        </div>
                        <div>
                          <Button
                            type="button"
                            variant="secondary"
                            size="md"
                            onClick={() => {
                              void openSkill(skill.name);
                            }}
                            className="shape-control control-outline h-11"
                            data-tools-action="view-skill"
                            data-skill-name={skill.name}
                          >
                            {active && skillState === "ready"
                              ? locale.tools.skillHide
                              : locale.tools.skillView}
                          </Button>
                        </div>
                      </li>
                    );
                  })}
                </ul>
              )}

              {selectedSkill !== null && skillState !== "idle" ? (
                <section
                  className="flex flex-col gap-2 border-t border-border pt-4"
                  aria-label={locale.tools.skillBodyLabel}
                  data-tools="skill-detail"
                  data-skill-name={selectedSkill}
                >
                  <h4 className="font-heading text-sm">{selectedSkill}</h4>
                  {skillState === "loading" ? (
                    <p
                      role="status"
                      className="text-sm text-muted-foreground"
                      data-tools="skill-loading"
                    >
                      {locale.tools.skillLoading}
                    </p>
                  ) : null}
                  {skillState === "error" ? (
                    <p
                      role="alert"
                      className="text-sm text-destructive"
                      data-tools="skill-error"
                    >
                      {skillError ?? locale.tools.skillLoadError}
                    </p>
                  ) : null}
                  {skillState === "ready" && skillDetail !== null ? (
                    <>
                      <p className="text-break text-sm text-muted-foreground">
                        {skillDetail.description}
                      </p>
                      <p className="text-break font-mono text-xs text-muted-foreground">
                        {locale.tools.skillShaLabel}: {skillDetail.sha256}
                      </p>
                      <p className="text-break text-xs text-muted-foreground">
                        {skillDetail.hasScripts
                          ? locale.tools.skillScriptsWarning
                          : locale.tools.skillNoScripts}
                      </p>
                      <p
                        className="text-break whitespace-pre-wrap rounded-[var(--radius-small)] bg-muted/40 p-3 font-mono text-xs leading-5"
                        data-tools="skill-body"
                      >
                        {skillDetail.body}
                      </p>
                    </>
                  ) : null}
                </section>
              ) : null}
            </section>
          </>
        ) : null}
      </CardContent>
    </Card>
  );

  const grantsCard = (
    <Card
      size={layout === "mobile" ? "compact" : "default"}
      className="shape-card border-border bg-card"
      data-tools="grants"
    >
      <CardHeader>
        <CardTitle as="h2" className="font-heading text-lg">
          {locale.tools.grantsTitle}
        </CardTitle>
        <CardAction>
          <Button
            type="button"
            variant="secondary"
            size="md"
            disabled={!canIssueGrant || formOpen}
            onClick={openGrantForm}
            className="shape-control control-outline h-11 gap-1.5"
            data-tools-action="new-grant"
          >
            <Plus aria-hidden="true" className="size-4" />
            {locale.tools.newGrant}
          </Button>
        </CardAction>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {!canIssueGrant && catalogState === "ready" ? (
          <p className="text-sm text-muted-foreground" data-tools="grant-disabled">
            {locale.tools.grantNoTools}
          </p>
        ) : null}

        {formOpen ? (
          <form
            onSubmit={submitGrant}
            noValidate
            className="flex flex-col gap-3 border-t border-border pt-4"
            data-tools="grant-form"
          >
            <h3 className="font-heading text-base">
              {locale.tools.grantFormTitle}
            </h3>
            <div className="flex flex-col gap-2">
              <span className="px-1 text-sm font-medium text-foreground">
                {locale.tools.grantToolLabel}
              </span>
              <DropdownMenu>
                <DropdownMenuTrigger>
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    aria-label={`${locale.tools.grantToolLabel}: ${
                      selectedTool?.toolName ?? locale.tools.grantToolMenuLabel
                    }`}
                    className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                    data-tools="grant-tool-trigger"
                  >
                    <span className="min-w-0 truncate">
                      {selectedTool?.toolName ?? locale.tools.grantToolMenuLabel}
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
                    {locale.tools.grantToolMenuLabel}
                  </DropdownMenuLabel>
                  <DropdownMenuRadioGroup
                    value={grantTool}
                    onValueChange={(value) => {
                      setGrantTool(value);
                      setGrantToolError(undefined);
                      setFormError(null);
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
              {grantToolError !== undefined ? (
                <p role="alert" className="px-1 text-xs text-destructive">
                  {grantToolError}
                </p>
              ) : null}
            </div>

            <Input
              ref={prefixRef}
              label={locale.tools.grantResourcePrefixLabel}
              placeholder={locale.tools.grantResourcePrefixPlaceholder}
              value={grantPrefix}
              onChange={(value) => {
                setGrantPrefix(value);
                setGrantPrefixError(undefined);
                setFormError(null);
              }}
              error={grantPrefixError}
              reserveErrorLine
              disabled={formBusy}
              maxLength={512}
              autoComplete="off"
              classNames={inputClassNames}
              data-tools-field="grant-prefix"
            />

            <div className="flex flex-col gap-2">
              <span className="px-1 text-sm font-medium text-foreground">
                {locale.tools.grantClassLabel}
              </span>
              <DropdownMenu>
                <DropdownMenuTrigger>
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    aria-label={`${locale.tools.grantClassLabel}: ${classLabel(grantClass)}`}
                    className="shape-control control-outline h-11 max-w-full justify-between gap-2"
                    data-tools="grant-class-trigger"
                  >
                    <span className="min-w-0 truncate">
                      {classLabel(grantClass)}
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
                    {locale.tools.grantClassMenuLabel}
                  </DropdownMenuLabel>
                  <DropdownMenuRadioGroup
                    value={grantClass}
                    onValueChange={(value) => {
                      if (
                        TOOL_CLASSES.includes(value as ToolClass)
                      ) {
                        setGrantClass(value as ToolClass);
                        setFormError(null);
                      }
                    }}
                    className="flex flex-col gap-0.5"
                  >
                    {TOOL_CLASSES.map((item) => (
                      <DropdownMenuRadioItem
                        key={item}
                        value={item}
                        closeOnSelect
                        textValue={classLabel(item)}
                      >
                        {classLabel(item)}
                      </DropdownMenuRadioItem>
                    ))}
                  </DropdownMenuRadioGroup>
                </DropdownMenuContent>
              </DropdownMenu>
            </div>

            <Input
              ref={expiresRef}
              type="datetime-local"
              label={locale.tools.grantExpiresLabel}
              value={grantExpires}
              onChange={(value) => {
                setGrantExpires(value);
                setGrantExpiresError(undefined);
                setFormError(null);
              }}
              error={grantExpiresError}
              reserveErrorLine
              disabled={formBusy}
              classNames={inputClassNames}
              data-tools-field="grant-expires"
            />

            {formError !== null ? (
              <div
                role="alert"
                className="border-l-2 border-destructive pl-3"
                data-tools="grant-form-error"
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
                onClick={closeGrantForm}
                className="shape-control control-outline h-11"
                data-tools-action="grant-form-cancel"
              >
                {locale.tools.cancelForm}
              </Button>
              <Button
                type="submit"
                variant="primary"
                size="md"
                disabled={formBusy}
                className="shape-control h-11"
                data-tools-action="grant-submit"
              >
                {formBusy
                  ? locale.tools.grantSubmitting
                  : locale.tools.grantSubmit}
              </Button>
            </div>
          </form>
        ) : null}

        {grantsNotice !== null ? (
          <p role="status" className="text-sm text-success" data-tools="grants-notice">
            {grantsNotice}
          </p>
        ) : null}
        {grantsActionError !== null ? (
          <p role="alert" className="text-sm text-destructive">
            {grantsActionError}
          </p>
        ) : null}

        {grantsState === "loading" ? (
          <p
            role="status"
            className="text-sm text-muted-foreground"
            data-tools="grants-loading"
          >
            {locale.tools.grantsLoading}
          </p>
        ) : null}

        {grantsState === "error" ? (
          <div
            role="alert"
            className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
            data-tools="grants-error"
            data-error-kind={grantsError?.offline ? "network" : "http"}
          >
            <p className="text-sm text-destructive">
              {grantsError?.message ?? locale.tools.grantsError}
            </p>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="shape-control control-outline h-11"
              onClick={() => {
                void loadGrants();
              }}
              data-tools-action="retry-grants"
            >
              {locale.boot.retry}
            </Button>
          </div>
        ) : null}

        {grantsState === "ready" && grants.length === 0 ? (
          <p className="text-sm text-muted-foreground" data-tools="grants-empty">
            {locale.tools.grantsEmpty}
          </p>
        ) : null}

        {grantsState === "ready" && grants.length > 0 ? (
          <ul className="flex flex-col" data-tools="grants-list">
            {grants.map((grant) => {
              const activeConfirm = revokeConfirm === grant.grantId;
              const busy = revokeBusy === grant.grantId;
              const error =
                revokeError?.grantId === grant.grantId
                  ? revokeError.message
                  : null;
              const revoked = grant.revokedAt != null && grant.revokedAt.length > 0;
              return (
                <li
                  key={grant.grantId}
                  className="flex flex-col gap-2 border-b border-border/70 py-3 first:pt-0 last:border-b-0 last:pb-0"
                  data-tools="grant"
                  data-grant-id={grant.grantId}
                  data-grant-revoked={String(revoked)}
                >
                  <div className="flex flex-wrap items-baseline justify-between gap-2">
                    <div className="flex min-w-0 flex-wrap items-baseline gap-x-2">
                      <span className="text-break font-mono text-sm">
                        {grant.toolName}
                      </span>
                      <span className="text-xs text-muted-foreground">
                        {locale.tools.grantVersionValue.replace(
                          "{version}",
                          String(grant.version),
                        )}
                      </span>
                    </div>
                    <span className="shrink-0 text-xs text-muted-foreground">
                      {grantStatusLabel(grant)}
                    </span>
                  </div>
                  <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.tools.grantPrefixValue}
                      </dt>
                      <dd className="text-break font-mono" data-tools="grant-prefix">
                        {grant.resourcePrefix}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.tools.grantClassValue}
                      </dt>
                      <dd data-tools="grant-class">{classLabel(grant.class)}</dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.tools.grantIssuedValue}
                      </dt>
                      <dd className="text-break">{formatDateTime(grant.issuedAt)}</dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.tools.grantExpiresValue}
                      </dt>
                      <dd className="text-break">{formatDateTime(grant.expiresAt)}</dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.tools.grantStatusValue}
                      </dt>
                      <dd>{grantStatusLabel(grant)}</dd>
                    </div>
                    {revoked ? (
                      <div className="flex min-w-0 flex-col gap-0.5">
                        <dt className="text-muted-foreground">
                          {locale.tools.grantStatusValue}
                        </dt>
                        <dd className="text-break" data-tools="grant-revoked-at">
                          {locale.tools.grantRevokedAtValue.replace(
                            "{date}",
                            formatDateTime(grant.revokedAt ?? ""),
                          )}
                        </dd>
                      </div>
                    ) : null}
                  </dl>

                  {error !== null ? (
                    <p role="alert" className="text-sm text-destructive">
                      {error}
                    </p>
                  ) : null}

                  {!revoked ? (
                    <div>
                      <Button
                        type="button"
                        variant="outline"
                        size="md"
                        disabled={revokeBusy !== null}
                        onClick={() => {
                          setRevokeConfirm(grant.grantId);
                          setRevokeError(null);
                          setGrantsNotice(null);
                          setGrantsActionError(null);
                        }}
                        className="shape-control h-11 text-destructive"
                        data-tools-action="revoke"
                        data-grant-id={grant.grantId}
                      >
                        {locale.tools.grantRevoke}
                      </Button>
                    </div>
                  ) : null}

                  {activeConfirm ? (
                    <section
                      role="group"
                      aria-label={locale.tools.grantRevokeTitle}
                      className="flex flex-col gap-3 border-l-2 border-destructive pl-4"
                      data-tools="grant-confirm"
                    >
                      <h3 className="font-heading text-base">
                        {locale.tools.grantRevokeTitle}
                      </h3>
                      <p className="text-sm text-muted-foreground">
                        {locale.tools.grantRevokeBody}
                      </p>
                      <div className="flex flex-col-reverse gap-2 sm:flex-row sm:justify-end">
                        <Button
                          ref={revokeCancelRef}
                          type="button"
                          variant="secondary"
                          size="md"
                          disabled={busy}
                          onClick={() => {
                            setRevokeConfirm(null);
                            setRevokeError(null);
                          }}
                          className="shape-control control-outline h-11"
                          data-tools-action="revoke-cancel"
                        >
                          {locale.tools.grantRevokeCancel}
                        </Button>
                        <Button
                          type="button"
                          variant="outline"
                          size="md"
                          disabled={revokeBusy !== null}
                          onClick={() => {
                            void confirmRevoke(grant.grantId);
                          }}
                          className="shape-control h-11 text-destructive"
                          data-tools-action="revoke-confirm"
                        >
                          {busy
                            ? locale.tools.grantRevoking
                            : locale.tools.grantRevokeConfirm}
                        </Button>
                      </div>
                    </section>
                  ) : null}
                </li>
              );
            })}
          </ul>
        ) : null}

        <p
          className="text-break text-xs text-muted-foreground"
          data-tools="execution-note"
        >
          {locale.tools.executionNote}
        </p>
        <div>
          <Button
            type="button"
            variant="secondary"
            size="md"
            onClick={() => onNavigate("tasks")}
            className="shape-control control-outline h-11"
            data-tools-action="open-tasks"
          >
            {locale.tools.openTasks}
          </Button>
        </div>
      </CardContent>
    </Card>
  );

  return (
    <div
      className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]"
      data-tools="view"
    >
      {catalogCard}
      {grantsCard}
    </div>
  );
}
