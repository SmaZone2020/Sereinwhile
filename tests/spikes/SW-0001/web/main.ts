import { version } from "react";
import { createRoot } from "react-dom/client";

const root = createRoot(document.createDocumentFragment());
root.render(null);
document.documentElement.dataset.reactVersion = version;
