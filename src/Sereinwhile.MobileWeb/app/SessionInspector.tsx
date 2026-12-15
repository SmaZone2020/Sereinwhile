import type { Budget, ChatAgent, Conversation } from "./api";
import type { StreamState } from "./useChatWorkspace";
import { failureText } from "./ChatView";
import { agentStatusLabel, language, locale } from "./i18n";

const numberFormat = new Intl.NumberFormat(language);

function formatUnits(value: number): string {
  return numberFormat.format(value);
}

function Row({
  label,
  value,
  detail,
}: {
  label: string;
  value: string;
  detail?: string;
}) {
  return (
    <div className="border-b border-border py-2 last:border-b-0">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="mt-0.5 text-sm font-medium text-break">{value}</dd>
      {detail ? (
        <dd className="mt-0.5 text-xs text-muted-foreground text-break">
          {detail}
        </dd>
      ) : null}
    </div>
  );
}

interface SessionInspectorProps {
  agent: ChatAgent | null;
  budget: Budget | null;
  conversation: Conversation | null;
  stream: StreamState;
}

export function SessionInspector({
  agent,
  budget,
  conversation,
  stream,
}: SessionInspectorProps) {
  const lastTurn = conversation?.lastTurn ?? null;
  const usage =
    stream.usage ??
    (lastTurn !== null &&
    lastTurn.inputTokens !== null &&
    lastTurn.inputTokens !== undefined &&
    lastTurn.outputTokens !== null &&
    lastTurn.outputTokens !== undefined
      ? {
          inputTokens: lastTurn.inputTokens,
          outputTokens: lastTurn.outputTokens,
          totalTokens: lastTurn.inputTokens + lastTurn.outputTokens,
        }
      : null);
  const turnStatus =
    stream.phase === "failed" && stream.failure !== null
      ? failureText(stream.failure.code, stream.failure.message)
      : lastTurn === null
        ? locale.real.notAvailable
        : lastTurn.status === "Completed"
          ? locale.real.completed
          : failureText(lastTurn.error, locale.real.activity.interrupted);

  return (
    <aside
      aria-label={locale.real.session}
      className="scroll-region w-80 shrink-0 border-l border-border px-4 py-4"
      data-inspector="session"
    >
      <h2 className="font-heading text-lg">{locale.real.session}</h2>
      <dl className="mt-2">
        <Row
          label={locale.real.status}
          value={
            agent === null
              ? locale.real.notAvailable
              : agentStatusLabel(agent.status)
          }
        />
        <Row
          label={locale.real.model}
          value={
            agent === null
              ? locale.real.notAvailable
              : `${agent.provider} · ${agent.model}`
          }
        />
        <Row
          label={locale.real.budget}
          value={
            budget === null
              ? locale.real.notAvailable
              : locale.real.budgetLine
                  .replace("{available}", formatUnits(budget.availableUnits))
                  .replace("{limit}", formatUnits(budget.limitUnits))
          }
          detail={
            budget === null
              ? undefined
              : locale.real.budgetDetail
                  .replace("{settled}", formatUnits(budget.settledActualUnits))
                  .replace("{reserved}", formatUnits(budget.reservedUnits))
          }
        />
        <Row
          label={locale.real.lastTurn}
          value={turnStatus}
          detail={
            lastTurn?.reservationRetained
              ? locale.real.reservationRetained
              : undefined
          }
        />
        <Row
          label={locale.real.usage}
          value={
            usage === null
              ? locale.real.notAvailable
              : locale.real.usageShort
                  .replace("{input}", formatUnits(usage.inputTokens))
                  .replace("{output}", formatUnits(usage.outputTokens))
          }
          detail={
            lastTurn?.actualUnits !== null &&
            lastTurn?.actualUnits !== undefined
              ? locale.real.actualUnitsLine.replace(
                  "{units}",
                  formatUnits(lastTurn.actualUnits),
                )
              : undefined
          }
        />
        <Row
          label={locale.real.grants}
          value={
            agent === null || agent.grants.length === 0
              ? locale.real.notAvailable
              : locale.real.grantCount.replace(
                  "{count}",
                  String(agent.grants.length),
                )
          }
          detail={
            agent === null
              ? undefined
              : agent.grants
                  .map(
                    (grant) =>
                      `${grant.capability}.${grant.operation}${
                        grant.revoked ? locale.real.revokedSuffix : ""
                      }`,
                  )
                  .join(", ")
          }
        />
      </dl>
    </aside>
  );
}
