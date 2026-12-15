import { locale } from "./i18n";

export const shellViews = ["home", "chat", "discovery", "more"] as const;
export type ShellView = (typeof shellViews)[number];

export const fixtureStates = [
  "normal",
  "long",
  "empty",
  "error",
  "loading",
  "images",
] as const;
export type FixtureState = (typeof fixtureStates)[number];

export const fixtureImageDataUrl =
  "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAKAAAABkCAIAAACO1KzYAAAAwElEQVR42u3RQQ0AIAwAMfyCAJTggOAAD3OFAP57LE1OwbXN1VW4ZgFgARZgARZgARZgwAIswAIswAIswIAFWIAFWIAFWIAFGLAAC7AAC7AACzBgARZgAVYG8I2twgEGLMACLMACLMACDFiABViABViABRiwAAuwAAuwAAuwAAMWYAEWYAEWYAEGLMACLMBKAY4zVDjAgAVYgAVYgAVYgAELsAALsAALsAADFmABFmABFmABFmDAAizAAizAAqyvB/qW7gAGI7AQAAAAAElFTkSuQmCC";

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
