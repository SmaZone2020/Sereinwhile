import tailwindcss from "@tailwindcss/vite";
import { defineConfig } from "vite";

const vendorDirectory = decodeURIComponent(
  new URL("./vendor", import.meta.url).pathname,
).replace(/^\/([A-Za-z]:\/)/, "$1");

export default defineConfig({
  plugins: [tailwindcss()],
  resolve: {
    alias: {
      "@": vendorDirectory,
    },
  },
});
