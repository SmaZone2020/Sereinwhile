// Deterministic host-configured command fixture for SW-0072 workspace Execute.
// It receives a fixed mode from the Host command catalog and optional allowlisted
// request arguments; it never needs network or secrets.
const mode = process.argv[2] ?? "ok";
const args = process.argv.slice(3);
const cwdName = process.cwd().split(/[\\/]/).filter(Boolean).pop() ?? "";

if (mode === "slow") {
  setTimeout(() => {
    process.stdout.write("slow-done\n");
  }, 8_000);
} else if (mode === "flood") {
  process.stdout.write("x".repeat(4_096));
} else if (mode === "fail") {
  process.stderr.write("fixture-failure\n");
  process.exitCode = 3;
} else {
  process.stdout.write(`ok cwd=${cwdName} args=${args.join(",")}\n`);
}
