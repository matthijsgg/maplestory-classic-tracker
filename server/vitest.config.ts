import { cloudflareTest, readD1Migrations } from "@cloudflare/vitest-plugin";
import { defineConfig } from "vitest/config";

export default defineConfig(async () => {
  const migrations = await readD1Migrations("./migrations");
  return {
    test: {
      projects: [
        {
          // The Worker in the real Workers runtime, with a real local D1 (fresh per test, see test/setup.ts).
          plugins: [
            cloudflareTest({
              wrangler: { configPath: "./wrangler.jsonc" },
              miniflare: {
                bindings: {
                  TEST_MIGRATIONS: migrations,
                  ADMIN_TOKEN: "test-admin-token",
                  ALLOW_PLAIN: "1",
                  ALLOW_DEV_BUILDS: "",
                  DEV_SEED: "",
                },
              },
            }),
          ],
          test: {
            name: "worker",
            include: ["test/*.test.ts"],
            setupFiles: ["./test/setup.ts"],
            sequence: { groupOrder: 0 },
          },
        },
        {
          // CPU time of parse + validate, in Node: the Workers runtime freezes timers during a request.
          // Runs after the worker tests (groupOrder), so they don't compete for the CPU.
          test: { name: "cpu", environment: "node", include: ["test/cpu/*.test.ts"], sequence: { groupOrder: 1 } },
        },
        {
          // Deploy settings read from the files themselves: static/_headers, wrangler.jsonc, the Angular build's options.
          test: { name: "config", environment: "node", include: ["test/config/*.test.ts"], sequence: { groupOrder: 1 } },
        },
      ],
    },
  };
});
