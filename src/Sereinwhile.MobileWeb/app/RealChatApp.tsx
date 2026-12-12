import { useEffect, useState } from "react";
import { useChatWorkspace } from "./useChatWorkspace";
import { RealDesktopShell } from "./RealDesktopShell";
import { RealMobileShell, type MobileView } from "./RealMobileShell";
import { useViewportHeight } from "./useViewportHeight";

export type ChatLayout = "mobile" | "desktop";

interface RealChatAppProps {
  layout: ChatLayout;
  theme: "light" | "dark";
}

export function RealChatApp({ layout, theme }: RealChatAppProps) {
  const workspace = useChatWorkspace(layout === "desktop");
  const [mobileView, setMobileView] = useState<MobileView>("roster");

  useViewportHeight();

  useEffect(() => {
    document.documentElement.dataset.layout = layout;
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.mode = "chat";
    document.documentElement.dataset.mobileView = mobileView;
  }, [layout, theme, mobileView]);

  if (layout === "mobile") {
    return (
      <RealMobileShell
        workspace={workspace}
        view={mobileView}
        onViewChange={setMobileView}
      />
    );
  }

  return <RealDesktopShell workspace={workspace} />;
}
