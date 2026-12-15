import {
  ArrowLeft,
  Comment,
  Compass,
  Ellipsis,
  House,
} from "@gravity-ui/icons";
import { Button } from "@/components/motion/button";
import { cn } from "@/lib/utils";
import type { ShellView } from "./fixtures";
import { locale } from "./i18n";

export const navigationItems: ReadonlyArray<{
  view: ShellView;
  label: string;
}> = [
  { view: "home", label: locale.views.home },
  { view: "chat", label: locale.views.chat },
  { view: "discovery", label: locale.views.discovery },
  { view: "more", label: locale.views.more },
];

export function ViewIcon({
  view,
  className,
}: {
  view: ShellView;
  className?: string;
}) {
  const props = { "aria-hidden": true, className } as const;
  if (view === "home") return <House {...props} />;
  if (view === "chat") return <Comment {...props} />;
  if (view === "discovery") return <Compass {...props} />;
  return <Ellipsis {...props} />;
}

export function BackIcon({ className }: { className?: string }) {
  return <ArrowLeft aria-hidden="true" className={className} />;
}

interface NavigationButtonProps {
  view: ShellView;
  label: string;
  active: boolean;
  layout: "bar" | "rail";
  onSelect: (view: ShellView) => void;
}

export function NavigationButton({
  view,
  label,
  active,
  layout,
  onSelect,
}: NavigationButtonProps) {
  return (
    <Button
      type="button"
      variant={active ? "primary" : "ghost"}
      size="lg"
      aria-current={active ? "page" : undefined}
      onClick={() => onSelect(view)}
      className={cn(
        "shape-control",
        layout === "bar"
          ? "h-14 min-w-0 flex-1 flex-col gap-0.5 px-1 text-xs"
          : "w-full justify-start gap-2 px-3 text-sm",
      )}
    >
      <ViewIcon view={view} className="size-5 shrink-0" />
      <span className="truncate">{label}</span>
    </Button>
  );
}
