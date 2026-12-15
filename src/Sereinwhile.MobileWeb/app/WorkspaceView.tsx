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
  issueWorkspaceGrant,
  listWorkspaceCommands,
  listWorkspaceGrants,
  listWorkspaceRoots,
  registerWorkspaceRoot,
  revokeWorkspaceGrant,
  revokeWorkspaceRoot,
  workspaceExecute,
  workspaceList,
  workspaceRead,
  workspaceStat,
  workspaceWrite,
  type ChatAgent,
  type WorkspaceCommand,
  type WorkspaceExecuteResult,
  type WorkspaceGrant,
  type WorkspaceListResult,
  type WorkspaceReadResult,
  type WorkspaceRoot,
  type WorkspaceStatResult,
  type WorkspaceWriteResult,
} from "./api";
import { errorCode, errorMessageFor, isAbortError } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { formatDateTime, locale } from "./i18n";
import type { OwnerSection } from "./OwnerNav";
import { AgentScopeGate, OwnerScopedShell, type OwnerScopeData } from "./OwnerScopedShell";
import type { ChatLayout } from "./RealChatApp";
import { useEscapeToCancel, useFocusWhenOpen } from "./useConfirmationKeys";

const ERROR_TABLE = locale.workspace.errors as unknown as Record<string, string>;

interface WorkspaceViewProps {
  layout: ChatLayout;
  scope: OwnerScopeData;
  onNavigate: (section: OwnerSection) => void;
  onLogout: () => void;
  logoutBusy: boolean;
  logoutError: string | null;
}

interface LoadFailure {
  message: string;
  offline: boolean;
}

interface RootForm {
  workspaceId: string;
  rootPath: string;
  prefixes: string;
  operations: string;
}

interface GrantForm {
  grantId: string;
  workspaceId: string;
  prefixes: string;
  operations: string;
  expiresAt: string;
}

interface WriteConfirmation {
  grantId: string;
  relativePath: string;
  content: string;
  expectedSha256: string;
  createOnly: boolean;
}

interface ExecuteConfirmation {
  grantId: string;
  relativePath: string;
  command: string;
  arguments: string[];
}

function splitList(value: string): string[] {
  return value
    .split(",")
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
}

function validWorkspaceId(value: string): boolean {
  return /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/.test(value);
}

function validOperations(values: string[]): boolean {
  const allowed = new Set(["Read", "Write", "Execute"]);
  return (
    values.length > 0 &&
    values.length <= 3 &&
    new Set(values).size === values.length &&
    values.every((value) => allowed.has(value))
  );
}

function safePath(value: string): boolean {
  const trimmed = value.trim();
  if (trimmed.length === 0 || trimmed.length > 1024) {
    return false;
  }
  if (Array.from(trimmed).some((character) => character.charCodeAt(0) < 32)) {
    return false;
  }
  if (
    trimmed.startsWith("/") ||
    trimmed.startsWith("\\") ||
    trimmed.includes(":") ||
    trimmed.includes("//") ||
    trimmed.includes("\\")
  ) {
    return false;
  }
  return !trimmed
    .split("/")
    .some(
      (segment) =>
        segment.length === 0 ||
        segment === "." ||
        segment === ".." ||
        segment.endsWith(" ") ||
        segment.endsWith("."),
    );
}

function validHexHash(value: string): boolean {
  return /^[0-9a-fA-F]{64}$/.test(value);
}

function rootIsRevoked(root: WorkspaceRoot): boolean {
  return root.revokedAt != null && root.revokedAt.length > 0;
}

function grantIsRevoked(grant: WorkspaceGrant): boolean {
  return grant.revokedAt != null && grant.revokedAt.length > 0;
}

function rootStateLabel(state: string): string {
  const table = locale.workspace.rootStates as unknown as Record<string, string>;
  return table[state] ?? state;
}

function operationsLabel(operations: string[]): string {
  const table = locale.workspace.operations as unknown as Record<string, string>;
  return operations.map((operation) => table[operation] ?? operation).join(", ");
}

function statKindLabel(kind: string): string {
  if (kind === "directory") {
    return locale.workspace.entryKindDirectory;
  }
  if (kind === "file") {
    return locale.workspace.entryKindFile;
  }
  return kind;
}

export function WorkspaceView({
  layout,
  scope,
  onNavigate,
  onLogout,
  logoutBusy,
  logoutError,
}: WorkspaceViewProps) {
  return (
    <OwnerScopedShell
      layout={layout}
      section="workspace"
      title={locale.workspace.title}
      onNavigate={onNavigate}
      onLogout={onLogout}
      logoutBusy={logoutBusy}
      logoutError={logoutError}
    >
      <AgentScopeGate scope={scope}>
        {(agent) => (
          <WorkspacePanel key={agent.agentId} agent={agent} layout={layout} />
        )}
      </AgentScopeGate>
    </OwnerScopedShell>
  );
}

