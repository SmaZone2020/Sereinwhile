import {
  ArrowRightFromSquare,
  Comment,
  Person,
  Sliders,
} from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { cn } from "@/lib/utils";
import { locale } from "./i18n";

export type OwnerSection = "chat" | "control" | "account";

interface OwnerNavProps {
  section: OwnerSection;
  onNavigate: (section: OwnerSection) => void;
}

const NAV_ITEMS: ReadonlyArray<{
  section: Exclude<OwnerSection, "account">;
  label: string;
  Icon: typeof Comment;
}> = [
  { section: "chat", label: locale.shell.chat, Icon: Comment },
  { section: "control", label: locale.shell.control, Icon: Sliders },
];

export function DesktopNavButtons({ section, onNavigate }: OwnerNavProps) {
  return (
    <nav
      aria-label={locale.shell.navigation}
      className="flex flex-col gap-1"
      data-owner-nav="desktop"
    >
      {NAV_ITEMS.map(({ section: item, label, Icon }) => {
        const active = section === item;
        return (
          <Button
            key={item}
            type="button"
            variant={active ? "primary" : "ghost"}
            size="lg"
            aria-current={active ? "page" : undefined}
            onClick={() => onNavigate(item)}
            className="shape-control h-10 w-full justify-start gap-2 px-3 text-sm font-normal"
            data-nav-item={item}
          >
            <Icon aria-hidden="true" className="size-4 shrink-0" />
            <span className="truncate">{label}</span>
          </Button>
        );
      })}
    </nav>
  );
}

export function SidebarLogout({
  onLogout,
  busy,
  error,
}: {
  onLogout: () => void;
  busy: boolean;
  error: string | null;
}) {
  return (
    <div className="flex shrink-0 flex-col gap-2 border-t border-border/70 p-2">
      <Button
        type="button"
        variant="ghost"
        size="lg"
        disabled={busy}
        onClick={onLogout}
        className="shape-control control-outline h-10 w-full justify-start gap-2 px-3 text-sm font-normal"
        data-auth="logout"
      >
        <ArrowRightFromSquare aria-hidden="true" className="size-4 shrink-0" />
        {busy ? locale.auth.loggingOut : locale.auth.logout}
      </Button>
      {error !== null ? (
        <p role="alert" className="px-2 text-xs text-destructive">
          {error}
        </p>
      ) : null}
    </div>
  );
}

export function MobileBottomNav({
  section,
  onNavigate,
}: {
  section: OwnerSection;
  onNavigate: (section: OwnerSection) => void;
}) {
  const items: ReadonlyArray<{
    section: OwnerSection;
    label: string;
    Icon: typeof Comment;
  }> = [
    { section: "chat", label: locale.shell.chat, Icon: Comment },
    { section: "control", label: locale.shell.control, Icon: Sliders },
    { section: "account", label: locale.shell.account, Icon: Person },
  ];
  return (
    <nav
      aria-label={locale.shell.navigation}
      className={cn(
        "flex shrink-0 items-stretch gap-1 border-t border-border/70 bg-sidebar px-2 pt-1 pb-[max(0.5rem,var(--safe-bottom))]",
      )}
      data-owner-nav="mobile"
    >
      {items.map(({ section: item, label, Icon }) => {
        const active = section === item;
        return (
          <Button
            key={item}
            type="button"
            variant={active ? "primary" : "ghost"}
            size="lg"
            aria-current={active ? "page" : undefined}
            onClick={() => onNavigate(item)}
            className="shape-control h-12 min-w-0 flex-1 flex-col gap-0.5 px-1 text-xs font-normal"
            data-nav-item={item}
          >
            <Icon aria-hidden="true" className="size-5 shrink-0" />
            <span className="truncate">{label}</span>
          </Button>
        );
      })}
    </nav>
  );
}
