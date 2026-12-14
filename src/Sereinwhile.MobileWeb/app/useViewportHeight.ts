import { useEffect } from "react";

/**
 * Keeps the app shell inside the visual viewport. On mobile browsers the
 * keyboard can shrink visualViewport without changing the layout viewport, so
 * the composer stays visible instead of sitting under the keyboard.
 */
export function useViewportHeight(): void {
  useEffect(() => {
    const viewport = window.visualViewport;
    let frame = 0;

    const apply = () => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        const height = viewport?.height ?? window.innerHeight;
        if (height > 0) {
          document.documentElement.style.setProperty(
            "--app-height",
            `${height}px`,
          );
        }
      });
    };

    apply();
    viewport?.addEventListener("resize", apply);
    viewport?.addEventListener("scroll", apply);
    window.addEventListener("resize", apply);

    return () => {
      cancelAnimationFrame(frame);
      viewport?.removeEventListener("resize", apply);
      viewport?.removeEventListener("scroll", apply);
      window.removeEventListener("resize", apply);
      document.documentElement.style.removeProperty("--app-height");
    };
  }, []);
}
