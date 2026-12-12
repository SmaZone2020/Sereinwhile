import { Plus } from "@gravity-ui/icons";
import { useState } from "react";
import { createRoot } from "react-dom/client";
import { Button } from "@/components/motion/button/base";
import locale from "./locale.en.json";
import "./style.css";

const probeStates = ["normal", "long", "empty", "error", "loading"] as const;
type ProbeState = (typeof probeStates)[number];

const parameters = new URLSearchParams(window.location.search);

function readProbeState(value: string | null): ProbeState {
  return value !== null && (probeStates as readonly string[]).includes(value)
    ? (value as ProbeState)
    : "normal";
}

const probeState = readProbeState(parameters.get("state"));
const isDark = parameters.get("theme") === "dark";
const isMobile = parameters.get("mobile") === "1";

document.documentElement.classList.toggle("dark", isDark);
document.title = locale.documentTitle;

function Probe() {
  const [isAdded, setIsAdded] = useState(false);
  const stateCopy = locale.states[probeState];
  const isIconOnly = probeState === "empty";
  const isLoading = probeState === "loading";
  const label = isAdded ? stateCopy.added : stateCopy.add;
  const size = isMobile ? "lg" : isIconOnly ? "icon" : "md";
  const variant =
    probeState === "long" || probeState === "error" ? "outline" : "primary";

  return (
    <main className="flex min-h-dvh w-full items-center justify-center pb-[max(1.5rem,env(safe-area-inset-bottom,0px))] pl-[max(1.5rem,env(safe-area-inset-left,0px))] pr-[max(1.5rem,env(safe-area-inset-right,0px))] pt-[max(1.5rem,env(safe-area-inset-top,0px))]">
      <Button
        variant={variant}
        size={size}
        aria-busy={isLoading || undefined}
        aria-label={isIconOnly ? label : undefined}
        aria-pressed={isLoading ? undefined : isAdded}
        disabled={isLoading}
        onClick={() => {
          setIsAdded((current) => !current);
        }}
      >
        <Plus aria-hidden="true" className="h-4 w-4" />
        {isIconOnly ? null : label}
      </Button>
    </main>
  );
}

const rootElement = document.getElementById("root");

if (rootElement === null) {
  throw new Error("The root element is missing.");
}

createRoot(rootElement).render(<Probe />);
