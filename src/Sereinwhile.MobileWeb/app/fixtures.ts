import { locale } from "./i18n";

export const shellViews = ["home", "chat", "discovery", "more"] as const;
export type ShellView = (typeof shellViews)[number];

export const fixtureStates = [
  "normal",
  "long",
  "empty",
  "error",
  "loading",
] as const;
export type FixtureState = (typeof fixtureStates)[number];

export type Theme = "light" | "dark";

export interface FixtureMessage {
  id: string;
  role: "user" | "agent";
  body: string;
}

function fixtureMessages(
  prefix: string,
  items: ReadonlyArray<{ role: string; body: string }>,
): readonly FixtureMessage[] {
  return items.map((item, index) => ({
    id: `${prefix}-${index + 1}`,
    role: item.role === "user" ? "user" : "agent",
    body: item.body,
  }));
}

export const normalMessages: readonly FixtureMessage[] = fixtureMessages(
  "fixture-normal",
  locale.fixtureChat.normalMessages,
);

export const longMessages: readonly FixtureMessage[] = [
  ...normalMessages,
  ...fixtureMessages("fixture-long", locale.fixtureChat.longExtra),
];

export const longDraft = locale.fixtureChat.longDraft;

export function messagesFor(state: FixtureState): readonly FixtureMessage[] {
  if (state === "empty") return [];
  if (state === "long") return longMessages;
  return normalMessages;
}
