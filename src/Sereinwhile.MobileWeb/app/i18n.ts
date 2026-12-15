import en from "../locale.en.json";
import zhCN from "../locale.zh-CN.json";

export type Language = "en" | "zh-CN";

const zhLocale: typeof en = zhCN;
const locales: Record<Language, typeof en> = {
  en,
  "zh-CN": zhLocale,
};

export function normalizeLanguage(value: string | null | undefined): Language | null {
  if (value === null || value === undefined) {
    return null;
  }
  const tag = value.trim().toLowerCase();
  if (tag === "zh" || tag.startsWith("zh-")) {
    return "zh-CN";
  }
  if (tag === "en" || tag.startsWith("en-")) {
    return "en";
  }
  return null;
}

function detectLanguage(): Language {
  const parameters = new URLSearchParams(window.location.search);
  const override = normalizeLanguage(parameters.get("lang"));
  if (override !== null) {
    return override;
  }
  const candidates =
    navigator.languages.length > 0 ? navigator.languages : [navigator.language];
  for (const candidate of candidates) {
    const language = normalizeLanguage(candidate);
    if (language !== null) {
      return language;
    }
  }
  return "en";
}

export const language: Language = detectLanguage();
export const locale = locales[language];

export function agentStatusLabel(status: string): string {
  const statuses = locale.real.statuses as Record<string, string>;
  return statuses[status] ?? status;
}
