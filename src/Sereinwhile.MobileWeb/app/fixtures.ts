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

export const normalMessages: readonly FixtureMessage[] = [
  {
    id: "fixture-normal-1",
    role: "user",
    body: "Summarize the open approvals.",
  },
  {
    id: "fixture-normal-2",
    role: "agent",
    body: "Fixture response: one scoped approval is waiting. This preview does not call a model.",
  },
  {
    id: "fixture-normal-3",
    role: "user",
    body: "Keep the mobile composer above the keyboard.",
  },
  {
    id: "fixture-normal-4",
    role: "agent",
    body: "Fixture note: the composer reports local submission only and keeps no conversation history.",
  },
];

export const longMessages: readonly FixtureMessage[] = [
  ...normalMessages,
  {
    id: "fixture-long-1",
    role: "user",
    body: "https://example.invalid/research/runtime/2026/12/safe-area-and-keyboard-measurements?source=synthetic-fixture&note=this-url-is-intentionally-long",
  },
  {
    id: "fixture-long-2",
    role: "agent",
    body: "Fixture response: this paragraph is intentionally long so the message list must wrap text without widening the page or hiding the composer. It includes a narrow-screen check, a long URL above, an unbroken token below, and mixed-script content for line breaking.",
  },
  {
    id: "fixture-long-3",
    role: "agent",
    body: "Fixture response: the following unbroken token and the long URL above verify that wrapping is local to the message list: abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz0123456789.",
  },
  {
    id: "fixture-long-4",
    role: "user",
    body: "unbroken-fixture-token-abcdefghijklmnopqrstuvwxyz-0123456789-abcdefghijklmnopqrstuvwxyz-0123456789",
  },
];

export const longDraft = [
  "Long draft fixture for composer growth.",
  "This line checks that the textarea reaches its bounded height and scrolls.",
  "https://example.invalid/composer/draft?fixture=long&token=abcdefghijklmnopqrstuvwxyz0123456789",
].join("\n");

export function messagesFor(state: FixtureState): readonly FixtureMessage[] {
  if (state === "empty") return [];
  if (state === "long") return longMessages;
  return normalMessages;
}
