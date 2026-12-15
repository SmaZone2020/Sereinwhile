// Global right-button drag guard for the workstation shell.
//
// Browsers such as Chromium/Edge and mouse-gesture extensions can react to a
// held right button with context menus, text selection, native drag, auxclick
// navigation or right-drag gestures. The product workstation owns right-button
// dragging, so this guard cancels those page-level defaults while the right
// button is held, captures the pointer during a drag, and keeps the gesture
// state visible through data attributes for styling and tests. Browser-level
// or extension-level mouse gestures remain outside the web platform sandbox and
// may still need to be disabled in the browser settings when a user wants the
// browser to ignore right-drag globally.

const DRAG_THRESHOLD_PX = 6;
const CONTEXT_SUPPRESS_MS = 250;

export function installRightDragGuard(
  targetDocument: Document = document,
): () => void {
  const root = targetDocument.documentElement;
  const view = targetDocument.defaultView;
  let active = false;
  let dragging = false;
  let pointerId: number | null = null;
  let startX = 0;
  let startY = 0;
  let suppressUntil = 0;
  let captureTarget: Element | null = null;

  const releaseCapture = () => {
    if (captureTarget !== null && pointerId !== null) {
      try {
        if (captureTarget.hasPointerCapture?.(pointerId)) {
          captureTarget.releasePointerCapture(pointerId);
        }
      } catch {
        // The pointer may already be gone; state cleanup still runs below.
      }
    }
    captureTarget = null;
  };

  const clear = () => {
    releaseCapture();
    active = false;
    dragging = false;
    pointerId = null;
    delete root.dataset.rightButtonDown;
    delete root.dataset.rightDragging;
  };

  const finish = (event: PointerEvent, preventDefault: boolean) => {
    if (!active || event.pointerId !== pointerId) {
      return;
    }
    if (dragging) {
      suppressUntil = Date.now() + CONTEXT_SUPPRESS_MS;
      if (preventDefault) {
        event.preventDefault();
      }
    }
    clear();
  };

  const onPointerDown = (event: PointerEvent) => {
    if (event.button !== 2 || event.pointerType === "touch") {
      return;
    }
    if (active) {
      clear();
    }
    active = true;
    dragging = false;
    pointerId = event.pointerId;
    startX = event.clientX;
    startY = event.clientY;
    root.dataset.rightButtonDown = "true";
    if (event.target instanceof Element && event.target.setPointerCapture) {
      try {
        event.target.setPointerCapture(event.pointerId);
        captureTarget = event.target;
      } catch {
        captureTarget = null;
      }
    }
    // Stop native focus loss, selection, dragstart and browser gesture
    // initiation where Chromium respects a canceled pointerdown.
    event.preventDefault();
  };

  const onPointerMove = (event: PointerEvent) => {
    if (!active || event.pointerId !== pointerId) {
      return;
    }
    if ((event.buttons & 2) === 0) {
      finish(event, false);
      return;
    }
    if (
      !dragging
      && Math.hypot(event.clientX - startX, event.clientY - startY) >= DRAG_THRESHOLD_PX
    ) {
      dragging = true;
      root.dataset.rightDragging = "true";
    }
    if (dragging) {
      event.preventDefault();
    }
  };

  const onMouseMove = (event: MouseEvent) => {
    if (active && (event.buttons & 2) !== 0 && dragging) {
      event.preventDefault();
    }
  };

  const onPointerUp = (event: PointerEvent) => {
    finish(event, true);
  };

  const onMouseUp = (event: MouseEvent) => {
    if (event.button === 2 && active) {
      if (dragging) {
        suppressUntil = Date.now() + CONTEXT_SUPPRESS_MS;
      }
      clear();
    }
  };

  const onContextMenu = (event: MouseEvent) => {
    if (active || dragging || Date.now() < suppressUntil) {
      event.preventDefault();
      event.stopPropagation();
    }
  };

  const onSelectStart = (event: Event) => {
    if (active || dragging) {
      event.preventDefault();
    }
  };

  const onDragStart = (event: Event) => {
    if (active || dragging) {
      event.preventDefault();
    }
  };

  const onAuxClick = (event: MouseEvent) => {
    if (event.button === 2 && (active || dragging || Date.now() < suppressUntil)) {
      event.preventDefault();
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Escape" && active) {
      clear();
    }
  };

  const onBlur = () => clear();
  const onVisibilityChange = () => {
    if (targetDocument.hidden) {
      clear();
    }
  };

  targetDocument.addEventListener("pointerdown", onPointerDown, true);
  targetDocument.addEventListener("pointermove", onPointerMove, {
    capture: true,
    passive: false,
  });
  targetDocument.addEventListener("mousemove", onMouseMove, {
    capture: true,
    passive: false,
  });
  targetDocument.addEventListener("pointerup", onPointerUp, true);
  targetDocument.addEventListener("pointercancel", onPointerUp, true);
  targetDocument.addEventListener("mouseup", onMouseUp, true);
  targetDocument.addEventListener("contextmenu", onContextMenu, true);
  targetDocument.addEventListener("selectstart", onSelectStart, true);
  targetDocument.addEventListener("dragstart", onDragStart, true);
  targetDocument.addEventListener("auxclick", onAuxClick, true);
  targetDocument.addEventListener("keydown", onKeyDown, true);
  view?.addEventListener("blur", onBlur);
  targetDocument.addEventListener("visibilitychange", onVisibilityChange);

  return () => {
    clear();
    targetDocument.removeEventListener("pointerdown", onPointerDown, true);
    targetDocument.removeEventListener("pointermove", onPointerMove, true);
    targetDocument.removeEventListener("mousemove", onMouseMove, true);
    targetDocument.removeEventListener("pointerup", onPointerUp, true);
    targetDocument.removeEventListener("pointercancel", onPointerUp, true);
    targetDocument.removeEventListener("mouseup", onMouseUp, true);
    targetDocument.removeEventListener("contextmenu", onContextMenu, true);
    targetDocument.removeEventListener("selectstart", onSelectStart, true);
    targetDocument.removeEventListener("dragstart", onDragStart, true);
    targetDocument.removeEventListener("auxclick", onAuxClick, true);
    targetDocument.removeEventListener("keydown", onKeyDown, true);
    view?.removeEventListener("blur", onBlur);
    targetDocument.removeEventListener("visibilitychange", onVisibilityChange);
  };
}
