import {
  ArrowRightFromSquare,
  Comment,
  Cpu,
  Cpus,
  Database,
  Ellipsis,
  EnvelopeOpen,
  FileText,
  Flask,
  FolderOpen,
  Globe,
  ListCheck,
  Person,
  PersonPencil,
  Puzzle,
  Sliders,
  Sparkles,
  TargetDart,
  Wrench,
} from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/motion/dropdown-menu";
import { cn } from "@/lib/utils";
import { locale } from "./i18n";

export type OwnerSection =
  | "chat"
  | "control"
  | "tasks"
  | "tools"
  | "inbox"
  | "memory"
  | "profile"
  | "cognition"
  | "radar"
  | "world"
  | "evolution"
  | "mind"
  | "prompts"
  | "plugins"
  | "skills"
  | "workspace"
  | "account";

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
  { section: "memory", label: locale.shell.memory, Icon: Database },
  { section: "profile", label: locale.shell.profile, Icon: PersonPencil },
  { section: "cognition", label: locale.shell.cognition, Icon: Cpu },
  { section: "mind", label: locale.shell.mind, Icon: Cpus },
  { section: "prompts", label: locale.shell.prompts, Icon: FileText },
  { section: "skills", label: locale.shell.skills, Icon: Sparkles },
  { section: "plugins", label: locale.shell.plugins, Icon: Puzzle },
  { section: "radar", label: locale.shell.radar, Icon: TargetDart },
  { section: "world", label: locale.shell.world, Icon: Globe },
  { section: "evolution", label: locale.shell.evolution, Icon: Flask },
  { section: "tasks", label: locale.shell.tasks, Icon: ListCheck },
  { section: "tools", label: locale.shell.tools, Icon: Wrench },
  { section: "inbox", label: locale.shell.inbox, Icon: EnvelopeOpen },
  { section: "workspace", label: locale.shell.workspace, Icon: FolderOpen },
];

type MobileMoreSection =
  | "tasks"
  | "tools"
  | "inbox"
  | "radar"
  | "world"
  | "evolution"
  | "mind"
  | "prompts"
  | "skills"
  | "plugins"
  | "workspace";

const MOBILE_MORE_ITEMS: ReadonlyArray<{
  section: MobileMoreSection;
  label: string;
  Icon: typeof Comment;
}> = [
  { section: "tasks", label: locale.shell.tasks, Icon: ListCheck },
  { section: "tools", label: locale.shell.tools, Icon: Wrench },
  { section: "inbox", label: locale.shell.inbox, Icon: EnvelopeOpen },
  { section: "radar", label: locale.shell.radar, Icon: TargetDart },
  { section: "world", label: locale.shell.world, Icon: Globe },
  { section: "evolution", label: locale.shell.evolution, Icon: Flask },
  { section: "mind", label: locale.shell.mind, Icon: Cpus },
  { section: "prompts", label: locale.shell.prompts, Icon: FileText },
  { section: "skills", label: locale.shell.skills, Icon: Sparkles },
  { section: "plugins", label: locale.shell.plugins, Icon: Puzzle },
  { section: "workspace", label: locale.shell.workspace, Icon: FolderOpen },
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

export function MobileSectionMenu({ section, onNavigate }: OwnerNavProps) {
  const activeMore =
    MOBILE_MORE_ITEMS.some((item) => item.section === section) ? section : "";
  return (
    <DropdownMenu>
      <DropdownMenuTrigger>
        <Button
          type="button"
          variant="secondary"
          size="lg"
          aria-label={locale.shell.more}
          className="shape-control control-outline size-11 shrink-0 gap-0 px-0"
          data-mobile-more="trigger"
        >
          <Ellipsis aria-hidden="true" className="size-5 shrink-0" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent
        side="bottom"
        align="end"
        sideOffset={6}
        className="shape-card w-56 max-w-[calc(100vw-2rem)]"
      >
        <DropdownMenuLabel>{locale.shell.moreMenuLabel}</DropdownMenuLabel>
        <DropdownMenuRadioGroup
          value={activeMore}
          onValueChange={(value) => {
            if (
              value === "tasks" ||
              value === "tools" ||
              value === "inbox" ||
              value === "radar" ||
              value === "world" ||
              value === "evolution" ||
              value === "mind" ||
              value === "prompts" ||
              value === "skills" ||
              value === "plugins" ||
              value === "workspace"
            ) {
              onNavigate(value);
            }
          }}
          className="flex flex-col gap-0.5"
        >
          {MOBILE_MORE_ITEMS.map(({ section: item, label, Icon }) => (
            <DropdownMenuRadioItem
              key={item}
              value={item}
              closeOnSelect
              textValue={label}
            >
              <Icon aria-hidden="true" className="size-4 shrink-0" />
              <span className="min-w-0 flex-1 truncate">{label}</span>
            </DropdownMenuRadioItem>
          ))}
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenu>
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
    { section: "chat", label: locale.shell.mobile.chat, Icon: Comment },
    { section: "control", label: locale.shell.mobile.control, Icon: Sliders },
    { section: "memory", label: locale.shell.mobile.memory, Icon: Database },
    { section: "profile", label: locale.shell.mobile.profile, Icon: PersonPencil },
    { section: "cognition", label: locale.shell.mobile.cognition, Icon: Cpu },
    { section: "account", label: locale.shell.mobile.account, Icon: Person },
  ];
  return (
    <nav
      aria-label={locale.shell.navigation}
      className={cn(
        "flex shrink-0 items-stretch gap-0.5 border-t border-border/70 bg-sidebar px-1 pt-1 pb-[max(0.5rem,var(--safe-bottom))]",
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
            aria-label={label}
            title={label}
            onClick={() => onNavigate(item)}
            className="shape-control h-12 min-w-0 flex-1 flex-col gap-0.5 px-0.5 text-[10px] font-normal min-[380px]:text-xs"
            data-nav-item={item}
          >
            <Icon
              aria-hidden="true"
              className="size-4 shrink-0 min-[380px]:size-5"
            />
            <span className="max-w-full truncate">{label}</span>
          </Button>
        );
      })}
    </nav>
  );
}
