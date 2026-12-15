import { spawnSync } from "node:child_process";
import { existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const runtime = join(root, "tests", "spikes", "SW-0001", "runtime", "RuntimeProbe.csproj");
const backendContractChecks = join(root, "tests", "contracts", "SW-0058", "ContractChecks.csproj");
const web = join(root, "tests", "spikes", "SW-0001", "web");
const mobileWeb = join(root, "src", "Sereinwhile.MobileWeb");

// Run npm through its JS entry point so no shell or .cmd shim is required on Windows.
function npm(args) {
  const candidates = [
    process.env.npm_execpath,
    join(dirname(process.execPath), "node_modules", "npm", "bin", "npm-cli.js"),
    join(dirname(process.execPath), "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
  ];
  const cli = candidates.find((value) => value?.endsWith(".js") && existsSync(value));
  return cli ? { command: process.execPath, args: [cli, ...args] } : { command: "npm", args };
}

const steps = [
  {
    label: "commit message tests",
    command: process.execPath,
    args: ["--test", join(root, "tests", "quality", "commit.test.mjs")],
  },
  {
    label: "commit message validator syntax",
    command: process.execPath,
    args: ["--check", join(root, "scripts", "validate-commit.mjs")],
  },
  { label: "unstaged whitespace", command: "git", args: ["diff", "--check"] },
  { label: "staged whitespace", command: "git", args: ["diff", "--cached", "--check"] },
  {
    label: "runtime locked restore",
    command: "dotnet",
    args: ["restore", runtime, "--locked-mode"],
  },
  {
    label: "runtime release build",
    command: "dotnet",
    args: ["build", runtime, "-c", "Release", "--no-restore", "-p:TreatWarningsAsErrors=true"],
  },
  {
    label: "runtime format verification",
    command: "dotnet",
    args: ["format", runtime, "--verify-no-changes", "--no-restore"],
  },
  {
    label: "runtime run",
    command: "dotnet",
    args: ["run", "--project", runtime, "-c", "Release", "--no-build"],
  },
  {
    label: "backend release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "admin CLI release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "offline contract checks release build",
    command: "dotnet",
    args: ["build", backendContractChecks, "-c", "Release", "--nologo"],
  },
  {
    label: "offline contract checks format verification",
    command: "dotnet",
    args: ["format", backendContractChecks, "--verify-no-changes", "--no-restore"],
  },
  {
    label: "offline contract checks",
    command: "dotnet",
    args: ["run", "--project", backendContractChecks, "-c", "Release", "--no-build"],
  },
  {
    label: "cognitive kernel release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Cognition", "Sereinwhile.Cognition.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "motivation release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Motivation", "Sereinwhile.Motivation.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "scheduler release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Scheduler", "Sereinwhile.Scheduler.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "outbox release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Outbox", "Sereinwhile.Outbox.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "memory release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Memory", "Sereinwhile.Memory.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "memory postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Memory.Postgres", "Sereinwhile.Memory.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "memory worker release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Memory.Worker", "Sereinwhile.Memory.Worker.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "exploration release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Exploration", "Sereinwhile.Exploration.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "exploration postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Exploration.Postgres", "Sereinwhile.Exploration.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "communication release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Communication", "Sereinwhile.Communication.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "workspace release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Workspace", "Sereinwhile.Workspace.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "tasks release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Tasks", "Sereinwhile.Tasks.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "tasks postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Tasks.Postgres", "Sereinwhile.Tasks.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "tools release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Tools", "Sereinwhile.Tools.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "world model release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.WorldModel", "Sereinwhile.WorldModel.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "world model postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.WorldModel.Postgres", "Sereinwhile.WorldModel.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "profile release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Profile", "Sereinwhile.Profile.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "profile postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Profile.Postgres", "Sereinwhile.Profile.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "mind release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Mind", "Sereinwhile.Mind.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "evolution release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Evolution", "Sereinwhile.Evolution.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "evolution postgres release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Evolution.Postgres", "Sereinwhile.Evolution.Postgres.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  {
    label: "schema release build",
    command: "dotnet",
    args: [
      "build",
      join(root, "src", "Sereinwhile.Schema", "Sereinwhile.Schema.csproj"),
      "-c",
      "Release",
      "--nologo",
    ],
  },
  ...["Policy", "ControlPlane", "ModelProvider", "Chat", "Persistence", "Prompts", "Cognition.Postgres", "Communication.Postgres"].map(
    (project) => ({
      label: `${project} release build`,
      command: "dotnet",
      args: [
        "build",
        join(root, "src", `Sereinwhile.${project}`, `Sereinwhile.${project}.csproj`),
        "-c",
        "Release",
        "--nologo",
      ],
    }),
  ),
  ...["Policy", "Cognition", "Cognition.Postgres", "Motivation", "Scheduler", "Outbox", "Memory", "Memory.Postgres", "Memory.Worker", "Exploration", "Exploration.Postgres", "Communication", "Communication.Postgres", "Workspace", "Tasks", "Tasks.Postgres", "Tools", "WorldModel", "WorldModel.Postgres", "Profile", "Profile.Postgres", "Mind", "Evolution", "Evolution.Postgres", "ControlPlane", "ModelProvider", "Chat", "Persistence", "Prompts", "Schema", "Host", "Admin"].map(
    (project) => ({
      label: `${project} format verification`,
      command: "dotnet",
      args: [
        "format",
        join(root, "src", `Sereinwhile.${project}`, `Sereinwhile.${project}.csproj`),
        "--verify-no-changes",
        "--no-restore",
      ],
    }),
  ),
  { label: "web strict build", ...npm(["--prefix", web, "run", "build"]) },
  { label: "web build verification", ...npm(["--prefix", web, "run", "verify"]) },
  {
    label: "mobile web vendor verification",
    command: process.execPath,
    args: [join(mobileWeb, "prepare.mjs")],
  },
  { label: "mobile web strict build", ...npm(["--prefix", mobileWeb, "run", "build"]) },
  { label: "mobile web build verification", ...npm(["--prefix", mobileWeb, "run", "verify"]) },
  {
    label: "SW-0060 design foundation verification",
    command: process.execPath,
    args: [join(root, "tests", "spikes", "SW-0060", "check-foundation.mjs")],
  },
];

for (const step of steps) {
  console.log(`\n[quality] ${step.label}`);
  const result = spawnSync(step.command, step.args, { cwd: root, stdio: "inherit" });
  if (result.error) throw result.error;
  if (result.status !== 0) {
    console.error(`[quality] failed: ${step.label} (exit ${result.status ?? "unknown"})`);
    process.exit(result.status ?? 1);
  }
}

console.log("\n[quality] all checks passed");
