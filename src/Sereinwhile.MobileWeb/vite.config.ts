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
  server: {
    proxy: {
      "/api": "http://127.0.0.1:5217",
    },
  },
  preview: {
    proxy: {
      "/api": "http://127.0.0.1:5217",
    },
  },
});
