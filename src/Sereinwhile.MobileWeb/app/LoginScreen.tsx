import { useRef, useState, type FormEvent } from "react";
import { Eye, EyeSlash, Lock } from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  Card,
  CardContent,
  CardFooter,
  CardHeader,
} from "@/components/motion/card";
import { Input } from "@/components/motion/input";
import { ApiRequestError, login, type AuthSession, type SetupStatus } from "./api";
import { errorMessageFor } from "./errors";
import { inputClassNames } from "./fieldClasses";
import { locale } from "./i18n";
import type { ChatLayout } from "./RealChatApp";

interface LoginScreenProps {
  layout: ChatLayout;
  status: SetupStatus;
  notice: "sessionExpired" | null;
  onLoggedIn: (auth: AuthSession, status: SetupStatus) => Promise<void>;
}

function credentialValid(value: string): boolean {
  return (
    value.length >= 12 &&
    value.length <= 256 &&
    value.trim() === value &&
    !/[\u0000-\u001F\u007F]/.test(value)
  );
}

export function LoginScreen({
  layout,
  status,
  notice,
  onLoggedIn,
}: LoginScreenProps) {
  const [credential, setCredential] = useState("");
  const [visible, setVisible] = useState(false);
  const [credentialError, setCredentialError] = useState<string | undefined>(
    undefined,
  );
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const inputRef = useRef<HTMLInputElement | null>(null);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (busy) {
      return;
    }
    if (!credentialValid(credential)) {
      setCredentialError(locale.auth.errors.InvalidRequest);
      setError(null);
      inputRef.current?.focus();
      return;
    }
    setCredentialError(undefined);
    setError(null);
    setBusy(true);
    try {
      const session = await login(credential);
      await onLoggedIn(session, status);
      setCredential("");
    } catch (failure) {
      if (
        failure instanceof ApiRequestError &&
        failure.code === "SetupRequired"
      ) {
        setError(locale.auth.errors.SetupRequired);
      } else {
        setError(
          errorMessageFor(
            failure,
            locale.auth.errors as unknown as Record<string, string>,
            locale.auth.errors.Unknown,
          ),
        );
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div
      className="app-shell workstation-shell flex flex-col pl-[var(--safe-left)] pr-[var(--safe-right)] text-foreground"
      data-shell={layout}
      data-auth="login"
    >
      <main className="scroll-region flex flex-1 flex-col items-center justify-center px-4 py-[max(1.5rem,var(--safe-top))] pb-[max(1.5rem,var(--safe-bottom))]">
        <Card
          size={layout === "mobile" ? "compact" : "default"}
          className="view-reveal shape-surface w-full max-w-[420px] border-border bg-card"
        >
          <form
            className="flex flex-col gap-5"
            onSubmit={submit}
            noValidate
            aria-busy={busy}
          >
            <CardHeader>
              <h1 className="font-heading text-2xl tracking-tight text-foreground">
                {locale.auth.title}
              </h1>
            </CardHeader>
            <CardContent className="flex flex-col gap-4">
              {notice === "sessionExpired" ? (
                <p
                  role="alert"
                  className="border-l-2 border-warning pl-3 text-sm text-warning"
                  data-auth="session-expired"
                >
                  {locale.auth.sessionExpired}
                </p>
              ) : null}
              <Input
                ref={inputRef}
                label={locale.auth.credentialLabel}
                type={visible ? "text" : "password"}
                value={credential}
                onChange={(value) => {
                  setCredential(value);
                  setCredentialError(undefined);
                  setError(null);
                }}
                leftIcon={<Lock />}
                rightIcon={
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    disabled={busy}
                    aria-label={
                      visible ? locale.auth.hideCredential : locale.auth.showCredential
                    }
                    aria-pressed={visible}
                    className="shape-control size-11 text-muted-foreground"
                    onClick={() => setVisible((current) => !current)}
                    data-auth="toggle-credential"
                  >
                    {visible ? (
                      <EyeSlash aria-hidden="true" className="size-4" />
                    ) : (
                      <Eye aria-hidden="true" className="size-4" />
                    )}
                  </Button>
                }
                error={credentialError}
                reserveErrorLine
                disabled={busy}
                autoComplete="current-password"
                classNames={inputClassNames}
                data-auth="credential"
              />
              {error !== null ? (
                <div
                  role="alert"
                  className="border-l-2 border-destructive pl-3"
                  data-auth="error"
                >
                  <p className="text-sm text-destructive">{error}</p>
                </div>
              ) : null}
            </CardContent>
            <CardFooter className="flex-col items-stretch">
              <Button
                type="submit"
                variant="primary"
                size="lg"
                disabled={busy}
                className="shape-control w-full"
                data-auth="submit"
              >
                {busy ? locale.auth.submitting : locale.auth.submit}
              </Button>
            </CardFooter>
          </form>
        </Card>
      </main>
    </div>
  );
}
