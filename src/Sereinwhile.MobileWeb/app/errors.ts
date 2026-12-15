import { ApiRequestError } from "./api";

export function isAbortError(error: unknown): boolean {
  return error instanceof DOMException
    ? error.name === "AbortError"
    : error instanceof Error && error.name === "AbortError";
}

export function errorCode(error: unknown): string {
  if (error instanceof ApiRequestError) {
    return error.code;
  }
  return isAbortError(error) ? "Aborted" : "Network";
}

export function errorMessageFor(
  error: unknown,
  table: Record<string, string>,
  fallback: string,
): string {
  if (isAbortError(error)) {
    return fallback;
  }
  if (error instanceof ApiRequestError) {
    const template = table[error.code];
    if (template !== undefined) {
      return template.replace(
        "{seconds}",
        String(error.retryAfterSeconds ?? 60),
      );
    }
    return table.Unknown ?? fallback;
  }
  return table.Network ?? fallback;
}
