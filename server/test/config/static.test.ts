// The deploy settings that only matter on the internet, read from the files themselves (Node, not the Workers runtime):
// static/_headers (copied into public/ for every build), wrangler.jsonc's production vars, and the Angular build's
// settings that keep inline scripts out of the page, so the CSP can forbid them.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

const server = join(__dirname, "..", "..");

/** _headers: a path pattern line, then indented "Name: value" lines. */
function parseHeaders(text: string): Map<string, Map<string, string>> {
  const rules = new Map<string, Map<string, string>>();
  let current: Map<string, string> | undefined;
  for (const line of text.split(/\r?\n/)) {
    if (line.trim() === "" || line.trim().startsWith("#")) continue;
    if (!/^\s/.test(line)) {
      current = new Map();
      rules.set(line.trim(), current);
    } else {
      const i = line.indexOf(":");
      current!.set(line.slice(0, i).trim().toLowerCase(), line.slice(i + 1).trim());
    }
  }
  return rules;
}

const headers = parseHeaders(readFileSync(join(server, "static", "_headers"), "utf8"));

describe("static/_headers", () => {
  const all = headers.get("/*")!;

  it("forbids inline and foreign scripts, framing, plugins and forms elsewhere", () => {
    const csp = Object.fromEntries(
      all.get("content-security-policy")!.split(";").map((d) => {
        const [name, ...values] = d.trim().split(/\s+/);
        return [name, values];
      }),
    );
    expect(csp["default-src"]).toEqual(["'self'"]);
    expect(csp["script-src"]).toEqual(["'self'"]);
    expect(csp["connect-src"]).toEqual(["'self'"]);
    expect(csp["img-src"]).toEqual(["'self'", "data:"]);
    expect(csp["object-src"]).toEqual(["'none'"]);
    expect(csp["frame-ancestors"]).toEqual(["'none'"]);
    expect(csp["base-uri"]).toEqual(["'self'"]);
    expect(all.get("x-content-type-options")).toBe("nosniff");
    expect(all.get("x-frame-options")).toBe("DENY");
    expect(all.get("referrer-policy")).toBe("strict-origin-when-cross-origin");
  });

  it("caches the daily data for an hour, icons and hashed build files for long", () => {
    expect(headers.get("/data/v1/*")!.get("cache-control")).toBe("public, max-age=3600");
    // A day: long, but a missing icon's fallback page (200, text/html) mustn't be kept for weeks.
    expect(headers.get("/img/*")!.get("cache-control")).toBe("public, max-age=86400");
    for (const p of ["/main-*", "/chunk-*", "/polyfills-*", "/styles-*"])
      expect(headers.get(p)!.get("cache-control"), p).toContain("immutable");
    // Nothing that changes without a new name (index.html, the data) is immutable.
    for (const [p, h] of headers) if (!/^\/(main|chunk|polyfills|styles)-\*$/.test(p)) expect(h.get("cache-control") ?? "", p).not.toContain("immutable");
  });
});

describe("production settings", () => {
  const jsonc = readFileSync(join(server, "wrangler.jsonc"), "utf8").replace(/^\s*\/\/.*$/gm, "");
  const config = JSON.parse(jsonc) as { name: string; vars: Record<string, string>; d1_databases: { binding: string }[] };

  it("enables no development switch (they are only ever in .dev.vars)", () => {
    expect(config.vars.ALLOW_PLAIN).toBe("");
    expect(config.vars.ALLOW_DEV_BUILDS).toBe("");
    expect(config.vars).not.toHaveProperty("DEV_SEED");
    expect(config.vars).not.toHaveProperty("ADMIN_TOKEN");
    expect(config.d1_databases[0]!.binding).toBe("DB");
  });

  it("the Angular build puts no script in the page (critical CSS inlining would add one)", () => {
    const angular = JSON.parse(readFileSync(join(server, "..", "web", "angular.json"), "utf8"));
    const production = angular.projects.web.architect.build.configurations.production;
    expect(production.optimization.styles.inlineCritical).toBe(false);
    const index = readFileSync(join(server, "..", "web", "src", "index.html"), "utf8");
    expect(index).not.toMatch(/<script(?![^>]*\bsrc=)/i);
    expect(index).not.toMatch(/\son[a-z]+=/i);
  });
});
