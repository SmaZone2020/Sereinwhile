import type { FixtureState } from "./fixtures";
import locale from "../locale.en.json";

function StatusRow({
  label,
  value,
  detail,
}: {
  label: string;
  value: string;
  detail?: string;
}) {
  return (
    <div className="border-b border-border py-3 last:border-b-0">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="mt-1 text-sm font-medium">{value}</dd>
      {detail ? (
        <dd className="mt-1 text-sm text-muted-foreground text-break">
          {detail}
        </dd>
      ) : null}
    </div>
  );
}

export function HomeSection() {
  return (
    <dl className="border-t border-border">
      <StatusRow {...locale.home.agent} />
      <StatusRow {...locale.home.approvals} />
      <StatusRow {...locale.home.discovery} />
    </dl>
  );
}

export function DiscoverySection() {
  return (
    <ul className="border-t border-border">
      {locale.discovery.items.map((item) => (
        <li key={item.title} className="border-b border-border py-3 last:border-b-0">
          <p className="text-sm font-medium">{item.title}</p>
          <p className="mt-1 text-xs text-muted-foreground">{item.source}</p>
        </li>
      ))}
    </ul>
  );
}

interface MoreSectionProps {
  theme: "light" | "dark";
}

export function MoreSection({ theme }: MoreSectionProps) {
  const themeValue =
    theme === "dark" ? locale.more.theme.dark : locale.more.theme.light;
  return (
    <dl className="border-t border-border">
      <StatusRow {...locale.more.provider} />
      <StatusRow {...locale.more.data} />
      <StatusRow {...locale.more.native} />
      <StatusRow label={locale.more.theme.label} value={themeValue} />
    </dl>
  );
}

interface DesktopInspectorProps {
  state: FixtureState;
}

export function DesktopInspector({ state }: DesktopInspectorProps) {
  return (
    <aside
      aria-label={locale.desktop.inspectorTitle}
      className="scroll-region w-72 shrink-0 border-l border-border px-4 py-4"
    >
      <h2 className="font-heading text-lg">{locale.desktop.inspectorTitle}</h2>
      <dl className="mt-2">
        <StatusRow
          label={locale.desktop.viewLabel}
          value={locale.desktop.viewValue}
        />
        <StatusRow label={locale.desktop.stateLabel} value={state} />
      </dl>
      <p className="mt-3 text-sm text-muted-foreground text-break">
        {locale.desktop.note}
      </p>
    </aside>
  );
}