function WorkspacePanel({
  agent,
  layout,
}: {
  agent: ChatAgent;
  layout: ChatLayout;
}) {
  const agentId = agent.agentId;
  const confirmRootTitleId = useId();
  const confirmGrantTitleId = useId();
  const confirmWriteTitleId = useId();
  const confirmExecuteTitleId = useId();

  const [rootsState, setRootsState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [roots, setRoots] = useState<WorkspaceRoot[]>([]);
  const [rootsError, setRootsError] = useState<LoadFailure | null>(null);
  const [rootForm, setRootForm] = useState<RootForm>({
    workspaceId: "",
    rootPath: "",
    prefixes: "",
    operations: "Read",
  });
  const [rootFieldErrors, setRootFieldErrors] = useState<
    Partial<Record<keyof RootForm, string>>
  >({});
  const [rootBusy, setRootBusy] = useState(false);
  const [rootActionError, setRootActionError] = useState<{
    code: string;
    message: string;
  } | null>(null);
  const [rootNotice, setRootNotice] = useState<string | null>(null);
  const [confirmRootId, setConfirmRootId] = useState<string | null>(null);

  const [grantsState, setGrantsState] = useState<"loading" | "ready" | "error">(
    "loading",
  );
  const [grants, setGrants] = useState<WorkspaceGrant[]>([]);
  const [grantsError, setGrantsError] = useState<LoadFailure | null>(null);
  const [grantForm, setGrantForm] = useState<GrantForm>({
    grantId: "",
    workspaceId: "",
    prefixes: "",
    operations: "Read",
    expiresAt: "",
  });
  const [grantFieldErrors, setGrantFieldErrors] = useState<
    Partial<Record<keyof GrantForm, string>>
  >({});
  const [grantBusy, setGrantBusy] = useState(false);
  const [grantActionError, setGrantActionError] = useState<{
    code: string;
    message: string;
  } | null>(null);
  const [grantNotice, setGrantNotice] = useState<string | null>(null);
  const [confirmGrantId, setConfirmGrantId] = useState<string | null>(null);
  const [selectedGrantId, setSelectedGrantId] = useState<string | null>(null);

  const [commandsState, setCommandsState] = useState<
    "loading" | "ready" | "error"
  >("loading");
  const [commands, setCommands] = useState<WorkspaceCommand[]>([]);
  const [commandsError, setCommandsError] = useState<string | null>(null);

  const [browsePath, setBrowsePath] = useState("");
  const [browseBusy, setBrowseBusy] = useState<
    "list" | "stat" | "read" | null
  >(null);
  const [listResult, setListResult] = useState<WorkspaceListResult | null>(null);
  const [statResult, setStatResult] = useState<WorkspaceStatResult | null>(null);
  const [readResult, setReadResult] = useState<WorkspaceReadResult | null>(null);
  const [opError, setOpError] = useState<{
    code: string;
    message: string;
    action: string;
  } | null>(null);
  const [opNotice, setOpNotice] = useState<string | null>(null);

  const [writePath, setWritePath] = useState("");
  const [writeContent, setWriteContent] = useState("");
  const [writeExpectedHash, setWriteExpectedHash] = useState("");
  const [writeCreateOnly, setWriteCreateOnly] = useState(false);
  const [writeError, setWriteError] = useState<string | null>(null);
  const [writeConfirm, setWriteConfirm] = useState<WriteConfirmation | null>(null);
  const [writeBusy, setWriteBusy] = useState(false);
  const [writeResult, setWriteResult] = useState<WorkspaceWriteResult | null>(null);

  const [executePath, setExecutePath] = useState("");
  const [executeCommand, setExecuteCommand] = useState("");
  const [executeArgs, setExecuteArgs] = useState("");
  const [executeError, setExecuteError] = useState<string | null>(null);
  const [executeConfirm, setExecuteConfirm] =
    useState<ExecuteConfirmation | null>(null);
  const [executeBusy, setExecuteBusy] = useState(false);
  const [executeResult, setExecuteResult] =
    useState<WorkspaceExecuteResult | null>(null);

  const rootsEpoch = useRef(0);
  const grantsEpoch = useRef(0);
  const commandsEpoch = useRef(0);
  const cancelRootRef = useRef<HTMLButtonElement | null>(null);
  const cancelGrantRef = useRef<HTMLButtonElement | null>(null);
  const cancelWriteRef = useRef<HTMLButtonElement | null>(null);
  const cancelExecuteRef = useRef<HTMLButtonElement | null>(null);

  useFocusWhenOpen(confirmRootId !== null, cancelRootRef);
  useFocusWhenOpen(confirmGrantId !== null, cancelGrantRef);
  useFocusWhenOpen(writeConfirm !== null, cancelWriteRef);
  useFocusWhenOpen(executeConfirm !== null, cancelExecuteRef);
  useEscapeToCancel(confirmRootId !== null, () => {
    if (!rootBusy) {
      setConfirmRootId(null);
    }
  });
  useEscapeToCancel(confirmGrantId !== null, () => {
    if (!grantBusy) {
      setConfirmGrantId(null);
    }
  });
  useEscapeToCancel(writeConfirm !== null, () => {
    if (!writeBusy) {
      setWriteConfirm(null);
    }
  });
  useEscapeToCancel(executeConfirm !== null, () => {
    if (!executeBusy) {
      setExecuteConfirm(null);
    }
  });

  const loadRoots = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++rootsEpoch.current;
    setRootsState("loading");
    setRootsError(null);
    try {
      const loaded = await listWorkspaceRoots(signal);
      if (epoch !== rootsEpoch.current || signal?.aborted) {
        return;
      }
      setRoots(loaded);
      setRootsState("ready");
    } catch (error) {
      if (
        isAbortError(error) ||
        signal?.aborted ||
        epoch !== rootsEpoch.current
      ) {
        return;
      }
      setRootsState("error");
      setRootsError({
        message: errorMessageFor(error, ERROR_TABLE, locale.workspace.rootsLoadError),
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
        const loaded = await listWorkspaceGrants(agentId, signal);
        if (epoch !== grantsEpoch.current || signal?.aborted) {
          return;
        }
        setGrants(loaded);
        setSelectedGrantId((current) => {
          if (
            current !== null &&
            loaded.some(
              (grant) => grant.grantId === current && !grantIsRevoked(grant),
            )
          ) {
            return current;
          }
          return loaded.find((grant) => !grantIsRevoked(grant))?.grantId ?? null;
        });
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
          message: errorMessageFor(error, ERROR_TABLE, locale.workspace.grantsLoadError),
          offline: errorCode(error) === "Network",
        });
      }
    },
    [agentId],
  );

  const loadCommands = useCallback(async (signal?: AbortSignal) => {
    const epoch = ++commandsEpoch.current;
    setCommandsState("loading");
    setCommandsError(null);
    try {
      const loaded = await listWorkspaceCommands(signal);
      if (epoch !== commandsEpoch.current || signal?.aborted) {
        return;
      }
      setCommands(loaded);
      setExecuteCommand((current) =>
        current.length > 0 || loaded.length === 0 ? current : loaded[0].name,
      );
      setCommandsState("ready");
    } catch (error) {
      if (
        isAbortError(error) ||
        signal?.aborted ||
        epoch !== commandsEpoch.current
      ) {
        return;
      }
      setCommandsState("error");
      setCommandsError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Network),
      );
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void loadRoots(controller.signal);
    void loadGrants(controller.signal);
    void loadCommands(controller.signal);
    return () => {
      rootsEpoch.current += 1;
      grantsEpoch.current += 1;
      commandsEpoch.current += 1;
      controller.abort();
    };
  }, [loadRoots, loadGrants, loadCommands]);

  const selectedGrant =
    grants.find(
      (grant) => grant.grantId === selectedGrantId && !grantIsRevoked(grant),
    ) ?? null;

  const setRootField = (field: keyof RootForm, value: string) => {
    setRootForm((current) => ({ ...current, [field]: value }));
    setRootFieldErrors((current) => ({ ...current, [field]: undefined }));
    setRootActionError(null);
    setRootNotice(null);
  };

  const submitRoot = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (rootBusy) {
      return;
    }
    const workspaceId = rootForm.workspaceId.trim();
    const rootPath = rootForm.rootPath.trim();
    const prefixes = splitList(rootForm.prefixes);
    const operations = splitList(rootForm.operations);
    const errors: Partial<Record<keyof RootForm, string>> = {};
    if (!validWorkspaceId(workspaceId)) {
      errors.workspaceId = locale.workspace.invalidWorkspaceId;
    }
    if (rootPath.length === 0) {
      errors.rootPath = locale.workspace.fieldRequired;
    }
    if (prefixes.length === 0 || prefixes.length > 32) {
      errors.prefixes = locale.workspace.invalidList;
    }
    if (!validOperations(operations)) {
      errors.operations = locale.workspace.invalidOperations;
    }
    setRootFieldErrors(errors);
    setRootActionError(null);
    setRootNotice(null);
    if (Object.keys(errors).length > 0) {
      return;
    }

    setRootBusy(true);
    try {
      const created = await registerWorkspaceRoot({
        workspaceId,
        rootPath,
        allowedPrefixes: prefixes,
        allowedOperations: operations,
      });
      setRoots((current) =>
        [...current.filter((entry) => entry.workspaceId !== created.workspaceId), created]
          .sort((left, right) => left.workspaceId.localeCompare(right.workspaceId)),
      );
      setRootForm({ workspaceId: "", rootPath: "", prefixes: "", operations: "Read" });
      setRootNotice(locale.workspace.registeredNotice);
    } catch (error) {
      setRootActionError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setRootBusy(false);
    }
  };

  const confirmRevokeRoot = async (root: WorkspaceRoot) => {
    if (rootBusy) {
      return;
    }
    setRootBusy(true);
    setRootActionError(null);
    setRootNotice(null);
    try {
      const updated = await revokeWorkspaceRoot(root.workspaceId, root.version);
      setRoots((current) =>
        current.map((entry) =>
          entry.workspaceId === updated.workspaceId ? updated : entry,
        ),
      );
      setConfirmRootId(null);
      setRootNotice(locale.workspace.rootRevokedNotice);
    } catch (error) {
      setRootActionError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setRootBusy(false);
    }
  };

  const setGrantField = (field: keyof GrantForm, value: string) => {
    setGrantForm((current) => ({ ...current, [field]: value }));
    setGrantFieldErrors((current) => ({ ...current, [field]: undefined }));
    setGrantActionError(null);
    setGrantNotice(null);
  };

  const submitGrant = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (grantBusy) {
      return;
    }
    const workspaceId = grantForm.workspaceId.trim();
    const prefixes = splitList(grantForm.prefixes);
    const operations = splitList(grantForm.operations);
    const grantId = grantForm.grantId.trim();
    const errors: Partial<Record<keyof GrantForm, string>> = {};
    if (!validWorkspaceId(workspaceId)) {
      errors.workspaceId = locale.workspace.invalidWorkspaceId;
    }
    if (prefixes.length === 0 || prefixes.length > 32) {
      errors.prefixes = locale.workspace.invalidList;
    }
    if (!validOperations(operations)) {
      errors.operations = locale.workspace.invalidOperations;
    }
    let expiresAt: string | undefined;
    if (grantForm.expiresAt.length > 0) {
      const parsed = new Date(grantForm.expiresAt);
      if (Number.isNaN(parsed.getTime()) || parsed.getTime() <= Date.now()) {
        errors.expiresAt = locale.workspace.fieldRequired;
      } else {
        expiresAt = parsed.toISOString();
      }
    }
    setGrantFieldErrors(errors);
    setGrantActionError(null);
    setGrantNotice(null);
    if (Object.keys(errors).length > 0) {
      return;
    }

    setGrantBusy(true);
    try {
      const created = await issueWorkspaceGrant(agentId, {
        ...(grantId.length > 0 ? { grantId } : {}),
        workspaceId,
        relativePrefixes: prefixes,
        operations,
        ...(expiresAt !== undefined ? { expiresAt } : {}),
      });
      setGrants((current) => [
        created,
        ...current.filter((entry) => entry.grantId !== created.grantId),
      ]);
      setSelectedGrantId(created.grantId);
      setGrantForm({
        grantId: "",
        workspaceId: "",
        prefixes: "",
        operations: "Read",
        expiresAt: "",
      });
      setGrantNotice(locale.workspace.issuedNotice);
    } catch (error) {
      setGrantActionError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setGrantBusy(false);
    }
  };

  const confirmRevokeGrant = async (grant: WorkspaceGrant) => {
    if (grantBusy) {
      return;
    }
    setGrantBusy(true);
    setGrantActionError(null);
    setGrantNotice(null);
    try {
      const updated = await revokeWorkspaceGrant(
        agentId,
        grant.grantId,
        grant.version,
      );
      setGrants((current) =>
        current.map((entry) =>
          entry.grantId === updated.grantId ? updated : entry,
        ),
      );
      setSelectedGrantId((current) =>
        current === updated.grantId ? null : current,
      );
      setConfirmGrantId(null);
      setGrantNotice(locale.workspace.grantRevokedNotice);
    } catch (error) {
      setGrantActionError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      });
    } finally {
      setGrantBusy(false);
    }
  };

  const runOperation = async (
    action: "list" | "stat" | "read",
  ): Promise<void> => {
    if (selectedGrant === null || browseBusy !== null) {
      return;
    }
    const relativePath = browsePath.trim();
    if (!safePath(relativePath)) {
      setOpError({
        code: "InvalidRequest",
        message: locale.workspace.invalidPath,
        action,
      });
      return;
    }
    setBrowseBusy(action);
    setOpError(null);
    setOpNotice(null);
    try {
      if (action === "list") {
        const result = await workspaceList(agentId, {
          grantId: selectedGrant.grantId,
          relativePath,
        });
        setListResult(result);
        setStatResult(null);
        setReadResult(null);
      } else if (action === "stat") {
        const result = await workspaceStat(agentId, {
          grantId: selectedGrant.grantId,
          relativePath,
        });
        setStatResult(result);
        setListResult(null);
        setReadResult(null);
      } else {
        const result = await workspaceRead(agentId, {
          grantId: selectedGrant.grantId,
          relativePath,
        });
        setReadResult(result);
        setListResult(null);
        setStatResult(null);
      }
    } catch (error) {
      setOpError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
        action,
      });
    } finally {
      setBrowseBusy(null);
    }
  };

  const readEntry = async (relativePath: string): Promise<void> => {
    if (selectedGrant === null || browseBusy !== null) {
      return;
    }
    setBrowsePath(relativePath);
    setBrowseBusy("read");
    setOpError(null);
    setOpNotice(null);
    try {
      const result = await workspaceRead(agentId, {
        grantId: selectedGrant.grantId,
        relativePath,
      });
      setReadResult(result);
      setListResult(null);
      setStatResult(null);
    } catch (error) {
      setOpError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
        action: "read",
      });
    } finally {
      setBrowseBusy(null);
    }
  };

  const reviewWrite = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (selectedGrant === null || writeBusy) {
      return;
    }
    const relativePath = writePath.trim();
    const expected = writeExpectedHash.trim();
    if (!safePath(relativePath)) {
      setWriteError(locale.workspace.invalidPath);
      return;
    }
    const bytes = new TextEncoder().encode(writeContent).length;
    if (
      writeContent.includes("\0") ||
      bytes > 65_536 ||
      Array.from(writeContent).some((character) => {
        const code = character.charCodeAt(0);
        return code < 32 && character !== "\n" && character !== "\r" && character !== "\t";
      })
    ) {
      setWriteError(locale.workspace.invalidContent);
      return;
    }
    if (expected.length > 0 && !validHexHash(expected)) {
      setWriteError(locale.workspace.writeFieldHashInvalid);
      return;
    }
    setWriteError(null);
    setOpNotice(null);
    setWriteResult(null);
    setWriteConfirm({
      grantId: selectedGrant.grantId,
      relativePath,
      content: writeContent,
      expectedSha256: expected,
      createOnly: writeCreateOnly,
    });
  };

  const confirmWrite = async () => {
    if (writeConfirm === null || writeBusy) {
      return;
    }
    setWriteBusy(true);
    setWriteError(null);
    setOpNotice(null);
    try {
      const result = await workspaceWrite(agentId, {
        grantId: writeConfirm.grantId,
        relativePath: writeConfirm.relativePath,
        content: writeConfirm.content,
        ...(writeConfirm.expectedSha256.length > 0
          ? { expectedSha256: writeConfirm.expectedSha256 }
          : {}),
        createOnly: writeConfirm.createOnly,
      });
      setWriteResult(result);
      setWriteConfirm(null);
      setOpNotice(
        locale.workspace.writtenNotice.replace(
          "{bytes}",
          String(result.sizeBytes),
        ),
      );
    } catch (error) {
      setWriteError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
      setOpError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
        action: "write",
      });
    } finally {
      setWriteBusy(false);
    }
  };

  const reviewExecute = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (selectedGrant === null || executeBusy) {
      return;
    }
    const relativePath = executePath.trim();
    const command = executeCommand.trim();
    if (!safePath(relativePath)) {
      setExecuteError(locale.workspace.invalidPath);
      return;
    }
    if (command.length === 0) {
      setExecuteError(locale.workspace.fieldRequired);
      return;
    }
    const argumentsList = splitList(executeArgs);
    const definition = commands.find((entry) => entry.name === command);
    if (
      definition !== undefined &&
      argumentsList.some(
        (argument) => !definition.allowedArguments.includes(argument),
      )
    ) {
      setExecuteError(locale.workspace.invalidList);
      return;
    }
    setExecuteError(null);
    setOpNotice(null);
    setExecuteResult(null);
    setExecuteConfirm({
      grantId: selectedGrant.grantId,
      relativePath,
      command,
      arguments: argumentsList,
    });
  };

  const confirmExecute = async () => {
    if (executeConfirm === null || executeBusy) {
      return;
    }
    setExecuteBusy(true);
    setExecuteError(null);
    setOpNotice(null);
    try {
      const result = await workspaceExecute(agentId, {
        grantId: executeConfirm.grantId,
        relativePath: executeConfirm.relativePath,
        command: executeConfirm.command,
        arguments: executeConfirm.arguments,
      });
      setExecuteResult(result);
      setExecuteConfirm(null);
      setOpNotice(locale.workspace.executedNotice);
    } catch (error) {
      setExecuteError(
        errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
      );
      setOpError({
        code: errorCode(error),
        message: errorMessageFor(error, ERROR_TABLE, ERROR_TABLE.Unknown),
        action: "execute",
      });
    } finally {
      setExecuteBusy(false);
    }
  };

  return (
    <div
      className="grid min-w-0 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_440px]"
      data-workspace="view"
    >
      <div className="flex min-w-0 flex-col gap-4">
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-workspace="roots"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.workspace.rootsTitle}
            </CardTitle>
            <CardAction>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={rootsState === "loading"}
                onClick={() => {
                  setRootNotice(null);
                  void loadRoots();
                }}
                className="shape-control control-outline h-11"
                data-workspace-action="refresh-roots"
              >
                {rootsState === "loading"
                  ? locale.inbox.refreshing
                  : locale.inbox.refresh}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            <p className="text-break text-xs text-muted-foreground">
              {locale.workspace.defaultBoundaryNote}
            </p>
            {rootNotice !== null ? (
              <p role="status" className="text-sm text-success" data-workspace="root-notice">
                {rootNotice}
              </p>
            ) : null}
            {rootActionError !== null ? (
              <p
                role="alert"
                className="text-break text-sm text-destructive"
                data-workspace="root-error"
                data-error-code={rootActionError.code}
              >
                {rootActionError.message}
              </p>
            ) : null}
            {rootsState === "loading" ? (
              <p
                role="status"
                className="text-sm text-muted-foreground"
                data-workspace="roots-loading"
              >
                {locale.workspace.rootsLoading}
              </p>
            ) : null}
            {rootsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                data-workspace="roots-error"
                data-error-kind={rootsError?.offline ? "network" : "http"}
              >
                <p className="text-sm text-destructive">
                  {rootsError?.message ?? locale.workspace.rootsLoadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={() => {
                    void loadRoots();
                  }}
                  data-workspace-action="retry-roots"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}
            {rootsState === "ready" && roots.length === 0 ? (
              <div className="flex flex-col gap-1" data-workspace="roots-empty">
                <p className="text-sm font-medium">
                  {locale.workspace.rootsEmptyTitle}
                </p>
                <p className="text-sm text-muted-foreground">
                  {locale.workspace.rootsEmptyBody}
                </p>
              </div>
            ) : null}
            {rootsState === "ready" && roots.length > 0 ? (
              <ul className="flex flex-col" data-workspace="root-list">
                {roots.map((root) => {
                  const revoked = rootIsRevoked(root);
                  const confirming = confirmRootId === root.workspaceId;
                  return (
                    <li
                      key={root.workspaceId}
                      className="flex flex-col gap-2 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-workspace-root={root.workspaceId}
                      data-root-state={root.state}
                      data-root-revoked={String(revoked)}
                    >
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                        <span className="text-break text-sm font-medium">
                          {root.workspaceId}
                        </span>
                        <span className="text-xs text-muted-foreground">
                          {locale.workspace.rootStateLabel}:{" "}
                          {revoked
                            ? locale.workspace.rootRevokedBadge
                            : rootStateLabel(root.state)}
                        </span>
                        <span className="text-xs text-muted-foreground">
                          {locale.workspace.rootVersionLabel.replace(
                            "{version}",
                            String(root.version),
                          )}
                        </span>
                      </div>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                          <dt className="text-muted-foreground">
                            {locale.workspace.rootPathValueLabel}
                          </dt>
                          <dd className="text-break font-mono">{root.rootPath}</dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.rootPrefixesLabel}
                          </dt>
                          <dd className="text-break">
                            {root.allowedPrefixes.join(", ")}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.rootOperationsLabel}
                          </dt>
                          <dd className="text-break">
                            {operationsLabel(root.allowedOperations)}
                          </dd>
                        </div>
                      </dl>
                      {confirming ? (
                        <section
                          role="alertdialog"
                          aria-labelledby={`${confirmRootTitleId}-${root.workspaceId}`}
                          className="flex flex-col gap-2 border-l-2 border-warning pl-3"
                          data-workspace="confirm-revoke-root"
                        >
                          <h3
                            id={`${confirmRootTitleId}-${root.workspaceId}`}
                            className="text-sm font-medium"
                          >
                            {locale.workspace.confirmRevokeRootTitle}
                          </h3>
                          <p className="text-break text-sm text-muted-foreground">
                            {locale.workspace.confirmRevokeRootBody.replace(
                              "{workspaceId}",
                              root.workspaceId,
                            )}
                          </p>
                          <div className="flex flex-wrap gap-2">
                            <Button
                              type="button"
                              variant="primary"
                              size="md"
                              disabled={rootBusy}
                              onClick={() => {
                                void confirmRevokeRoot(root);
                              }}
                              className="shape-control h-11"
                              data-workspace-action="confirm-revoke-root"
                            >
                              {rootBusy
                                ? locale.workspace.revokingRoot
                                : locale.workspace.confirmRevokeRoot}
                            </Button>
                            <Button
                              ref={cancelRootRef}
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={rootBusy}
                              onClick={() => setConfirmRootId(null)}
                              className="shape-control control-outline h-11"
                              data-workspace-action="cancel-revoke-root"
                            >
                              {locale.workspace.cancel}
                            </Button>
                          </div>
                        </section>
                      ) : null}
                      {!revoked ? (
                        <div>
                          <Button
                            type="button"
                            variant="secondary"
                            size="md"
                            disabled={rootBusy}
                            onClick={() => setConfirmRootId(root.workspaceId)}
                            className="shape-control control-outline h-11"
                            data-workspace-action="revoke-root"
                            data-workspace-id={root.workspaceId}
                          >
                            {locale.workspace.revokeRoot}
                          </Button>
                        </div>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : null}

            <form
              onSubmit={(event) => {
                void submitRoot(event);
              }}
              noValidate
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-workspace="register-root"
            >
              <h3 className="font-heading text-base">
                {locale.workspace.register}
              </h3>
              <Input
                label={locale.workspace.workspaceIdLabel}
                placeholder={locale.workspace.workspaceIdPlaceholder}
                value={rootForm.workspaceId}
                onChange={(value) => setRootField("workspaceId", value)}
                error={rootFieldErrors.workspaceId}
                reserveErrorLine
                disabled={rootBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="root-workspace-id"
              />
              <Input
                label={locale.workspace.rootPathLabel}
                placeholder={locale.workspace.rootPathPlaceholder}
                value={rootForm.rootPath}
                onChange={(value) => setRootField("rootPath", value)}
                error={rootFieldErrors.rootPath}
                reserveErrorLine
                disabled={rootBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="root-path"
              />
              <Input
                label={locale.workspace.prefixesLabel}
                value={rootForm.prefixes}
                onChange={(value) => setRootField("prefixes", value)}
                error={rootFieldErrors.prefixes}
                reserveErrorLine
                disabled={rootBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="root-prefixes"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.workspace.prefixesHint}
              </p>
              <Input
                label={locale.workspace.operationsLabel}
                value={rootForm.operations}
                onChange={(value) => setRootField("operations", value)}
                error={rootFieldErrors.operations}
                reserveErrorLine
                disabled={rootBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="root-operations"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.workspace.operationsHint}
              </p>
              <div>
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={rootBusy}
                  className="shape-control h-11 w-full sm:w-auto"
                  data-workspace-action="register-root"
                >
                  {rootBusy
                    ? locale.workspace.registering
                    : locale.workspace.register}
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>

        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-workspace="grants"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.workspace.grantsTitle}
            </CardTitle>
            <CardAction>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={grantsState === "loading"}
                onClick={() => {
                  setGrantNotice(null);
                  void loadGrants();
                }}
                className="shape-control control-outline h-11"
                data-workspace-action="refresh-grants"
              >
                {grantsState === "loading"
                  ? locale.inbox.refreshing
                  : locale.inbox.refresh}
              </Button>
            </CardAction>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            <p className="text-break text-xs text-muted-foreground">
              {locale.workspace.grantsHint}
            </p>
            {grantNotice !== null ? (
              <p role="status" className="text-sm text-success" data-workspace="grant-notice">
                {grantNotice}
              </p>
            ) : null}
            {grantActionError !== null ? (
              <p
                role="alert"
                className="text-break text-sm text-destructive"
                data-workspace="grant-error"
                data-error-code={grantActionError.code}
              >
                {grantActionError.message}
              </p>
            ) : null}
            {grantsState === "loading" ? (
              <p
                role="status"
                className="text-sm text-muted-foreground"
                data-workspace="grants-loading"
              >
                {locale.workspace.grantsLoading}
              </p>
            ) : null}
            {grantsState === "error" ? (
              <div
                role="alert"
                className="flex flex-col items-start gap-3 border-l-2 border-destructive pl-3"
                data-workspace="grants-error"
                data-error-kind={grantsError?.offline ? "network" : "http"}
              >
                <p className="text-sm text-destructive">
                  {grantsError?.message ?? locale.workspace.grantsLoadError}
                </p>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  className="shape-control control-outline h-11"
                  onClick={() => {
                    void loadGrants();
                  }}
                  data-workspace-action="retry-grants"
                >
                  {locale.boot.retry}
                </Button>
              </div>
            ) : null}
            {grantsState === "ready" && grants.length === 0 ? (
              <div className="flex flex-col gap-1" data-workspace="grants-empty">
                <p className="text-sm font-medium">
                  {locale.workspace.grantsEmptyTitle}
                </p>
                <p className="text-sm text-muted-foreground">
                  {locale.workspace.grantsEmptyBody}
                </p>
              </div>
            ) : null}
            {grantsState === "ready" && grants.length > 0 ? (
              <ul className="flex flex-col" data-workspace="grant-list">
                {grants.map((grant) => {
                  const revoked = grantIsRevoked(grant);
                  const selected = grant.grantId === selectedGrantId;
                  const confirming = confirmGrantId === grant.grantId;
                  return (
                    <li
                      key={grant.grantId}
                      className="flex flex-col gap-2 border-b border-border/70 py-4 first:pt-0 last:border-b-0 last:pb-0"
                      data-workspace-grant={grant.grantId}
                      data-grant-revoked={String(revoked)}
                      data-grant-selected={String(selected)}
                    >
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                        <span className="text-break font-mono text-xs">
                          {grant.grantId}
                        </span>
                        <span className="text-xs text-muted-foreground">
                          {locale.workspace.rootVersionLabel.replace(
                            "{version}",
                            String(grant.version),
                          )}
                        </span>
                        {revoked ? (
                          <span className="text-xs text-destructive">
                            {locale.workspace.grantRevokedBadge}
                          </span>
                        ) : null}
                      </div>
                      <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-2">
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.grantWorkspaceLabel}
                          </dt>
                          <dd className="text-break">{grant.workspaceId}</dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.grantExpiresLabel}
                          </dt>
                          <dd className="text-break">
                            {grant.expiresAt != null
                              ? locale.workspace.grantExpiresValue.replace(
                                  "{date}",
                                  formatDateTime(grant.expiresAt),
                                )
                              : locale.workspace.grantNoExpiry}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.grantPrefixesLabelShort}
                          </dt>
                          <dd className="text-break">
                            {grant.relativePrefixes.join(", ")}
                          </dd>
                        </div>
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <dt className="text-muted-foreground">
                            {locale.workspace.grantOperationsLabelShort}
                          </dt>
                          <dd className="text-break">
                            {operationsLabel(grant.operations)}
                          </dd>
                        </div>
                      </dl>
                      {confirming ? (
                        <section
                          role="alertdialog"
                          aria-labelledby={`${confirmGrantTitleId}-${grant.grantId}`}
                          className="flex flex-col gap-2 border-l-2 border-warning pl-3"
                          data-workspace="confirm-revoke-grant"
                        >
                          <h3
                            id={`${confirmGrantTitleId}-${grant.grantId}`}
                            className="text-sm font-medium"
                          >
                            {locale.workspace.confirmRevokeGrantTitle}
                          </h3>
                          <p className="text-break text-sm text-muted-foreground">
                            {locale.workspace.confirmRevokeGrantBody
                              .replace("{grantId}", grant.grantId)
                              .replace(
                                "{prefixes}",
                                grant.relativePrefixes.join(", "),
                              )
                              .replace(
                                "{operations}",
                                operationsLabel(grant.operations),
                              )}
                          </p>
                          <div className="flex flex-wrap gap-2">
                            <Button
                              type="button"
                              variant="primary"
                              size="md"
                              disabled={grantBusy}
                              onClick={() => {
                                void confirmRevokeGrant(grant);
                              }}
                              className="shape-control h-11"
                              data-workspace-action="confirm-revoke-grant"
                            >
                              {grantBusy
                                ? locale.workspace.revokingGrant
                                : locale.workspace.confirmRevokeGrant}
                            </Button>
                            <Button
                              ref={cancelGrantRef}
                              type="button"
                              variant="secondary"
                              size="md"
                              disabled={grantBusy}
                              onClick={() => setConfirmGrantId(null)}
                              className="shape-control control-outline h-11"
                              data-workspace-action="cancel-revoke-grant"
                            >
                              {locale.workspace.cancel}
                            </Button>
                          </div>
                        </section>
                      ) : null}
                      {!revoked ? (
                        <div className="flex flex-wrap gap-2">
                          <Button
                            type="button"
                            variant={selected ? "primary" : "secondary"}
                            size="md"
                            aria-pressed={selected}
                            onClick={() => {
                              setSelectedGrantId(grant.grantId);
                              setOpError(null);
                              setOpNotice(null);
                            }}
                            className="shape-control control-outline h-11"
                            data-workspace-action="select-grant"
                            data-grant-id={grant.grantId}
                          >
                            {locale.workspace.selectGrant}
                          </Button>
                          <Button
                            type="button"
                            variant="secondary"
                            size="md"
                            disabled={grantBusy}
                            onClick={() => setConfirmGrantId(grant.grantId)}
                            className="shape-control control-outline h-11"
                            data-workspace-action="revoke-grant"
                            data-grant-id={grant.grantId}
                          >
                            {locale.workspace.revokeGrant}
                          </Button>
                        </div>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            ) : null}

            <form
              onSubmit={(event) => {
                void submitGrant(event);
              }}
              noValidate
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-workspace="issue-grant"
            >
              <h3 className="font-heading text-base">
                {locale.workspace.issueGrant}
              </h3>
              <Input
                label={locale.workspace.grantIdLabel}
                value={grantForm.grantId}
                onChange={(value) => setGrantField("grantId", value)}
                disabled={grantBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="grant-id"
              />
              <Input
                label={locale.workspace.grantWorkspaceLabel}
                value={grantForm.workspaceId}
                onChange={(value) => setGrantField("workspaceId", value)}
                error={grantFieldErrors.workspaceId}
                reserveErrorLine
                disabled={grantBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="grant-workspace-id"
              />
              <Input
                label={locale.workspace.grantPrefixesLabel}
                value={grantForm.prefixes}
                onChange={(value) => setGrantField("prefixes", value)}
                error={grantFieldErrors.prefixes}
                reserveErrorLine
                disabled={grantBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="grant-prefixes"
              />
              <Input
                label={locale.workspace.grantOperationsLabel}
                value={grantForm.operations}
                onChange={(value) => setGrantField("operations", value)}
                error={grantFieldErrors.operations}
                reserveErrorLine
                disabled={grantBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="grant-operations"
              />
              <Input
                type="datetime-local"
                label={locale.workspace.grantExpiresLabel}
                value={grantForm.expiresAt}
                onChange={(value) => setGrantField("expiresAt", value)}
                error={grantFieldErrors.expiresAt}
                reserveErrorLine
                disabled={grantBusy}
                classNames={inputClassNames}
                data-workspace-field="grant-expires-at"
              />
              <div>
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={grantBusy}
                  className="shape-control h-11 w-full sm:w-auto"
                  data-workspace-action="issue-grant"
                >
                  {grantBusy
                    ? locale.workspace.issuingGrant
                    : locale.workspace.issueGrant}
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>
      </div>

      <div className="flex min-w-0 flex-col gap-4">
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-card border-border bg-card"
          data-workspace="browser"
        >
          <CardHeader>
            <CardTitle as="h2" className="font-heading text-lg">
              {locale.workspace.browserTitle}
            </CardTitle>
          </CardHeader>
          <CardContent className="flex flex-col gap-4">
            <p className="text-break text-xs text-muted-foreground">
              {locale.workspace.browserHint}
            </p>
            <div className="flex min-w-0 flex-col gap-1">
              <span className="text-xs text-muted-foreground">
                {locale.workspace.selectedGrantLabel}
              </span>
              <span
                className="text-break font-mono text-xs"
                data-workspace="selected-grant"
              >
                {selectedGrant !== null
                  ? `${selectedGrant.grantId} · ${selectedGrant.workspaceId} · ${selectedGrant.relativePrefixes.join(", ")} · ${operationsLabel(selectedGrant.operations)}`
                  : locale.workspace.noGrantSelected}
              </span>
            </div>
            {opNotice !== null ? (
              <p role="status" className="text-sm text-success" data-workspace="op-notice">
                {opNotice}
              </p>
            ) : null}
            {opError !== null ? (
              <p
                role="alert"
                className="text-break border-l-2 border-destructive pl-3 text-sm text-destructive"
                data-workspace="op-error"
                data-error-code={opError.code}
                data-workspace-op={opError.action}
              >
                {opError.message}
              </p>
            ) : null}
            <Input
              label={locale.workspace.relativePathLabel}
              placeholder={locale.workspace.relativePathPlaceholder}
              value={browsePath}
              onChange={(value) => setBrowsePath(value)}
              disabled={browseBusy !== null}
              autoComplete="off"
              classNames={inputClassNames}
              data-workspace-field="browse-path"
            />
            <div className="flex flex-wrap gap-2">
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={selectedGrant === null || browseBusy !== null}
                onClick={() => {
                  void runOperation("list");
                }}
                className="shape-control control-outline h-11"
                data-workspace-action="list"
              >
                {browseBusy === "list"
                  ? locale.workspace.listing
                  : locale.workspace.list}
              </Button>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={selectedGrant === null || browseBusy !== null}
                onClick={() => {
                  void runOperation("stat");
                }}
                className="shape-control control-outline h-11"
                data-workspace-action="stat"
              >
                {browseBusy === "stat"
                  ? locale.workspace.statting
                  : locale.workspace.stat}
              </Button>
              <Button
                type="button"
                variant="secondary"
                size="md"
                disabled={selectedGrant === null || browseBusy !== null}
                onClick={() => {
                  void runOperation("read");
                }}
                className="shape-control control-outline h-11"
                data-workspace-action="read"
              >
                {browseBusy === "read"
                  ? locale.workspace.reading
                  : locale.workspace.read}
              </Button>
            </div>

            {listResult !== null ? (
              <div className="flex flex-col gap-2 border-t border-border pt-3" data-workspace="list-result">
                <p role="status" className="text-xs text-muted-foreground">
                  {locale.workspace.entriesSummary.replace(
                    "{count}",
                    String(listResult.entries.length),
                  )}
                </p>
                {listResult.truncated ? (
                  <p className="text-xs text-warning">
                    {locale.workspace.entriesTruncated}
                  </p>
                ) : null}
                {listResult.entries.length === 0 ? (
                  <p className="text-sm text-muted-foreground">
                    {locale.workspace.entriesEmpty}
                  </p>
                ) : (
                  <ul className="flex flex-col" data-workspace="entries">
                    {listResult.entries.map((entry) => (
                      <li
                        key={entry.relativePath}
                        className="flex flex-wrap items-center justify-between gap-2 border-b border-border/70 py-2 last:border-b-0"
                        data-workspace-entry={entry.relativePath}
                        data-entry-kind={entry.kind}
                      >
                        <div className="flex min-w-0 flex-col gap-0.5">
                          <span className="text-break text-sm">
                            {entry.name}
                          </span>
                          <span className="text-break text-xs text-muted-foreground">
                            {entry.kind === "directory"
                              ? locale.workspace.entryKindDirectory
                              : locale.workspace.entryKindFile}
                            {entry.sizeBytes != null
                              ? ` · ${locale.workspace.entrySize.replace(
                                  "{bytes}",
                                  String(entry.sizeBytes),
                                )}`
                              : ""}
                          </span>
                        </div>
                        {entry.kind === "file" ? (
                          <Button
                            type="button"
                            variant="secondary"
                            size="sm"
                            disabled={browseBusy !== null}
                            onClick={() => {
                              void readEntry(entry.relativePath);
                            }}
                            className="shape-control control-outline h-11"
                            data-workspace-action="read-entry"
                            data-path={entry.relativePath}
                          >
                            {locale.workspace.entryRead}
                          </Button>
                        ) : null}
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            ) : null}

            {statResult !== null ? (
              <dl
                className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 border-t border-border pt-3 text-xs sm:grid-cols-2"
                data-workspace="stat-result"
              >
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">
                    {locale.workspace.relativePathLabel}
                  </dt>
                  <dd className="text-break">{statResult.relativePath}</dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">
                    {locale.workspace.statKind}
                  </dt>
                  <dd className="text-break">{statKindLabel(statResult.kind)}</dd>
                </div>
                <div className="flex min-w-0 flex-col gap-0.5">
                  <dt className="text-muted-foreground">
                    {locale.workspace.statSize}
                  </dt>
                  <dd className="text-break">
                    {statResult.sizeBytes != null
                      ? locale.workspace.entrySize.replace(
                          "{bytes}",
                          String(statResult.sizeBytes),
                        )
                      : locale.workspace.noRoots}
                  </dd>
                </div>
                {statResult.sha256 != null ? (
                  <div className="flex min-w-0 flex-col gap-0.5 sm:col-span-2">
                    <dt className="text-muted-foreground">
                      {locale.workspace.statHash}
                    </dt>
                    <dd className="text-break font-mono">{statResult.sha256}</dd>
                  </div>
                ) : null}
              </dl>
            ) : null}

            {readResult !== null ? (
              <div className="flex flex-col gap-2 border-t border-border pt-3" data-workspace="read-result">
                <span className="text-sm font-medium">
                  {locale.workspace.readTitle}
                </span>
                <p className="text-break text-xs text-muted-foreground">
                  {locale.workspace.readMeta
                    .replace("{bytes}", String(readResult.sizeBytes))
                    .replace("{hash}", readResult.sha256)}
                </p>
                <pre
                  className="scroll-region max-h-64 min-w-0 overflow-auto whitespace-pre-wrap break-words border border-border/70 bg-muted/40 p-3 font-mono text-xs"
                  data-workspace="read-content"
                >
                  {readResult.content.length > 0
                    ? readResult.content
                    : locale.workspace.outputNone}
                </pre>
              </div>
            ) : null}

            <form
              onSubmit={reviewWrite}
              noValidate
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-workspace="write"
            >
              <h3 className="font-heading text-base">
                {locale.workspace.writeTitle}
              </h3>
              <Input
                label={locale.workspace.relativePathLabel}
                placeholder={locale.workspace.relativePathPlaceholder}
                value={writePath}
                onChange={(value) => {
                  setWritePath(value);
                  setWriteError(null);
                  setWriteConfirm(null);
                }}
                disabled={writeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="write-path"
              />
              <Input
                label={locale.workspace.writeContentLabel}
                value={writeContent}
                onChange={(value) => {
                  setWriteContent(value);
                  setWriteError(null);
                  setWriteConfirm(null);
                }}
                disabled={writeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="write-content"
              />
              <Input
                label={locale.workspace.writeExpectedHashLabel}
                value={writeExpectedHash}
                onChange={(value) => {
                  setWriteExpectedHash(value);
                  setWriteError(null);
                  setWriteConfirm(null);
                }}
                disabled={writeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="write-expected-hash"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.workspace.writeExpectedHashHint}
              </p>
              <Switch
                checked={writeCreateOnly}
                disabled={writeBusy}
                onCheckedChange={(checked) => {
                  setWriteCreateOnly(checked);
                  setWriteConfirm(null);
                }}
                label={locale.workspace.writeCreateOnly}
              />
              {writeError !== null ? (
                <p
                  role="alert"
                  className="text-break text-sm text-destructive"
                  data-workspace="write-error"
                >
                  {writeError}
                </p>
              ) : null}
              {writeConfirm !== null ? (
                <section
                  role="alertdialog"
                  aria-labelledby={confirmWriteTitleId}
                  className="flex flex-col gap-2 border-l-2 border-warning pl-3"
                  data-workspace="confirm-write"
                >
                  <h3 id={confirmWriteTitleId} className="text-sm font-medium">
                    {locale.workspace.confirmWriteTitle}
                  </h3>
                  <p className="text-break text-sm text-muted-foreground">
                    {locale.workspace.confirmWriteBody
                      .replace("{path}", writeConfirm.relativePath)
                      .replace(
                        "{workspaceId}",
                        selectedGrant?.workspaceId ?? "",
                      )}
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      type="button"
                      variant="primary"
                      size="md"
                      disabled={writeBusy}
                      onClick={() => {
                        void confirmWrite();
                      }}
                      className="shape-control h-11"
                      data-workspace-action="confirm-write"
                    >
                      {writeBusy
                        ? locale.workspace.writing
                        : locale.workspace.confirmWrite}
                    </Button>
                    <Button
                      ref={cancelWriteRef}
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={writeBusy}
                      onClick={() => setWriteConfirm(null)}
                      className="shape-control control-outline h-11"
                      data-workspace-action="cancel-write"
                    >
                      {locale.workspace.cancel}
                    </Button>
                  </div>
                </section>
              ) : null}
              <div>
                <Button
                  type="submit"
                  variant="primary"
                  size="md"
                  disabled={
                    selectedGrant === null || writeBusy || writeConfirm !== null
                  }
                  className="shape-control h-11 w-full sm:w-auto"
                  data-workspace-action="review-write"
                >
                  {locale.workspace.write}
                </Button>
              </div>
              {writeResult !== null ? (
                <dl
                  className="grid min-w-0 grid-cols-1 gap-2 text-xs"
                  data-workspace="write-result"
                >
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <dt className="text-muted-foreground">
                      {locale.workspace.writeHashLabel}
                    </dt>
                    <dd className="text-break font-mono">{writeResult.sha256}</dd>
                  </div>
                </dl>
              ) : null}
            </form>

            <form
              onSubmit={reviewExecute}
              noValidate
              className="flex flex-col gap-3 border-t border-border pt-4"
              data-workspace="execute"
            >
              <h3 className="font-heading text-base">
                {locale.workspace.executeTitle}
              </h3>
              <p className="text-break text-xs text-muted-foreground">
                {locale.workspace.executeHint}
              </p>
              {commandsState === "loading" ? (
                <p
                  role="status"
                  className="text-xs text-muted-foreground"
                  data-workspace="commands-loading"
                >
                  {locale.inbox.loading}
                </p>
              ) : null}
              {commandsState === "error" ? (
                <p role="alert" className="text-xs text-warning">
                  {commandsError ?? locale.workspace.executeUnavailable}
                </p>
              ) : null}
              {commandsState === "ready" ? (
                <div className="flex flex-col gap-1" data-workspace="commands">
                  <span className="text-xs text-muted-foreground">
                    {locale.workspace.commandsLabel}
                  </span>
                  {commands.length === 0 ? (
                    <p
                      className="text-break text-xs text-warning"
                      data-workspace="execute-unavailable"
                    >
                      {locale.workspace.executeUnavailable}
                    </p>
                  ) : (
                    <ul className="flex flex-col gap-1">
                      {commands.map((command) => (
                        <li
                          key={command.name}
                          className="text-break text-xs"
                          data-workspace-command={command.name}
                        >
                          <span className="font-medium">{command.name}</span>
                          <span className="text-muted-foreground">
                            {" "}
                            ·{" "}
                            {command.allowedArguments.length > 0
                              ? locale.workspace.allowedArgsLabel.replace(
                                  "{args}",
                                  command.allowedArguments.join(", "),
                                )
                              : locale.workspace.allowedArgumentsNone}
                          </span>
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              ) : null}
              <Input
                label={locale.workspace.relativePathLabel}
                placeholder={locale.workspace.relativePathPlaceholder}
                value={executePath}
                onChange={(value) => {
                  setExecutePath(value);
                  setExecuteError(null);
                  setExecuteConfirm(null);
                }}
                disabled={executeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="execute-path"
              />
              <Input
                label={locale.workspace.commandLabel}
                value={executeCommand}
                onChange={(value) => {
                  setExecuteCommand(value);
                  setExecuteError(null);
                  setExecuteConfirm(null);
                }}
                disabled={executeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="execute-command"
              />
              <Input
                label={locale.workspace.argumentsLabel}
                value={executeArgs}
                onChange={(value) => {
                  setExecuteArgs(value);
                  setExecuteError(null);
                  setExecuteConfirm(null);
                }}
                disabled={executeBusy}
                autoComplete="off"
                classNames={inputClassNames}
                data-workspace-field="execute-arguments"
              />
              <p className="px-1 text-xs text-muted-foreground">
                {locale.workspace.argumentsHint}
              </p>
              {executeError !== null ? (
                <p
                  role="alert"
                  className="text-break text-sm text-destructive"
                  data-workspace="execute-error"
                >
                  {executeError}
                </p>
              ) : null}
              {executeConfirm !== null ? (
                <section
                  role="alertdialog"
                  aria-labelledby={confirmExecuteTitleId}
                  className="flex flex-col gap-2 border-l-2 border-warning pl-3"
                  data-workspace="confirm-execute"
                >
                  <h3 id={confirmExecuteTitleId} className="text-sm font-medium">
                    {locale.workspace.confirmExecuteTitle}
                  </h3>
                  <p className="text-break text-sm text-muted-foreground">
                    {locale.workspace.confirmExecuteBody
                      .replace("{command}", executeConfirm.command)
                      .replace("{path}", executeConfirm.relativePath)
                      .replace("{grantId}", executeConfirm.grantId)}
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      type="button"
                      variant="primary"
                      size="md"
                      disabled={executeBusy}
                      onClick={() => {
                        void confirmExecute();
                      }}
                      className="shape-control h-11"
                      data-workspace-action="confirm-execute"
                    >
                      {executeBusy
                        ? locale.workspace.executing
                        : locale.workspace.confirmExecute}
                    </Button>
                    <Button
                      ref={cancelExecuteRef}
                      type="button"
                      variant="secondary"
                      size="md"
                      disabled={executeBusy}
                      onClick={() => setExecuteConfirm(null)}
                      className="shape-control control-outline h-11"
                      data-workspace-action="cancel-execute"
                    >
                      {locale.workspace.cancel}
                    </Button>
                  </div>
                </section>
              ) : null}
              <div>
                <Button
                  type="submit"
                  variant="secondary"
                  size="md"
                  disabled={
                    selectedGrant === null ||
                    executeBusy ||
                    commandsState !== "ready" ||
                    commands.length === 0 ||
                    executeConfirm !== null
                  }
                  className="shape-control control-outline h-11 w-full sm:w-auto"
                  data-workspace-action="review-execute"
                >
                  {locale.workspace.execute}
                </Button>
              </div>
              {executeResult !== null ? (
                <div className="flex flex-col gap-2" data-workspace="execute-result">
                  <dl className="grid min-w-0 grid-cols-1 gap-x-4 gap-y-2 text-xs sm:grid-cols-3">
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.workspace.exitCodeLabel}
                      </dt>
                      <dd data-workspace="execute-exit-code">
                        {executeResult.exitCode != null
                          ? String(executeResult.exitCode)
                          : locale.workspace.outputNone}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.workspace.timedOutLabel}
                      </dt>
                      <dd data-workspace="execute-timed-out">
                        {executeResult.timedOut
                          ? locale.workspace.yes
                          : locale.workspace.no}
                      </dd>
                    </div>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <dt className="text-muted-foreground">
                        {locale.workspace.outputTruncatedLabel}
                      </dt>
                      <dd data-workspace="execute-truncated">
                        {executeResult.outputTruncated
                          ? locale.workspace.yes
                          : locale.workspace.no}
                      </dd>
                    </div>
                  </dl>
                  <div className="flex min-w-0 flex-col gap-1">
                    <span className="text-xs text-muted-foreground">
                      {locale.workspace.stdoutLabel}
                    </span>
                    <pre
                      className="scroll-region max-h-48 min-w-0 overflow-auto whitespace-pre-wrap break-words border border-border/70 bg-muted/40 p-3 font-mono text-xs"
                      data-workspace="execute-stdout"
                    >
                      {executeResult.stdout.length > 0
                        ? executeResult.stdout
                        : locale.workspace.outputNone}
                    </pre>
                  </div>
                  <div className="flex min-w-0 flex-col gap-1">
                    <span className="text-xs text-muted-foreground">
                      {locale.workspace.stderrLabel}
                    </span>
                    <pre
                      className="scroll-region max-h-48 min-w-0 overflow-auto whitespace-pre-wrap break-words border border-border/70 bg-muted/40 p-3 font-mono text-xs"
                      data-workspace="execute-stderr"
                    >
                      {executeResult.stderr.length > 0
                        ? executeResult.stderr
                        : locale.workspace.outputNone}
                    </pre>
                  </div>
                </div>
              ) : null}
            </form>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
