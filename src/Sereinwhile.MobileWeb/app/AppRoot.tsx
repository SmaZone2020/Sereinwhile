import { useCallback, useEffect, useState } from "react";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardFooter,
  CardHeader,
} from "@/components/motion/card";
import {
  UNAUTHORIZED_EVENT,
  ApiRequestError,
  getAuthMe,
  getSetupStatus,
  logout,
  type AuthSession,
  type SetupStatus,
} from "./api";
import { errorMessageFor, isAbortError } from "./errors";
import { locale } from "./i18n";
import { LoginScreen } from "./LoginScreen";
import { OwnerWorkspace } from "./OwnerWorkspace";
import { RealChatApp, type ChatLayout } from "./RealChatApp";
import { SetupWizard } from "./SetupWizard";
import { useViewportHeight } from "./useViewportHeight";

type BootState =
  | { kind: "loading" }
  | { kind: "error"; message: string }
  | { kind: "setup"; status: SetupStatus }
  | {
      kind: "login";
      status: SetupStatus;
      notice: "sessionExpired" | null;
    }
  | { kind: "devnoauth"; status: SetupStatus; auth: AuthSession }
  | { kind: "owner"; status: SetupStatus; auth: AuthSession };

interface AppRootProps {
  layout: ChatLayout;
  theme: "light" | "dark";
}

export function AppRoot({ layout, theme }: AppRootProps) {
  const [boot, setBoot] = useState<BootState>({ kind: "loading" });
  const [reloadKey, setReloadKey] = useState(0);
  useViewportHeight();

  useEffect(() => {
    const controller = new AbortController();
    setBoot({ kind: "loading" });
    void (async () => {
      try {
        const status = await getSetupStatus(controller.signal);
        if (controller.signal.aborted) {
          return;
        }
        if (status.authMode === "dev-no-auth") {
          const me = await getAuthMe(controller.signal);
          if (controller.signal.aborted) {
            return;
          }
          setBoot({ kind: "devnoauth", status, auth: me });
          return;
        }
        if (status.setupRequired) {
          setBoot({ kind: "setup", status });
          return;
        }
        try {
          const me = await getAuthMe(controller.signal);
          if (controller.signal.aborted) {
            return;
          }
          setBoot({ kind: "owner", status, auth: me });
        } catch (error) {
          if (isAbortError(error) || controller.signal.aborted) {
            return;
          }
          if (error instanceof ApiRequestError && error.status === 401) {
            setBoot({ kind: "login", status, notice: null });
            return;
          }
          throw error;
        }
      } catch (error) {
        if (isAbortError(error) || controller.signal.aborted) {
          return;
        }
        setBoot({
          kind: "error",
          message: errorMessageFor(
            error,
            locale.boot.errors as unknown as Record<string, string>,
            locale.boot.loadError,
          ),
        });
      }
    })();
    return () => controller.abort();
  }, [reloadKey]);

  useEffect(() => {
    const onUnauthorized = () => {
      setBoot((current) => {
        if (current.kind !== "owner") {
          return current;
        }
        return {
          kind: "login",
          status: current.status,
          notice: "sessionExpired",
        };
      });
    };
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
  }, []);

  useEffect(() => {
    document.title =
      boot.kind === "setup"
        ? locale.setup.documentTitle
        : boot.kind === "login"
          ? locale.auth.documentTitle
          : locale.real.documentTitle;
  }, [boot.kind]);

  const enterOwner = useCallback(
    async (auth: AuthSession, fallback: SetupStatus) => {
      let status = fallback;
      try {
        const latest = await getSetupStatus();
        status = latest;
      } catch {
        status = { ...fallback, ownerConfigured: true, setupRequired: false };
      }
      setBoot({ kind: "owner", status, auth });
    },
    [],
  );

  const refreshOwnerStatus = useCallback(async () => {
    try {
      const latest = await getSetupStatus();
      setBoot((current) =>
        current.kind === "owner" ? { ...current, status: latest } : current,
      );
    } catch {
      // Keep the last confirmed setup status; a later explicit retry can refresh it.
    }
  }, []);

  const handleLogout = useCallback(async () => {
    const fallback =
      boot.kind === "owner"
        ? boot.status
        : {
            setupRequired: false,
            ownerConfigured: true,
            existingWorkspace: false,
            existingAgents: false,
            authMode: "owner",
            provider: {
              configured: false,
              routeValid: false,
              secretAvailable: false,
              ready: false,
              guidanceKey: "provider_not_configured",
              guidance: "",
            },
          };
    try {
      await logout();
    } catch (error) {
      if (error instanceof ApiRequestError && error.status === 401) {
        setBoot((current) =>
          current.kind === "owner"
            ? { kind: "login", status: current.status, notice: "sessionExpired" }
            : current,
        );
        return;
      }
      throw error;
    }
    let status = fallback;
    try {
      status = await getSetupStatus();
    } catch {
      // The Host is still reachable for login; fall back to the last status.
    }
    setBoot({ kind: "login", status, notice: null });
  }, [boot]);

  const goToLogin = useCallback(async () => {
    let status: SetupStatus | null = null;
    try {
      status = await getSetupStatus();
    } catch {
      status = null;
    }
    setBoot((current) => {
      if (current.kind !== "setup") {
        return current;
      }
      return {
        kind: "login",
        status:
          status ??
          ({ ...current.status, ownerConfigured: true, setupRequired: false } as SetupStatus),
        notice: null,
      };
    });
  }, []);

  if (boot.kind === "loading") {
    return (
      <main
        className="app-shell workstation-shell flex flex-col items-center justify-center px-4 pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
        data-boot="loading"
        data-shell={layout}
        aria-busy="true"
      >
        <h1 className="sr-only">{locale.appName}</h1>
        <p role="status" className="text-sm text-muted-foreground">
          {locale.boot.loading}
        </p>
      </main>
    );
  }

  if (boot.kind === "error") {
    return (
      <main
        className="app-shell workstation-shell flex flex-col items-center justify-center px-4 py-[max(1.5rem,var(--safe-top))] pb-[max(1.5rem,var(--safe-bottom))] pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
        data-boot="error"
        data-shell={layout}
      >
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="shape-surface w-full max-w-[420px] border-border bg-card"
        >
          <CardHeader>
            <h1 className="font-heading text-xl text-foreground">
              {locale.appName}
            </h1>
          </CardHeader>
          <CardContent>
            <p role="alert" className="text-sm text-destructive">
              {boot.message}
            </p>
          </CardContent>
          <CardFooter className="justify-end">
            <Button
              type="button"
              variant="primary"
              size="md"
              className="shape-control h-11 w-full sm:w-auto"
              onClick={() => setReloadKey((key) => key + 1)}
            >
              {locale.boot.retry}
            </Button>
          </CardFooter>
        </Card>
      </main>
    );
  }

  if (boot.kind === "setup") {
    return (
      <SetupWizard
        layout={layout}
        status={boot.status}
        onOpenWorkspace={enterOwner}
        onGoToSignIn={() => {
          void goToLogin();
        }}
      />
    );
  }

  if (boot.kind === "login") {
    return (
      <LoginScreen
        layout={layout}
        status={boot.status}
        notice={boot.notice}
        onLoggedIn={enterOwner}
      />
    );
  }

  if (boot.kind === "devnoauth") {
    return <RealChatApp layout={layout} theme={theme} />;
  }

  return (
    <OwnerWorkspace
      layout={layout}
      theme={theme}
      status={boot.status}
      auth={boot.auth}
      onLogout={handleLogout}
      onRefreshStatus={refreshOwnerStatus}
    />
  );
}
