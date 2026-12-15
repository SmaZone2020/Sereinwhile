export function localDateTimeInput(date: Date): string {
  const offset = date.getTimezoneOffset();
  const local = new Date(date.getTime() - offset * 60_000);
  return local.toISOString().slice(0, 16);
}

export function isSafeResourcePath(value: string): boolean {
  if (
    value.trim().length === 0 ||
    value.length > 512 ||
    value.startsWith("/") ||
    value.includes(":") ||
    value.includes("\0")
  ) {
    return false;
  }
  const segments = value.replaceAll("\\", "/").split("/");
  return segments.every(
    (segment) =>
      segment.length > 0 &&
      segment !== "." &&
      segment !== ".." &&
      !segment.endsWith(" ") &&
      !segment.endsWith("."),
  );
}

export function resourceWithin(resource: string, prefix: string): boolean {
  if (prefix.length === 0) {
    return true;
  }
  const normalizedResource = resource.replaceAll("\\", "/").toLowerCase();
  const normalizedPrefix = prefix.replaceAll("\\", "/").toLowerCase();
  return (
    normalizedResource === normalizedPrefix ||
    normalizedResource.startsWith(`${normalizedPrefix}/`)
  );
}
