import { useEffect, useRef, type RefObject } from "react";

/**
 * Escape cancels an inline confirmation when focus is not inside an open menu.
 * The latest callback is kept in a ref so re-renders do not re-subscribe.
 */
export function useEscapeToCancel(active: boolean, onCancel: () => void): void {
  const cancelRef = useRef(onCancel);
  cancelRef.current = onCancel;

  useEffect(() => {
    if (!active) {
      return;
    }
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== "Escape" || event.defaultPrevented) {
        return;
      }
      const target = event.target;
      if (
        target instanceof Element &&
        target.closest('[role="menu"]') !== null
      ) {
        return;
      }
      event.preventDefault();
      cancelRef.current();
    };
    document.addEventListener("keydown", handleKeyDown);
    return () => document.removeEventListener("keydown", handleKeyDown);
  }, [active]);
}

/** Moves focus to a safe control when an inline confirmation opens. */
export function useFocusWhenOpen<T extends HTMLElement>(
  active: boolean,
  target: RefObject<T | null>,
): void {
  useEffect(() => {
    if (active) {
      target.current?.focus();
    }
  }, [active, target]);
}
