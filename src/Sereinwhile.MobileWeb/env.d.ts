// Vite replaces process.env.NODE_ENV in the client bundle. The vendored beUI
// tooltip reads it for a development-only warning, so declare the minimal shape
// instead of adding Node typings to a browser-only app.
declare const process: {
  env: {
    NODE_ENV?: "development" | "production" | "test";
  };
};
